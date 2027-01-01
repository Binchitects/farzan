// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json;
using Llm.Api.Code.ChangeReports;

namespace Llm.Api.Scorecard;

/// <summary>A judgement a metric is from, as its report has it.</summary>
public sealed record MetricJudgement(string Name, int Score, string Why, IReadOnlyList<string> Commits, Guid Run);

/// <summary>What a metric's value rests on: in words, how many things, and which.</summary>
/// <param name="Evidence">How many commits, days or reviews.</param>
/// <param name="Commits">Some of the commits, the newest first.</param>
public sealed record MetricBasis(string Text, int Evidence, IReadOnlyList<string> Commits, IReadOnlyList<MetricJudgement> Judgements);

/// <summary>A person's number over a window. Made by <see cref="Of"/> alone, which makes none without a basis.</summary>
public sealed record MetricValue
{
    private MetricValue(string metric, int window, double value, MetricBasis basis) => (Metric, Window, Value, Basis) = (metric, window, value, basis);

    public string Metric { get; }
    public int Window { get; }
    public double Value { get; }
    public MetricBasis Basis { get; }

    public static MetricValue? Of(string metric, int window, double value, MetricBasis basis) =>
        basis.Evidence > 0 && basis.Text.Length > 0 ? new(metric, window, Math.Round(value, 1, MidpointRounding.AwayFromZero), basis) : null;
}

/// <summary>What one change report says of a person, and the run that made it.</summary>
public sealed record ReportedPerson(Guid Run, DateTimeOffset At, PersonFacts Facts);

/// <summary>
/// People's metrics, worked out by plain code from what change reports say of them, from the reviews and fixes they asked for
/// and from the days they used Code Arena. A commit counts once however many reports have it, and of two judgements of the same
/// thing that rest on a commit in common the newer counts.
/// </summary>
public static class MetricRules
{
    /// <summary>The windows, in days up to now.</summary>
    public static readonly IReadOnlyList<int> Windows = [30, 90, 365];
    public const int DefaultWindow = 90;

    public const string Programming = "programming";
    public const string Tests = "tests";
    public const string Reviews = "reviews";
    public const string Fixes = "fixes";
    public const string CodeArena = "code-arena";
    public const string Knowledge = "knowledge:";
    public const string Language = "language:";
    public const string Area = "area:";

    /// <summary>The commits a judged score, and the share with tests, need at least.</summary>
    public const int LeastCommits = 3;
    /// <summary>The commits knowledge of an area needs at least.</summary>
    public const int LeastOfArea = 2;
    private const int MostShares = 8;
    private const int MostCommits = 10;

    /// <summary>What each metric is: its name here (or the start of it), its unit and its rule in words.</summary>
    public static readonly IReadOnlyList<(string Metric, string Name, string Unit, string Rule)> All =
    [
        (Programming, "Programming", "1 to 5", $"The mean of a model's judgements of their changes in change reports: correctness, tests, size and clarity, each aspect counted once. None under {LeastCommits} commits. It is of those changes, not of the person, and has not been checked against people's own judgement."),
        (Knowledge, "Knowledge", "1 to 5", $"What a model saw their changes show knowledge of, from a fixed list of areas. None under {LeastOfArea} commits. An area not shown is one no change showed, not one they do not know."),
        (Language, "Language", "commits", "Their commits that change files of the language, generated files left out. How much, not how well."),
        (Area, "Part", "commits", "Their commits in that part of a repository: who to ask about it."),
        (Tests, "With tests", "%", $"Of their commits that change code, those that change tests too. None under {LeastCommits}."),
        (Reviews, "Reviews run", "reviews", "Code reviews they asked Arena for that ended. Reviews made elsewhere are not seen."),
        (Fixes, "Fixes opened", "fixes", "Merge requests they opened with Fix it."),
        (CodeArena, "Code Arena", "days", "Days with an answer to Code Arena in Arena's ledger, as far back as it is kept. Which of their code it wrote is not detectable, but for the commits it makes itself."),
    ];

    /// <summary>A person's metrics over a window, from what reports say of them.</summary>
    public static List<MetricValue> FromReports(IEnumerable<ReportedPerson> reports, int window, DateTimeOffset now)
    {
        var newest = reports.OrderByDescending(r => r.At).ThenByDescending(r => r.Run).ToList();
        var from = now.AddDays(-window);
        var commits = newest.SelectMany(r => r.Facts.Log).DistinctBy(c => c.Sha).Where(c => c.At >= from && c.At <= now)
            .OrderByDescending(c => c.At).ThenBy(c => c.Sha, StringComparer.Ordinal).ToList();
        var when = commits.Select((c, i) => (c.Sha, Place: i)).ToDictionary(x => x.Sha, x => x.Place, StringComparer.Ordinal);
        var found = new List<MetricValue?>();

        // By aspect first, so what a model says most about does not weigh most.
        var quality = Judged(newest, a => a.Quality, when).GroupBy(j => j.Name, StringComparer.Ordinal).ToList();
        var shown = Commits(quality.SelectMany(g => g), when);
        if (shown.Count >= LeastCommits)
        {
            var aspects = quality.Select(g => (g.Key, Score: Mean(g))).ToList();
            found.Add(MetricValue.Of(Programming, window, aspects.Average(a => a.Score), new(
                $"{string.Join(", ", aspects.Select(a => N($"{a.Key} {a.Score:0.#}")))}: a model's judgement of {Count(shown.Count, "commit")} in {Count(quality.SelectMany(g => g).Select(j => j.Run).Distinct().Count(), "change report")}",
                shown.Count, [.. shown.Take(MostCommits)], [.. quality.SelectMany(g => g)])));
        }
        foreach (var g in Judged(newest, a => a.Skills, when).GroupBy(j => j.Name, StringComparer.Ordinal))
        {
            var shas = Commits(g, when);
            if (shas.Count >= LeastOfArea)
            {
                found.Add(MetricValue.Of(Knowledge + g.Key, window, Mean(g), new($"A model's judgement of {Count(shas.Count, "commit")} in {Count(g.Select(j => j.Run).Distinct().Count(), "change report")}", shas.Count, [.. shas.Take(MostCommits)], [.. g])));
            }
        }

        found.AddRange(Shares(Language, c => c.Languages));
        found.AddRange(Shares(Area, c => c.Areas));
        var code = commits.Where(c => c.Code).ToList();
        if (code.Count >= LeastCommits)
        {
            var tested = code.Where(c => c.Tests).ToList();
            found.Add(MetricValue.Of(Tests, window, 100.0 * tested.Count / code.Count, new($"{tested.Count} of {Count(code.Count, "commit")} that change code change tests too", code.Count, [.. (tested.Count > 0 ? tested : code).Take(MostCommits).Select(c => c.Sha)], [])));
        }
        return [.. found.OfType<MetricValue>()];

        IEnumerable<MetricValue?> Shares(string kind, Func<ReportCommit, IReadOnlyList<string>> of) =>
            commits.SelectMany(c => of(c).Distinct(StringComparer.Ordinal).Select(name => (Name: name, Commit: c))).GroupBy(x => x.Name, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(MostShares)
                .Select(g => MetricValue.Of(kind + g.Key, window, g.Count(), new($"{g.Count()} of their {Count(commits.Count, "commit")} in change reports", g.Count(), [.. g.Take(MostCommits).Select(x => x.Commit.Sha)], [])));
    }

    /// <summary>What they did in Arena itself: the moments of the reviews that ended, of the fixes opened, and the days with Code Arena.</summary>
    public static List<MetricValue> FromArena(IReadOnlyCollection<DateTimeOffset> reviews, IReadOnlyCollection<DateTimeOffset> fixes, IReadOnlyCollection<DateOnly> codeArena, int window, DateTimeOffset now)
    {
        var from = now.AddDays(-window);
        var (reviewed, opened, days) = (reviews.Count(at => at >= from), fixes.Count(at => at >= from), codeArena.Where(d => d >= DateOnly.FromDateTime(from.UtcDateTime)).Distinct().Count());
        return
        [
            .. new[]
            {
                MetricValue.Of(Reviews, window, reviewed, new($"{Count(reviewed, "review")} in Arena that ended", reviewed, [], [])),
                MetricValue.Of(Fixes, window, opened, new($"{Count(opened, "merge request")} opened with Fix it", opened, [], [])),
                MetricValue.Of(CodeArena, window, days, new($"{Count(days, "day")} with an answer to Code Arena in the ledger", days, [], [])),
            }.OfType<MetricValue>(),
        ];
    }

    /// <summary>
    /// The judgements that rest only on commits in the window, the newest report's first; one that shares a commit with a newer
    /// one of the same thing is left out.
    /// </summary>
    private static List<MetricJudgement> Judged(IReadOnlyList<ReportedPerson> newest, Func<Assessment, IReadOnlyList<Judgement>> of, Dictionary<string, int> inWindow)
    {
        var (kept, used) = (new List<MetricJudgement>(), new HashSet<(string Name, string Sha)>());
        foreach (var r in newest)
        {
            foreach (var j in r.Facts.Assessment is { } a ? of(a) : [])
            {
                if (j.Commits.Count > 0 && j.Commits.All(c => inWindow.ContainsKey(c) && !used.Contains((j.Name, c))))
                {
                    kept.Add(new(j.Name, j.Score, j.Why, j.Commits, r.Run));
                    used.UnionWith(j.Commits.Select(c => (j.Name, c)));
                }
            }
        }
        return kept;
    }

    /// <summary>The mean, each judgement weighing as many commits as it rests on.</summary>
    private static double Mean(IEnumerable<MetricJudgement> of)
    {
        var all = of.ToList();
        return all.Sum(j => (double)j.Score * j.Commits.Count) / all.Sum(j => j.Commits.Count);
    }

    private static List<string> Commits(IEnumerable<MetricJudgement> of, Dictionary<string, int> place) => [.. of.SelectMany(j => j.Commits).Distinct(StringComparer.Ordinal).OrderBy(c => place[c])];
    private static string Count(int n, string one) => N($"{n} {one}{(n == 1 ? "" : "s")}");
    private static string N(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    public static readonly JsonSerializerOptions Json = ReportContent.Json;
}
