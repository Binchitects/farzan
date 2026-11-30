// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Llm.Api.Operations;
using Llm.Core.CoreIntel;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.CoreIntel;

/// <summary>
/// Core Intel's sources, one model of all four kinds, kept in step with their stores: the repositories Core Intel indexes
/// (and the refs each is indexed at), the knowledge sources, Ask your data's connections and the installed packs. A source
/// that is gone is marked so, not deleted: the scopes that name it keep the line and say it is missing.
/// </summary>
public sealed partial class SourceRegistry(AppDbContext db, CoreIntelAdmin coreIntel, TimeProvider clock, ILogger<SourceRegistry> logger)
{
    /// <summary>What a store holds now: (kind, ref) to its name and detail. A store that could not be asked is left out, so its sources stay as they were.</summary>
    public sealed record Seen(string Kind, string Ref, string Name, string? Detail);

    /// <summary>Brings the registry up to date with every store; returns how many sources are present.</summary>
    public async Task<int> SyncAsync(CancellationToken ct)
    {
        var asked = new HashSet<string>(StringComparer.Ordinal);
        var seen = new List<Seen>();

        asked.Add(SourceKinds.Documents);
        seen.AddRange((await db.KnowledgeSources.AsNoTracking().Select(s => new { s.Id, s.Name, s.Kind }).ToListAsync(ct))
            .Select(s => new Seen(SourceKinds.Documents, s.Id.ToString(), s.Name, s.Kind)));
        asked.Add(SourceKinds.Data);
        seen.AddRange((await db.DataSources.AsNoTracking().Select(s => new { s.Id, s.Name, s.Kind }).ToListAsync(ct))
            .Select(s => new Seen(SourceKinds.Data, s.Id.ToString(), s.Name, s.Kind)));

        if (coreIntel.Enabled)
        {
            try
            {
                var status = await coreIntel.GetAsync("index/status", ct);
                if (status?["repos"] is JsonArray rows)
                {
                    asked.Add(SourceKinds.Repo);
                    seen.AddRange(rows.OfType<JsonObject>()
                        .Select(r => (Path: r["repo"]?.GetValue<string>() ?? "", Branch: r["branch"]?.GetValue<string>() ?? ""))
                        .Where(r => r.Path.Length > 0)
                        .GroupBy(r => r.Path, StringComparer.Ordinal)
                        .Select(g => new Seen(SourceKinds.Repo, "gitlab:" + g.Key, g.Key, string.Join(", ", g.Select(r => r.Branch).Distinct().Order(StringComparer.Ordinal)))));
                }
            }
            catch (Exception ex) when (ex is CoreIntelException or HttpRequestException or TaskCanceledException)
            {
                NotRead(logger, "repositories", ex.Message);
            }
            try
            {
                var packs = await coreIntel.GetAsync("packs", ct);
                if (packs?["packs"] is JsonArray rows && packs["error"] is null)
                {
                    asked.Add(SourceKinds.Pack);
                    seen.AddRange(rows.OfType<JsonObject>().Select(p => (Name: p["name"]?.GetValue<string>() ?? "", Version: p["version"]?.ToString()))
                        .Where(p => p.Name.Length > 0).DistinctBy(p => p.Name)
                        .Select(p => new Seen(SourceKinds.Pack, p.Name, p.Name, p.Version)));
                }
            }
            catch (Exception ex) when (ex is CoreIntelException or HttpRequestException or TaskCanceledException)
            {
                NotRead(logger, "packs", ex.Message);
            }
        }
        await ApplyAsync(asked, seen, ct);
        return await db.CoreIntelSources.CountAsync(s => s.Present, ct);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Core Intel's {What} were not read for the sources ({Error}): they stay as they were")]
    private static partial void NotRead(ILogger logger, string what, string error);

    /// <summary>The registry made to say what the stores asked hold: new ones added, the rest updated, those gone marked.</summary>
    public async Task ApplyAsync(IReadOnlySet<string> asked, IReadOnlyList<Seen> seen, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var kinds = asked.ToList();
        var rows = await db.CoreIntelSources.Where(s => kinds.Contains(s.Kind)).ToListAsync(ct);
        var byKey = rows.ToDictionary(r => (r.Kind, r.Ref));
        foreach (var s in seen.DistinctBy(s => (s.Kind, s.Ref)))
        {
            if (byKey.Remove((s.Kind, s.Ref), out var row))
            {
                row.Name = s.Name;
                row.Detail = s.Detail;
                row.Present = true;
                row.SeenAt = now;
            }
            else
            {
                db.CoreIntelSources.Add(new CoreIntelSource { Kind = s.Kind, Ref = s.Ref, Name = s.Name, Detail = s.Detail, SeenAt = now });
            }
        }
        foreach (var gone in byKey.Values)
        {
            gone.Present = false;
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Keeps the sources in step every few minutes (a new repository, source, connection or pack is a source within that time).</summary>
public sealed partial class SourceRegistrySync(IServiceScopeFactory scopes, ILogger<SourceRegistrySync> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Core Intel's sources could not be brought up to date; trying again in 5 minutes")]
    private static partial void Failed(ILogger logger, Exception ex);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<SourceRegistry>().SyncAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Failed(logger, ex);
            }
            try
            {
                await Task.Delay(Every, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
