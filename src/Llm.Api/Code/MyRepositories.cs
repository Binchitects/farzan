// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Core.Identity;

using Branding;
namespace Llm.Api.Code;

/// <summary>A repository a person may read: its path, default branch and when it was last indexed.</summary>
public sealed record MyRepository(string Path, string? DefaultBranch, string? IndexedAt);

/// <summary>
/// The repositories a person may read, asked of core-intel as them (its index_status, which answers only for what the
/// person's own access to the code host allows). Code's pickers and the "all my repositories" reviews take their list from
/// here, on the server: a person cannot name a repository they may not read into it, and a client's list is never trusted.
/// </summary>
public static class MyRepositories
{
    public static async Task<IReadOnlyList<MyRepository>> ListAsync(CoreIntelMcp coreIntel, AppUser me, CancellationToken ct)
    {
        var session = await coreIntel.ConnectAsync(me.Id, me.Email ?? "", ct);
        var answer = await session.CallAsync("index_status", [], null, ct);
        if (answer.IsError)
        {
            throw new McpException(answer.Text.Length > 300 ? answer.Text[..300] : answer.Text);
        }
        return Parse(answer.Text);
    }

    /// <summary>One repository per path (index_status has a row per repository and branch), by path.</summary>
    public static IReadOnlyList<MyRepository> Parse(string text)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
        var rows = node switch
        {
            JsonObject o when o["result"] is JsonArray a => a.OfType<JsonObject>(),
            JsonArray a => a.OfType<JsonObject>(),
            _ => [],
        };
        return [.. rows.Where(r => !string.IsNullOrWhiteSpace(r["path_with_namespace"]?.ToString()))
            .GroupBy(r => r["path_with_namespace"]!.ToString(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var main = g.OrderByDescending(r => r["branch"]?.ToString() == r["default_branch"]?.ToString()).First();
                return new MyRepository(g.Key, main["default_branch"]?.ToString(), main["last_indexed_at"]?.ToString() ?? main["indexed_at"]?.ToString());
            })
            .OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The repositories for a review of all of a person's: theirs only, at least 2 and at most <paramref name="most"/> (the review's own limit); else
    /// the words that say why not (never a silent cut: a review that leaves some out says nothing of them).
    /// </summary>
    public static async Task<(List<string>? Projects, string? Problem)> AllAsync(CoreIntelMcp coreIntel, AppUser me, int most, CancellationToken ct)
    {
        IReadOnlyList<MyRepository> mine;
        try
        {
            mine = await ListAsync(coreIntel, me, ct);
        }
        catch (Exception ex) when (ex is McpException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (null, $"{Brand.CoreIntel} could not list your repositories: {ex.Message}");
        }
        if (mine.Count < 2)
        {
            return (null, mine.Count == 0 ? "No repository you may read is indexed yet." : $"Only one repository is yours to read ({mine[0].Path}): review it on its own.");
        }
        if (mine.Count > most)
        {
            return (null, $"You may read {mine.Count} repositories, more than the {most} one review takes: choose which to review.");
        }
        return ([.. mine.Select(r => r.Path)], null);
    }
}
