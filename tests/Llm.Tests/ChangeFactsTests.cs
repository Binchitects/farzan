// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json.Nodes;
using Llm.Api.Code.ChangeReports;
using Llm.Core.Code;

namespace Llm.Tests;

/// <summary>
/// The change report's plain part, on the history core-intel's own tests read from a real repository
/// (tests/fixtures/change-report): who changed what, what shows of Code Arena, and the time estimate's rule.
/// </summary>
public sealed class ChangeFactsTests
{
    public const string Session = "0198c0de-aaaa-7000-8000-000000000001";

    public static JsonObject Fixture() => JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "changereport", "commit-log.json")))!.AsObject();

    private static ChangeLog Log(string repo = "acme/shop") => ChangeHistory.Read(repo, Fixture());
    private static readonly Dictionary<string, IReadOnlyList<DateTimeOffset>> NoSessions = [];
    private static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture);

    [Fact]
    public void People_are_joined_by_their_address_and_merges_automations_and_generated_lines_are_told_apart()
    {
        var authors = ChangeFacts.Authors([Log()], together: true);
        Assert.Equal(["ana@example.com", "bob@example.com", "support@github.com"], authors.Select(a => a.Email));
        Assert.Equal([false, false, true], authors.Select(a => a.Bot));

        var ana = ChangeFacts.Person(authors[0], NoSessions, null, null);
        Assert.Equal((3, 1, 1), (ana.Commits, ana.Merges, ana.Days));
        Assert.Equal((3, 1), (ana.CodeCommits, ana.WithTests));
        var cs = Assert.Single(ana.Languages);
        Assert.Equal(("C#", 3), (cs.Name, cs.Commits));
        Assert.All(cs.Evidence, sha => Assert.Contains(authors[0].Commits, c => c.Sha == sha));

        // The automation's lock file is in no count of written lines.
        var bot = ChangeFacts.Person(authors[2], NoSessions, null, null);
        Assert.Equal((0L, 0L, 40L), (bot.Added, bot.Deleted, bot.Generated));
        Assert.Null(bot.Time);

        var repo = ChangeFacts.Repository(Log());
        Assert.Equal((7, 1, 3, 0, 1), (repo.Commits, repo.Merges, repo.Authors, repo.NotRead, repo.CodeArena));
        Assert.Equal(40, repo.Generated);
    }

    [Fact]
    public void Only_a_commit_with_both_trailers_is_counted_as_Code_Arenas_and_the_rest_is_not_called_handwritten()
    {
        var bob = ChangeFacts.Authors([Log()], together: true).Single(a => a.Name == "Bob");
        // Three commits: one with the trailers, one with the words in the middle of its message, one with neither.
        var made = Assert.Single(bob.Commits, c => c.CodeArena);
        Assert.Equal(("Add coupons", Session), (made.Subject, made.Session));
        var facts = ChangeFacts.Person(bob, NoSessions, null, null);
        Assert.Equal((1, 3, 1, 0), (facts.CodeArena.Commits, facts.CodeArena.Of, facts.CodeArena.Sessions, facts.CodeArena.Linked));
        Assert.Equal([made.Sha], facts.CodeArena.Evidence);
        Assert.Contains("not detectable", ChangeFacts.CodeArenaRule, StringComparison.Ordinal);

        static ChangeCommit With(params (string, string)[] trailers) => ChangeHistory.Read("r", new JsonObject
        {
            ["commits"] = new JsonArray(new JsonObject { ["sha"] = "a", ["trailers"] = new JsonArray([.. trailers.Select(t => (JsonNode)new JsonObject { ["key"] = t.Item1, ["value"] = t.Item2 })]) }),
        }).Commits[0];
        Assert.False(With(("Code-Arena-Session", "s")).CodeArena);
        Assert.False(With(("Co-Authored-By", ChangeHistory.CoAuthor)).CodeArena);
        Assert.False(With(("Co-Authored-By", "Ana <ana@example.com>"), ("Code-Arena-Session", "s")).CodeArena);
        Assert.Equal("s", With(("co-authored-by", ChangeHistory.CoAuthor), ("Code-Arena-Session", "s")).Session);
    }

    [Fact]
    public void Together_joins_a_person_over_the_repositories_and_counts_a_shared_commit_once()
    {
        var logs = new[] { Log(), Log("acme/fork") };
        var joined = ChangeFacts.Authors(logs, together: true);
        Assert.Equal(3, joined.Count);
        Assert.Equal(3, ChangeFacts.Person(joined[0], NoSessions, null, null).Commits);
        var apart = ChangeFacts.Authors(logs, together: false);
        Assert.Equal(6, apart.Count);
        Assert.Equal(["acme/fork", "acme/fork", "acme/fork", "acme/shop", "acme/shop", "acme/shop"], apart.Select(a => a.Repo));
    }

    [Fact]
    public void Time_is_sittings_of_commits_with_half_an_hour_before_each()
    {
        // 9:00 and 10:30 are one sitting (90 minutes and 30 before), 15:00 another (30 before).
        var ana = ChangeFacts.Person(ChangeFacts.Authors([Log()], true)[0], NoSessions, null, null);
        Assert.Equal((2.5, 2, 3), (ana.Time!.Hours, ana.Time.Sittings, ana.Time.Commits));
        Assert.Equal("3 commits in 2 sittings", ana.Time.Basis);
        // Two hours apart is still one; a minute more is two.
        Assert.Equal(2.5, WorkTime.Estimate([At("2026-10-05T09:00Z"), At("2026-10-05T11:00Z")])!.Hours);
        Assert.Equal(1, WorkTime.Estimate([At("2026-10-05T09:00Z"), At("2026-10-05T11:01Z")])!.Hours);
        Assert.Null(WorkTime.Estimate([]));
        // Only what was written in the period: a commit rebased into it keeps its own date.
        Assert.Equal(1, ChangeFacts.Person(ChangeFacts.Authors([Log()], true)[0], NoSessions, At("2026-10-05T12:00Z"), null).Time!.Commits);
    }

    [Fact]
    public void A_linked_session_adds_the_time_it_was_in_use_and_time_in_both_counts_once()
    {
        // In use 9:00 to 9:20, then quiet for an hour, then 10:20 to 10:40.
        DateTimeOffset[] session = [At("2026-10-05T09:00Z"), At("2026-10-05T09:20Z"), At("2026-10-05T10:20Z"), At("2026-10-05T10:40Z")];
        Assert.Equal((0.7, 0, 0.7), WorkTime.Estimate([], [session]) is { } alone ? (alone.Hours, alone.Sittings, alone.SessionHours) : default);
        // The commit's half hour, 8:45 to 9:15, overlaps the first stretch by 15 minutes: 30 + 5 + 20 minutes.
        var both = WorkTime.Estimate([At("2026-10-05T09:15Z")], [session])!;
        Assert.Equal((0.9, 0.7), (both.Hours, both.SessionHours));
        Assert.Contains("Code Arena", both.Basis, StringComparison.Ordinal);
        // The same through a person's commits: linked by the session their commit names, never another's.
        var bob = ChangeFacts.Authors([Log()], true).Single(a => a.Name == "Bob");
        var linked = ChangeFacts.Person(bob, new Dictionary<string, IReadOnlyList<DateTimeOffset>> { [Session] = [At("2026-10-06T09:00Z"), At("2026-10-06T09:25Z"), At("2026-10-06T09:50Z")], ["other"] = session }, null, null);
        Assert.Equal((1, 0.8), (linked.CodeArena.Linked, linked.Time!.SessionHours));
    }

    [Theory]
    [InlineData("src/Cart.cs", "C#", false, false)]
    [InlineData("tests/CartTests.cs", "C#", true, false)]
    [InlineData("web/src/cart.test.tsx", "TypeScript", true, false)]
    [InlineData("pkg/cart_test.go", "Go", true, false)]
    [InlineData("package-lock.json", null, false, true)]
    [InlineData("go.sum", null, false, true)]
    [InlineData("vendor/x/y.go", "Go", false, true)]
    [InlineData("README.md", null, false, false)]
    [InlineData("deploy/Dockerfile", "Dockerfile", false, false)]
    [InlineData("src/latest/contest.py", "Python", false, false)]
    public void A_file_is_told_by_its_path(string path, string? language, bool test, bool generated) =>
        Assert.Equal((language, test, generated), (ChangeHistory.Language(path), ChangeHistory.IsTest(path), ChangeHistory.IsGenerated(path)));

    [Fact]
    public void An_area_is_a_part_of_its_repository()
    {
        Assert.Equal("shop: src/Api", ChangeHistory.Area("acme/shop", "src/Api/Cart.cs"));
        Assert.Equal("shop: docs", ChangeHistory.Area("github:acme/shop", "docs/a/b.md"));
        Assert.Equal("shop: the top folder", ChangeHistory.Area("https://git.example.com/acme/shop", "README.md"));
        Assert.Equal("shop: src", ChangeHistory.Area("acme/shop", "src/Cart.cs"));
    }

    [Fact]
    public void A_period_is_the_last_days_whole_dates_or_since_a_ref()
    {
        var run = At("2026-10-15T08:00:00Z");
        Assert.Equal((run.AddDays(-7), run), new ReviewPeriod(Days: 7).At(run));
        Assert.Equal((At("2026-10-01T00:00:00Z"), At("2026-10-07T23:59:59Z")), new ReviewPeriod(From: new(2026, 10, 1), To: new(2026, 10, 7)).At(run));
        Assert.Equal((null, null), new ReviewPeriod(SinceRef: "v1").At(run));
        Assert.Equal(new ReviewPeriod(SinceRef: "v1"), ReviewPeriod.Read(new ReviewPeriod(SinceRef: "v1").Write()));
    }
}
