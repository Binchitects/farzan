// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Code;
using Llm.Api.Code.ChangeReports;
using Llm.Core.Chat;
using Llm.Core.Code;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Change reports: a run reads each repository's history for its period, says who changed what with the commits that show it,
/// links only the author's own Code Arena sessions, keeps no judgement without a commit, and is run, read and exported only by
/// whom the setting lets, each time in the audit log.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class ChangeReportTests(AppFixture app)
{
    private const string Tasks = "/api/code/code-review/tasks";
    private const string Runs = "/api/code/code-review/runs";

    private WebApplicationFactory<Program> NewApp(string who = ReviewOptions.Admins) =>
        app.Create(app.ConnectionStringFor("changes_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?> { ["Reviews:ChangeReports"] = who });

    private static Task<TestBrowser> AdminAsync(WebApplicationFactory<Program> f) => new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);

    private static async Task<(TestBrowser Browser, Guid Id)> PersonAsync(WebApplicationFactory<Program> f, TestBrowser admin, string name)
    {
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.com", displayName = name }));
        return (await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!), made.GetProperty("id").GetGuid());
    }

    private const string Tip = "1111111111111111111111111111111111111111";
    private static readonly Dictionary<string, string> Ids = ChangeHistory.Read("r", ChangeFactsTests.Fixture()).Commits.ToDictionary(c => c.Subject, c => c.Sha);

    /// <summary>core-intel with the fixture's history, and a diff for each commit that says its subject.</summary>
    private void History(Action<JsonElement>? asked = null)
    {
        app.CoreIntel.Handlers["files_at"] = args => JsonSerializer.Serialize(new { project = args.GetProperty("project").GetString(), @ref = "main", sha = Tip, total = 0, files = Array.Empty<object>() });
        app.CoreIntel.Handlers["commit_log"] = args =>
        {
            asked?.Invoke(args.Clone());
            return ChangeFactsTests.Fixture().ToJsonString();
        };
        app.CoreIntel.Handlers["commit_diff"] = args => JsonSerializer.Serialize(new
        {
            files = new[] { new { new_path = "src/Cart.cs", diff = $"@@ -1 +1 @@\n+// {Ids.Single(i => i.Value == args.GetProperty("sha").GetString()).Key}\n" }, new { new_path = "package-lock.json", diff = "+GENERATED\n" } },
        });
        app.Model.Answers[ChangeAssessor.ChangesPrompt] = _ => $$"""
            ```json
            {"changes": [{"text": "A cart with a price.", "commits": ["{{Ids["Price the cart"][..12]}}"]}, {"text": "Nobody can check this.", "commits": ["deadbeefdead"]}, {"text": "Nor this.", "commits": []}]}
            ```
            """;
        app.Model.Answers[ChangeAssessor.AssessPrompt] = question =>
        {
            var id = question.Split("<commit id=\"")[1][..12];
            return $$"""
                {"quality": [{"aspect": "Correctness", "score": 4, "why": "The rounding | is fixed.", "commits": ["{{id}}"]}, {"aspect": "tests", "score": 5, "why": "Made up.", "commits": ["0123456789ab"]},
                             {"aspect": "size", "score": 9, "why": "Off the scale.", "commits": ["{{id}}"]}, {"aspect": "attitude", "score": 1, "why": "Not in the rubric.", "commits": ["{{id}}"]}],
                 "skills": [{"area": "back end", "score": 3, "why": "Prices a cart.", "commits": ["{{id}}"]}, {"area": "charm", "score": 5, "why": "No such area.", "commits": ["{{id}}"]}]}
                """;
        };
    }

    private static object Repo(string project, string? kind = null, string? at = null, string host = "gitlab") => new { host, project, refKind = kind, @ref = at };

    private static async Task<Guid> MadeAsync(TestBrowser b, object body)
    {
        var res = await b.PostAsync(Tasks, body);
        await StatusAssert.Is(HttpStatusCode.Created, res);
        return (await b.JsonAsync(res)).GetProperty("id").GetGuid();
    }

    private static async Task<(Guid Id, JsonElement Run)> RanAsync(WebApplicationFactory<Program> f, TestBrowser b, Guid task)
    {
        var res = await b.PostAsync($"{Tasks}/{task}/run", new { });
        await StatusAssert.Is(HttpStatusCode.Accepted, res);
        var id = (await b.JsonAsync(res)).GetProperty("id").GetGuid();
        await f.Services.GetRequiredService<CodeReviewRuns>().Finished(id).WaitAsync(TimeSpan.FromSeconds(60));
        return (id, await b.JsonAsync(await b.GetAsync($"{Runs}/{id}")));
    }

    private static async Task<List<(string Action, bool Success, string? Detail)>> AuditAsync(WebApplicationFactory<Program> f, string action)
    {
        await using var scope = f.Services.CreateAsyncScope();
        return [.. (await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.Id).ToListAsync()).Select(e => (e.Action, e.Success, e.Detail))];
    }

    private static JsonElement Of(JsonElement report, string email) => report.GetProperty("people").EnumerateArray().Single(p => p.GetProperty("email").GetString() == email);

    [Fact]
    [Trait("Control", "DAT-12")]
    public async Task A_report_says_who_changed_what_with_the_commits_that_show_it_and_keeps_no_claim_without_one()
    {
        JsonElement asked = default;
        History(a => asked = a);
        await using var f = NewApp();
        var admin = await AdminAsync(f);
        var (_, bob) = await PersonAsync(f, admin, "bob");
        var (_, eve) = await PersonAsync(f, admin, "eve");
        await using (var scope = f.Services.CreateAsyncScope())
        {
            // Bob's own session, which his commit names: 25 minutes. Eve's chat of the same reference is not his.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var (who, minutes) in new[] { (bob, 25), (eve, 300) })
            {
                var chat = new Conversation { UserId = who, Title = "Coupons", Origin = "code-arena", OriginRef = ChangeFactsTests.Session };
                db.Conversations.Add(chat);
                var at = new DateTimeOffset(2026, 10, 6, 8, 0, 0, TimeSpan.Zero);
                db.ChatMessages.AddRange(Enumerable.Range(0, minutes / 5 + 1).Select(i => new ChatMessage { ConversationId = chat.Id, Sequence = i, Role = "user", Content = "secret words", CreatedAt = at.AddMinutes(5 * i) }));
            }
            await db.SaveChangesAsync();
        }

        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync(Tasks, new { name = "Agent", preset = "change-report", engine = "agentic", repos = new[] { Repo("g/shop") } }));
        var task = await MadeAsync(admin, new { name = "October", preset = "change-report", repos = new[] { Repo("g/shop") }, period = new { from = "2026-10-01", to = "2026-10-31" } });
        var (id, ended) = await RanAsync(f, admin, task);
        var run = ended.GetProperty("run");
        Assert.True(run.GetProperty("status").GetString() == "done", run.GetProperty("error").ToString());
        Assert.Equal(("2026-10-01T00:00:00Z", "2026-10-31T23:59:59Z", Tip), (asked.GetProperty("since").GetString(), asked.GetProperty("until").GetString(), asked.GetProperty("ref").GetString()));
        // The run, which everyone who sees runs sees, names nobody.
        Assert.Equal("2026-10-01 00:00 to 2026-10-31 23:59 UTC: 7 commits by 2 people in 1 repository.", ended.GetProperty("summary").GetString());

        var report = await admin.JsonAsync(await admin.GetAsync($"{Runs}/{id}/report"));
        var change = Assert.Single(report.GetProperty("repos")[0].GetProperty("changes").EnumerateArray());
        Assert.Equal(("A cart with a price.", Ids["Price the cart"]), (change.GetProperty("text").GetString(), change.GetProperty("commits")[0].GetString()));
        var ana = Of(report, "ana@example.com");
        Assert.Equal((3, 1, 2.5), (ana.GetProperty("commits").GetInt32(), ana.GetProperty("withTests").GetInt32(), ana.GetProperty("time").GetProperty("hours").GetDouble()));
        Assert.False(ana.TryGetProperty("userId", out var nobody) && nobody.ValueKind == JsonValueKind.String);
        // Only the aspect of the rubric with a score on the scale and a commit that was read is kept, and only a skill of the list.
        var judged = Assert.Single(ana.GetProperty("assessment").GetProperty("quality").EnumerateArray());
        Assert.Equal(("correctness", 4), (judged.GetProperty("name").GetString(), judged.GetProperty("score").GetInt32()));
        Assert.Contains(judged.GetProperty("commits")[0].GetString(), ana.GetProperty("log").EnumerateArray().Select(c => c.GetProperty("sha").GetString()));
        Assert.Equal("back end", Assert.Single(ana.GetProperty("assessment").GetProperty("skills").EnumerateArray()).GetProperty("name").GetString());
        Assert.StartsWith("The diffs of 3 of 3 commits, read by ", ana.GetProperty("assessment").GetProperty("basis").GetString(), StringComparison.Ordinal);

        var his = Of(report, "bob@example.com");
        Assert.Equal(bob, his.GetProperty("userId").GetGuid());
        Assert.Equal((1, 3, 1), (his.GetProperty("codeArena").GetProperty("commits").GetInt32(), his.GetProperty("codeArena").GetProperty("of").GetInt32(), his.GetProperty("codeArena").GetProperty("linked").GetInt32()));
        Assert.Contains("for the others its part is not detectable", his.GetProperty("codeArenaSaid").GetString(), StringComparison.Ordinal);
        Assert.Equal(0.4, his.GetProperty("time").GetProperty("sessionHours").GetDouble());
        // The automation is there, with no estimate and no judgement.
        var bot = Of(report, "support@github.com");
        Assert.True(bot.GetProperty("bot").GetBoolean());
        Assert.False(bot.TryGetProperty("assessment", out var none) && none.ValueKind != JsonValueKind.Null);

        // The model was told no one's name or address, was given no generated file, and was asked as a change report's run.
        var questions = app.Model.Requests.Select(r => r.Body["messages"]!.AsArray()).Where(m => m[0]!["content"]?.ToString() == ChangeAssessor.AssessPrompt).Select(m => m[1]!["content"]!.ToString()).TakeLast(2).ToList();
        Assert.All(questions, q => Assert.DoesNotMatch("(?i)ana@|bob|GENERATED|secret words", q));
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var booked = await scope.ServiceProvider.GetRequiredService<AppDbContext>().GatewayRequests.AsNoTracking().Where(r => r.SourceRef == id.ToString()).Select(r => new { r.SourceKind, r.SourceName }).Distinct().ToListAsync();
            Assert.Equal((SourceKind.ChangeReport, "October"), (Assert.Single(booked).SourceKind, booked[0].SourceName));
        }
        Assert.Equal([(true, "3 entries about people")], (await AuditAsync(f, "code-review.report.read")).Select(e => (e.Success, e.Detail!)));
        Assert.Single(await AuditAsync(f, "code-review.report.write"));
    }

    [Fact]
    public async Task It_is_exported_as_Markdown_csv_and_json_with_the_basis_beside_every_score()
    {
        History();
        await using var f = NewApp();
        var admin = await AdminAsync(f);
        var task = await MadeAsync(admin, new { name = "October", preset = "change-report", repos = new[] { Repo("g/shop") }, period = new { from = "2026-10-01", to = "2026-10-31" } });
        var (id, _) = await RanAsync(f, admin, task);
        async Task<string> As(string format)
        {
            var res = await admin.GetAsync($"{Runs}/{id}/export?format={format}");
            await StatusAssert.Is(HttpStatusCode.OK, res);
            return await res.Content.ReadAsStringAsync();
        }
        var md = await As("md");
        Assert.Contains("### What changed in g/shop", md, StringComparison.Ordinal);
        Assert.Contains("| Correctness | 4 | The rounding \\| is fixed. | `", md, StringComparison.Ordinal);
        Assert.Contains("_A model's judgement. Basis: The diffs of", md, StringComparison.Ordinal);
        Assert.Contains("Code Arena: 1 of 3 commits made by it", md, StringComparison.Ordinal);
        Assert.Contains("not detectable: none of the commits carries its trailers", md, StringComparison.Ordinal);
        Assert.Contains(WorkTime.Rule, md, StringComparison.Ordinal);

        // The first line is the mark every export carries.
        var csv = (await As("csv")).TrimEnd().Split('\n')[1..];
        var columns = csv[0].Split(',').Length;
        Assert.Equal(5, csv.Length);
        // No cell here holds a comma outside quotes, so each row has the header's columns.
        Assert.All(csv, row => Assert.Equal(columns, System.Text.RegularExpressions.Regex.Replace(row, "\"[^\"]*\"", "").Split(',').Length));
        Assert.Contains("estimate: 3 commits in 2 sittings", csv.Single(r => r.Contains("ana@example.com", StringComparison.Ordinal)), StringComparison.Ordinal);

        var json = JsonNode.Parse(await As("json"))!;
        Assert.Equal(3, json["report"]!["people"]!.AsArray().Count);
        Assert.Equal(ReadReport.Rules.Count, json["report"]!["rules"]!.AsArray().Count);
        Assert.Equal(["md", "csv", "json"], (await AuditAsync(f, "code-review.export")).Select(e => e.Detail!.Split(' ')[^1]));
    }

    [Fact]
    [Trait("Control", "DAT-12")]
    public async Task Only_reviews_admins_run_and_read_one_until_the_setting_opens_it()
    {
        History();
        var body = new { name = "Mine", preset = "change-report", repos = new[] { Repo("g/shop") } };
        await using (var f = NewApp())
        {
            var admin = await AdminAsync(f);
            var (ana, anaId) = await PersonAsync(f, admin, "ana");
            await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.PostAsync(Tasks, body));
            // A shared one is seen, and not run.
            var shared = await MadeAsync(admin, new { name = "Shared", preset = "change-report", repos = new[] { Repo("g/shop") }, shared = true });
            await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.PostAsync($"{Tasks}/{shared}/run", new { }));
            Assert.Contains(await AuditAsync(f, "code-review.start"), e => !e.Success);
            // Nor one that waited its turn since she might: asked again as it starts.
            await using var scope = f.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var run = new CodeReviewRun { UserId = anaId, Preset = CodeReviewTask.ChangeReport, Repos = ReviewRepo.Write([new("gitlab", "g/shop")]) };
            db.CodeReviewRuns.Add(run);
            await db.SaveChangesAsync();
            var engine = f.Services.GetRequiredService<CodeReviewRuns>();
            await engine.StartWaitingAsync(default);
            await engine.Finished(run.Id).WaitAsync(TimeSpan.FromSeconds(60));
            var refused = await ana.JsonAsync(await ana.GetAsync($"{Runs}/{run.Id}"));
            Assert.Equal(ChangeReportAccess.RefusedRun, refused.GetProperty("run").GetProperty("error").GetString());
            // One of hers written while she might read it is not hers to read now.
            db.ChangeReports.Add(new ChangeReport { RunId = run.Id, UserId = anaId });
            await db.SaveChangesAsync();
            await db.CodeReviewRuns.ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, CodeReviewRun.Done));
            await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.GetAsync($"{Runs}/{run.Id}/report"));
            await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.GetAsync($"{Runs}/{run.Id}/export?format=json"));
            Assert.False(Assert.Single(await AuditAsync(f, "code-review.report.read")).Success);
        }
        await using (var f = NewApp(ReviewOptions.Reviewers))
        {
            var admin = await AdminAsync(f);
            var (ana, _) = await PersonAsync(f, admin, "ana");
            var (bob, _) = await PersonAsync(f, admin, "bob");
            var (id, _) = await RanAsync(f, ana, await MadeAsync(ana, body));
            await StatusAssert.Is(HttpStatusCode.OK, await ana.GetAsync($"{Runs}/{id}/report"));
            await StatusAssert.Is(HttpStatusCode.NotFound, await bob.GetAsync($"{Runs}/{id}/report"));
            await StatusAssert.Is(HttpStatusCode.OK, await admin.GetAsync($"{Runs}/{id}/report"));
            // Hers is in nobody's metrics: only what a reviews admin ran is.
            await using var scope = f.Services.CreateAsyncScope();
            Assert.False((await scope.ServiceProvider.GetRequiredService<AppDbContext>().ChangeReports.AsNoTracking().SingleAsync()).Counts);
        }
        await using (var f = NewApp(ReviewOptions.Off))
        {
            var refused = await (await AdminAsync(f)).PostAsync(Tasks, body);
            await StatusAssert.Is(HttpStatusCode.Forbidden, refused);
            Assert.Contains("turned off", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Control", "DAT-12")]
    public async Task Whose_data_may_not_be_processed_is_in_none_and_what_is_said_of_a_person_goes_with_them()
    {
        History();
        await using var f = NewApp();
        var admin = await AdminAsync(f);
        var (_, ana) = await PersonAsync(f, admin, "ana");
        var (bobs, bob) = await PersonAsync(f, admin, "bob");
        var task = await MadeAsync(admin, new { name = "All", preset = "change-report", repos = new[] { Repo("g/shop") } });
        var (first, _) = await RanAsync(f, admin, task);
        Assert.Equal(3, (await admin.JsonAsync(await admin.GetAsync($"{Runs}/{first}/report"))).GetProperty("people").GetArrayLength());
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Users.Where(u => u.Id == ana).ExecuteUpdateAsync(s => s.SetProperty(u => u.ProcessingRestrictedAt, DateTimeOffset.UtcNow));

        // Gone from the one written before, and never in the next, which says so without her name.
        var people = (await admin.JsonAsync(await admin.GetAsync($"{Runs}/{first}/report"))).GetProperty("people").EnumerateArray().Select(p => p.GetProperty("email").GetString());
        Assert.DoesNotContain("ana@example.com", people);
        // Nor from one that has her by her address alone, from before she had an account.
        await db.ChangeReportPeople.Where(p => p.UserId == ana).ExecuteUpdateAsync(s => s.SetProperty(p => p.UserId, (Guid?)null));
        Assert.DoesNotContain("ana@example.com", await (await admin.GetAsync($"{Runs}/{first}/report")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var (second, _) = await RanAsync(f, admin, task);
        var next = await admin.JsonAsync(await admin.GetAsync($"{Runs}/{second}/report"));
        Assert.DoesNotContain("ana@example.com", next.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("One author is left out", next.GetProperty("notes")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal(0, await db.ChangeReportPeople.CountAsync(p => p.Email == "ana@example.com" && p.ReportId == db.ChangeReports.Where(r => r.RunId == second).Select(r => r.Id).Single()));

        // His part is in his copy of his data, and goes when he is erased; an address that became a person's later too.
        using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(await (await bobs.GetAsync("/api/account/export")).Content.ReadAsByteArrayAsync())))
        {
            Assert.NotNull(zip.Entries.SingleOrDefault(e => e.Name == "change-reports.json"));
        }
        await db.ChangeReportPeople.Where(p => p.UserId == bob && p.ReportId == db.ChangeReports.Where(r => r.RunId == first).Select(r => r.Id).Single()).ExecuteUpdateAsync(s => s.SetProperty(p => p.UserId, (Guid?)null));
        var asked = await admin.JsonAsync(await admin.PostAsync("/api/admin/compliance/data-requests", new { kind = "erasure", userId = bob }));
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync($"/api/admin/compliance/data-requests/{asked.GetProperty("id").GetGuid()}/erase"));
        Assert.False(await db.ChangeReportPeople.AnyAsync(p => p.Email == "bob@example.com"));
        Assert.Equal(2, await db.ChangeReports.CountAsync());
        // A run deleted takes its report with it.
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"{Runs}/{first}", UriKind.Relative)));
        Assert.Equal(1, await db.ChangeReports.CountAsync());
    }

    [Fact]
    public async Task Each_repository_is_counted_from_its_own_tag_or_commit_and_the_others_from_the_tasks_period()
    {
        var asked = new List<JsonElement>();
        History(asked.Add);
        const string tagged = "2222222222222222222222222222222222222222";
        var log = app.CoreIntel.Handlers["commit_log"];
        app.CoreIntel.Handlers["commit_log"] = args =>
        {
            var answer = JsonNode.Parse(log(args))!;
            if (args.TryGetProperty("from", out _))
            {
                answer["from_sha"] = tagged;
            }
            return answer.ToJsonString();
        };
        await using var f = NewApp();
        var admin = await AdminAsync(f);
        object Bounded(string project, string kind, string from, string? at = null) => new { host = "gitlab", project, refKind = at is null ? null : "tag", @ref = at, fromKind = kind, from };
        var task = await MadeAsync(admin, new
        {
            name = "Release 2", preset = "change-report", mode = "separate", period = new { sinceRef = "v1" },
            repos = new[] { Bounded("g/shop", "tag", "v1.2", "v2.0"), Bounded("g/pay", "commit", "abcdef1"), Repo("g/web") },
        });
        var (id, ended) = await RanAsync(f, admin, task);
        Assert.True(ended.GetProperty("run").GetProperty("status").GetString() == "done", ended.GetProperty("run").GetProperty("error").ToString());
        // A tag by its full name, a commit as it is, the task's own for the one that has none.
        Assert.Equal([("g/shop", "refs/tags/v1.2"), ("g/pay", "abcdef1"), ("g/web", "v1")], asked.Select(a => (a.GetProperty("project").GetString()!, a.GetProperty("from").GetString()!)));
        Assert.StartsWith("Since v1; 2 of 3 repositories since a tag or commit of their own: ", ended.GetProperty("summary").GetString(), StringComparison.Ordinal);
        Assert.Equal([tagged, tagged, null], ended.GetProperty("run").GetProperty("repos").EnumerateArray().Select(r => r.TryGetProperty("fromCommit", out var c) ? c.GetString() : null));
        var report = await admin.JsonAsync(await admin.GetAsync($"{Runs}/{id}/report"));
        Assert.Equal(["Since v1.2", "Since abcdef1", "Since v1"], report.GetProperty("repos").EnumerateArray().Select(r => r.GetProperty("range").GetString()));
        var people = report.GetProperty("people").EnumerateArray().ToList();
        Assert.Equal(3, people.Where(p => p.GetProperty("email").GetString() == "ana@example.com").Select(p => p.GetProperty("repo").GetString()).Distinct().Count());
        async Task<string> As(string format) => await (await admin.GetAsync($"{Runs}/{id}/export?format={format}")).Content.ReadAsStringAsync();
        Assert.Contains("| g/shop | Since v1.2 (`222222222222`) | v2.0 |", await As("md"), StringComparison.Ordinal);
        Assert.Contains("repository,\"g/shop\",\"Since v1.2\",\"v2.0\",", await As("csv"), StringComparison.Ordinal);
        Assert.Contains("\"fromCommit\": \"" + tagged, await As("json"), StringComparison.Ordinal);

        // With dates as the task's own, they are asked for only where a repository has no boundary.
        asked.Clear();
        var dated = await MadeAsync(admin, new { name = "Days", preset = "change-report", repos = new[] { Bounded("g/shop", "tag", "v1.2"), Repo("g/web") }, period = new { days = 7 } });
        await RanAsync(f, admin, dated);
        Assert.Equal([(true, false), (false, true)], asked.Select(a => (a.TryGetProperty("from", out _), a.TryGetProperty("since", out _))));
        // A branch is no boundary: it moves.
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync(Tasks, new { name = "x", preset = "change-report", repos = new[] { Bounded("g/shop", "branch", "main") } }));
    }

    [Fact]
    public async Task A_model_that_refuses_or_says_nothing_readable_leaves_the_facts_standing()
    {
        History();
        app.Model.Answers[ChangeAssessor.ChangesPrompt] = _ => "I would rather not.";
        app.Model.Answers[ChangeAssessor.AssessPrompt] = _ => """{"quality": [{"aspect": "tests", "score": 5, "why": "Trust me.", "commits": []}]}""";
        await using var f = NewApp();
        var admin = await AdminAsync(f);
        var (id, ended) = await RanAsync(f, admin, await MadeAsync(admin, new { name = "Quiet", preset = "change-report", repos = new[] { Repo("g/shop") } }));
        Assert.Equal("done", ended.GetProperty("run").GetProperty("status").GetString());
        var report = await admin.JsonAsync(await admin.GetAsync($"{Runs}/{id}/report"));
        Assert.Equal("The model's answer could not be read.", report.GetProperty("repos")[0].GetProperty("problem").GetString());
        var ana = Of(report, "ana@example.com");
        Assert.Equal(3, ana.GetProperty("commits").GetInt32());
        Assert.Contains("named no commits", ana.GetProperty("assessment").GetProperty("problem").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Control", "DAT-12")]
    public async Task What_is_asked_for_goes_with_what_changed_and_never_with_the_judgement_of_a_person()
    {
        History();
        await using var f = NewApp();
        var admin = await AdminAsync(f);
        var (id, ended) = await RanAsync(f, admin, await MadeAsync(admin, new { name = "For the board", preset = "change-report", prompt = "FORTHEBOARD: say what customers see.", repos = new[] { Repo("g/shop") } }));
        Assert.Equal("done", ended.GetProperty("run").GetProperty("status").GetString());
        var with = app.Model.Requests.Select(r => r.Body["messages"]!.AsArray()).Where(m => m[^1]!["content"]!.ToString().Contains("FORTHEBOARD", StringComparison.Ordinal)).Select(m => m[0]!["content"]!.ToString()).Distinct().ToList();
        Assert.Contains(ChangeAssessor.ChangesPrompt, with);
        Assert.DoesNotContain(ChangeAssessor.AssessPrompt, with);
        // Still only what a commit shows.
        Assert.Single((await admin.JsonAsync(await admin.GetAsync($"{Runs}/{id}/report"))).GetProperty("repos")[0].GetProperty("changes").EnumerateArray());
    }

    [Theory]
    [InlineData("""{"days": 7, "sinceRef": "v1"}""", "one way")]
    [InlineData("""{}""", "one way")]
    [InlineData("""{"days": 0}""", "1 to 366")]
    [InlineData("""{"from": "2026-10-01"}""", "both dates")]
    [InlineData("""{"from": "2026-10-02", "to": "2026-10-01"}""", "before its first")]
    [InlineData("""{"from": "2024-10-02", "to": "2026-10-01"}""", "at most")]
    [InlineData("""{"from": "2026-10-01", "to": "2026-10-02"}""", null)]
    [InlineData("""{"sinceRef": "--all"}""", "is not a branch")]
    [InlineData("""{"sinceRef": "v1.2"}""", null)]
    [InlineData("""{"days": 366}""", null)]
    public void A_period_is_said_in_one_way(string period, string? problem)
    {
        var said = CodeReviewTasks.PeriodProblem(ReviewPeriod.Read(period)!);
        if (problem is null)
        {
            Assert.Null(said);
        }
        else
        {
            Assert.Contains(problem, said, StringComparison.Ordinal);
        }
    }
}
