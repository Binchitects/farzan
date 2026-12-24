// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Knowledge;

/// <summary>
/// What needs a person's look in company knowledge: documents past their review day, verified longer ago than the window or never
/// verified, documents with no owner, and documents whose text is the same as another's (the same text under two names). Made on
/// request, and each night kept (one a day) so the page and the audit can show it.
/// </summary>
public static class KnowledgeTrustReport
{
    private const int Listed = 200;

    public static async Task<JsonObject> ComputeAsync(AppDbContext db, DateTimeOffset now, int withinDays, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var since = now - TimeSpan.FromDays(withinDays);
        var docs = await db.KnowledgeDocuments.AsNoTracking().Where(d => d.SourceId != null)
            .GroupJoin(db.KnowledgeTrust, d => d.Id, t => t.DocumentId, (d, t) => new { d, t })
            .SelectMany(x => x.t.DefaultIfEmpty(), (x, t) => new
            {
                x.d.Id, x.d.Title, x.d.Url, Source = db.KnowledgeSources.Where(s => s.Id == x.d.SourceId).Select(s => s.Name).FirstOrDefault(),
                Owner = t == null ? null : t.Owner, VerifiedAt = t == null ? (DateTimeOffset?)null : t.VerifiedAt, ReviewBy = t == null ? (DateOnly?)null : t.ReviewBy,
            }).ToListAsync(ct);
        string StatusOf(DateTimeOffset? v, DateOnly? r) => v is null ? "unverified" : r is { } d && d < today ? "review overdue" : v < since ? "stale" : "verified";
        var needing = docs.Select(d => (Doc: d, Status: StatusOf(d.VerifiedAt, d.ReviewBy))).Where(x => x.Status != "verified").ToList();
        var duplicates = (await db.Database.SqlQueryRaw<DuplicateRow>(
            "SELECT x.\"Id\", x.\"Title\", x.\"Source\", x.\"Hash\" FROM (SELECT d.\"Id\", d.\"Title\", s.\"Name\" AS \"Source\", " +
            "md5(string_agg(c.\"Text\", ' ' ORDER BY c.\"Ordinal\")) AS \"Hash\" FROM knowledge_documents d JOIN knowledge_chunks c ON c.\"DocumentId\" = d.\"Id\" " +
            "LEFT JOIN knowledge_sources s ON s.\"Id\" = d.\"SourceId\" WHERE d.\"SourceId\" IS NOT NULL GROUP BY d.\"Id\", d.\"Title\", s.\"Name\") x " +
            "WHERE x.\"Hash\" IN (SELECT md5h FROM (SELECT md5(string_agg(c.\"Text\", ' ' ORDER BY c.\"Ordinal\")) AS md5h FROM knowledge_documents d JOIN knowledge_chunks c ON c.\"DocumentId\" = d.\"Id\" " +
            "WHERE d.\"SourceId\" IS NOT NULL GROUP BY d.\"Id\") y GROUP BY md5h HAVING count(*) > 1) ORDER BY x.\"Hash\", x.\"Title\"").ToListAsync(ct))
            .GroupBy(r => r.Hash).Select(g => g.ToList()).ToList();
        JsonObject Row(string? title, string? source, string? owner, string status, DateTimeOffset? v, DateOnly? r, Guid id) => new()
        {
            ["id"] = id, ["title"] = title, ["source"] = source, ["owner"] = owner, ["status"] = status,
            ["verifiedAt"] = v?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), ["reviewBy"] = r?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        };
        return new JsonObject
        {
            ["day"] = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["documents"] = docs.Count,
            ["verified"] = docs.Count - needing.Count,
            ["unverified"] = needing.Count(x => x.Status == "unverified"),
            ["stale"] = needing.Count(x => x.Status == "stale"),
            ["reviewOverdue"] = needing.Count(x => x.Status == "review overdue"),
            ["withoutOwner"] = docs.Count(d => string.IsNullOrWhiteSpace(d.Owner)),
            ["needAttention"] = new JsonArray([.. needing.OrderBy(x => x.Status == "review overdue" ? 0 : x.Status == "stale" ? 1 : 2).ThenBy(x => x.Doc.Title).Take(Listed)
                .Select(x => (JsonNode)Row(x.Doc.Title, x.Doc.Source, x.Doc.Owner, x.Status, x.Doc.VerifiedAt, x.Doc.ReviewBy, x.Doc.Id))]),
            ["duplicateGroups"] = duplicates.Count,
            ["duplicates"] = new JsonArray([.. duplicates.Take(Listed).Select(g => (JsonNode)new JsonArray([.. g.Select(r => (JsonNode)new JsonObject
                { ["id"] = r.Id, ["title"] = r.Title, ["source"] = r.Source })]))]),
        };
    }

    public sealed class DuplicateRow
    {
        public Guid Id { get; init; }
        public required string Title { get; init; }
        public string? Source { get; init; }
        public required string Hash { get; init; }
    }
}

/// <summary>Once a night (the first replica to look after midnight UTC), the report is kept and its counts audited.</summary>
public sealed partial class KnowledgeTrustNightly(IServiceScopeFactory scopes, TimeProvider clock, ILogger<KnowledgeTrustNightly> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(15), clock, stoppingToken);
                await RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogFailed(logger, ex.Message);
                await Task.Delay(TimeSpan.FromHours(1), clock, stoppingToken);
            }
        }
    }

    /// <summary>Today's report unless kept already; true when it was made.</summary>
    public async Task<bool> RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (await db.KnowledgeReports.AnyAsync(r => r.Day == today, ct) || !await db.KnowledgeSources.AnyAsync(ct))
        {
            return false;
        }
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<KnowledgeOptions>>().CurrentValue;
        await KnowledgeGaps.ForgetAsync(db, options.QuestionDays, now, ct);
        var days = options.VerifiedWithinDays;
        var report = await KnowledgeTrustReport.ComputeAsync(db, now, days, ct);
        db.KnowledgeReports.Add(new KnowledgeReport { Day = today, Json = report.ToJsonString(), CreatedAt = now });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another replica made today's first.
            return false;
        }
        await scope.ServiceProvider.GetRequiredService<Llm.Api.Identity.Audit>().WriteAsync("knowledge.report", today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            detail: $"{report["unverified"]} unverified, {report["stale"]} stale, {report["reviewOverdue"]} review overdue, {report["duplicateGroups"]} duplicate groups");
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The nightly knowledge report failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, string reason);
}
