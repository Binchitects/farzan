// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using Llm.Core.Models;

namespace Llm.Api.Models;

/// <summary>A stretch of real time a schedule is open for.</summary>
public readonly record struct OpenSpan(DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// A schedule at a moment: "open", "warming" (loaded already, requests still refused) or "closed"; when it opens next (null while
/// it is open, and when it never does), when it closes (null: not within a year), and when it closed last.
/// </summary>
public sealed record OpenState(string State, DateTimeOffset? OpensAt, DateTimeOffset? ClosesAt, DateTimeOffset? ClosedAt)
{
    public const string OpenNow = "open";
    public const string Warming = "warming";
    public const string Closed = "closed";

    public bool IsOpen => State == OpenNow;
}

/// <summary>
/// When a schedule is open (pure: the clock and the zone are given; docs/design/working-hours.md). Windows are wall-clock times;
/// each becomes one stretch of real time, so a change of the clocks never cuts one in two.
/// </summary>
public static class WorkingHours
{
    /// <summary>How far ahead an opening or a closing is looked for: past a year of holidays.</summary>
    private const int DaysAhead = 400;

    public static OpenState At(ModelSchedule schedule, TimeZoneInfo zone, DateTimeOffset now)
    {
        // From three days back (a window that began the day before, and the last closing), a merged stretch at a time.
        DateTimeOffset? closed = null;
        foreach (var span in Spans(schedule, zone, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime)))
        {
            if (span.To <= now)
            {
                closed = span.To;
                continue;
            }
            if (span.From <= now)
            {
                return new OpenState(OpenState.OpenNow, null, span.To >= now.AddDays(DaysAhead - 10) ? null : span.To, null);
            }
            var warming = now >= span.From.AddMinutes(-schedule.PrewarmMinutes);
            return new OpenState(warming ? OpenState.Warming : OpenState.Closed, span.From, null, closed);
        }
        return new OpenState(OpenState.Closed, null, null, closed);
    }

    /// <summary>Its stretches from three days before <paramref name="today"/>, in order, those that touch or overlap as one.</summary>
    private static IEnumerable<OpenSpan> Spans(ModelSchedule schedule, TimeZoneInfo zone, DateOnly today)
    {
        OpenSpan? open = null;
        for (var i = -3; i <= DaysAhead; i++)
        {
            var day = today.AddDays(i);
            if (schedule.Holidays.Contains(day))
            {
                continue;
            }
            foreach (var w in schedule.Windows.Where(w => w.Days.Contains(Hours.Iso(day.DayOfWeek))).OrderBy(w => w.Start))
            {
                var span = new OpenSpan(Instant(day.ToDateTime(w.Start), zone, last: false),
                    Instant((w.End > w.Start ? day : day.AddDays(1)).ToDateTime(w.End), zone, last: true));
                if (span.To <= span.From)
                {
                    // The clocks skipped all of it.
                    continue;
                }
                if (open is not { } o)
                {
                    open = span;
                }
                else if (span.From <= o.To)
                {
                    open = o with { To = span.To > o.To ? span.To : o.To };
                }
                else
                {
                    yield return o;
                    open = span;
                }
            }
        }
        if (open is { } rest)
        {
            yield return rest;
        }
    }

    /// <summary>
    /// The moment the zone's clocks show <paramref name="local"/>: of a time that comes twice the first, or the
    /// <paramref name="last"/>; for one they skip, the moment they skip it.
    /// </summary>
    public static DateTimeOffset Instant(DateTime local, TimeZoneInfo zone, bool last)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            // The first moment whose wall clock is past it. Offsets lie between -12 and +14 hours.
            var asUtc = DateTime.SpecifyKind(local, DateTimeKind.Utc);
            var (before, at) = (asUtc.AddHours(-15).Ticks, asUtc.AddHours(15).Ticks);
            while (at - before > 1)
            {
                var middle = before + ((at - before) / 2);
                if (TimeZoneInfo.ConvertTimeFromUtc(new DateTime(middle, DateTimeKind.Utc), zone) >= local)
                {
                    at = middle;
                }
                else
                {
                    before = middle;
                }
            }
            return new DateTimeOffset(at, TimeSpan.Zero);
        }
        var offset = zone.IsAmbiguousTime(local)
            ? last ? zone.GetAmbiguousTimeOffsets(local).Min() : zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static readonly string[] DayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    /// <summary>Its windows in words: "Mon-Fri 08:00-12:00, 13:00-18:00; Sat 22:00-06:00".</summary>
    public static string Describe(ModelSchedule schedule) => schedule.Windows.Count == 0 ? "always closed"
        : string.Join("; ", schedule.Windows.OrderBy(w => w.Days.DefaultIfEmpty().Min()).GroupBy(w => Days(w.Days)).Select(g => g.Key + " " + string.Join(", ", g.OrderBy(w => w.Start).Select(Times))));

    private static string Times(OpenWindow w) => w.Start == w.End && w.Start == default ? "all day"
        : string.Create(CultureInfo.InvariantCulture, $"{w.Start:HH\\:mm}-{w.End:HH\\:mm}");

    private static string Days(IEnumerable<int> days)
    {
        var all = days.Where(d => d is >= 1 and <= 7).Distinct().Order().ToList();
        if (all.Count == 7)
        {
            return "every day";
        }
        var runs = new List<string>();
        for (var i = 0; i < all.Count; i++)
        {
            var from = i;
            while (i + 1 < all.Count && all[i + 1] == all[i] + 1)
            {
                i++;
            }
            runs.Add(i - from >= 2 ? $"{DayNames[all[from] - 1]}-{DayNames[all[i] - 1]}" : string.Join(", ", all.Skip(from).Take(i - from + 1).Select(d => DayNames[d - 1])));
        }
        return string.Join(", ", runs);
    }

    /// <summary>A moment in the zone's wall clock: "Mon 2027-01-04 08:00".</summary>
    public static string Wall(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("ddd yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
