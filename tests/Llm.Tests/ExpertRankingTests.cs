// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Llm.Api.Experts;
using Llm.Core.Experts;
using Xunit.Abstractions;

namespace Llm.Tests;

/// <summary>The expert ranking, CODEOWNERS and what issues name, with no I/O; and the ranking's precision on a small set labelled by hand.</summary>
public sealed class ExpertRankingTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);

    private static ExpertEvidence Sign(string person, string kind, double relevance = 1, int daysAgo = 30, string what = "x") =>
        new(person, kind, what, null, Now.AddDays(-daysAgo), relevance);

    [Fact]
    public void A_code_owner_outranks_an_author_who_wrote_many_loosely_related_notes()
    {
        var ranked = ExpertRanking.Rank(
            [Sign("owen", ExpertKinds.Owner, 0.9), .. Enumerable.Range(0, 6).Select(_ => Sign("wanda", ExpertKinds.Author, 0.3))], Now);
        Assert.Equal(["owen", "wanda"], ranked.Select(r => r.Person));
        // Nearness and age count: the same sign, old and far from the subject, is worth less.
        Assert.True(ExpertRanking.Recency(Now.AddDays(-730), Now) < ExpertRanking.Recency(Now.AddDays(-30), Now));
        Assert.Equal(0.25, ExpertRanking.Recency(Now.AddDays(-5000), Now));
    }

    [Fact]
    public void Names_are_one_person_whatever_their_case_and_their_signs_are_listed_strongest_first()
    {
        var ranked = ExpertRanking.Rank([Sign("Ana", ExpertKinds.Author, what: "note"), Sign("ana", ExpertKinds.Owner, what: "owns"), Sign("ANA", ExpertKinds.Assignee, what: "issue")], Now);
        var ana = Assert.Single(ranked);
        Assert.Equal(["owns", "issue", "note"], ana.Evidence.Select(e => e.What));
    }

    [Fact]
    public void CODEOWNERS_rules_are_read_as_GitLab_and_GitHub_read_them()
    {
        var rules = CodeOwners.Parse("""
            # owners
            *                @lead
            /docs/           @writer @team/docs ops@example.com
            *.sql            @dba
            src/billing/**   @bill
            [Security] @sec
            /deploy/
            ^[Optional]
            """);
        Assert.Equal(["lead"], CodeOwners.OwnersOf(rules, "README.md"));
        Assert.Equal(["writer"], CodeOwners.OwnersOf(rules, "docs/guide/intro.md"));
        Assert.Equal(["dba"], CodeOwners.OwnersOf(rules, "db/schema.sql"));
        Assert.Equal(["bill"], CodeOwners.OwnersOf(rules, "src/billing/ledger/Post.cs"));
        // A section's default owners go to the rules under it that name none; the last rule wins.
        Assert.Equal(["sec"], CodeOwners.OwnersOf(rules, "deploy/run.sh"));
        // A group and an email are not people the finder names.
        Assert.DoesNotContain("team/docs", CodeOwners.OwnersOf(rules, "docs/a.md"));
        Assert.Empty(CodeOwners.OwnersOf(CodeOwners.Parse("/docs/ @writer"), "src/a.cs"));
    }

    [Fact]
    public void An_issue_list_names_its_assignees_and_its_author()
    {
        var issues = new[]
        {
            JsonNode.Parse("""{"iid":7,"title":"Retry on 429","state":"closed","author":"carl","assignees":["dora"],"updated_at":"2026-12-01T10:00:00Z","web_url":"https://g/app/-/issues/7"}""")!.AsObject(),
        };
        var made = CodeExpertEvidence.IssueEvidence("group/app", issues, 1);
        Assert.Contains(made, e => e.Person == "dora" && e.Kind == ExpertKinds.Assignee && e.Url == "https://g/app/-/issues/7" && e.What.StartsWith("#7 Retry on 429", StringComparison.Ordinal));
        Assert.Contains(made, e => e.Person == "carl" && e.Kind == ExpertKinds.Contributor);
        Assert.Equal(["result"], CodeExpertEvidence.Rows(JsonNode.Parse("""{"result":[{"a":1}]}""")).Select(_ => "result"));
        Assert.Single(CodeExpertEvidence.Rows(JsonNode.Parse("""[{"a":1}]""")));
    }

    private sealed record Case(string Topic, string Expert, ExpertEvidence[] Signs);

    /// <summary>
    /// Ten subjects of an imagined company, each with the signs a finder would meet and the person who really knows it, labelled by
    /// hand before the ranking was run: several have a prolific writer or a one-off assignee beside the true expert.
    /// </summary>
    private static readonly Case[] Labelled =
    [
        new("billing ledger", "owen", [Sign("owen", ExpertKinds.Owner, 0.9), Sign("owen", ExpertKinds.Assignee, 0.8, 200), Sign("wanda", ExpertKinds.Author, 0.4), Sign("wanda", ExpertKinds.Author, 0.4), Sign("wanda", ExpertKinds.Author, 0.3), Sign("ivy", ExpertKinds.Contributor, 0.5)]),
        new("retry backoff", "dora", [Sign("dora", ExpertKinds.Assignee, 1, 60), Sign("dora", ExpertKinds.Assignee, 0.9, 120), Sign("carl", ExpertKinds.Contributor, 0.6, 60), Sign("sam", ExpertKinds.Author, 0.5, 900)]),
        new("sso login", "ivy", [Sign("ivy", ExpertKinds.Owner, 1, 10), Sign("ivy", ExpertKinds.Author, 0.8, 40), Sign("sam", ExpertKinds.Assignee, 0.4, 20), Sign("max", ExpertKinds.Author, 0.4, 700)]),
        new("gpu scheduling", "max", [Sign("max", ExpertKinds.Author, 0.9, 50), Sign("max", ExpertKinds.Author, 0.8, 80), Sign("max", ExpertKinds.Assignee, 0.7, 90), Sign("ana", ExpertKinds.Assignee, 0.5, 15)]),
        new("data retention", "ana", [Sign("ana", ExpertKinds.Owner, 0.7, 100), Sign("ana", ExpertKinds.Author, 1, 60), Sign("old", ExpertKinds.Owner, 0.7, 1500), Sign("sam", ExpertKinds.Contributor, 0.6, 30)]),
        new("search ranking", "sam", [Sign("sam", ExpertKinds.Assignee, 1, 30), Sign("sam", ExpertKinds.Author, 0.9, 45), Sign("dora", ExpertKinds.Author, 0.9, 60), Sign("wanda", ExpertKinds.Author, 0.5, 20), Sign("wanda", ExpertKinds.Author, 0.5, 25)]),
        new("invoice pdf", "carl", [Sign("carl", ExpertKinds.Owner, 1, 70), Sign("owen", ExpertKinds.Contributor, 0.8, 40), Sign("ivy", ExpertKinds.Author, 0.4, 10)]),
        new("audit log", "wanda", [Sign("wanda", ExpertKinds.Owner, 0.8, 90), Sign("wanda", ExpertKinds.Author, 0.9, 30), Sign("max", ExpertKinds.Assignee, 0.5, 400), Sign("ana", ExpertKinds.Author, 0.5, 60)]),
        new("terraform modules", "old", [Sign("old", ExpertKinds.Owner, 1, 300), Sign("old", ExpertKinds.Assignee, 0.9, 330), Sign("new", ExpertKinds.Contributor, 0.7, 20)]),
        new("mobile app release", "new", [Sign("new", ExpertKinds.Assignee, 1, 15), Sign("new", ExpertKinds.Assignee, 0.9, 40), Sign("old", ExpertKinds.Author, 0.8, 800), Sign("ivy", ExpertKinds.Contributor, 0.5, 30)]),
    ];

    [Fact]
    public void The_ranking_names_the_labelled_expert_first_in_most_cases_and_beats_counting_signs()
    {
        var (first, top3, baseline) = (0, 0, 0);
        foreach (var c in Labelled)
        {
            var ranked = ExpertRanking.Rank(c.Signs, Now).Select(r => r.Person).ToList();
            first += ranked[0] == c.Expert ? 1 : 0;
            top3 += ranked.Take(3).Contains(c.Expert) ? 1 : 0;
            // The plain way: whoever has the most signs.
            baseline += c.Signs.GroupBy(s => s.Person).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key == c.Expert ? 1 : 0;
        }
        output.WriteLine($"MEASURED precision@1 {first}/{Labelled.Length}, precision@3 {top3}/{Labelled.Length}, counting signs {baseline}/{Labelled.Length}");
        Assert.True(first >= 8, $"precision@1 {first}/{Labelled.Length}");
        Assert.Equal(Labelled.Length, top3);
        Assert.True(first > baseline, "weighing the signs must beat counting them");
    }
}
