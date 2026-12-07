// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using Llm.Core.Data;
using Llm.Core.Scorecard;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Scorecard;

/// <summary>A KPI as it applies now: Arena's own with the admin's changes, or one of the company's.</summary>
public sealed record KpiNow(Kpi Kpi, bool Custom, bool Changed, bool Off);

public sealed record CardKpi(
    string Key, string Domain, string Name, string Unit, string Description, string Source, double? Value, int? Sample, double Floor, double Target, double Weight,
    double? Score, string Band, string? EnteredBy, string? Advice);

public sealed record Card(
    DateOnly Week, string Scope, bool Preview, DateTimeOffset? MeasuredAt, double OnTrack, double AtRisk, CardScore Score, IReadOnlyList<CardKpi> Kpis,
    IReadOnlyDictionary<string, double> DomainWeights);

public sealed record HistoryPoint(DateOnly Week, double? Score, string Band, IReadOnlyDictionary<string, double?> Domains);

/// <summary>The scorecard: what is measured and how it is scored, each week kept as it was, and reading it back.</summary>
public sealed class ScorecardService(AppDbContext db, ScorecardMeasure measure, TimeProvider clock)
{
    public const string Company = "";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ScorecardSettings> SettingsAsync(CancellationToken ct) =>
        await db.ScorecardSettings.SingleOrDefaultAsync(s => s.Id == ScorecardSettings.OnlyId, ct) ?? new ScorecardSettings();

    public static Dictionary<string, double> Weights(string json) => JsonSerializer.Deserialize<Dictionary<string, double>>(json, Json) ?? [];

    public async Task<List<KpiNow>> KpisAsync(CancellationToken ct)
    {
        var said = await db.ScorecardKpis.AsNoTracking().ToDictionaryAsync(k => k.Key, ct);
        var list = KpiCatalog.All.Select(k =>
        {
            var o = said.GetValueOrDefault(k.Key);
            return o is null
                ? new KpiNow(k, false, false, false)
                : new KpiNow(k with { Floor = o.Floor ?? k.Floor, Target = o.Target ?? k.Target, Weight = o.Weight ?? k.Weight }, false,
                    o.Floor is not null || o.Target is not null || o.Weight is not null, o.Off);
        }).ToList();
        list.AddRange(said.Values.Where(o => o.Custom).OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).Select(o =>
            new KpiNow(new Kpi(o.Key, o.Domain!, o.Name!, o.Unit ?? "", o.Floor ?? 0, o.Target ?? 100, KpiCatalog.Entered, o.Description ?? "") { Weight = o.Weight ?? 1 }, true, false, o.Off)));
        return list;
    }

    /// <summary>The week last finished: the one the scorecard measures.</summary>
    public DateOnly LastWeek() => KpiCatalog.WeekOf(clock.GetUtcNow()).AddDays(-7);

    /// <summary>
    /// Measures the last finished week for the company and each scored group, once: a week already measured is left as it was.
    /// Only the last one can be measured, since some numbers (tasks blocked, overdue) are as things stand.
    /// </summary>
    public async Task<int> MeasureLastWeekAsync(CancellationToken ct)
    {
        var week = LastWeek();
        var settings = await SettingsAsync(ct);
        var scopes = new List<Guid?> { null };
        var groups = await db.Groups.Where(g => settings.Groups.Contains(g.Id)).Select(g => g.Id).ToListAsync(ct);
        scopes.AddRange(groups.Select(g => (Guid?)g));
        var definitions = await KpisAsync(ct);
        var done = 0;
        foreach (var group in scopes)
        {
            var scope = group?.ToString() ?? Company;
            if (await db.ScorecardWeeks.AnyAsync(w => w.Week == week && w.Scope == scope, ct))
            {
                continue;
            }
            var numbers = await measure.MeasureAsync(week, group, KpiCatalog.Start(week).AddDays(7), ct);
            var typed = (await db.ScorecardValues.Where(v => v.Week == week && v.Scope == scope).Select(v => v.Kpi).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            db.ScorecardWeeks.Add(new ScorecardWeek
            {
                Week = week, Scope = scope, MeasuredAt = clock.GetUtcNow(), OnTrack = settings.OnTrack, AtRisk = settings.AtRisk, DomainWeights = settings.DomainWeights,
                Gates = JsonSerializer.Serialize(numbers.Gates, Json),
            });
            db.ScorecardValues.AddRange(Applicable(definitions, group is not null).Where(d => !typed.Contains(d.Kpi.Key)).Select(d => Row(week, scope, d.Kpi, numbers)));
            try
            {
                await db.SaveChangesAsync(ct);
                done++;
            }
            catch (DbUpdateException)
            {
                // Another replica measured it first: its measurement stands.
            }
            db.ChangeTracker.Clear();
        }
        return done;
    }

    private static IEnumerable<KpiNow> Applicable(IEnumerable<KpiNow> all, bool group) => all.Where(d => !d.Off && !(group && d.Kpi.CompanyOnly));

    private static ScorecardValue Row(DateOnly week, string scope, Kpi k, Measurement numbers)
    {
        var number = k.Source == KpiCatalog.Entered ? null : numbers.Values.GetValueOrDefault(k.Key);
        return new ScorecardValue
        {
            Week = week, Scope = scope, Kpi = k.Key, Domain = k.Domain, Source = k.Source, Floor = k.Floor, Target = k.Target, Weight = k.Weight,
            Value = number?.Value, Sample = number?.Sample,
        };
    }

    /// <summary>The weeks there are numbers for, newest first.</summary>
    public async Task<List<DateOnly>> WeeksAsync(string scope, CancellationToken ct)
    {
        var measured = await db.ScorecardWeeks.Where(w => w.Scope == scope).Select(w => w.Week).ToListAsync(ct);
        var typed = await db.ScorecardValues.Where(v => v.Scope == scope && v.Value != null).Select(v => v.Week).Distinct().ToListAsync(ct);
        return [.. measured.Union(typed).OrderDescending()];
    }

    public async Task<Card> CardAsync(DateOnly week, string scope, CancellationToken ct)
    {
        var kept = await db.ScorecardWeeks.AsNoTracking().SingleOrDefaultAsync(w => w.Week == week && w.Scope == scope, ct);
        var rows = await db.ScorecardValues.AsNoTracking().Where(v => v.Week == week && v.Scope == scope).ToListAsync(ct);
        var settings = await SettingsAsync(ct);
        var gates = kept is null ? [] : JsonSerializer.Deserialize<List<Gate>>(kept.Gates, Json) ?? [];
        return Build(week, scope, false, kept?.MeasuredAt, rows, gates, kept?.OnTrack ?? settings.OnTrack, kept?.AtRisk ?? settings.AtRisk,
            Weights(kept?.DomainWeights ?? settings.DomainWeights), await KpisAsync(ct));
    }

    /// <summary>The week under way, as it stands now: shown, not kept.</summary>
    public async Task<Card> PreviewAsync(Guid? group, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var week = KpiCatalog.WeekOf(now);
        var scope = group?.ToString() ?? Company;
        var definitions = await KpisAsync(ct);
        var numbers = await measure.MeasureAsync(week, group, now, ct);
        var typed = await db.ScorecardValues.AsNoTracking().Where(v => v.Week == week && v.Scope == scope).ToDictionaryAsync(v => v.Kpi, ct);
        var rows = Applicable(definitions, group is not null).Select(d => typed.GetValueOrDefault(d.Kpi.Key) ?? Row(week, scope, d.Kpi, numbers)).ToList();
        var settings = await SettingsAsync(ct);
        return Build(week, scope, true, now, rows, numbers.Gates, settings.OnTrack, settings.AtRisk, Weights(settings.DomainWeights), definitions);
    }

    private static Card Build(DateOnly week, string scope, bool preview, DateTimeOffset? at, List<ScorecardValue> rows, IReadOnlyList<Gate> gates, double onTrack,
        double atRisk, Dictionary<string, double> weights, List<KpiNow> definitions)
    {
        var names = definitions.ToDictionary(d => d.Kpi.Key, d => d.Kpi, StringComparer.Ordinal);
        var order = definitions.Select((d, i) => (d.Kpi.Key, i)).ToDictionary(x => x.Key, x => x.i, StringComparer.Ordinal);
        var kpis = rows.OrderBy(r => order.GetValueOrDefault(r.Kpi, int.MaxValue)).Select(r =>
        {
            var d = names.GetValueOrDefault(r.Kpi);
            var score = KpiCatalog.Score(r.Value, r.Floor, r.Target);
            return new CardKpi(r.Kpi, r.Domain, d?.Name ?? r.Kpi, d?.Unit ?? "", d?.Description ?? "", r.Source, r.Value, r.Sample, r.Floor, r.Target, r.Weight,
                score is { } s ? Math.Round(s, 1) : null, KpiCatalog.Band(score, onTrack, atRisk), r.EnteredBy,
                KpiCatalog.Advice.GetValueOrDefault(r.Kpi));
        }).ToList();
        var card = KpiCatalog.Card([.. rows.Select(r => new Scored(r.Kpi, r.Domain, r.Value, r.Floor, r.Target, r.Weight))], weights, gates, onTrack, atRisk);
        return new Card(week, scope, preview, at, onTrack, atRisk, card, kpis,
            KpiCatalog.Domains.ToDictionary(d => d.Key, d => weights.GetValueOrDefault(d.Key, KpiCatalog.DomainWeight), StringComparer.Ordinal));
    }

    /// <summary>The last weeks' scores up to one, oldest first.</summary>
    public async Task<List<HistoryPoint>> HistoryAsync(string scope, DateOnly until, int most, CancellationToken ct)
    {
        var weeks = (await WeeksAsync(scope, ct)).Where(w => w <= until).Take(most).ToList();
        var points = new List<HistoryPoint>();
        foreach (var week in weeks.AsEnumerable().Reverse())
        {
            var card = await CardAsync(week, scope, ct);
            points.Add(new HistoryPoint(week, card.Score.Score, card.Score.Band, card.Score.Domains.ToDictionary(d => d.Domain, d => d.Score)));
        }
        return points;
    }

    /// <summary>Types a number for a KPI that is typed or imported (never over a measured one); null takes it away.</summary>
    /// <returns>The number it had.</returns>
    public async Task<double?> EnterAsync(DateOnly week, string scope, string kpi, double? value, string by, CancellationToken ct)
    {
        if (week.DayOfWeek != DayOfWeek.Monday || week > KpiCatalog.WeekOf(clock.GetUtcNow()))
        {
            throw new ScorecardException("A week is named by its Monday, and is not in the future.");
        }
        var definition = (await KpisAsync(ct)).FirstOrDefault(d => d.Kpi.Key == kpi)?.Kpi ?? throw new ScorecardException($"There is no KPI {kpi}.");
        if (definition.Source != KpiCatalog.Entered)
        {
            throw new ScorecardException($"{definition.Name} is measured by Arena: it is not typed.");
        }
        if (value is { } v && (!double.IsFinite(v) || Math.Abs(v) > 1e12))
        {
            throw new ScorecardException("That is not a number.");
        }
        var row = await db.ScorecardValues.SingleOrDefaultAsync(x => x.Week == week && x.Scope == scope && x.Kpi == kpi, ct);
        if (row is null)
        {
            row = new ScorecardValue
            {
                Week = week, Scope = scope, Kpi = kpi, Domain = definition.Domain, Source = definition.Source, Floor = definition.Floor, Target = definition.Target,
                Weight = definition.Weight,
            };
            db.ScorecardValues.Add(row);
        }
        var before = row.Value;
        row.Value = value;
        row.EnteredBy = by;
        await db.SaveChangesAsync(ct);
        return before;
    }
}

public sealed class ScorecardException(string message) : Exception(message);
