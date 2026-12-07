// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Access;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Scorecard;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Scorecard;

public sealed record KpiRequest(double? Floor, double? Target, double? Weight, bool Off = false, string? Name = null, string? Domain = null, string? Unit = null, string? Description = null);

public sealed record ScorecardSettingsRequest(double OnTrack, double AtRisk, Dictionary<string, double>? DomainWeights, List<Guid>? Groups);

public sealed record EnterRequest(DateOnly Week, Guid? Group, string Kpi, double? Value);

public sealed record ImportRequest(string Csv);

public sealed record PulseRequest(int Satisfaction, int Helped);

/// <summary>Admin → Scorecard: the week's numbers and scores, how they are scored, and numbers typed in; and each person's weekly pulse.</summary>
public static partial class ScorecardEndpoints
{
    public const int MostRows = 5_000;

    [GeneratedRegex("^[a-z][a-z0-9_]{1,59}$")]
    private static partial Regex Key();

    public static void MapScorecard(IEndpointRouteBuilder app)
    {
        var read = app.MapGroup("/api/admin/scorecard").RequirePermission(Permissions.ScorecardRead);
        read.MapGet("", GetAsync);
        read.MapGet("/preview", async (Guid? group, ScorecardService card, CancellationToken ct) => Results.Ok(await card.PreviewAsync(group, ct)));
        read.MapGet("/config", ConfigAsync);
        read.MapGet("/export", ExportAsync);
        var manage = app.MapGroup("/api/admin/scorecard").RequirePermission(Permissions.ScorecardManage);
        manage.MapPost("/measure", MeasureAsync);
        manage.MapPut("/kpis/{key}", SaveKpiAsync);
        manage.MapDelete("/kpis/{key}", ResetKpiAsync);
        manage.MapPut("/settings", SaveSettingsAsync);
        manage.MapPut("/values", EnterAsync);
        manage.MapPost("/values/import", ImportAsync);

        read.MapGet("/skills", SkillRulesAsync);
        manage.MapPut("/skills", SaveSkillRulesAsync);

        // A person's own, and everyone's ranking, for whoever is signed in.
        app.MapGet("/api/account/skills", MySkillsAsync).PersonOnly();
        app.MapGet("/api/arena/people", RankingAsync).PersonOnly();

        var pulse = app.MapGroup("/api/pulse").PersonOnly();
        pulse.MapGet("", PulseAsync);
        pulse.MapPut("", AnswerAsync);
    }

    private static async Task<IResult> GetAsync(DateOnly? week, Guid? group, AppDbContext db, ScorecardService card, CancellationToken ct)
    {
        var settings = await card.SettingsAsync(ct);
        var scope = group?.ToString() ?? ScorecardService.Company;
        var weeks = await card.WeeksAsync(scope, ct);
        var shown = week is { } w ? KpiCatalog.WeekOf(w) : weeks.Count > 0 ? weeks[0] : card.LastWeek();
        var groups = await db.Groups.AsNoTracking().Where(g => settings.Groups.Contains(g.Id)).OrderBy(g => g.Name).Select(g => new { g.Id, g.Name }).ToListAsync(ct);
        return Results.Ok(new
        {
            weeks,
            groups,
            domains = KpiCatalog.Domains,
            card = weeks.Contains(shown) ? await card.CardAsync(shown, scope, ct) : null,
            history = await card.HistoryAsync(scope, shown, 12, ct),
        });
    }

    /// <summary>A measured week as a file: slides to show, or a workbook that works the scores out again (never the week under way).</summary>
    private static async Task<IResult> ExportAsync(string? format, DateOnly? week, Guid? group, AppDbContext db, ScorecardService card, TimeProvider clock,
        ClaimsPrincipal principal, CancellationToken ct)
    {
        if (format is not ("pptx" or "xlsx"))
        {
            return AuthEndpoints.Problem(400, "format", "A report is pptx or xlsx.");
        }
        var name = group is { } g ? await db.Groups.Where(x => x.Id == g).Select(x => x.Name).SingleOrDefaultAsync(ct) : "Whole company";
        if (name is null)
        {
            return AuthEndpoints.Problem(404, "group", "There is no such group.");
        }
        var scope = group?.ToString() ?? ScorecardService.Company;
        var weeks = await card.WeeksAsync(scope, ct);
        var shown = week is { } w ? KpiCatalog.WeekOf(w) : weeks.Count > 0 ? weeks[0] : card.LastWeek();
        if (!weeks.Contains(shown))
        {
            return AuthEndpoints.Problem(404, "week", "That week has no numbers yet.");
        }
        var report = new ScorecardReport(await card.CardAsync(shown, scope, ct), await card.HistoryAsync(scope, shown, 12, ct), name,
            clock.GetUtcNow(), principal.Identity?.Name);
        return report.File(format);
    }

    private static async Task<IResult> ConfigAsync(AppDbContext db, ScorecardService card, CancellationToken ct)
    {
        var settings = await card.SettingsAsync(ct);
        var weights = ScorecardService.Weights(settings.DomainWeights);
        return Results.Ok(new
        {
            settings.OnTrack,
            settings.AtRisk,
            settings.Groups,
            domains = KpiCatalog.Domains.Select(d => new { d.Key, d.Name, d.Description, weight = weights.GetValueOrDefault(d.Key, KpiCatalog.DomainWeight) }),
            kpis = (await card.KpisAsync(ct)).Select(k => new
            {
                k.Kpi.Key, k.Kpi.Domain, k.Kpi.Name, k.Kpi.Unit, k.Kpi.Description, k.Kpi.Source, k.Kpi.Floor, k.Kpi.Target, k.Kpi.Weight, k.Kpi.CompanyOnly, k.Custom, k.Changed, k.Off,
            }),
            allGroups = await db.Groups.AsNoTracking().OrderBy(g => g.Name).Select(g => new { g.Id, g.Name }).ToListAsync(ct),
        });
    }

    private static async Task<IResult> MeasureAsync(ScorecardService card, Audit audit, CancellationToken ct)
    {
        var week = card.LastWeek();
        var done = await card.MeasureLastWeekAsync(ct);
        if (done > 0)
        {
            await audit.WriteAsync("scorecard.measured", week.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        return Results.Ok(new { week, measured = done });
    }

    private static async Task<IResult> SaveKpiAsync(string key, KpiRequest body, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (!Key().IsMatch(key))
        {
            return AuthEndpoints.Problem(400, "key", "A KPI's key is lower-case letters, digits and underscores, starting with a letter.");
        }
        double?[] numbers = [body.Floor, body.Target, body.Weight];
        if (numbers.Any(n => n is { } v && (!double.IsFinite(v) || Math.Abs(v) > 1e12)) || body.Weight is < 0 or > 1000)
        {
            return AuthEndpoints.Problem(400, "number", "Floor and target are numbers; a weight is 0 to 1000.");
        }
        var own = KpiCatalog.Find(key);
        var row = await db.ScorecardKpis.SingleOrDefaultAsync(k => k.Key == key, ct);
        if (own is null)
        {
            if (body.Name?.Trim() is not { Length: > 0 and <= 120 } name || KpiCatalog.Domains.All(d => d.Key != body.Domain) || body.Floor is null || body.Target is null)
            {
                return AuthEndpoints.Problem(400, "kpi", "A KPI of your own needs a name, a domain, a floor and a target.");
            }
            if (body.Unit is { Length: > 20 } || body.Description is { Length: > 500 })
            {
                return AuthEndpoints.Problem(400, "kpi", "A unit is at most 20 characters, a description at most 500.");
            }
            row ??= db.ScorecardKpis.Add(new ScorecardKpi { Key = key, Custom = true }).Entity;
            (row.Name, row.Domain, row.Unit, row.Description) = (name, body.Domain, body.Unit?.Trim(), body.Description?.Trim());
        }
        else
        {
            row ??= db.ScorecardKpis.Add(new ScorecardKpi { Key = key }).Entity;
        }
        // Of Arena's own, only what differs is kept, so its later defaults reach what was not changed.
        row.Floor = own is not null && body.Floor == own.Floor ? null : body.Floor;
        row.Target = own is not null && body.Target == own.Target ? null : body.Target;
        row.Weight = own is not null && body.Weight == own.Weight ? null : body.Weight;
        row.Off = body.Off;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("scorecard.kpi", key, detail: $"floor {body.Floor}, target {body.Target}, weight {body.Weight}{(body.Off ? ", off" : "")}");
        return Results.NoContent();
    }

    private static async Task<IResult> ResetKpiAsync(string key, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (await db.ScorecardKpis.Where(k => k.Key == key).ExecuteDeleteAsync(ct) == 0)
        {
            return Results.NotFound();
        }
        // Weeks already measured keep the numbers and scores they had.
        await audit.WriteAsync("scorecard.kpi_reset", key);
        return Results.NoContent();
    }

    private static async Task<IResult> SaveSettingsAsync(ScorecardSettingsRequest body, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (!(body.AtRisk > 0 && body.AtRisk < body.OnTrack && body.OnTrack <= 100))
        {
            return AuthEndpoints.Problem(400, "bands", "At risk is above 0 and below on track, which is at most 100.");
        }
        var weights = body.DomainWeights ?? [];
        if (weights.Any(w => KpiCatalog.Domains.All(d => d.Key != w.Key) || !(w.Value >= 0 && w.Value <= 1000)))
        {
            return AuthEndpoints.Problem(400, "weights", "A domain's weight is 0 to 1000.");
        }
        var groups = await db.Groups.Where(g => (body.Groups ?? new List<Guid>()).Contains(g.Id)).Select(g => g.Id).ToListAsync(ct);
        var row = await db.ScorecardSettings.SingleOrDefaultAsync(s => s.Id == ScorecardSettings.OnlyId, ct)
            ?? db.ScorecardSettings.Add(new ScorecardSettings()).Entity;
        (row.OnTrack, row.AtRisk, row.DomainWeights, row.Groups) = (body.OnTrack, body.AtRisk, JsonSerializer.Serialize(weights), groups);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("scorecard.settings", detail: $"on track {body.OnTrack}, at risk {body.AtRisk}, {groups.Count} groups");
        return Results.NoContent();
    }

    private static string What(DateOnly week, Guid? group, string kpi) =>
        string.Create(CultureInfo.InvariantCulture, $"{kpi} {week:yyyy-MM-dd}{(group is null ? "" : $" group {group}")}");

    private static async Task<IResult> EnterAsync(EnterRequest body, AppDbContext db, ScorecardService card, ClaimsPrincipal p, Audit audit, CancellationToken ct)
    {
        if (body.Group is { } g && !await db.Groups.AnyAsync(x => x.Id == g, ct))
        {
            return Results.NotFound();
        }
        try
        {
            var before = await card.EnterAsync(body.Week, body.Group?.ToString() ?? ScorecardService.Company, body.Kpi ?? "", body.Value, p.Identity!.Name!, ct);
            await audit.WriteAsync("scorecard.entered", What(body.Week, body.Group, body.Kpi!), detail: string.Create(CultureInfo.InvariantCulture, $"{before} -> {body.Value}"));
            return Results.NoContent();
        }
        catch (ScorecardException e)
        {
            return AuthEndpoints.Problem(400, "value", e.Message);
        }
    }

    /// <summary>Lines of week,group,kpi,value (the group's name, empty for the company). All are checked before any is kept.</summary>
    private static async Task<IResult> ImportAsync(ImportRequest body, AppDbContext db, ScorecardService card, ClaimsPrincipal p, Audit audit, CancellationToken ct)
    {
        var lines = (body.Csv ?? "").Split('\n').Select((l, i) => (Text: l.Trim().TrimStart('﻿'), Number: i + 1))
            .Where(l => l.Text.Length > 0 && !l.Text.StartsWith("week,", StringComparison.OrdinalIgnoreCase)).ToList();
        if (lines.Count is 0 or > MostRows)
        {
            return AuthEndpoints.Problem(400, "csv", $"Send 1 to {MostRows} lines of week,group,kpi,value.");
        }
        var groups = (await db.Groups.AsNoTracking().Select(g => new { g.Id, g.Name }).ToListAsync(ct))
            .ToDictionary(g => g.Name, g => g.Id, StringComparer.OrdinalIgnoreCase);
        var entered = (await card.KpisAsync(ct)).Where(k => k.Kpi.Source == KpiCatalog.Entered).Select(k => k.Kpi.Key).ToHashSet(StringComparer.Ordinal);
        var thisWeek = KpiCatalog.WeekOf(DateTimeOffset.UtcNow);
        var rows = new List<(DateOnly Week, Guid? Group, string Kpi, double Value)>();
        foreach (var (text, number) in lines)
        {
            // The group's name may hold commas: it is what is between the week and the last two.
            var parts = text.Split(',');
            var name = parts.Length >= 4 ? string.Join(",", parts[1..^2]).Trim().Trim('"') : "";
            string? why = parts.Length < 4 ? "it needs week,group,kpi,value"
                : !DateOnly.TryParseExact(parts[0].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var week) || week.DayOfWeek != DayOfWeek.Monday || week > thisWeek
                    ? "the week is its Monday, as 2026-01-05, and not in the future"
                    : name.Length > 0 && !groups.ContainsKey(name) ? $"there is no group {name}"
                    : !entered.Contains(parts[^2].Trim()) ? $"{parts[^2].Trim()} is not a KPI that is typed in"
                    : !double.TryParse(parts[^1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value) || Math.Abs(value) > 1e12
                        ? "the value is not a number" : null;
            if (why is not null)
            {
                return AuthEndpoints.Problem(400, "csv", $"Line {number}: {why}. Nothing was imported.");
            }
            rows.Add((DateOnly.ParseExact(parts[0].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture), name.Length > 0 ? groups[name] : null, parts[^2].Trim(),
                double.Parse(parts[^1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture)));
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var r in rows)
        {
            await card.EnterAsync(r.Week, r.Group?.ToString() ?? ScorecardService.Company, r.Kpi, r.Value, p.Identity!.Name!, ct);
        }
        await tx.CommitAsync(ct);
        await audit.WriteAsync("scorecard.imported", detail: $"{rows.Count} values");
        return Results.Ok(new { imported = rows.Count });
    }

    private static object Catalog() => SkillRules.All.Select(s => new { s.Key, s.Name, s.Description, s.Signals, s.Next });

    private static async Task<IResult> SkillRulesAsync(PeopleSkills skills, CancellationToken ct) =>
        Results.Ok(new { settings = await skills.SettingsAsync(ct), skills = Catalog(), selfReported = SkillRules.SelfReported });

    private static async Task<IResult> SaveSkillRulesAsync(SkillSettings body, PeopleSkills skills, Audit audit, CancellationToken ct)
    {
        var levels = body.Levels ?? [];
        if (body.WindowDays is < 14 or > 365 || body.DayCap is < 1 or > 20 || !(body.FullPoints >= 1 && body.FullPoints <= 1000) || body.Best < 1 || body.Best > SkillRules.All.Count)
        {
            return AuthEndpoints.Problem(400, "rules", $"The window is 14 to 365 days, a day's cap 1 to 20, the points of a full score 1 to 1000, and the best skills counted 1 to {SkillRules.All.Count}.");
        }
        if (levels.Count is < 1 or > 10 || levels.Any(l => l is null || string.IsNullOrWhiteSpace(l.Name) || l.Name.Length > 40 || !(l.From >= 0 && l.From <= 100))
            || levels.All(l => l.From > 0) || levels.Select(l => l.From).Distinct().Count() != levels.Count)
        {
            return AuthEndpoints.Problem(400, "levels", "1 to 10 levels, each with a name and a score it starts at, one of them starting at 0.");
        }
        var off = (body.Off ?? []).Where(k => SkillRules.All.Any(s => s.Key == k)).Distinct().ToList();
        if (off.Count >= SkillRules.All.Count)
        {
            return AuthEndpoints.Problem(400, "skills", "Keep at least one skill.");
        }
        await skills.SaveSettingsAsync(body with { Levels = [.. levels.OrderBy(l => l.From)], Off = off }, ct);
        // Weeks already kept keep their scores.
        await audit.WriteAsync("scorecard.skill_rules", detail: $"window {body.WindowDays} days, day cap {body.DayCap}, full {body.FullPoints}, best {body.Best}, off: {string.Join(",", off)}");
        return Results.NoContent();
    }

    private static async Task<IResult> MySkillsAsync(ClaimsPrincipal p, UserManager<AppUser> users, PeopleSkills skills, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        var settings = await skills.SettingsAsync(ct);
        var mine = await skills.OfAsync(me.Id, ct);
        // What is measured is said with the numbers, and when there are none, why.
        return Results.Ok(new
        {
            scored = mine is not null,
            settings.WindowDays,
            settings.Best,
            settings.DayCap,
            settings.Levels,
            skills = Catalog(),
            mine,
        });
    }

    /// <summary>Everyone by score, on the Leaderboard: seen by whoever sees the leaderboard.</summary>
    private static async Task<IResult> RankingAsync(ClaimsPrincipal p, UserManager<AppUser> users, PeopleSkills skills, IOptionsMonitor<Quality.QualityOptions> quality,
        AccessService access, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        if (!quality.CurrentValue.PublicLeaderboard && !await access.MayAsync(me, Permissions.MonitoringRead, ct))
        {
            return AuthEndpoints.Problem(403, "hidden", "Your admins keep the leaderboard to themselves.");
        }
        var (week, people) = await skills.RankedAsync(ct);
        return Results.Ok(new { week, people, me = me.Id });
    }

    private static async Task<IResult> PulseAsync(ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        var week = KpiCatalog.WeekOf(clock.GetUtcNow());
        var mine = await db.PulseAnswers.AsNoTracking().SingleOrDefaultAsync(a => a.Week == week && a.UserId == me.Id, ct);
        return Results.Ok(new { week, answer = mine is null ? null : new { mine.Satisfaction, mine.Helped } });
    }

    private static async Task<IResult> AnswerAsync(PulseRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (body.Satisfaction is < 1 or > 5 || body.Helped is < 1 or > 5)
        {
            return AuthEndpoints.Problem(400, "answer", "Each answer is 1 to 5.");
        }
        var me = (await users.GetUserAsync(p))!;
        var now = clock.GetUtcNow();
        var week = KpiCatalog.WeekOf(now);
        var mine = await db.PulseAnswers.SingleOrDefaultAsync(a => a.Week == week && a.UserId == me.Id, ct)
            ?? db.PulseAnswers.Add(new PulseAnswer { Week = week, UserId = me.Id }).Entity;
        (mine.Satisfaction, mine.Helped, mine.At) = (body.Satisfaction, body.Helped, now);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }
}
