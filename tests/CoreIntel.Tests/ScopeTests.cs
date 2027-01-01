// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using CoreIntel.Access;
using CoreIntel.Configuration;
using CoreIntel.Server;
using CoreIntel.Store;
using CoreIntel.Util;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;

namespace CoreIntel.Tests;

/// <summary>Every tool says how it keeps to a session's scope.</summary>
public sealed class ScopeDecisionTests
{
    [Fact]
    public void Every_tool_has_a_scope_decision_and_every_decision_a_tool()
    {
        var tools = ToolCatalog.Specs.Select(s => s.Name).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(tools, ToolCatalog.ScopeDecisions.Keys.Order(StringComparer.Ordinal).ToList());
        Assert.All(ToolCatalog.ScopeDecisions.Values, d => Assert.Contains(d, new[] { "rows", "project", "packs", "scope" }));
        Assert.Equal(ToolCatalog.ScopeTools.Order(StringComparer.Ordinal), ToolCatalog.ScopeDecisions.Where(d => d.Value == "scope").Select(d => d.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void In_a_scope_that_names_packs_the_documentation_tools_open_only_those()
    {
        using var ix = new TestIndex();
        var packs = Path.Combine(ix.Root, "packs");
        Directory.CreateDirectory(packs);
        CoreIntel.Packs.PackBuilder.BuildPack(new CoreIntel.Packs.Sources.IsoCatalog(), IsoPackTests.Root, Path.Combine(packs, "iso.kpack"), "1", FakeEmbedder.Embed, log: TextWriter.Null);
        var tools = new Tools(ix.Config(packs));
        try
        {
            Assert.NotEmpty(tools.DocsLookup("ISO 9001", null).AsArray());
            Tools.PackScope.Value = ["iso"];
            Assert.NotEmpty(tools.DocsLookup("ISO 9001", null).AsArray());
            Tools.PackScope.Value = ["win32"];
            Assert.Empty(tools.DocsLookup("ISO 9001", null).AsArray());
        }
        finally { Tools.PackScope.Value = null; }
    }

    [Theory]
    [InlineData("v3.3", "v3.3", true)]
    [InlineData("release/3.*", "release/3.5", true)]
    [InlineData("release/3.*", "release/4.0", false)]
    [InlineData("v3.?", "v3.5", true)]
    [InlineData("v3.3", "v3.30", false)]
    [InlineData("v3.3", "V3.3", false)]
    public void A_ref_is_inside_by_its_name_or_glob(string pattern, string name, bool inside) =>
        Assert.Equal(inside, ScopeRules.Glob(pattern, name));
}

/// <summary>
/// Core Intel in the platform with scopes: a session locked to one (the client's Core-Intel-Scope header, or scope_use) answers
/// only from its repositories at its refs; a scope the person may not use and one that does not exist answer alike.
/// </summary>
[Collection("process-state")]
public sealed class ScopeServerTests : IAsyncLifetime
{
    readonly FakePlatform _platform = new();
    readonly TestIndex _ix = new();
    readonly StringWriter _log = new();
    EnvScope _env = null!;
    WebApplication _app = null!;
    HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        _env = new EnvScope(("CORE_INTEL_KEY_CHECK_URL", _platform.KeyCheckUrl), ("CORE_INTEL_CHAT_CLIENT_TOKEN", FakePlatform.Credential),
            ("CORE_INTEL_APP", "off"), ("CORE_INTEL_ACCESS_NOTICES", "1"), ("CORE_INTEL_AUDIT_LOG", "1"), ("CORE_INTEL_INDEX_INTERVAL", "0"), ("CORE_INTEL_USERS_FILE", null));
        AuditLog.Writer = _log;
        ScopeSessions.Clear();
        // grp/alpha at main and v3.3, grp/beta at main: alice may read both in GitLab.
        var alphaMain = _ix.Repo(11, "grp/alpha");
        _ix.Symbol(alphaMain, _ix.File(alphaMain, "src/decode.c", "int DecodeFrame(int x) { return x; }\n"), "DecodeFrame");
        var alpha33 = _ix.Repo(11, "grp/alpha", "v3.3");
        _ix.Symbol(alpha33, _ix.File(alpha33, "src/decode.c", "int DecodeFrame(int x) { return 2 * x; }\n"), "DecodeFrame");
        var beta = _ix.Repo(13, "grp/beta");
        _ix.Symbol(beta, _ix.File(beta, "src/frame.c", "int DecodeFrame(void);\n"), "DecodeFrame");
        _platform.Members[13] = [(5, "alice", "Alice", 30)];
        _platform.Scopes["v3.3"] = (["alice@corp.example"], [("grp/alpha", ["v3.3"])], []);
        _platform.Scopes["product"] = (["alice@corp.example"], [("grp/alpha", []), ("grp/beta", [])], []);
        _platform.Scopes["secret"] = (["bob@corp.example"], [("grp/beta", [])], []);
        // grp/hidden: only bob may read it in GitLab; a scope alice may use names it beside grp/alpha.
        _ix.Repo(12, "grp/hidden");
        _platform.Scopes["mixed"] = (["alice@corp.example"], [("grp/alpha", []), ("grp/hidden", [])], []);

        var cfg = _ix.Config() with { GitLab = GitLabConfig.Create(_platform.Url, "svc") };
        _app = CoreIntelServer.Create(cfg, configure: b => b.WebHost.UseTestServer());
        await _app.StartAsync();
        _http = _app.GetTestClient();
        _http.BaseAddress = new Uri("http://localhost:7700");
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        AuditLog.Writer = null;
        ScopeSessions.Clear();
        _env.Dispose();
        _ix.Dispose();
        await _platform.DisposeAsync();
    }

    /// <summary>A session whose client names a scope in its configuration (the header on every request).</summary>
    async Task<string> Session(string? scope)
    {
        var init = McpCalls.Request(new
        {
            jsonrpc = "2.0", id = 1, method = "initialize",
            @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "t", version = "1" } },
        }, "sk-alice");
        if (scope is not null) init.Headers.Add(ScopeRules.Header, scope);
        var resp = await _http.SendAsync(init);
        var session = resp.Headers.GetValues("mcp-session-id").Single();
        await _http.SendAsync(McpCalls.Request(new { jsonrpc = "2.0", method = "notifications/initialized" }, "sk-alice", session));
        return session;
    }

    async Task<JsonNode> Call(string session, string? scope, string tool, object args)
    {
        var req = McpCalls.Request(new { jsonrpc = "2.0", id = 2, method = "tools/call", @params = new { name = tool, arguments = args } }, "sk-alice", session);
        if (scope is not null) req.Headers.Add(ScopeRules.Header, scope);
        var resp = await _http.SendAsync(req);
        return McpCalls.Rpc(await resp.Content.ReadAsStringAsync())["result"]!;
    }

    static string Text(JsonNode result) => result["content"]![0]!["text"]!.GetValue<string>();

    /// <summary>Everything a call answered: its words, and its structured answer with each search's score taken out (a float that varies by the run).</summary>
    static string Answer(JsonNode result)
    {
        var copy = result.DeepClone();
        void Strip(JsonNode? n)
        {
            if (n is JsonObject o) { o.Remove("rank"); o.Remove("score"); foreach (var (_, v) in o.ToList()) Strip(v); }
            else if (n is JsonArray a) foreach (var v in a) Strip(v);
        }
        Strip(copy["structuredContent"]);
        return string.Join("\n", (copy["content"] as JsonArray ?? []).Select(c => c?["text"]?.GetValue<string>() ?? "")
            .Select(t => System.Text.RegularExpressions.Regex.Replace(t, "\"rank\": [-0-9.e]+,?", ""))) + (copy["structuredContent"]?.ToJsonString() ?? "");
    }

    static List<string> Places(JsonNode result) =>
        [.. result["structuredContent"]!["result"]!.AsArray().Select(r => $"{r!["repo"] ?? r["path_with_namespace"]}@{r["branch"]}")];

    [Fact]
    public async Task Without_a_scope_every_readable_row_answers_and_inside_one_only_its_repositories_at_its_refs()
    {
        var none = await Session(null);
        var all = await Call(none, null, "find_symbol", new { name = "DecodeFrame" });
        Assert.False(all["isError"]!.GetValue<bool>(), Text(all));
        // The default branches: grp/alpha's main and grp/beta's.
        Assert.Equal(2, all["structuredContent"]!["result"]!.AsArray().Count);

        var s = await Session("v3.3");
        var inside = await Call(s, "v3.3", "find_symbol", new { name = "DecodeFrame", branch = "v3.3" });
        Assert.False(inside["isError"]!.GetValue<bool>(), Text(inside));
        var row = Assert.Single(inside["structuredContent"]!["result"]!.AsArray());
        Assert.Contains("grp/alpha", row!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("grp/beta", inside.ToJsonString(), StringComparison.Ordinal);
        // Asked of the app as alice, for that scope.
        Assert.Contains(("alice@corp.example", "v3.3"), _platform.ScopeChecks);
        // Asked without a branch, the scope's own ref answers (v3.3, which is not grp/alpha's default branch).
        var unqualified = await Call(s, "v3.3", "find_symbol", new { name = "DecodeFrame" });
        Assert.False(unqualified["isError"]!.GetValue<bool>(), Text(unqualified));
        var only = Assert.Single(unqualified["structuredContent"]!["result"]!.AsArray());
        Assert.Equal(Sql.One(_ix.Conn, "SELECT id FROM repos WHERE path_with_namespace = 'grp/alpha' AND branch = 'v3.3'")!.Long("id"), only!["repo_id"]!.GetValue<long>());
        Assert.DoesNotContain("grp/beta", unqualified.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_scope_the_person_may_not_use_answers_exactly_as_one_that_is_not_there()
    {
        var secret = await Session("secret");
        var nope = await Session("nope");
        var a = await Call(secret, "secret", "find_symbol", new { name = "DecodeFrame" });
        var b = await Call(nope, "nope", "find_symbol", new { name = "DecodeFrame" });
        Assert.True(a["isError"]!.GetValue<bool>());
        Assert.Equal(Text(b), Text(a));
        Assert.Contains(ScopeRules.NoSuchScope, Text(a), StringComparison.Ordinal);
        Assert.DoesNotContain("beta", Text(a), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_project_outside_the_scope_answers_as_none_with_no_notice_or_maintainers()
    {
        var s = await Session("v3.3");
        var outside = await Call(s, "v3.3", "file_at", new { project = "grp/beta", path = "src/frame.c" });
        var unknown = await Call(s, "v3.3", "file_at", new { project = "grp/zeta", path = "src/frame.c" });
        Assert.True(outside["isError"]!.GetValue<bool>());
        Assert.DoesNotContain("maintainer", Text(outside), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Text(unknown).Replace("grp/zeta", "X", StringComparison.Ordinal), Text(outside).Replace("grp/beta", "X", StringComparison.Ordinal));
        // A ref of a project inside, but not the scope's, is refused too; the default branch (main) is not v3.3's either.
        var mainRef = await Call(s, "v3.3", "file_at", new { project = "grp/alpha", path = "src/decode.c", @ref = "main" });
        Assert.True(mainRef["isError"]!.GetValue<bool>());
        Assert.Contains("not in the scope v3.3", Text(mainRef), StringComparison.Ordinal);
        // A commit id is taken as the project's (a code review reads on at the commit its ref was): whatever else it answers, not that.
        var commit = await Call(s, "v3.3", "file_at", new { project = "grp/alpha", path = "src/decode.c", @ref = new string('a', 40) });
        Assert.DoesNotContain("not in the scope", Text(commit), StringComparison.Ordinal);
        Assert.DoesNotContain("is in the scope", Text(commit), StringComparison.Ordinal);
        var noRef = await Call(s, "v3.3", "files_at", new { project = "grp/alpha" });
        Assert.True(noRef["isError"]!.GetValue<bool>());
    }

    /// <summary>A tool's arguments, its required ones filled: the project, repository or row given, the rest a name or 1.</summary>
    static Dictionary<string, object> ArgsFor(ToolSpec spec, string project, long row)
    {
        var args = new Dictionary<string, object>();
        var properties = spec.InputSchema["properties"]!.AsObject();
        foreach (var name in (spec.InputSchema["required"] as JsonArray ?? []).Select(n => n!.GetValue<string>()))
        {
            var type = properties[name]?["type"]?.GetValue<string>();
            args[name] = name switch
            {
                "project" or "repo" or "from" or "to" => project,
                "repo_id" => row,
                "path" => "src/frame.c",
                _ when type == "integer" => 1,
                _ => "DecodeFrame",
            };
        }
        return args;
    }

    [Fact]
    public async Task Every_code_tool_answers_about_a_repository_outside_the_scope_exactly_as_about_one_that_does_not_exist()
    {
        var s = await Session("v3.3");
        var betaRow = Sql.One(_ix.Conn, "SELECT id FROM repos WHERE path_with_namespace = 'grp/beta'")!.Long("id");
        foreach (var spec in ToolCatalog.Specs.Where(t => ToolCatalog.ScopeDecisions[t.Name] is "rows" or "project"))
        {
            var args = ArgsFor(spec, "grp/beta", betaRow);
            var outside = Answer(await Call(s, "v3.3", spec.Name, args));
            // A tool that names no repository: the one outside the scope is nowhere in what it says.
            if (!args.Keys.Any(k => k is "project" or "repo" or "repo_id" or "from" or "to"))
            {
                Assert.DoesNotContain("grp/beta", outside, StringComparison.Ordinal);
                continue;
            }
            var missing = Answer(await Call(s, "v3.3", spec.Name, ArgsFor(spec, "grp/zeta", 99_999)));
            var asMissing = outside.Replace("grp/beta", "grp/zeta", StringComparison.Ordinal);
            if (args.ContainsKey("repo_id")) asMissing = System.Text.RegularExpressions.Regex.Replace(asMissing, $"\\b{betaRow}\\b", "99999");
            Assert.True(missing == asMissing,
                $"{spec.Name}: outside the scope\n{outside}\nnot there\n{missing}");
        }
    }

    [Fact]
    public async Task Scope_list_names_only_the_persons_scopes_and_scope_use_locks_the_session_to_another_they_may_use()
    {
        var s = await Session("v3.3");
        var list = await Call(s, "v3.3", "scope_list", new { });
        Assert.False(list["isError"]!.GetValue<bool>(), Text(list));
        var keys = list["structuredContent"]!["scopes"]!.AsArray().Select(x => x!["key"]!.GetValue<string>()).ToList();
        Assert.Equal(["mixed", "product", "v3.3"], keys);
        Assert.Equal("v3.3", list["structuredContent"]!["current"]!.GetValue<string>());

        var refused = await Call(s, "v3.3", "scope_use", new { scope = "secret" });
        Assert.True(refused["isError"]!.GetValue<bool>());
        Assert.Contains(ScopeRules.NoSuchScope, Text(refused), StringComparison.Ordinal);

        var used = await Call(s, "v3.3", "scope_use", new { scope = "product" });
        Assert.False(used["isError"]!.GetValue<bool>(), Text(used));
        // The session's choice wins over the header for the rest of the session.
        var wider = await Call(s, "v3.3", "find_symbol", new { name = "DecodeFrame" });
        Assert.Contains("grp/beta", wider.ToJsonString(), StringComparison.Ordinal);
        var current = await Call(s, "v3.3", "scope_current", new { });
        Assert.Equal("product", current["structuredContent"]!["scope"]!.GetValue<string>());

        // A scope that also names a repository she may not read: scope_current names only hers.
        var mixed = await Session("mixed");
        var named = await Call(mixed, "mixed", "scope_current", new { });
        Assert.False(named["isError"]!.GetValue<bool>(), Text(named));
        Assert.Equal(["grp/alpha"], named["structuredContent"]!["repos"]!.AsArray().Select(x => x!["path"]!.GetValue<string>()));
        Assert.DoesNotContain("grp/hidden", named.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(_log.ToString().Split('\n'), l => l.Contains("\"scope_use\"", StringComparison.Ordinal) && l.Contains("product", StringComparison.Ordinal));
    }

    [Fact]
    public void A_lock_is_kept_on_the_session_and_without_one_on_the_key_never_shared_between_keys()
    {
        Assert.Equal("s-1", ScopeSessions.Key("s-1", "Bearer a"));
        var a = ScopeSessions.Key(null, "Bearer key-a");
        Assert.StartsWith("token:", a, StringComparison.Ordinal);
        Assert.Equal(a, ScopeSessions.Key("", "Bearer key-a"));
        Assert.NotEqual(a, ScopeSessions.Key("", "Bearer key-b"));
        Assert.DoesNotContain("key-a", a, StringComparison.Ordinal);
        Assert.Equal("", ScopeSessions.Key(null, null));
    }
}
