// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;

namespace Llm.Tests;

/// <summary>
/// What a code review task's repositories page suggests: repositories, branches, tags and commits, asked of core-intel as the
/// person, with what was typed checked first and the app's own repository rules held to.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class RepoSearchTests(AppFixture app)
{
    private const string Base = "/api/code/code-review";

    /// <summary>What core-intel was asked by this person, in order: the tool and its arguments.</summary>
    private List<(string Tool, JsonElement Args)> Asked(string email) =>
        [.. app.CoreIntel.McpCalls.Where(c => c.Method == "tools/call" && c.Email == email).Select(c => (c.Params!.Value.GetProperty("name").GetString()!, c.Params.Value.GetProperty("arguments")))];

    private async Task<(TestBrowser Browser, string Email, Guid Id)> PersonAsync(TestBrowser admin)
    {
        var name = "rs" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test", displayName = name }));
        return (await new TestBrowser(app.Factory).SignedInAsync(name, made.GetProperty("password").GetString()!), $"{name}@example.test", made.GetProperty("id").GetGuid());
    }

    private Task<TestBrowser> AdminAsync() => new TestBrowser(app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);

    private static Task<HttpResponseMessage> DenyAsync(TestBrowser admin, Guid person, string kind, string resource, string action) =>
        admin.PostAsync("/api/admin/access/rules", new { effect = "Deny", subjectKind = "Person", subjectId = person, resourceKind = kind, resource, action });

    [Fact]
    public async Task Repositories_are_searched_as_the_person_and_a_limit_is_kept_in_bounds()
    {
        var (me, email, _) = await PersonAsync(await AdminAsync());
        app.CoreIntel.Handlers["repo_search"] = _ => """
            {"repos": [{"project": "pay/api", "description": "Takes the money", "default_branch": "trunk", "indexed": false, "gitlab_id": 9}, {"project": "pay/web", "description": null, "default_branch": "main", "indexed": true},
                       {"project": "not a path", "default_branch": "main"}], "more": true}
            """;
        var found = await me.JsonAsync(await me.GetAsync($"{Base}/repo-search?q=%20pay%20&limit=5000"));
        Assert.Equal("""{"repos":[{"path":"pay/api","description":"Takes the money","defaultBranch":"trunk","indexed":false},{"path":"pay/web","description":null,"defaultBranch":"main","indexed":true}],"more":true}""",
            JsonSerializer.Serialize(found));
        foreach (var limit in new[] { "", "&limit=0", "&limit=-3", "&limit=1" })
        {
            await StatusAssert.Is(HttpStatusCode.OK, await me.GetAsync($"{Base}/repo-search?q=pay{limit}"));
        }
        Assert.All(Asked(email), c => Assert.Equal(("repo_search", "pay"), (c.Tool, c.Args.GetProperty("q").GetString())));
        Assert.Equal([50, 20, 1, 1, 1], Asked(email).Select(c => c.Args.GetProperty("limit").GetInt32()));
    }

    [Fact]
    public async Task Branches_tags_and_commits_are_asked_of_one_repository()
    {
        var (me, email, _) = await PersonAsync(await AdminAsync());
        var sha = new string('a', 40);
        app.CoreIntel.Handlers["repo_refs"] = args => args.GetProperty("kind").GetString() == "commit"
            ? $$"""{"refs": [{"name": "aaaaaaaa", "sha": "{{sha}}", "title": "Fix it", "at": "2026-12-01T10:00:00Z", "author": "Ana"}]}"""
            : $$"""{"refs": [{"name": "main", "sha": "{{sha}}", "title": "Fix it", "at": "2026-12-01T10:00:00Z", "default": true}, {"name": "odd#1", "sha": "{{sha}}"}], "more": true}""";
        var branches = await me.JsonAsync(await me.GetAsync($"{Base}/repo-refs?project=/pay/api/&kind=branch&q=ma&ref=ignored"));
        Assert.Equal($$"""{"refs":[{"name":"main","sha":"{{sha}}","title":"Fix it","at":"2026-12-01T10:00:00Z","isDefault":true}],"more":true}""", JsonSerializer.Serialize(branches));
        var commits = await me.JsonAsync(await me.GetAsync($"{Base}/repo-refs?project=pay/api&kind=commit&q=fix&ref=release/3&limit=7"));
        Assert.Equal($$"""{"refs":[{"name":"aaaaaaaa","sha":"{{sha}}","title":"Fix it","at":"2026-12-01T10:00:00Z","isDefault":false}],"more":false}""", JsonSerializer.Serialize(commits));
        Assert.Equal(["""{"project":"pay/api","kind":"branch","q":"ma","limit":20}""", """{"project":"pay/api","kind":"commit","q":"fix","limit":7,"ref":"release/3"}"""],
            Asked(email).Select(c => JsonSerializer.Serialize(c.Args)));
        // One they may not read answers as core-intel says it, for them alone.
        app.CoreIntel.Unreadable[$"{email}|pay/secret"] = true;
        await StatusAssert.Is(HttpStatusCode.BadRequest, await me.GetAsync($"{Base}/repo-refs?project=pay/secret&kind=tag"));
    }

    [Fact]
    public async Task What_is_no_repository_kind_ref_or_search_is_refused_before_core_intel_is_asked()
    {
        var (me, email, _) = await PersonAsync(await AdminAsync());
        foreach (var bad in new[]
        {
            "repo-refs?kind=branch", "repo-refs?project=api&kind=branch", "repo-refs?project=../etc/passwd%00&kind=branch", "repo-refs?project=github:acme/web&kind=branch", $"repo-refs?project=g/{new string('a', 500)}&kind=tag",
            "repo-refs?project=pay/api", "repo-refs?project=pay/api&kind=pipeline", "repo-refs?project=pay/api&kind=Branch", "repo-refs?project=pay/api&kind=commit&ref=--all", "repo-refs?project=pay/api&kind=commit&ref=a..b",
            "repo-refs?project=pay/api&kind=tag&q=a%0Ab", $"repo-search?q={new string('a', 201)}", "repo-search?q=https://oauth2:token@git.test/pay/api", "repo-search?q=a&limit=many",
        })
        {
            await StatusAssert.Is(HttpStatusCode.BadRequest, await me.GetAsync($"{Base}/{bad}"));
        }
        Assert.Empty(Asked(email));
    }

    [Fact]
    public async Task Only_who_may_run_reviews_is_answered_and_the_apps_repository_rules_hold()
    {
        var admin = await AdminAsync();
        app.CoreIntel.Handlers["repo_search"] = _ => """{"repos": [{"project": "pay/api", "default_branch": "main"}, {"project": "secret/vault", "default_branch": "main"}]}""";
        app.CoreIntel.Handlers["repo_refs"] = _ => """{"refs": []}""";
        var (me, email, id) = await PersonAsync(admin);
        await StatusAssert.Is(HttpStatusCode.Created, await DenyAsync(admin, id, "repo", "gitlab:secret/**", "code.read"));
        var found = await me.JsonAsync(await me.GetAsync($"{Base}/repo-search?q=a"));
        Assert.Equal(["pay/api"], found.GetProperty("repos").EnumerateArray().Select(r => r.GetProperty("path").GetString()));
        await StatusAssert.Is(HttpStatusCode.NotFound, await me.GetAsync($"{Base}/repo-refs?project=secret/vault&kind=branch"));
        await StatusAssert.Is(HttpStatusCode.OK, await me.GetAsync($"{Base}/repo-refs?project=pay/api&kind=branch"));
        Assert.DoesNotContain(Asked(email), c => c.Args.TryGetProperty("project", out var p) && p.GetString() == "secret/vault");

        await StatusAssert.Is(HttpStatusCode.Created, await DenyAsync(admin, id, "feature", "review.run", "use"));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await me.GetAsync($"{Base}/repo-search?q=a"));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await me.GetAsync($"{Base}/repo-refs?project=pay/api&kind=branch"));
        await StatusAssert.Is(HttpStatusCode.Unauthorized, await new TestBrowser(app.Factory).GetAsync($"{Base}/repo-search?q=a"));
    }

    [Fact]
    public async Task Without_core_intel_it_says_so_and_the_page_goes_on_by_hand()
    {
        await using var off = app.Factory.WithWebHostBuilder(b => b.UseSetting("CoreIntel:Url", ""));
        var admin = await new TestBrowser(off).SignedInAsync("admin", AppFixture.AdminPassword);
        foreach (var path in new[] { "repo-search?q=a", "repo-refs?project=pay/api&kind=branch" })
        {
            var res = await admin.GetAsync($"{Base}/{path}");
            await StatusAssert.Is(HttpStatusCode.ServiceUnavailable, res);
            Assert.Contains("is not set up here", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }
}
