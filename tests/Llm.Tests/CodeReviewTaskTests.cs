// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Llm.Api.Code;
using Llm.Core.Code;
using Llm.Core.CoreIntel;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Code review tasks: what one may be (its repositories and their refs), its runs as whoever runs it,
/// each repository read at the commit its ref was when the run started, together or each by itself, the custom preset's
/// prompt, skills and packs, and who sees what.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class CodeReviewTaskTests(AppFixture app)
{
    private const string Tasks = "/api/code/code-review/tasks";
    private const string Runs = "/api/code/code-review/runs";

    /// <summary>A commit for each project and ref, as the fake core-intel resolves them.</summary>
    private static string Sha(string project, string? at) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{project}|{at}")))[..40];

    /// <summary>What core-intel was asked, in order: the tool, the project and the ref.</summary>
    private List<(string Tool, string Project, string? Ref, string? Email)> Asked(string project) =>
        [.. app.CoreIntel.McpCalls.Where(c => c.Method == "tools/call" && c.Params?.GetProperty("arguments").TryGetProperty("project", out var p) == true && p.GetString() == project)
            .Select(c => (c.Params!.Value.GetProperty("name").GetString()!, project,
                c.Params.Value.GetProperty("arguments").TryGetProperty("ref", out var r) ? r.GetString() : null, c.Email))];

    private void CoreIntel()
    {
        app.CoreIntel.Handlers["files_at"] = args =>
        {
            var at = args.TryGetProperty("ref", out var r) ? r.GetString() : null;
            var project = args.GetProperty("project").GetString()!;
            return JsonSerializer.Serialize(new
            {
                project, @ref = at ?? "main", sha = at is { Length: 40 } ? at : Sha(project, at), total = 1, more = 0,
                files = new[] { new { path = "src/Program.cs", size = 900, language = "csharp" }, new { path = "tests/ProgramTests.cs", size = 900, language = "csharp" } },
            });
        };
        app.CoreIntel.Handlers["file_at"] = _ => """{"start_line": 1, "end_line": 2, "total_lines": 2, "content": "class Program {\n  void Retry() { } // no limit\n}"}""";
        app.CoreIntel.Handlers["grep_at"] = _ => """{"matches": [], "more": false}""";
        app.CoreIntel.Handlers["sbom"] = _ => """{"bomFormat": "CycloneDX", "components": []}""";
        app.CoreIntel.Handlers["scan_at"] = _ => """{"tools": [], "findings": [], "history": false, "more": 0}""";
        app.CoreIntel.Handlers["deps_check"] = args => $$"""
            {"dependencies": 2, "sha": "{{args.GetProperty("ref").GetString()}}", "advisories": [{"pack": "advisories", "as_of": "2026-12-30"}],
             "findings": [{"ecosystem": "NuGet", "package": "Newtonsoft.Json", "version": "12.0.3", "direct": true, "file": "packages.lock.json", "line": 7, "advisory": "GHSA-5crp-9r3c-p9vr",
                           "aliases": [], "severity": "high", "cwes": ["CWE-755"], "exploited": false, "summary": "=Improper | handling", "upgrade_to": "13.0.1", "url": "https://github.com/advisories/x"}]}
            """;
        app.CoreIntel.Handlers["docs_search"] = args => $$"""{"result": [{"title": "Retries", "doc_path": "{{args.GetProperty("lang").GetString()}}/retries.md", "url": "https://docs.test/retries"}]}""";
        app.CoreIntel.Handlers["docs_get"] = _ => """{"result": {"title": "Retries", "text": "Give up after a few tries, each later than the one before."}}""";
    }

    private async Task<(TestBrowser Browser, string Name, Guid Id)> PersonAsync(TestBrowser admin, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? f = null)
    {
        var name = "ct" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test", displayName = name }));
        var browser = await new TestBrowser(f ?? app.Factory).SignedInAsync(name, made.GetProperty("password").GetString()!);
        await using var scope = (f ?? app.Factory).Services.CreateAsyncScope();
        return (browser, name, await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.Where(u => u.UserName == name).Select(u => u.Id).SingleAsync());
    }

    private Task<TestBrowser> AdminAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? f = null) => new TestBrowser(f ?? app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);

    private static Task<HttpResponseMessage> PutAsync(TestBrowser b, Guid id, object body) => b.Http.PutAsJsonAsync(new Uri($"{Tasks}/{id}", UriKind.Relative), body);

    private static async Task<Guid> MadeAsync(TestBrowser b, object body)
    {
        var res = await b.PostAsync(Tasks, body);
        await StatusAssert.Is(HttpStatusCode.Created, res);
        return (await b.JsonAsync(res)).GetProperty("id").GetGuid();
    }

    /// <summary>The task run now, and the run once it ended.</summary>
    private async Task<JsonElement> RanAsync(TestBrowser b, Guid task, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? f = null)
    {
        var res = await b.PostAsync($"{Tasks}/{task}/run", new { });
        await StatusAssert.Is(HttpStatusCode.Accepted, res);
        return await EndedAsync(b, (await b.JsonAsync(res)).GetProperty("id").GetGuid(), f);
    }

    private async Task<JsonElement> EndedAsync(TestBrowser b, Guid run, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? f = null)
    {
        await (f ?? app.Factory).Services.GetRequiredService<CodeReviewRuns>().Finished(run).WaitAsync(TimeSpan.FromSeconds(60));
        var ended = await b.JsonAsync(await b.GetAsync($"{Runs}/{run}"));
        Assert.Contains(ended.GetProperty("run").GetProperty("status").GetString(), new[] { "done", "failed" });
        return ended;
    }

    private static object Repo(string project, string? kind = null, string? at = null, string host = "gitlab") => new { host, project, refKind = kind, @ref = at };

    [Fact]
    [Trait("Control", "VUL-01")]
    public async Task A_security_task_reads_each_repository_at_the_commit_its_ref_was_and_looks_across_them_together()
    {
        CoreIntel();
        var admin = await AdminAsync();
        var (me, name, _) = await PersonAsync(admin);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (shop, pay, web) = ($"g/shop-{tag}", $"g/pay-{tag}", $"g/web-{tag}");
        var task = await MadeAsync(me, new
        {
            name = "Payments", preset = "security", mode = "together", defaultRef = "develop",
            repos = new[] { Repo(shop, "branch", "release/3"), Repo(pay, "tag", "v1.2"), Repo(web) },
        });

        var ended = await RanAsync(me, task);
        var run = ended.GetProperty("run");
        Assert.True(run.GetProperty("status").GetString() == "done", run.GetProperty("error").ToString());
        // A branch and a tag by their full names, the default ref where none was named; then every read at that commit.
        foreach (var (project, at) in new[] { (shop, "refs/heads/release/3"), (pay, "refs/tags/v1.2"), (web, "develop") })
        {
            var asked = Asked(project);
            Assert.Equal(("files_at", project, at, $"{name}@example.test"), asked[0]);
            Assert.True(asked.Count > 5);
            Assert.All(asked.Skip(1), a => Assert.Equal(Sha(project, at), a.Ref));
        }
        Assert.Equal([Sha(shop, "refs/heads/release/3"), Sha(pay, "refs/tags/v1.2"), Sha(web, "develop")], run.GetProperty("repos").EnumerateArray().Select(r => r.GetProperty("commit").GetString()));
        // A scan for each keeps the ref as the person named it (the next review is compared with it), in one batch that looked across.
        Assert.Equal([(shop, "release/3"), (pay, "v1.2"), (web, "develop")], ended.GetProperty("scans").EnumerateArray().Select(s => (s.GetProperty("project").GetString()!, s.GetProperty("ref").GetString()!)));
        Assert.Contains(app.Model.Requests, r => r.Body["messages"]![0]!["content"]!.GetValue<string>() == SecurityCross.Prompt && r.Body["messages"]![1]!["content"]!.GetValue<string>().Contains(shop, StringComparison.Ordinal));
        Assert.False(string.IsNullOrWhiteSpace(ended.GetProperty("summary").GetString()));
        Assert.True(run.GetProperty("promptTokens").GetInt32() > 0);

        // The tasks table: the last run and what is still open.
        var listed = (await me.JsonAsync(await me.GetAsync(Tasks))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == task);
        Assert.Equal(("done", 3), (listed.GetProperty("lastRun").GetProperty("status").GetString(), listed.GetProperty("lastRun").GetProperty("open").GetProperty("high").GetInt32()));
        Assert.Equal("v1.2", listed.GetProperty("repos")[1].GetProperty("ref").GetString());
        // A commit is never kept on the task: the next run finds its own.
        Assert.False(listed.GetProperty("repos")[0].TryGetProperty("commit", out var kept) && kept.ValueKind == JsonValueKind.String);

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.AuditEvents.AnyAsync(e => e.Action == "code-review.task.create" && e.Actor == name));
        Assert.True(await db.AuditEvents.AnyAsync(e => e.Action == "code-review.start" && e.Actor == name && e.Detail!.Contains(shop + "@release/3")));
    }

    [Fact]
    public async Task Separate_writes_one_report_of_them_all_without_a_look_across()
    {
        CoreIntel();
        var (me, _, _) = await PersonAsync(await AdminAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        var task = await MadeAsync(me, new { name = "Each", mode = "separate", repos = new[] { Repo($"g/a-{tag}"), Repo($"g/b-{tag}") } });
        var ended = await RanAsync(me, task);
        Assert.Equal("done", ended.GetProperty("run").GetProperty("status").GetString());
        var asked = app.Model.Requests.Where(r => r.Body["messages"]!.AsArray().Count > 1 && r.Body["messages"]![1]!["content"]!.ToString().Contains($"# g/a-{tag}", StringComparison.Ordinal)).ToList();
        Assert.Equal(SecurityCross.CombinedPrompt, Assert.Single(asked).Body["messages"]![0]!["content"]!.GetValue<string>());
        Assert.DoesNotContain("## Paths across repositories", SecurityCross.CombinedPrompt, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(ended.GetProperty("summary").GetString()));
        // No ref named anywhere: the default branch, said by its name on the run.
        Assert.Equal(("branch", "main"), (ended.GetProperty("run").GetProperty("repos")[0].GetProperty("refKind").GetString(), ended.GetProperty("run").GetProperty("repos")[0].GetProperty("ref").GetString()));
    }

    [Fact]
    public async Task One_repository_that_cannot_be_read_is_said_and_the_others_are_reviewed()
    {
        CoreIntel();
        var (me, _, _) = await PersonAsync(await AdminAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        app.CoreIntel.Unreadable[$"g/gone-{tag}"] = true;
        var task = await MadeAsync(me, new { name = "Some", repos = new[] { Repo($"g/there-{tag}"), Repo($"g/gone-{tag}") } });
        var ended = await RanAsync(me, task);
        Assert.Equal("done", ended.GetProperty("run").GetProperty("status").GetString());
        Assert.Contains($"g/gone-{tag} (No project by that path is visible to you)", ended.GetProperty("run").GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Single(ended.GetProperty("scans").EnumerateArray());
        // One repository's report is its own summary.
        Assert.StartsWith("2 package(s) checked", ended.GetProperty("summary").GetString(), StringComparison.Ordinal);

        // None readable: the run failed, with why.
        var none = await MadeAsync(me, new { name = "None", repos = new[] { Repo($"g/gone-{tag}") } });
        var failed = (await RanAsync(me, none)).GetProperty("run");
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Contains("No project by that path is visible to you", failed.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_custom_task_gives_the_model_its_prompt_skills_packs_and_scope()
    {
        CoreIntel();
        var admin = await AdminAsync();
        var (me, _, mine) = await PersonAsync(admin);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var skill = (await me.JsonAsync(await me.PostAsync("/api/skills", new { name = "r" + tag, title = "Resilience", instructions = "Judge every retry by its limit." }))).GetProperty("id").GetGuid();
        var (pack, scopeId) = ("resilience-" + tag, Guid.NewGuid());
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.CoreIntelSources.Add(new CoreIntelSource { Kind = SourceKinds.Pack, Ref = pack, Name = pack });
            db.Scopes.Add(new Scope { Id = scopeId, Key = "sc-" + tag, Name = "Product" });
            db.ScopeMembers.Add(new ScopeMember { ScopeId = scopeId, Kind = ScopeMember.Person, PrincipalId = mine, Role = ScopeMember.Read });
            await db.SaveChangesAsync();
        }
        object Body(string mode) => new
        {
            name = "Retries", preset = "custom", mode, prompt = $"Find retries without a limit ({tag}).", skillIds = new[] { skill }, packIds = new[] { pack }, scopeId, skillMode = "fixed", repos = new[] { Repo($"g/a-{tag}", "branch", "main"), Repo($"g/b-{tag}") },
        };
        var task = await MadeAsync(me, Body("together"));
        var ended = await RanAsync(me, task);
        Assert.True(ended.GetProperty("run").GetProperty("status").GetString() == "done", ended.GetProperty("run").GetProperty("error").ToString());

        List<string> Questions() => [.. app.Model.Requests.Select(r => r.Body["messages"]!.AsArray()[^1]!["content"]!.ToString()).Where(q => q.Contains($"without a limit ({tag})", StringComparison.Ordinal))];
        var asked = Questions();
        Assert.Equal(3, asked.Count);
        Assert.All(asked, q => Assert.Contains("Judge every retry by its limit.", q, StringComparison.Ordinal));
        Assert.Contains("Give up after a few tries", asked[0], StringComparison.Ordinal);
        Assert.Contains("    2   void Retry() { } // no limit", asked[0], StringComparison.Ordinal);
        Assert.DoesNotContain("ProgramTests.cs", asked[0], StringComparison.Ordinal);
        Assert.Contains("across them", asked[2], StringComparison.Ordinal);
        // In the scope: its session is locked to it, and the branch goes by its name, which the scope is checked against.
        Assert.Contains(app.CoreIntel.McpScopes, s => s.Method == "tools/call" && s.Scope == scopeId.ToString());
        Assert.Equal("main", Asked($"g/a-{tag}")[0].Ref);
        // Each one's report is under the combined one, with how much of it was read.
        Assert.Contains($"## g/a-{tag}@main", ended.GetProperty("summary").GetString(), StringComparison.Ordinal);
        Assert.Contains("1 of 1 code files read at", ended.GetProperty("summary").GetString(), StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.BadRequest, await me.GetAsync($"{Runs}/{ended.GetProperty("run").GetProperty("id").GetGuid()}/export?format=csv"));

        await StatusAssert.Is(HttpStatusCode.OK, await PutAsync(me, task, Body("separate")));
        await RanAsync(me, task);
        Assert.Contains("nobody looked", Questions()[^1], StringComparison.Ordinal);

        // The scope taken from them, a run stops: it never goes on without it.
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().ScopeMembers.Where(m => m.ScopeId == scopeId).ExecuteDeleteAsync();
        }
        var refused = (await RanAsync(me, task)).GetProperty("run");
        Assert.Equal(("failed", "Its scope is not there any more, or not one you may use."), (refused.GetProperty("status").GetString(), refused.GetProperty("error").GetString()));
        Assert.Equal(6, Questions().Count);
    }

    private static async Task<Guid> SkillAsync(TestBrowser b, string name, string description, string instructions, bool autoUse = true)
    {
        var res = await b.PostAsync("/api/skills", new { name, title = name.ToUpperInvariant(), description, instructions, autoUse });
        await StatusAssert.Is(HttpStatusCode.Created, res);
        return (await b.JsonAsync(res)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task The_model_chooses_skills_for_each_repository_from_all_the_person_may_use_and_reads_only_those()
    {
        CoreIntel();
        await using var f = app.Create(app.ConnectionStringFor("skills_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway());
        var (me, _, _) = await PersonAsync(await AdminAsync(f), f);
        var pinned = await SkillAsync(me, "house-rules", "The rules of the house", "HOUSE: every method has a comment.");
        await SkillAsync(me, "retries", "Judging retries and time limits", "RETRIES: look for the limit of each.");
        await SkillAsync(me, "by-hand", "Only by its name", "BYHAND", autoUse: false);
        await SkillAsync(me, "needs", "Takes a parameter", "NEEDS {{file}}");
        for (var i = 0; i < 60; i++)
        {
            await SkillAsync(me, $"filler-{i}", $"For subject number {i}", $"FILLER{i}");
        }
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (a, b) = ($"g/a-{tag}", $"g/b-{tag}");
        var chosen = new List<string>();
        app.Model.Answers[ReviewSkills.ChoosePrompt] = q =>
        {
            chosen.Add(q);
            // In a fence, as models write it; a name twice, one nobody has, and one that was not offered.
            return q.Contains(a, StringComparison.Ordinal) ? """
                ```json
                {"skills": [{"name": "/Retries", "why": "It asks for\nretries."}, {"name": "made-up", "why": "?"}, {"name": "needs"}, {"name": "retries"}]}
                ```
                """ : "I would take retries.";
        };
        try
        {
            var task = await MadeAsync(me, new { name = "Smart", preset = "custom", prompt = $"Find retries without a limit ({tag}).", skillIds = new[] { pinned }, repos = new[] { Repo(a), Repo(b) } });
            var ended = await RanAsync(me, task, f);
            Assert.True(ended.GetProperty("run").GetProperty("status").GetString() == "done", ended.GetProperty("run").GetProperty("error").ToString());

            // Each repository once, with what is asked, what it is, and every skill that may be chosen by name alone: no cap, no text of any.
            Assert.Equal(2, chosen.Count);
            Assert.All(chosen, q => Assert.Contains($"without a limit ({tag})", q, StringComparison.Ordinal));
            Assert.Contains("csharp (2)", chosen[0], StringComparison.Ordinal);
            Assert.Contains("- retries: Judging retries and time limits", chosen[0], StringComparison.Ordinal);
            Assert.Contains("- filler-59:", chosen[0], StringComparison.Ordinal);
            Assert.All(new[] { "by-hand", "- needs", "house-rules", "RETRIES:", "FILLER1" }, no => Assert.DoesNotContain(no, chosen[0], StringComparison.Ordinal));

            // The review of the first has the pinned one and the chosen one in full; the second's the pinned one alone.
            List<string> Questions(string project) => [.. app.Model.Requests.Where(r => r.Body["messages"]![0]!["content"]!.ToString() != ReviewSkills.ChoosePrompt).Select(r => r.Body["messages"]!.AsArray()[^1]!["content"]!.ToString())
                .Where(q => q.Contains($"The repository is {project}", StringComparison.Ordinal))];
            Assert.Contains("HOUSE:", Assert.Single(Questions(a)), StringComparison.Ordinal);
            Assert.Contains("RETRIES:", Questions(a)[0], StringComparison.Ordinal);
            Assert.DoesNotContain("FILLER", Questions(a)[0], StringComparison.Ordinal);
            Assert.Contains("HOUSE:", Assert.Single(Questions(b)), StringComparison.Ordinal);
            Assert.DoesNotContain("RETRIES:", Questions(b)[0], StringComparison.Ordinal);

            // Kept on the run: what was offered, what was chosen for which and why, and that one answer could not be read.
            var skills = ended.GetProperty("skills");
            Assert.True(skills.GetProperty("offered").GetInt32() >= 61);
            Assert.Equal([("house-rules", true, null, null), ("retries", false, a, "It asks for retries.")], skills.GetProperty("used").EnumerateArray().Select(s =>
                (s.GetProperty("name").GetString()!, s.GetProperty("pinned").GetBoolean(), s.TryGetProperty("repo", out var r) ? r.GetString() : null, s.TryGetProperty("why", out var w) ? w.GetString() : null)));
            Assert.Contains($"{b}: the model's choice of skills could not be read", Assert.Single(skills.GetProperty("notes").EnumerateArray()).GetString(), StringComparison.Ordinal);

            // Its cost is the run's, in the ledger too.
            await f.Services.GetRequiredService<Llm.Api.Gateway.ModelGateway>().FlushAsync(CancellationToken.None);
            await using var scope = f.Services.CreateAsyncScope();
            var id = ended.GetProperty("run").GetProperty("id").GetGuid().ToString();
            var booked = await scope.ServiceProvider.GetRequiredService<AppDbContext>().GatewayRequests.AsNoTracking().Where(r => r.SourceRef == id).ToListAsync();
            Assert.Equal(ended.GetProperty("run").GetProperty("promptTokens").GetInt32(), booked.Sum(r => r.PromptTokens));

            // Fixed: those named and no question; what the page shows says which the model may choose.
            chosen.Clear();
            await StatusAssert.Is(HttpStatusCode.OK, await PutAsync(me, task, new { name = "Smart", preset = "custom", prompt = "Look", skillMode = "fixed", skillIds = new[] { pinned }, repos = new[] { Repo(a) } }));
            Assert.Equal(0, (await RanAsync(me, task, f)).GetProperty("skills").GetProperty("offered").GetInt32());
            Assert.Empty(chosen);
            var listed = (await me.JsonAsync(await me.GetAsync("/api/code/code-review/skills"))).EnumerateArray().ToDictionary(s => s.GetProperty("name").GetString()!);
            Assert.Equal((true, false, false), (listed["retries"].GetProperty("auto").GetBoolean(), listed["by-hand"].GetProperty("auto").GetBoolean(), listed["needs"].GetProperty("auto").GetBoolean()));
            Assert.Contains("needs file", listed["needs"].GetProperty("problem").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            app.Model.Answers.TryRemove(ReviewSkills.ChoosePrompt, out _);
        }
    }

    [Fact]
    public async Task As_many_skills_as_wanted_may_be_named_and_what_a_question_has_no_room_for_is_said()
    {
        CoreIntel();
        var (me, _, _) = await PersonAsync(await AdminAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        var ids = new List<Guid>();
        for (var i = 0; i < 9; i++)
        {
            ids.Add(await SkillAsync(me, $"s{i}-{tag}", "One of many", $"S{i}:{new string('x', i < 3 ? 15_000 : 100)}"));
        }
        var task = await MadeAsync(me, new { name = "Many", preset = "custom", prompt = $"Look ({tag})", skillMode = "fixed", skillIds = ids, repos = new[] { Repo($"g/m-{tag}") } });
        var ended = await RanAsync(me, task);
        Assert.Equal("done", ended.GetProperty("run").GetProperty("status").GetString());
        var asked = app.Model.Requests.Select(r => r.Body["messages"]!.AsArray()[^1]!["content"]!.ToString()).Single(q => q.Contains($"The repository is g/m-{tag}", StringComparison.Ordinal));
        Assert.All(Enumerable.Range(0, 9), i => Assert.Equal(i != 2, asked.Contains($"S{i}:", StringComparison.Ordinal)));
        Assert.Contains($"no room for s2-{tag}.", ended.GetProperty("skills").GetProperty("notes")[0].GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_prompt_and_skills_of_a_security_task_go_with_what_it_looks_at_and_not_with_the_pass_that_refutes()
    {
        CoreIntel();
        app.CoreIntel.Handlers["grep_at"] = _ => """{"matches": [{"path": "src/Program.cs", "line": 2, "text": "Run(sql); // [vuln]"}], "more": false}""";
        app.CoreIntel.Handlers["file_at"] = _ => """{"start_line": 1, "end_line": 3, "total_lines": 3, "content": "class Program {\n  Run(sql); // [vuln]\n}"}""";
        app.CoreIntel.Handlers["docs_lookup"] = _ => """{"result": [{"name": "CWE-89", "signature": "CWE-89: SQL Injection (Base)", "doc_path": "cwe/CWE-89.md", "url": "https://cwe.test/89"}]}""";
        var (me, _, _) = await PersonAsync(await AdminAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        var skill = await SkillAsync(me, "sec-" + tag, "Tenants", $"TENANTS {tag}: one never reads another's rows.");
        var task = await MadeAsync(me, new { name = "Strict", prompt = $"Mind the tenants ({tag}).", skillMode = "fixed", skillIds = new[] { skill }, repos = new[] { Repo($"g/s1-{tag}"), Repo($"g/s2-{tag}") } });
        var ended = await RanAsync(me, task);
        Assert.True(ended.GetProperty("run").GetProperty("status").GetString() == "done", ended.GetProperty("run").GetProperty("error").ToString());
        Assert.Equal($"Mind the tenants ({tag}).", ended.GetProperty("prompt").GetString());
        var with = app.Model.Requests.Select(r => r.Body["messages"]!.AsArray()).Where(m => m[^1]!["content"]!.ToString().Contains($"Mind the tenants ({tag})", StringComparison.Ordinal)).ToList();
        Assert.All(with, m => Assert.Contains($"TENANTS {tag}", m[^1]!["content"]!.ToString(), StringComparison.Ordinal));
        Assert.Equal(new[] { SecurityCross.Prompt, SecurityReview.AnalyzePrompt }.Order(StringComparer.Ordinal), with.Select(m => m[0]!["content"]!.ToString()).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_security_review_from_before_the_tasks_is_read_by_its_person_and_deleted_by_an_admin_alone()
    {
        var admin = await AdminAsync();
        var (me, _, _) = await PersonAsync(admin);
        var person = (await me.JsonAsync(await me.GetAsync("/api/auth/me"))).GetProperty("id").GetGuid();
        var (batch, old) = (new SecurityBatch { UserId = person, Status = SecurityBatch.Done }, Guid.NewGuid());
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.SecurityBatches.Add(batch);
            db.SecurityScans.Add(new SecurityScan { UserId = person, Project = "g/old", Status = SecurityScan.Done, BatchId = batch.Id, Findings = [new SecurityFinding { Path = "a.cs", Line = 1, Cwe = "CWE-89", Severity = "high", Title = "SQL" }] });
            db.CodeReviewRuns.Add(new CodeReviewRun { Id = old, UserId = person, Status = CodeReviewRun.Done, Trigger = CodeReviewRun.Earlier, Summary = "One.", BatchId = batch.Id, Repos = ReviewRepo.Write([new(ReviewRepo.GitLab, "g/old", Commit: "abc")]) });
            await db.SaveChangesAsync();
        }
        Assert.Equal(1, (await me.JsonAsync(await me.GetAsync($"{Runs}/loose"))).GetProperty("earlier").GetInt32());
        Assert.Equal(old, Assert.Single((await me.JsonAsync(await me.GetAsync($"{Runs}?from=earlier"))).EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Empty((await me.JsonAsync(await me.GetAsync($"{Runs}?from=earlier&skip=1"))).EnumerateArray());
        Assert.Equal("SQL", (await me.JsonAsync(await me.GetAsync($"{Runs}/{old}"))).GetProperty("findings")[0].GetProperty("title").GetString());
        await StatusAssert.Is(HttpStatusCode.OK, await me.GetAsync($"{Runs}/{old}/export?format=md"));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await me.GetAsync($"{Runs}?from=somewhere"));

        await StatusAssert.Is(HttpStatusCode.Forbidden, await me.Http.DeleteAsync(new Uri($"{Runs}/{old}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"{Runs}/{old}", UriKind.Relative)));
        await using var after = app.Factory.Services.CreateAsyncScope();
        Assert.False(await after.ServiceProvider.GetRequiredService<AppDbContext>().SecurityScans.AnyAsync(s => s.BatchId == batch.Id));
    }

    [Fact]
    public async Task What_a_task_may_be_is_checked_on_the_server()
    {
        CoreIntel();
        var (me, _, _) = await PersonAsync(await AdminAsync());
        object[] one = [Repo("g/app")];
        async Task Refused(HttpStatusCode status, string words, object body)
        {
            var res = await me.PostAsync(Tasks, body);
            await StatusAssert.Is(status, res);
            Assert.Contains(words, (await me.JsonAsync(res)).GetProperty("error").GetString(), StringComparison.Ordinal);
        }
        await Refused(HttpStatusCode.Forbidden, "for reviews admins", new { name = "x", preset = "change-report", repos = one });
        await Refused(HttpStatusCode.BadRequest, "Only a change report", new { name = "x", repos = one, period = new { days = 7 } });
        await Refused(HttpStatusCode.BadRequest, "The preset is", new { name = "x", preset = "other", repos = one });
        await Refused(HttpStatusCode.BadRequest, "1 to 20", new { name = "x", repos = Array.Empty<object>() });
        await Refused(HttpStatusCode.BadRequest, "1 to 20", new { name = "x", repos = Enumerable.Range(0, 21).Select(i => Repo($"g/r{i}")) });
        await Refused(HttpStatusCode.BadRequest, "Say what to look for", new { name = "x", preset = "custom", repos = one });
        await Refused(HttpStatusCode.BadRequest, "Only the custom preset", new { name = "x", packIds = new[] { "p" }, repos = one });
        await Refused(HttpStatusCode.BadRequest, "auto", new { name = "x", skillMode = "some", repos = one });
        await Refused(HttpStatusCode.BadRequest, "in 8000 characters", new { name = "x", prompt = new string('p', 8_001), repos = one });
        await Refused(HttpStatusCode.BadRequest, "skills", new { name = "x", preset = "custom", prompt = "p", skillIds = new[] { Guid.NewGuid() }, repos = one });
        await Refused(HttpStatusCode.BadRequest, "No pack named", new { name = "x", preset = "custom", prompt = "p", packIds = new[] { "nope" }, repos = one });
        await Refused(HttpStatusCode.BadRequest, "No such scope", new { name = "x", scopeId = Guid.NewGuid(), repos = one });
        await Refused(HttpStatusCode.BadRequest, "not one you may use", new { name = "x", model = "no-such-model", repos = one });
        await Refused(HttpStatusCode.BadRequest, "is not a branch, tag or commit", new { name = "x", repos = new[] { Repo("g/app", "branch", "--upload-pack=touch") } });
        await Refused(HttpStatusCode.BadRequest, "is not a branch, tag or commit", new { name = "x", defaultRef = "main..dev", repos = one });
        await Refused(HttpStatusCode.BadRequest, "is not a commit id", new { name = "x", repos = new[] { Repo("g/app", "commit", "main") } });
        foreach (var (host, project) in new[] { ("github", "octo/app"), ("gitea", "acme/app"), ("url", "https://git.example.com/a/b") })
        {
            await Refused(HttpStatusCode.BadRequest, "connected GitLab", new { name = "x", repos = new[] { Repo(project, host: host) } });
        }
        await Refused(HttpStatusCode.BadRequest, "is not a repository's path", new { name = "x", repos = new[] { Repo("https://git.example.com/a/b") } });
        await Refused(HttpStatusCode.BadRequest, "is not a repository's path", new { name = "x", repos = new[] { Repo("github:a/b") } });
        await Refused(HttpStatusCode.BadRequest, "Only a change report counts", new { name = "x", repos = new[] { new { host = "gitlab", project = "g/app", fromKind = "tag", from = "v1" } } });
        // The same repository twice is one.
        var task = await MadeAsync(me, new { name = "Twice", repos = new[] { Repo("g/app"), Repo("G/App"), Repo("g/app", "branch", "next") } });
        Assert.Equal(2, (await me.JsonAsync(await me.GetAsync($"{Tasks}/{task}"))).GetProperty("repos").GetArrayLength());
    }

    [Fact]
    public async Task A_shared_task_is_run_by_others_as_themselves_and_shows_nobody_anothers_findings()
    {
        CoreIntel();
        var admin = await AdminAsync();
        var (owner, _, _) = await PersonAsync(admin);
        var (other, otherName, _) = await PersonAsync(admin);
        var tag = Guid.NewGuid().ToString("N")[..6];
        object Body(bool shared) => new { name = "Team " + tag, repos = new[] { Repo($"g/team-{tag}") }, shared };
        var task = await MadeAsync(owner, Body(false));
        await StatusAssert.Is(HttpStatusCode.NotFound, await other.GetAsync($"{Tasks}/{task}"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await other.PostAsync($"{Tasks}/{task}/run", new { }));
        await StatusAssert.Is(HttpStatusCode.OK, await PutAsync(owner, task, Body(true)));
        var first = (await RanAsync(owner, task)).GetProperty("run").GetProperty("id").GetGuid();

        // Seen, without the owner's run; not theirs to change.
        var seen = (await other.JsonAsync(await other.GetAsync(Tasks))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == task);
        Assert.Equal((false, JsonValueKind.Null), (seen.GetProperty("mine").GetBoolean(), seen.GetProperty("lastRun").ValueKind));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await PutAsync(other, task, Body(true)));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await other.Http.DeleteAsync(new Uri($"{Tasks}/{task}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.NotFound, await other.GetAsync($"{Runs}/{first}"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await other.GetAsync($"{Runs}/{first}/export"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await other.Http.DeleteAsync(new Uri($"{Runs}/{first}", UriKind.Relative)));

        // Theirs reads as them, and is theirs alone.
        var second = (await RanAsync(other, task)).GetProperty("run").GetProperty("id").GetGuid();
        Assert.Equal($"{otherName}@example.test", Asked($"g/team-{tag}")[^1].Email);
        Assert.Equal([second], (await other.JsonAsync(await other.GetAsync($"{Runs}?task={task}"))).EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));
        // A reviews admin sees both, and may take the task away; the runs stay, as runs of none.
        Assert.Equal([second, first], (await admin.JsonAsync(await admin.GetAsync($"{Runs}?task={task}"))).EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await PutAsync(admin, task, Body(false)));
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"{Tasks}/{task}", UriKind.Relative)));
        Assert.Equal(JsonValueKind.Null, (await owner.JsonAsync(await owner.GetAsync($"{Runs}/{first}"))).GetProperty("run").GetProperty("taskId").ValueKind);
    }

    [Fact]
    public async Task Nothing_runs_by_itself_and_one_who_may_no_longer_run_reviews_reads_nothing()
    {
        CoreIntel();
        var (me, name, id) = await PersonAsync(await AdminAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        // A schedule of an old page's is not taken for one: there is no such thing on a task.
        var task = await MadeAsync(me, new { name = "By hand", repos = new[] { Repo($"g/n-{tag}") }, schedule = "* * * * *", enabled = true });
        Assert.False((await me.JsonAsync(await me.GetAsync($"{Tasks}/{task}"))).TryGetProperty("schedule", out _));
        var run = new CodeReviewRun { TaskId = task, UserId = id, Repos = ReviewRepo.Write([new(ReviewRepo.GitLab, $"g/n-{tag}")]) };
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Users.Where(u => u.UserName == name).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDisabled, true));
        db.CodeReviewRuns.Add(run);
        await db.SaveChangesAsync();
        var engine = app.Factory.Services.GetRequiredService<CodeReviewRuns>();
        await engine.StartWaitingAsync(CancellationToken.None);
        await engine.Finished(run.Id).WaitAsync(TimeSpan.FromSeconds(30));
        var ended = await db.CodeReviewRuns.AsNoTracking().SingleAsync(r => r.TaskId == task);
        Assert.Equal((CodeReviewRun.Failed, "Its person may no longer run reviews."), (ended.Status, ended.Error));
        Assert.Empty(Asked($"g/n-{tag}"));
    }

    [Fact]
    public async Task A_persons_runs_go_one_at_a_time_in_the_order_asked()
    {
        CoreIntel();
        var (me, _, _) = await PersonAsync(await AdminAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        var held = new TaskCompletionSource();
        var answer = app.CoreIntel.Handlers["files_at"];
        app.CoreIntel.Handlers["files_at"] = args =>
        {
            if (args.GetProperty("project").GetString() == $"g/one-{tag}")
            {
                held.Task.Wait(TimeSpan.FromSeconds(30));
            }
            return answer(args);
        };
        var one = await MadeAsync(me, new { name = "One", repos = new[] { Repo($"g/one-{tag}") } });
        var two = await MadeAsync(me, new { name = "Two", repos = new[] { Repo($"g/two-{tag}") } });
        async Task<Guid> StartAsync(Guid task) => (await me.JsonAsync(await me.PostAsync($"{Tasks}/{task}/run", new { }))).GetProperty("id").GetGuid();
        var first = await StartAsync(one);
        var second = await StartAsync(two);
        async Task<string?> StatusAsync(Guid run) => (await me.JsonAsync(await me.GetAsync($"{Runs}/{run}"))).GetProperty("run").GetProperty("status").GetString();
        Assert.Equal(("running", "queued"), (await StatusAsync(first), await StatusAsync(second)));
        // The same task twice at once is refused; a task with a run going on is not deleted, nor is that run.
        await StatusAssert.Is(HttpStatusCode.Conflict, await me.PostAsync($"{Tasks}/{two}/run", new { }));
        await StatusAssert.Is(HttpStatusCode.Conflict, await me.Http.DeleteAsync(new Uri($"{Tasks}/{one}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.Conflict, await me.Http.DeleteAsync(new Uri($"{Runs}/{first}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.Conflict, await me.GetAsync($"{Runs}/{first}/export"));
        var engine = app.Factory.Services.GetRequiredService<CodeReviewRuns>();
        var firstEnds = engine.Finished(first);
        held.SetResult();
        await firstEnds.WaitAsync(TimeSpan.FromSeconds(60));
        // The first's end started the second.
        await EndedAsync(me, second);
        Assert.Equal(("done", "done"), (await StatusAsync(first), await StatusAsync(second)));
    }

    [Fact]
    public async Task A_run_is_exported_as_markdown_csv_and_json_and_deleted_with_its_reviews()
    {
        CoreIntel();
        var (me, name, _) = await PersonAsync(await AdminAsync());
        var tag = Guid.NewGuid().ToString("N")[..6];
        var task = await MadeAsync(me, new { name = "Export | me", repos = new[] { Repo($"g/x-{tag}", "branch", "main") } });
        var ended = await RanAsync(me, task);
        var id = ended.GetProperty("run").GetProperty("id").GetGuid();
        var scan = ended.GetProperty("scans")[0].GetProperty("id").GetGuid();
        async Task<string> ExportAsync(string format, string type)
        {
            var res = await me.GetAsync($"{Runs}/{id}/export?format={format}");
            await StatusAssert.Is(HttpStatusCode.OK, res);
            Assert.Equal(type, res.Content.Headers.ContentType!.MediaType);
            return await res.Content.ReadAsStringAsync();
        }
        var md = await ExportAsync("md", "text/markdown");
        Assert.Contains($"| g/x-{tag} | main | {Sha($"g/x-{tag}", "refs/heads/main")} |", md, StringComparison.Ordinal);
        // A pipe in a finding's title does not break the table.
        Assert.Contains(@"=Improper \| handling", md, StringComparison.Ordinal);
        Assert.Contains("ArenaExport", md, StringComparison.Ordinal);
        var csv = await ExportAsync("csv", "text/csv");
        Assert.Contains("repository,ref,severity", csv, StringComparison.Ordinal);
        // Nor does one that starts as a formula run in a spreadsheet.
        Assert.Contains("\"'=Improper | handling\"", csv, StringComparison.Ordinal);
        var json = JsonDocument.Parse(await ExportAsync("json", "application/json")).RootElement;
        Assert.Equal((1, "Export | me"), (json.GetProperty("findings").GetArrayLength(), json.GetProperty("task").GetString()));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await me.GetAsync($"{Runs}/{id}/export?format=exe"));

        await StatusAssert.Is(HttpStatusCode.NoContent, await me.Http.DeleteAsync(new Uri($"{Runs}/{id}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.NotFound, await me.GetAsync($"{Runs}/{id}"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await me.GetAsync($"/api/code/code-review/{scan}"));
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(3, await db.AuditEvents.CountAsync(e => e.Action == "code-review.export" && e.Actor == name));
        Assert.True(await db.ExportMarks.AnyAsync(m => m.Person == name && m.Format == "md"));
    }

    [Fact]
    public void Files_go_to_the_model_in_as_few_questions_as_hold_them()
    {
        static (string, string) File(string path, int size) => (path, new string('x', size));
        Assert.Single(CustomReview.Parts([File("a.cs", 10_000), File("b.cs", 20_000)]));
        var parts = CustomReview.Parts([File("a.cs", 40_000), File("b.cs", 30_000), File("c.cs", 20_000)]);
        Assert.Equal(2, parts.Count);
        Assert.Contains("b.cs", parts[1], StringComparison.Ordinal);
        Assert.Contains("c.cs", parts[1], StringComparison.Ordinal);
        Assert.Empty(CustomReview.Parts([]));
    }
}
