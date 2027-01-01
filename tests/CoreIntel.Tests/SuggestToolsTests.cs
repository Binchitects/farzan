// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using CoreIntel.Access;
using CoreIntel.CodeHosts;
using CoreIntel.Configuration;
using CoreIntel.Indexing;
using CoreIntel.Server;
using CoreIntel.Store;
using CoreIntel.Util;

namespace CoreIntel.Tests;

/// <summary>
/// What a picker suggests as a person types: the repositories they may read, and one's branches, tags and commits, each
/// asked of a GitLab that only answers reads.
/// </summary>
[Collection("process-state")]
public sealed class SuggestToolsTests : IAsyncLifetime
{
    const long Eal = ReviewFixture.EalCore, Shim = ReviewFixture.DriverShim;
    readonly TestIndex _ix = new();
    readonly EnvScope _env = new(("CORE_INTEL_ACCESS_NOTICES", "0"), (ForeignHosts.GitHubApiEnv, "off"), (ForeignHosts.GiteaUrlEnv, null));
    readonly FakeGitLabMr _gitlab = ReviewFixture.Build();
    Tools _tools = null!;
    PersonAccess _access = null!;

    public Task InitializeAsync()
    {
        // GitLab lists both; only driver-shim is indexed.
        Choices.Record(_ix.Conn,
        [
            new Project(Eal, "root/eal-core", "main", _gitlab[Eal].Bare, Description: "Frames and their decoder"),
            new Project(Shim, "root/driver-shim", "main", _gitlab[Shim].Bare, Description: "The decoder's driver"),
        ], 1000);
        _ix.Repo(Shim, "root/driver-shim");
        var cfg = _ix.Config() with { GitLab = GitLabConfig.Create(_gitlab.Url, FakeGitLabMr.ServiceToken) };
        _tools = new Tools(cfg);
        _access = PersonAccess.For(_ix.DbPath, new Lazy<MemberDirectory>(() => new MemberDirectory(cfg.GitLab)));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _gitlab.AssertOnlyReads();
        _env.Dispose();
        _ix.Dispose();
        await _gitlab.DisposeAsync();
    }

    Identity Alpha => _access.Resolve("dev_alpha@core-intel.test", null);
    Identity Bob => _access.Resolve("bob@corp.example", null);

    /// <summary>A call as the server makes it: its arguments validated, then dispatched as the person.</summary>
    JsonNode Call(string tool, object args, Identity who)
    {
        var raw = System.Text.Json.JsonSerializer.SerializeToElement(args).EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        return _tools.Dispatch(tool, ToolRuntime.Validate(ToolCatalog.Specs.Single(s => s.Name == tool), raw), () => who)!;
    }

    string[] Found(Identity who, string? q) => [.. Call("repo_search", new { q }, who)["repos"]!.AsArray().Select(r => r!["project"]!.GetValue<string>())];

    JsonNode Refs(string kind, string? q = null, string? @ref = null, int limit = 20) => Call("repo_refs", new { project = "root/eal-core", kind, q, @ref, limit }, Alpha);
    static string[] Names(JsonNode answer, string field = "name") => [.. answer["refs"]!.AsArray().Select(r => r![field]!.GetValue<string>())];

    [Fact]
    public void A_person_finds_the_projects_they_may_read_indexed_or_not_and_learns_nothing_of_the_others()
    {
        var answer = Call("repo_search", new { q = "decoder" }, Alpha);
        var eal = Assert.Single(answer["repos"]!.AsArray())!;
        Assert.Equal(("root/eal-core", "Frames and their decoder", "main", false), (eal["project"]!.GetValue<string>(), eal["description"]!.GetValue<string>(), eal["default_branch"]!.GetValue<string>(), eal["indexed"]!.GetValue<bool>()));
        Assert.Empty(Found(Alpha, "driver-shim"));
        Assert.Equal("""{"repos":[]}""", Call("repo_search", new { q = "driver", limit = 1 }, Alpha).ToJsonString());
        Assert.Equal(["root/eal-core"], Found(Alpha, null));
        Assert.Empty(Found(_access.Resolve("gary@core-intel.test", null), "eal"));
        // Bob may read both: those of the index first when they answer alike, every word in the path or the description.
        Assert.Equal(["root/driver-shim", "root/eal-core"], Found(Bob, "decoder"));
        Assert.Equal(["root/eal-core"], Found(Bob, "ROOT frames"));
        Assert.Equal(["root/eal-core"], Found(Bob, "eal"));
        Assert.Empty(Found(Bob, "100%_"));
        var first = Call("repo_search", new { q = "root", limit = 1 }, Bob);
        Assert.Single(first["repos"]!.AsArray());
        Assert.True(first["more"]!.GetValue<bool>());
        // Nothing but their members was asked of GitLab.
        Assert.All(_gitlab.Requests, r => Assert.Matches("/members/all|/users", r.Path));
    }

    [Fact]
    public void Who_may_read_the_matches_outside_the_index_is_asked_of_only_so_many_and_gitlab_down_is_said_not_taken_for_none()
    {
        Choices.Record(_ix.Conn, [.. Enumerable.Range(1000, 400).Select(i => new Project(i, $"bulk/p{i}", "main", "x"))], 2000);
        var who = Alpha;
        _gitlab.Requests.Clear();
        Assert.Empty(Found(who, "bulk"));
        Assert.Equal(Tools.MostAccessChecks, _gitlab.Requests.Count(r => r.Path.Contains("/members/all", StringComparison.Ordinal)));
        _gitlab.Down = true;
        Assert.Throws<AclDenied>(() => Found(who, "eal"));
    }

    [Fact]
    public void An_address_is_no_search_and_never_reaches_the_audit()
    {
        foreach (var (tool, args) in new (string, object)[]
        {
            ("repo_search", new { q = "https://oauth2:glpat-secret@git.test/a/b" }), ("repo_refs", new { project = "root/eal-core", kind = "commit", q = "https://oauth2:glpat-secret@git.test/a/b" }),
            ("repo_search", new { q = new string('a', 201) }),
        })
            Assert.Throws<ToolError>(() => Call(tool, args, Alpha));
        Call("repo_search", new { q = "eal" }, Alpha);
        using var audit = Db.ConnectAudit(_ix.DbPath);
        var written = Assert.Single(Sql.Query(audit, "SELECT * FROM audit").ToList()).ToJson().ToJsonString();
        Assert.Contains("repo_search", written, StringComparison.Ordinal);
        Assert.Contains("dev_alpha", written, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Branches_come_newest_first_with_the_default_one_marked_whatever_order_gitlab_gives(bool older)
    {
        _gitlab.NoBranchSort = older;
        var all = Refs("branch");
        Assert.Equal(["hotfix", "frame-sum", "main"], Names(all));
        Assert.Equal([null, null, "true"], all["refs"]!.AsArray().Select(r => r!["default"]?.ToJsonString()));
        Assert.Equal(_gitlab[Eal].Sha("hotfix"), all["refs"]![0]!["sha"]!.GetValue<string>());
        Assert.Equal("A hotfix branch nobody indexed", all["refs"]![0]!["title"]!.GetValue<string>());
        Assert.Null(all["more"]);
        Assert.Equal(["frame-sum"], Names(Refs("branch", "SUM")));
        Assert.Empty(Names(Refs("branch", "^main")));
        // Few are asked for: the default branch is still one of them.
        var two = Refs("branch", limit: 2);
        Assert.Equal(["hotfix", "main"], Names(two));
        Assert.True(two["more"]!.GetValue<bool>());
    }

    [Fact]
    public void Tags_come_newest_first_and_those_no_review_takes_are_left_out()
    {
        _gitlab[Eal].Tag("v1.0", "main");
        _gitlab[Eal].Tag("v1.1", "hotfix");
        _gitlab[Eal].Tag("odd#1", "hotfix");
        Assert.Equal(["v1.1", "v1.0"], Names(Refs("tag")));
        Assert.Equal(["v1.0"], Names(Refs("tag", "1.0")));
        Assert.DoesNotContain("default", Refs("tag").ToJsonString().Replace("default_branch", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Commits_are_found_by_the_words_of_their_message_or_the_beginning_of_their_id()
    {
        Assert.Equal(["Add the decoder", "Initial commit"], Names(Refs("commit"), "title"));
        Assert.Equal(["Add SumFrame", "Add the decoder", "Initial commit"], Names(Refs("commit", @ref: "frame-sum"), "title").Skip(1));
        Assert.Equal(["Add the decoder"], Names(Refs("commit", "DECODER"), "title"));
        // On another branch: by its id, which is not of the branch listed.
        var hotfix = _gitlab[Eal].Sha("hotfix")!;
        var byId = Assert.Single(Refs("commit", hotfix[..6])["refs"]!.AsArray())!;
        Assert.Equal((hotfix, hotfix[..8]), (byId["sha"]!.GetValue<string>(), byId["name"]!.GetValue<string>()));
        Assert.NotNull(byId["at"]);
        // No names and no addresses: who wrote what is commit_log's to say.
        Assert.DoesNotContain("dev_alpha", Refs("commit").ToJsonString(), StringComparison.Ordinal);
        // A branch whose name reads as an id is not one.
        _gitlab[Eal].Commit("beef", new() { ["b.txt"] = "b" }, "On beef");
        Assert.Empty(Names(Refs("commit", "beef")));
        Assert.Throws<ToolError>(() => Refs("commit", @ref: "--all"));
        Assert.Throws<NotFoundError>(() => Refs("commit", @ref: "no-such"));
        Assert.Throws<ToolError>(() => Refs("pipeline"));
    }

    [Fact]
    public void An_old_commit_is_found_by_gitlabs_own_search_and_with_it_off_the_recent_ones_still_are()
    {
        _gitlab[Eal].History("long", 120, i => i == 3 ? "Retry the upload" : $"Step {i}");
        Assert.Equal(["Retry the upload"], Names(Refs("commit", "retry", "long"), "title"));
        Assert.True(Refs("commit", @ref: "long")["more"]!.GetValue<bool>());
        _gitlab.NoSearch = true;
        Assert.Empty(Names(Refs("commit", "retry", "long"), "title"));
        Assert.Equal(["Step 119"], Names(Refs("commit", "step 119", "long"), "title"));
    }

    [Fact]
    public void In_a_scope_only_its_projects_and_its_refs_are_suggested()
    {
        var scoped = Bob with { InScope = (id, r) => id == Eal && r is null or "hotfix", Scope = "s", MayRead = id => id == Eal };
        Assert.Equal(["root/eal-core"], [.. Call("repo_search", new { q = "root" }, scoped)["repos"]!.AsArray().Select(r => r!["project"]!.GetValue<string>())]);
        Assert.Equal(["hotfix"], Names(Call("repo_refs", new { project = "root/eal-core", kind = "branch" }, scoped)));
        Assert.Throws<NotFoundError>(() => Call("repo_refs", new { project = "root/eal-core", kind = "commit" }, scoped));
        Assert.Equal("A hotfix branch nobody indexed", Names(Call("repo_refs", new { project = "root/eal-core", kind = "commit", @ref = "hotfix" }, scoped), "title")[0]);
        Assert.Throws<NotFoundError>(() => Call("repo_refs", new { project = "root/driver-shim", kind = "branch" }, scoped));
    }
}
