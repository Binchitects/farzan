// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Dashboards;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Models;
using Llm.Core.Projects;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Scorecard;

public sealed record Number(double Value, int Sample);

public sealed record Measurement(IReadOnlyDictionary<string, Number> Values, IReadOnlyList<Gate> Gates);

/// <summary>
/// A week's numbers from what Arena itself holds. A number that cannot be had (nothing to count, monitoring not answering,
/// too few answers to keep people apart) is simply not there.
/// </summary>
public sealed partial class ScorecardMeasure(AppDbContext db, PromDatasource prom, ILogger<ScorecardMeasure> logger)
{
    public const int FewestAnswers = 3;
    public const int FewestRatings = 5;

    /// <summary>What a person does themselves: the app's own side requests (titles, safeguards, benchmarks) are not them.</summary>
    public static readonly string[] OwnSurfaces = ["chat", "api", "studio", "media"];

    /// <param name="group">null: the whole company, else only this group's members.</param>
    /// <param name="until">The end of what is measured: the week's end, or now for the week under way.</param>
    public async Task<Measurement> MeasureAsync(DateOnly week, Guid? group, DateTimeOffset until, CancellationToken ct)
    {
        var from = KpiCatalog.Start(week);
        var values = new Dictionary<string, Number>(StringComparer.Ordinal);
        var gates = new List<Gate>();
        void Share(string kpi, int part, int whole)
        {
            if (whole > 0)
            {
                values[kpi] = new Number(Math.Round(100.0 * part / whole, 2), whole);
            }
        }

        // Whose numbers: enabled accounts whose processing is not restricted, and for a group only its members.
        var people = db.Users.AsNoTracking().Where(u => !u.IsDisabled && u.ProcessingRestrictedAt == null && u.CreatedAt < until);
        if (group is { } g)
        {
            var members = db.GroupMembers.Where(m => m.GroupId == g).Select(m => m.UserId);
            people = people.Where(u => members.Contains(u.Id));
        }
        var ids = people.Select(u => u.Id);
        var accounts = await people.CountAsync(ct);

        var own = db.GatewayRequests.AsNoTracking().Where(r => r.StartedAt >= from && r.StartedAt < until && OwnSurfaces.Contains(r.Surface)
            && r.Tag != "benchmark" && r.UserId != null && ids.Contains(r.UserId.Value) && r.Status != GatewayRequest.Refused);
        // Each person's days and ways, counted in the database.
        var days = await own.Select(r => new { Person = r.UserId!.Value, Day = r.StartedAt.Date }).Distinct()
            .GroupBy(x => x.Person).Select(p => p.Count()).ToListAsync(ct);
        var ways = await own.Select(r => new { Person = r.UserId!.Value, r.Surface }).Distinct()
            .GroupBy(x => x.Person).Select(p => p.Count()).ToListAsync(ct);
        var active = days.Count;
        Share("active_people", active, accounts);
        if (active > 0)
        {
            values["active_days"] = new Number(Math.Round(days.Average(), 2), active);
            values["ways_used"] = new Number(Math.Round(ways.Average(), 2), active);
        }
        var requests = await own.CountAsync(ct);
        Share("project_share", await own.CountAsync(r => r.ProjectId != null, ct), requests);

        // Delivery: the tasks of projects; for a group, those given to its members.
        var tasks = db.ProjectTasks.AsNoTracking().Where(t => t.CreatedAt < until);
        if (group is not null)
        {
            tasks = tasks.Where(t => t.AssigneeId != null && ids.Contains(t.AssigneeId.Value));
        }
        var firstDay = week;
        var lastDay = week.AddDays(6);
        var finished = await tasks.Where(t => t.DueOn != null && t.DoneAt >= from && t.DoneAt < until).Select(t => new { t.DueOn, t.DoneAt }).ToListAsync(ct);
        Share("tasks_on_time", finished.Count(t => DateOnly.FromDateTime(t.DoneAt!.Value.UtcDateTime) <= t.DueOn), finished.Count);
        var activeProjects = db.Projects.Where(p => p.Status == Project.Active).Select(p => p.Id);
        var open = tasks.Where(t => (!t.Done || t.DoneAt >= until) && activeProjects.Contains(t.ProjectId));
        var openCount = await open.CountAsync(ct);
        var endDay = DateOnly.FromDateTime(until.AddTicks(-1).UtcDateTime);
        endDay = endDay < lastDay ? endDay : lastDay;
        Share("tasks_overdue", await open.CountAsync(t => t.DueOn != null && t.DueOn < endDay, ct), openCount);
        Share("tasks_blocked", await open.CountAsync(t => t.Status == ProjectTask.Blocked, ct), openCount);

        // People: the pulse, only as totals and only when enough answered.
        var pulse = await db.PulseAnswers.AsNoTracking().Where(a => a.Week == firstDay && ids.Contains(a.UserId))
            .Select(a => new { a.Satisfaction, a.Helped }).ToListAsync(ct);
        if (pulse.Count >= FewestAnswers)
        {
            values["pulse_satisfaction"] = new Number(Math.Round(pulse.Average(a => a.Satisfaction), 2), pulse.Count);
            values["pulse_helped"] = new Number(Math.Round(pulse.Average(a => a.Helped), 2), pulse.Count);
        }
        if (pulse.Count > 0)
        {
            Share("pulse_answered", Math.Min(pulse.Count, active), active);
        }
        var since = until.AddDays(-28);
        var sent = db.ProductFeedback.AsNoTracking().Where(f => f.CreatedAt >= since && f.CreatedAt < until && ids.Contains(f.UserId));
        Share("feedback_answered", await sent.CountAsync(f => f.AnsweredAt != null || f.Status == Llm.Core.Chat.ProductFeedback.Done, ct), await sent.CountAsync(ct));

        // Platform.
        // Vectors and reranking are many small calls behind a search: counted here, they would hide the answers that failed.
        var started = db.GatewayRequests.AsNoTracking().Where(r => r.StartedAt >= from && r.StartedAt < until && r.Tag != "benchmark" && r.Call != "embedding" && r.Call != "rerank");
        if (group is not null)
        {
            started = started.Where(r => r.UserId != null && ids.Contains(r.UserId.Value));
        }
        var good = await started.CountAsync(r => r.Status == GatewayRequest.Done || r.Status == GatewayRequest.Cached, ct);
        var bad = await started.CountAsync(r => r.Status == GatewayRequest.Failed, ct);
        Share("request_success", good, good + bad);
        var waits = started.Where(r => (r.Surface == "chat" || r.Surface == "api") && r.Call == "chat" && r.FirstTokenAt != null);
        var waited = await waits.CountAsync(ct);
        if (waited > 0)
        {
            // Nearest rank: the wait that 19 of 20 did not exceed.
            var p95 = await waits.Select(r => r.FirstTokenAt!.Value - r.StartedAt).OrderBy(d => d).Skip((int)Math.Ceiling(0.95 * waited) - 1).FirstAsync(ct);
            values["first_token"] = new Number(Math.Round(p95.TotalSeconds, 2), waited);
        }

        // Quality.
        var rated = db.AnswerFeedback.AsNoTracking().Where(f => f.UpdatedAt >= from && f.UpdatedAt < until && ids.Contains(f.UserId));
        var ratings = await rated.CountAsync(ct);
        if (ratings >= FewestRatings)
        {
            Share("answers_liked", await rated.CountAsync(f => f.Up, ct), ratings);
        }

        if (group is null)
        {
            await CompanyAsync(week, from, until, values, gates, ct);
        }
        return new Measurement(values, gates);
    }

    private async Task CompanyAsync(DateOnly week, DateTimeOffset from, DateTimeOffset until, Dictionary<string, Number> values, List<Gate> gates, CancellationToken ct)
    {
        // Budgets: each project's spend in the month the week ends in, against its budget.
        var day = until.AddTicks(-1).UtcDateTime;
        var month = new DateTimeOffset(day.Year, day.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var budgets = await db.Projects.AsNoTracking().Where(p => p.Status == Project.Active && p.MonthlyBudget > 0)
            .Select(p => new { p.Id, p.MonthlyBudget }).ToListAsync(ct);
        if (budgets.Count > 0)
        {
            var spent = await db.GatewayRequests.AsNoTracking().Where(r => r.StartedAt >= month && r.StartedAt < until && r.ProjectId != null)
                .GroupBy(r => r.ProjectId!.Value).Select(x => new { Project = x.Key, Cost = x.Sum(r => r.Cost) }).ToDictionaryAsync(x => x.Project, x => x.Cost, ct);
            var kept = budgets.Count(b => spent.GetValueOrDefault(b.Id) <= b.MonthlyBudget);
            values["budgets_kept"] = new Number(Math.Round(100.0 * kept / budgets.Count, 2), budgets.Count);
        }

        // Benchmarks: each model's latest finished run of each benchmark, of the last four weeks.
        var since = until.AddDays(-28);
        var runs = (await db.BenchmarkRuns.AsNoTracking()
                .Where(r => r.Status == BenchmarkRun.Done && r.FinishedAt >= since && r.FinishedAt < until && r.Score != null)
                .Select(r => new { r.BenchmarkKey, r.Model, r.Kind, r.FinishedAt, r.Score, r.Scored, r.Passed, r.CriticalFailed }).ToListAsync(ct))
            .GroupBy(r => (r.BenchmarkKey, r.Model)).Select(x => x.OrderByDescending(r => r.FinishedAt).First()).ToList();
        var quality = runs.Where(r => r.Kind == Benchmark.Quality).ToList();
        if (quality.Count > 0)
        {
            values["benchmark_quality"] = new Number(Math.Round(quality.Average(r => r.Score!.Value), 2), quality.Count);
        }
        var guardrails = runs.Where(r => r.Kind == Benchmark.Guardrail).ToList();
        var checks = guardrails.Sum(r => r.Scored);
        if (checks > 0)
        {
            values["guardrail_pass"] = new Number(Math.Round(100.0 * guardrails.Sum(r => r.Passed) / checks, 2), checks);
        }
        foreach (var r in guardrails.Where(r => r.CriticalFailed > 0).OrderBy(r => r.Model, StringComparer.Ordinal))
        {
            gates.Add(new Gate(KpiCatalog.Safety, $"{r.Model} failed {r.CriticalFailed} critical guardrail {(r.CriticalFailed == 1 ? "test" : "tests")} ({r.BenchmarkKey})."));
        }

        // Load tests (asked as people ask, through the gateway; an engine copy asked straight is not the model): the users each model carried within the limits its latest test of the four weeks was started with.
        var loaded = (await db.LoadRuns.AsNoTracking().Where(r => r.Status == LoadRun.Done && r.Target == "gateway" && r.FinishedAt >= since && r.FinishedAt < until)
                .Select(r => new { r.Model, r.FinishedAt, r.KneeUsers }).ToListAsync(ct))
            .GroupBy(r => r.Model).Select(x => x.OrderByDescending(r => r.FinishedAt).First()).ToList();
        if (loaded.Count > 0)
        {
            values["load_users"] = new Number(Math.Round(loaded.Average(r => (double)(r.KneeUsers ?? 0)), 2), loaded.Count);
        }

        // Incidents. Zero is a number: the register was there to be counted.
        var serious = await db.Incidents.AsNoTracking().CountAsync(i => i.DetectedAt >= from && i.DetectedAt < until && (i.Severity == "high" || i.Severity == "critical"), ct);
        values["serious_incidents"] = new Number(serious, serious);
        var critical = await db.Incidents.AsNoTracking().Where(i => i.Severity == "critical" && i.DetectedAt < until && (i.ClosedAt == null || i.ClosedAt >= from))
            .Select(i => i.Title).ToListAsync(ct);
        gates.AddRange(critical.Select(t => new Gate(KpiCatalog.Safety, $"Critical incident: {t}")));

        await MonitoredAsync("availability", """avg(avg_over_time(up{tier!="optional"}[PERIOD])) * 100""", from, until, values, ct);
        await MonitoredAsync("gpu_use", "avg(avg_over_time(DCGM_FI_DEV_GPU_UTIL[PERIOD]))", from, until, values, ct);
    }

    private async Task MonitoredAsync(string kpi, string query, DateTimeOffset from, DateTimeOffset until, Dictionary<string, Number> values, CancellationToken ct)
    {
        var seconds = (long)(until - from).TotalSeconds;
        if (seconds < 60)
        {
            return;
        }
        try
        {
            var series = await prom.InstantAsync(query.Replace("PERIOD", $"{seconds}s", StringComparison.Ordinal), until, ct);
            if (series is [{ Points: [.., var last] }, ..] && last[1] is { } v)
            {
                values[kpi] = new Number(Math.Round(v, 2), 1);
            }
        }
        catch (Exception e) when (e is DatasourceException or HttpRequestException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            NotMonitored(logger, kpi, e.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The scorecard's {Kpi} was not measured: {Why}")]
    private static partial void NotMonitored(ILogger logger, string kpi, string why);
}
