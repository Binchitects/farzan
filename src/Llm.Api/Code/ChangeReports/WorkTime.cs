// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;

namespace Llm.Api.Code.ChangeReports;

/// <summary>An estimate of the time some commits took, never a measure of it.</summary>
/// <param name="Hours">Of sittings and Code Arena sessions together, where they overlap counted once.</param>
/// <param name="SessionHours">The linked Code Arena sessions' own share, overlapping the sittings or not.</param>
public sealed record TimeEstimate(double Hours, int Sittings, int Commits, double SessionHours, string Basis);

/// <summary>
/// The time estimate's rule. Two commits by one person at most two hours apart are one sitting, and the time between them counts;
/// the work before a sitting's first commit counts as half an hour. Author dates only, and only those in the period. A Code Arena
/// session a commit names adds the time it was in use: its messages, split where nothing was said for half an hour.
/// </summary>
public static class WorkTime
{
    public static readonly TimeSpan LongestGap = TimeSpan.FromMinutes(120);
    public static readonly TimeSpan BeforeFirst = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan SessionIdle = TimeSpan.FromMinutes(30);

    public const string Rule =
        "An estimate, not a measure. Commits by one author at most 2 hours apart are one sitting and the time between them counts; 30 minutes are added before the first commit of each sitting. " +
        "Author dates only, merges left out. Where a commit names a Code Arena session whose chat is theirs here, the time that session was in use counts too (split after 30 quiet minutes), and time in both counts once. " +
        "Work that left no commit (reading, meetings, reviews, thrown-away code) is not in it, and a rebased or squashed history makes it too low.";

    /// <summary>The estimate for one person's commits; null without any dated in the period.</summary>
    public static TimeEstimate? Estimate(IEnumerable<DateTimeOffset> commits, IEnumerable<IReadOnlyList<DateTimeOffset>>? sessions = null)
    {
        var dated = commits.Order().ToList();
        var sittings = Spans(dated, LongestGap).Select(s => (From: s.From - BeforeFirst, s.To)).ToList();
        var used = (sessions ?? []).SelectMany(s => Spans([.. s.Order()], SessionIdle)).Where(s => s.To > s.From).ToList();
        if (sittings.Count == 0 && used.Count == 0)
        {
            return null;
        }
        var (hours, inUse) = (Together([.. sittings, .. used]), Together(used));
        return new(Round(hours), sittings.Count, dated.Count, Round(inUse),
            string.Create(CultureInfo.InvariantCulture, $"{dated.Count} commit{(dated.Count == 1 ? "" : "s")} in {sittings.Count} sitting{(sittings.Count == 1 ? "" : "s")}{(used.Count == 0 ? "" : $", and {Round(inUse)} hours of linked Code Arena sessions")}"));
    }

    private static double Round(TimeSpan t) => Math.Round(t.TotalHours, 1, MidpointRounding.AwayFromZero);

    /// <summary>Moments in order, as stretches: a new one starts after a gap longer than this.</summary>
    private static List<(DateTimeOffset From, DateTimeOffset To)> Spans(IReadOnlyList<DateTimeOffset> moments, TimeSpan gap)
    {
        var spans = new List<(DateTimeOffset From, DateTimeOffset To)>();
        foreach (var at in moments)
        {
            if (spans.Count > 0 && at - spans[^1].To <= gap)
            {
                spans[^1] = (spans[^1].From, at);
            }
            else
            {
                spans.Add((at, at));
            }
        }
        return spans;
    }

    /// <summary>The time the stretches cover, where they overlap once.</summary>
    private static TimeSpan Together(IEnumerable<(DateTimeOffset From, DateTimeOffset To)> spans)
    {
        var (total, end) = (TimeSpan.Zero, DateTimeOffset.MinValue);
        foreach (var (from, to) in spans.OrderBy(s => s.From))
        {
            if (to <= end)
            {
                continue;
            }
            total += to - (from > end ? from : end);
            end = to;
        }
        return total;
    }
}
