// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using Llm.Api.Code.ChangeReports;
using Llm.Core.Code;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Llm.Core.Scorecard;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Scorecard;

public sealed record MeasuredPerson(Guid Id, string Name, IReadOnlyList<PersonMetric> Metrics);

/// <summary>
/// Keeps people's code metrics (<see cref="MetricRules"/>): worked out again after each report that counts, when one is deleted
/// and once a day. Who turned them off, is disabled or has had processing of their data restricted has none; nobody has any
/// while change reports are off.
/// </summary>
public sealed class PersonMetrics(AppDbContext db, IOptionsMonitor<ReviewOptions> options, TimeProvider clock)
{
    private static readonly int Longest = MetricRules.Windows.Max();
    /// <summary>Whoever works them out holds this, so that two replicas do not write the same rows.</summary>
    private const long Writing = 0x636f64656d657472;

    private IQueryable<AppUser> Measured() => db.Users.AsNoTracking().Where(u => !u.IsDisabled && u.ProcessingRestrictedAt == null && u.CodeMetricsOffAt == null);

    /// <summary>Works them out again, of these people or of everyone.</summary>
    public async Task MeasureAsync(IReadOnlyCollection<Guid>? people, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({Writing})", ct);
        await db.PersonMetrics.Where(m => people == null || people.Contains(m.UserId)).ExecuteDeleteAsync(ct);
        if (options.CurrentValue.ChangeReports != ReviewOptions.Off)
        {
            var ids = await Measured().Where(u => people == null || people.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
            var rows = await RowsAsync(ids, now, ct);
            db.PersonMetrics.AddRange(rows);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                // Let go of these alone: the caller may still be at work on what else is tracked.
                rows.ForEach(r => db.Entry(r).State = EntityState.Detached);
            }
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>Works everyone's out once a day: a window moves on though no report is made.</summary>
    public async Task MeasureDailyAsync(CancellationToken ct)
    {
        var today = new DateTimeOffset(clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        if (!await db.PersonMetrics.AnyAsync(m => m.At >= today, ct) || await db.PersonMetrics.AnyAsync(m => m.At < today, ct))
        {
            await MeasureAsync(null, ct);
        }
    }

    private async Task<List<PersonMetric>> RowsAsync(List<Guid> ids, DateTimeOffset now, CancellationToken ct)
    {
        var from = now.AddDays(-Longest);
        // Only the reports of reviews admins: others may have read a part of a repository's people.
        var said = db.ChangeReportPeople.AsNoTracking().Where(x => x.UserId != null && ids.Contains(x.UserId.Value))
            .Join(db.ChangeReports.Where(r => r.Counts && r.CreatedAt >= from), x => x.ReportId, r => r.Id, (x, r) => new { Person = x.UserId!.Value, r.RunId, r.CreatedAt, x.Content });
        var reported = (await said.Select(x => x.Person).Distinct().ToListAsync(ct)).ToHashSet();
        var reviews = (await db.CodeReviews.AsNoTracking().Where(x => x.Status == CodeReview.Done && x.CreatedAt >= from && ids.Contains(x.UserId)).Select(x => new { x.UserId, x.CreatedAt })
                .Concat(db.CodeReviewRuns.AsNoTracking().Where(x => x.Status == CodeReviewRun.Done && x.Trigger != CodeReviewRun.Earlier && x.Preset != CodeReviewTask.ChangeReport && x.CreatedAt >= from && ids.Contains(x.UserId)).Select(x => new { x.UserId, x.CreatedAt }))
                .ToListAsync(ct)).ToLookup(x => x.UserId, x => x.CreatedAt);
        var fixes = (await db.CodeFixes.AsNoTracking().Where(x => x.Status == CodeFix.Opened && x.CreatedAt >= from && ids.Contains(x.UserId)).Select(x => new { x.UserId, x.CreatedAt }).ToListAsync(ct))
            .ToLookup(x => x.UserId, x => x.CreatedAt);
        var days = (await db.GatewayRequests.AsNoTracking().Where(r => r.SourceKind == SourceKind.CodeArena && r.Status == GatewayRequest.Done && r.StartedAt >= from && r.UserId != null && ids.Contains(r.UserId.Value))
            .Select(r => new { Person = r.UserId!.Value, Day = r.StartedAt.Date }).Distinct().ToListAsync(ct)).ToLookup(x => x.Person, x => DateOnly.FromDateTime(x.Day));

        var rows = new List<PersonMetric>();
        foreach (var id in ids.Where(id => reported.Contains(id) || reviews.Contains(id) || fixes.Contains(id) || days.Contains(id)))
        {
            // One person's reports at a time: each has up to 2,000 commits.
            var reports = !reported.Contains(id) ? [] : (await said.Where(x => x.Person == id).ToListAsync(ct))
                .Select(x => new ReportedPerson(x.RunId, x.CreatedAt, JsonSerializer.Deserialize<PersonFacts>(x.Content, ReportContent.Json) ?? new())).ToList();
            foreach (var window in MetricRules.Windows)
            {
                rows.AddRange(MetricRules.FromReports(reports, window, now).Concat(MetricRules.FromArena([.. reviews[id]], [.. fixes[id]], [.. days[id]], window, now))
                    .Select(m => new PersonMetric { UserId = id, Metric = Cut(m.Metric), Window = m.Window, Value = m.Value, Basis = JsonSerializer.Serialize(m.Basis, MetricRules.Json), At = now })
                    .DistinctBy(m => m.Metric));
            }
        }
        return rows;
    }

    private static string Cut(string s) => s.Length <= PersonMetric.LongestName ? s : s[..PersonMetric.LongestName];

    /// <summary>A person's own, over every window.</summary>
    public Task<List<PersonMetric>> OfAsync(Guid person, CancellationToken ct) =>
        db.PersonMetrics.AsNoTracking().Where(m => m.UserId == person && Measured().Any(u => u.Id == m.UserId)).OrderBy(m => m.Window).ThenBy(m => m.Metric).ToListAsync(ct);

    /// <summary>Everyone's over a window. Asked again at reading: who turned theirs off since they were worked out is not in it.</summary>
    public async Task<List<MeasuredPerson>> AllAsync(int window, CancellationToken ct)
    {
        var rows = await db.PersonMetrics.AsNoTracking().Where(m => m.Window == window).ToListAsync(ct);
        var ids = rows.Select(m => m.UserId).Distinct().ToList();
        var names = await Measured().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, Name = u.DisplayName.Length > 0 ? u.DisplayName : u.UserName! }).ToListAsync(ct);
        var theirs = rows.ToLookup(m => m.UserId);
        return [.. names.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).Select(n => new MeasuredPerson(n.Id, n.Name, [.. theirs[n.Id].OrderBy(m => m.Metric, StringComparer.Ordinal)]))];
    }
}
