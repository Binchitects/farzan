// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Net;
using System.Text.Json;
using Llm.Api.Code;
using Llm.Api.Code.ChangeReports;
using Llm.Api.Scorecard;
using Llm.Core.Code;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Scorecard;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Llm.Tests;

/// <summary>The rules people's code metrics follow: plain code over what reports say, no number without its basis.</summary>
public sealed class MetricRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Older = Guid.CreateVersion7(), Newer = Guid.CreateVersion7();

    private static ReportCommit Commit(string sha, int daysAgo, bool code = true, bool tests = false, string language = "C#", string area = "shop: src") =>
        new("g/shop", sha, sha, Now.AddDays(-daysAgo), 1, 10, 1, false, null, [language], [area], code, tests);

    private static ReportedPerson Report(Guid run, int daysAgo, IReadOnlyList<ReportCommit> log, IReadOnlyList<Judgement>? quality = null, IReadOnlyList<Judgement>? skills = null) =>
        new(run, Now.AddDays(-daysAgo), new PersonFacts { Log = log, Assessment = quality is null && skills is null ? null : new(quality ?? [], skills ?? [], "read", null) });

    private static MetricValue? Of(string metric, int window, params ReportedPerson[] reports) => MetricRules.FromReports(reports, window, Now).SingleOrDefault(m => m.Metric == metric);

    [Fact]
    public void Programming_is_the_mean_of_the_aspects_with_its_commits_judgements_and_reports()
    {
        var log = new[] { Commit("a", 1), Commit("b", 2), Commit("c", 3) };
        var m = Of(MetricRules.Programming, 30, Report(Newer, 0, log, [new("correctness", 5, "Handles the edge.", ["a", "b"]), new("tests", 2, "None for c.", ["c"])]))!;
        // (5 + 2) / 2: the aspect resting on more commits does not weigh more.
        Assert.Equal((3.5, 3), (m.Value, m.Basis.Evidence));
        Assert.Equal(["a", "b", "c"], m.Basis.Commits);
        Assert.Equal("correctness 5, tests 2: a model's judgement of 3 commits in 1 change report", m.Basis.Text);
        Assert.Equal((Newer, "None for c."), (m.Basis.Judgements[1].Run, m.Basis.Judgements[1].Why));
    }

    [Fact]
    [Trait("Control", "DAT-12")]
    public void Too_little_evidence_is_no_number_at_all()
    {
        var two = new[] { Commit("a", 1), Commit("b", 2) };
        var found = MetricRules.FromReports([Report(Newer, 0, two, [new("correctness", 5, "Good.", ["a", "b"])], [new("security", 4, "Checks input.", ["a"])])], 30, Now);
        Assert.Equal(["language:C#", "area:shop: src"], found.Select(m => m.Metric));
        Assert.Empty(MetricRules.FromReports([Report(Newer, 0, [])], 30, Now));
        Assert.Empty(MetricRules.FromArena([], [], [], 30, Now));
        Assert.Null(MetricValue.Of("programming", 30, 5, new("", 3, [], [])));
        Assert.Null(MetricValue.Of("programming", 30, 5, new("Trust me", 0, [], [])));
    }

    [Fact]
    public void A_commit_in_two_reports_counts_once_and_the_newer_judgement_of_it_stands()
    {
        var log = new[] { Commit("a", 1, tests: true), Commit("b", 2), Commit("c", 3), Commit("docs", 4, code: false, language: "Markdown") };
        var old = Report(Older, 2, log, [new("correctness", 1, "Old.", ["a", "b", "c"])], [new("security", 2, "Old.", ["b", "c"])]);
        var now = Report(Newer, 1, log, [new("correctness", 4, "New.", ["a", "b", "c"])]);
        foreach (var order in new[] { new[] { old, now }, [now, old] })
        {
            Assert.Equal(4, Of(MetricRules.Programming, 30, order)!.Value);
            Assert.Equal((3, "3 of their 4 commits in change reports"), (Of("language:C#", 30, order)!.Value, Of("language:C#", 30, order)!.Basis.Text));
            Assert.Equal((33.3, 3), (Of(MetricRules.Tests, 30, order)!.Value, Of(MetricRules.Tests, 30, order)!.Basis.Evidence));
            // The newer said nothing of security, so the older's word of it stays.
            Assert.Equal(2, Of("knowledge:security", 30, order)!.Value);
        }
    }

    [Fact]
    public void A_window_holds_the_commits_made_in_it_and_no_judgement_that_rests_on_older_ones()
    {
        var log = new[] { Commit("a", 1), Commit("b", 20), Commit("c", 40), Commit("old", 400) };
        var r = Report(Newer, 0, log, [new("correctness", 4, "All.", ["a", "b", "c"]), new("size", 2, "Old.", ["old", "a", "b"])]);
        Assert.Null(Of(MetricRules.Programming, 30, r));
        Assert.Equal(4, Of(MetricRules.Programming, 90, r)!.Value);
        Assert.Equal((2, 3, 3), (Of("language:C#", 30, r)!.Value, Of("language:C#", 90, r)!.Value, Of("language:C#", 365, r)!.Value));
    }

    [Fact]
    public void Reviews_fixes_and_days_with_Code_Arena_count_in_their_window()
    {
        var day = DateOnly.FromDateTime(Now.UtcDateTime);
        var found = MetricRules.FromArena([Now.AddDays(-1), Now.AddDays(-50)], [], [day, day.AddDays(-2), day.AddDays(-60)], 30, Now);
        Assert.Equal([("reviews", 1.0), ("code-arena", 2.0)], found.Select(m => (m.Metric, m.Value)));
        Assert.Equal("2 days with an answer to Code Arena in the ledger", found[1].Basis.Text);
    }

    [Fact]
    public void Every_metric_has_a_rule_in_words()
    {
        var log = new[] { Commit("a", 1), Commit("b", 2), Commit("c", 3) };
        var found = MetricRules.FromReports([Report(Newer, 0, log, [new("size", 3, "Fine.", ["a", "b", "c"])], [new("testing", 3, "Tests.", ["a", "b"])])], 30, Now)
            .Concat(MetricRules.FromArena([Now], [Now], [DateOnly.FromDateTime(Now.UtcDateTime)], 30, Now)).ToList();
        Assert.Equal(MetricRules.All.Count, MetricRules.All.Count(r => found.Any(m => r.Metric.EndsWith(':') ? m.Metric.StartsWith(r.Metric, StringComparison.Ordinal) : m.Metric == r.Metric)));
    }
}

/// <summary>
/// People's code metrics kept and read: made from reviews admins' reports alone, gone with their evidence, read by reviews
/// admins and by each person their own, and by nobody once the person turns them off.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class PersonMetricTests(AppFixture app)
{
    private const string All = "/api/arena/people/metrics";
    private const string Mine = "/api/account/code-metrics";
    private const string Runs = "/api/code/code-review/runs";

    private WebApplicationFactory<Program> NewApp(string who = ReviewOptions.Admins) =>
        app.Create(app.ConnectionStringFor("metrics_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?> { ["Reviews:ChangeReports"] = who });

    private static async Task<(TestBrowser Browser, Guid Id)> PersonAsync(WebApplicationFactory<Program> f, TestBrowser admin, string name)
    {
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.com", displayName = name }));
        return (await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!), made.GetProperty("id").GetGuid());
    }

    /// <summary>A report of a person with three commits of the last days, judged by a model.</summary>
    private static async Task<Guid> ReportedAsync(AppDbContext db, Guid by, Guid person, int score, bool counts = true)
    {
        var run = new CodeReviewRun { UserId = by, Preset = CodeReviewTask.ChangeReport, Repos = ReviewRepo.Write([new("gitlab", "g/shop")]), Status = CodeReviewRun.Done };
        var log = Enumerable.Range(1, 3).Select(i => new ReportCommit("g/shop", $"{i}".PadLeft(40, 'a'), $"Change {i}", DateTimeOffset.UtcNow.AddDays(-i), 1, 5, 1, false, null, ["C#"], ["shop: src"], true, i == 1)).ToList();
        var facts = new PersonFacts { Commits = 3, Log = log, Assessment = new([new("correctness", score, "It holds.", [.. log.Select(c => c.Sha)])], [], "The diffs of 3 of 3 commits, read by main", null) };
        db.CodeReviewRuns.Add(run);
        db.ChangeReports.Add(new ChangeReport
        {
            RunId = run.Id, UserId = by, Counts = counts,
            People = [new ChangeReportPerson { UserId = person, Name = "P", Email = "p@example.com", Content = JsonSerializer.Serialize(facts, ReportContent.Json) }],
        });
        await db.SaveChangesAsync();
        return run.Id;
    }

    [Fact]
    [Trait("Control", "DAT-12")]
    public async Task Reviews_admins_read_everyones_each_person_their_own_and_every_reading_is_audited()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (anas, ana) = await PersonAsync(f, admin, "ana");
        var (bobs, bob) = await PersonAsync(f, admin, "bob");
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var metrics = scope.ServiceProvider.GetRequiredService<PersonMetrics>();
        await ReportedAsync(db, ana, ana, 4);
        // What someone who is no reviews admin ran is in nobody's metrics.
        await ReportedAsync(db, ana, bob, 1, counts: false);
        foreach (var (days, kind) in new[] { (1, SourceKind.CodeArena), (1, SourceKind.CodeArena), (2, SourceKind.CodeArena), (3, SourceKind.Chat) })
        {
            db.GatewayRequests.Add(new GatewayRequest { UserId = bob, Person = "bob@example.com", Model = "main", Call = "chat", CreditKind = "included", Surface = "api", Status = GatewayRequest.Done, StartedAt = DateTimeOffset.UtcNow.AddDays(-days), SourceKind = kind });
        }
        await db.SaveChangesAsync();
        await metrics.MeasureDailyAsync(default);

        var read = await admin.JsonAsync(await admin.GetAsync(All));
        var people = read.GetProperty("people").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("metrics").EnumerateArray().ToDictionary(m => m.GetProperty("metric").GetString()!));
        Assert.Equal(4, people["ana"]["programming"].GetProperty("value").GetDouble());
        Assert.Equal(3, people["ana"]["programming"].GetProperty("basis").GetProperty("commits").GetArrayLength());
        Assert.Equal(["code-arena"], people["bob"].Keys);
        Assert.Equal(2, people["bob"]["code-arena"].GetProperty("value").GetDouble());
        // No number anywhere without words and evidence under it.
        Assert.All(people.Values.SelectMany(p => p.Values), m => Assert.True(m.GetProperty("basis").GetProperty("text").GetString()!.Length > 0 && m.GetProperty("basis").GetProperty("evidence").GetInt32() > 0));

        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.GetAsync(All + "?window=7"));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await anas.GetAsync(All));
        var own = await anas.JsonAsync(await anas.GetAsync(Mine));
        Assert.Equal([30, 90, 365], own.GetProperty("metrics").EnumerateArray().Where(m => m.GetProperty("metric").GetString() == "programming").Select(m => m.GetProperty("window").GetInt32()));
        Assert.Equal([true, false], await db.AuditEvents.AsNoTracking().Where(e => e.Action == "code-review.metrics.read").OrderBy(e => e.Id).Select(e => e.Success).ToListAsync());

        // Turned off: forgotten at once, and not worked out again.
        await StatusAssert.Is(HttpStatusCode.NoContent, await anas.PutAsync(Mine, new { on = false }));
        Assert.False(await db.PersonMetrics.AnyAsync(m => m.UserId == ana));
        await metrics.MeasureAsync(null, default);
        Assert.False(await db.PersonMetrics.AnyAsync(m => m.UserId == ana));
        Assert.DoesNotContain("ana", (await admin.JsonAsync(await admin.GetAsync(All))).GetProperty("people").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        await StatusAssert.Is(HttpStatusCode.NoContent, await anas.PutAsync(Mine, new { on = true }));
        Assert.True(await db.PersonMetrics.AnyAsync(m => m.UserId == ana));
        Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "code-review.metrics.opt_out"));

        // Restricted since: not shown, though the rows are of before.
        await db.Users.Where(u => u.Id == bob).ExecuteUpdateAsync(u => u.SetProperty(x => x.ProcessingRestrictedAt, DateTimeOffset.UtcNow));
        Assert.Equal(["ana"], (await admin.JsonAsync(await admin.GetAsync(All))).GetProperty("people").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        Assert.Equal(0, (await bobs.JsonAsync(await bobs.GetAsync(Mine))).GetProperty("metrics").GetArrayLength());
    }

    [Theory]
    [InlineData(ReviewOptions.Reviewers)]
    [InlineData(ReviewOptions.Off)]
    public async Task Opening_reports_does_not_open_the_metrics_and_off_makes_none(string who)
    {
        await using var f = NewApp(who);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (anas, ana) = await PersonAsync(f, admin, "ana");
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await ReportedAsync(db, ana, ana, 4);
        await scope.ServiceProvider.GetRequiredService<PersonMetrics>().MeasureAsync(null, default);
        var off = who == ReviewOptions.Off;
        Assert.Equal(!off, await db.PersonMetrics.AnyAsync());
        await StatusAssert.Is(HttpStatusCode.Forbidden, await anas.GetAsync(All));
        await StatusAssert.Is(off ? HttpStatusCode.Forbidden : HttpStatusCode.OK, await admin.GetAsync(All));
        Assert.Equal(!off, (await anas.JsonAsync(await anas.GetAsync(Mine))).GetProperty("available").GetBoolean());
    }

    [Fact]
    [Trait("Control", "DAT-12")]
    public async Task A_report_works_them_out_as_it_ends_its_deletion_takes_them_back_and_who_turned_them_off_is_not_judged()
    {
        // The fixture's three days, moved to the last week.
        var history = ChangeFactsTests.Fixture().ToJsonString();
        foreach (var day in new[] { 5, 6, 7 })
        {
            history = history.Replace($"2026-10-0{day}", DateTime.UtcNow.AddDays(day - 9).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        app.CoreIntel.Handlers["files_at"] = args => JsonSerializer.Serialize(new { project = args.GetProperty("project").GetString(), @ref = "main", sha = new string('1', 40), total = 0, files = Array.Empty<object>() });
        app.CoreIntel.Handlers["commit_log"] = _ => history;
        app.CoreIntel.Handlers["commit_diff"] = _ => JsonSerializer.Serialize(new { files = new[] { new { new_path = "src/Cart.cs", diff = "@@ -1 +1 @@\n+x\n" } } });
        app.Model.Answers[ChangeAssessor.ChangesPrompt] = _ => """{"changes": []}""";
        app.Model.Answers[ChangeAssessor.AssessPrompt] = question =>
        {
            var ids = question.Split("<commit id=\"").Skip(1).Select(x => $"\"{x[..12]}\"");
            return $$"""{"quality": [{"aspect": "correctness", "score": 4, "why": "It holds.", "commits": [{{string.Join(",", ids)}}]}], "skills": []}""";
        };
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (_, ana) = await PersonAsync(f, admin, "ana");
        var (bobs, bob) = await PersonAsync(f, admin, "bob");
        var made = await admin.JsonAsync(await admin.PostAsync("/api/code/code-review/tasks", new { name = "All", preset = "change-report", repos = new[] { new { host = "gitlab", project = "g/shop" } } }));
        async Task<Guid> RanAsync()
        {
            var id = (await admin.JsonAsync(await admin.PostAsync($"/api/code/code-review/tasks/{made.GetProperty("id").GetGuid()}/run", new { }))).GetProperty("id").GetGuid();
            await f.Services.GetRequiredService<CodeReviewRuns>().Finished(id).WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Equal("done", (await admin.JsonAsync(await admin.GetAsync($"{Runs}/{id}"))).GetProperty("run").GetProperty("status").GetString());
            return id;
        }
        async Task<JsonElement> BobsAsync(Guid run) => (await admin.JsonAsync(await admin.GetAsync($"{Runs}/{run}/report"))).GetProperty("people").EnumerateArray().Single(p => p.GetProperty("email").GetString() == "bob@example.com").GetProperty("assessment");

        var first = await RanAsync();
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(4, (await db.PersonMetrics.AsNoTracking().SingleAsync(m => m.UserId == ana && m.Window == 30 && m.Metric == "programming")).Value);
        Assert.Equal(1, (await BobsAsync(first)).GetProperty("quality").GetArrayLength());

        await StatusAssert.Is(HttpStatusCode.NoContent, await bobs.PutAsync(Mine, new { on = false }));
        // Not in the report of before either, and the next does not ask a model about him. What he changed stays: it is the repository's history.
        Assert.Equal((0, ChangeReporter.TurnedOff), ((await BobsAsync(first)).GetProperty("quality").GetArrayLength(), (await BobsAsync(first)).GetProperty("problem").GetString()));
        Assert.DoesNotContain("It holds.", await (await admin.GetAsync($"{Runs}/{first}/export?format=csv")).Content.ReadAsStringAsync().ContinueWith(t => t.Result.Split('\n').Single(l => l.Contains("bob@example.com", StringComparison.Ordinal))), StringComparison.Ordinal);
        await db.ChangeReportPeople.Where(x => x.UserId == bob).ExecuteUpdateAsync(s => s.SetProperty(x => x.UserId, (Guid?)null));
        Assert.Equal(ChangeReporter.TurnedOff, (await BobsAsync(first)).GetProperty("problem").GetString());
        using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await (await bobs.GetAsync("/api/account/export")).Content.ReadAsByteArrayAsync())))
        using (var says = new StreamReader(zip.Entries.Single(e => e.Name == "change-reports.json").Open()))
        {
            Assert.Contains("bob@example.com", await says.ReadToEndAsync(), StringComparison.Ordinal);
        }
        var second = await RanAsync();
        Assert.Equal(ChangeReporter.TurnedOff, (await BobsAsync(second)).GetProperty("problem").GetString());
        Assert.False(await db.PersonMetrics.AnyAsync(m => m.UserId == bob));

        foreach (var (run, left) in new[] { (first, true), (second, false) })
        {
            await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"{Runs}/{run}", UriKind.Relative)));
            Assert.Equal(left, await db.PersonMetrics.AnyAsync(m => m.UserId == ana));
        }
    }

    [Fact]
    public async Task People_from_before_the_metrics_are_kept_with_them_on_and_a_row_without_its_basis_has_an_empty_one()
    {
        var cs = app.ConnectionStringFor("metricsup_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_PersonMetrics", StringComparison.Ordinal)) - 1]);
        var user = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = user, ["UserName"] = "ana", ["Email"] = "ana@corp.test" });
        await conn.ReloadTypesAsync();
        await db.Database.MigrateAsync();

        Assert.Null((await db.Users.AsNoTracking().SingleAsync(u => u.Id == user)).CodeMetricsOffAt);
        await V61MigrationTests.InsertAsync(conn, "person_metrics", new() { ["UserId"] = user, ["Metric"] = "programming", ["Window"] = 90, ["Value"] = 3.5 });
        Assert.Equal("{}", (await db.PersonMetrics.AsNoTracking().SingleAsync()).Basis);
        await db.Users.Where(u => u.Id == user).ExecuteDeleteAsync();
        Assert.False(await db.PersonMetrics.AnyAsync());
    }
}
