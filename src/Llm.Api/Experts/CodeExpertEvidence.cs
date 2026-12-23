// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Llm.Api.Chat;
using Llm.Core.Experts;
using Llm.Core.Identity;

using Branding;
namespace Llm.Api.Experts;

/// <summary>
/// The code's signs for a subject, asked of Core Intel as the person (so only repositories they may read): the repositories and
/// files whose words hold the subject, who owns those files (CODEOWNERS), and who the repositories' issues about the subject were
/// assigned to or written by. At most <see cref="Repos"/> repositories are asked about.
/// </summary>
public sealed partial class CodeExpertEvidence(CoreIntelMcp coreIntel) : IExpertCodeEvidence
{
    public const int Repos = 4, Paths = 12, Issues = 20;

    private static readonly string[] OwnersFiles = ["CODEOWNERS", ".gitlab/CODEOWNERS", "docs/CODEOWNERS", ".github/CODEOWNERS"];

    public async Task<(IReadOnlyList<ExpertEvidence> Evidence, string? Note)> ForAsync(AppUser asker, string topic, CancellationToken ct)
    {
        if (!coreIntel.Enabled)
        {
            return ([], null);
        }
        var words = string.Join(' ', Words().Matches(topic).Select(m => m.Value).Take(6));
        if (words.Length == 0)
        {
            return ([], null);
        }
        var session = await coreIntel.ConnectAsync(asker.Id, asker.Email ?? "", ct);
        var evidence = new List<ExpertEvidence>();
        var hits = Rows(await Call(session, "search_code", new JsonObject { ["query"] = words }, ct)).Where(r => r["repo_id"] is not null && r["path_with_namespace"] is not null && r["path"] is not null).ToList();
        var repos = hits.GroupBy(h => (Id: h["repo_id"]!.GetValue<long>(), Path: h["path_with_namespace"]!.GetValue<string>())).OrderByDescending(g => g.Count()).Take(Repos).ToList();
        if (repos.Count == 0)
        {
            return ([], null);
        }
        var total = Math.Max(1, repos[0].Count());
        foreach (var repo in repos)
        {
            var relevance = Math.Clamp((double)repo.Count() / total, 0.2, 1);
            var rules = await OwnersAsync(session, repo.Key.Id, ct);
            var paths = repo.Select(h => h["path"]!.GetValue<string>()).Distinct().Take(Paths).ToList();
            foreach (var owner in Owned(rules, paths).GroupBy(o => o.Owner))
            {
                // The share of the files found here that this owner owns, nearer the subject the more of them.
                var share = (double)owner.Count() / paths.Count;
                evidence.Add(new ExpertEvidence(owner.Key, ExpertKinds.Owner, $"Owns {owner.Count()} of {paths.Count} files about it in {repo.Key.Path}", null, null, Math.Clamp(relevance * (0.4 + 0.6 * share), 0.1, 1)));
            }
            var issues = Rows(await TryCall(session, "issue_list", new JsonObject { ["project"] = repo.Key.Path, ["state"] = "all", ["search"] = words, ["limit"] = Issues }, ct));
            evidence.AddRange(IssueEvidence(repo.Key.Path, issues, relevance));
        }
        return (evidence, null);
    }

    /// <summary>The people an issue list names: who each was assigned to (an assignee), and who wrote it (a contributor).</summary>
    public static List<ExpertEvidence> IssueEvidence(string repo, IEnumerable<JsonObject> issues, double relevance)
    {
        var made = new List<ExpertEvidence>();
        foreach (var issue in issues)
        {
            var title = $"#{issue["iid"]} {issue["title"]?.GetValue<string>()} ({repo})";
            var url = issue["web_url"]?.GetValue<string>();
            var at = DateTimeOffset.TryParse(issue["updated_at"]?.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : (DateTimeOffset?)null;
            foreach (var a in issue["assignees"] as JsonArray ?? [])
            {
                if (a?.GetValue<string>() is { Length: > 0 } login)
                {
                    made.Add(new ExpertEvidence(login, ExpertKinds.Assignee, title, url, at, relevance));
                }
            }
            if (issue["author"]?.GetValue<string>() is { Length: > 0 } author)
            {
                made.Add(new ExpertEvidence(author, ExpertKinds.Contributor, title, url, at, relevance * 0.6));
            }
        }
        return made;
    }

    /// <summary>The owner of each path, by the rules: (owner, path) for each owner of each path.</summary>
    public static IEnumerable<(string Owner, string Path)> Owned(IReadOnlyList<CodeOwners.Rule> rules, IEnumerable<string> paths) =>
        paths.SelectMany(p => CodeOwners.OwnersOf(rules, p).Select(o => (o, p)));

    private static async Task<IReadOnlyList<CodeOwners.Rule>> OwnersAsync(McpSession session, long repo, CancellationToken ct)
    {
        foreach (var file in OwnersFiles)
        {
            var got = await TryCall(session, "get_file", new JsonObject { ["repo_id"] = repo, ["path"] = file }, ct);
            if (got is JsonObject o && o["content"]?.GetValue<string>() is { Length: > 0 } text)
            {
                return CodeOwners.Parse(text);
            }
        }
        return [];
    }

    private static async Task<JsonNode?> Call(McpSession session, string tool, JsonObject args, CancellationToken ct)
    {
        var (text, isError) = await session.CallAsync(tool, args, null, ct);
        return isError ? throw new McpException($"{Brand.CoreIntel}: {text}") : Parse(text);
    }

    /// <summary>A call whose failure (the file is not there, the project is not readable) only means no signs from it.</summary>
    private static async Task<JsonNode?> TryCall(McpSession session, string tool, JsonObject args, CancellationToken ct)
    {
        var (text, isError) = await session.CallAsync(tool, args, null, ct);
        return isError ? null : Parse(text);
    }

    public static JsonNode? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The rows of an answer: a list, or an object holding one as "result".</summary>
    public static IEnumerable<JsonObject> Rows(JsonNode? node) =>
        (node as JsonArray ?? (node as JsonObject)?["result"] as JsonArray ?? []).OfType<JsonObject>();

    [GeneratedRegex(@"[\p{L}\p{N}_]{2,}")]
    private static partial Regex Words();
}
