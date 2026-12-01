// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Core.CoreIntel;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.CoreIntel;

/// <summary>
/// Which of Core Intel's sources a person may read themselves, whatever scope names them: a repository Core Intel lets them
/// read, a document source with a document they may read, a data connection open to them, and every pack. A scope's page
/// names to its readers only these, so a scope never tells anyone the name of a source they could not read without it.
/// </summary>
public sealed class SourceReach(AppDbContext db, Knowledge.KnowledgeSearch knowledge, Insights.DataQuestions data, CoreIntelMcp coreIntel)
{
    public async Task<HashSet<Guid>> ReadableAsync(AppUser me, CancellationToken ct)
    {
        var readers = await knowledge.ReadersAsync(me, ct);
        var documents = (await db.KnowledgeDocuments.AsNoTracking()
            .Where(d => d.SourceId != null && d.Readers.Any(r => readers.Contains(r)) && d.Requires.All(r => readers.Contains(r)))
            .Select(d => d.SourceId!.Value).Distinct().ToListAsync(ct)).Select(id => id.ToString()).ToHashSet(StringComparer.Ordinal);
        var dataSources = (await data.SourcesForAsync(me, ct)).Select(s => s.Id.ToString()).ToHashSet(StringComparer.Ordinal);
        var repos = await ReposAsync(me, ct);
        var all = await db.CoreIntelSources.AsNoTracking().Select(s => new { s.Id, s.Kind, s.Ref }).ToListAsync(ct);
        return [.. all.Where(s => s.Kind switch
        {
            SourceKinds.Pack => true,
            SourceKinds.Documents => documents.Contains(s.Ref),
            SourceKinds.Data => dataSources.Contains(s.Ref),
            SourceKinds.Repo => repos.Contains(s.Ref),
            _ => false,
        }).Select(s => s.Id)];
    }

    /// <summary>The repositories Core Intel lets the person read, as sources name them ("gitlab:group/project"); none when it cannot be asked.</summary>
    private async Task<HashSet<string>> ReposAsync(AppUser me, CancellationToken ct)
    {
        if (!coreIntel.Enabled || me.Email is not { Length: > 0 } email)
        {
            return [];
        }
        try
        {
            var session = await coreIntel.ConnectAsync(me.Id, email, ct);
            var (text, isError) = await session.CallAsync("index_status", [], null, ct);
            if (isError)
            {
                return [];
            }
            var rows = JsonNode.Parse(text) switch
            {
                JsonObject o when o["result"] is JsonArray a => a,
                JsonArray a => a,
                _ => [],
            };
            return [.. rows.OfType<JsonObject>().Select(r => r["path_with_namespace"]?.ToString()).Where(p => p is { Length: > 0 }).Select(p => "gitlab:" + p)];
        }
        catch (Exception ex) when (ex is McpException or HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            // Unknown is unreadable: the scope's page names none of its repositories.
            return [];
        }
    }
}
