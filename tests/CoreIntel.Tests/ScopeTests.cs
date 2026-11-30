// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using CoreIntel.Access;
using CoreIntel.Configuration;
using CoreIntel.Server;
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
        // The scope's default branch is not v3.3: asked without a branch, nothing of the scope's is on it.
        var main = await Call(s, "v3.3", "find_symbol", new { name = "DecodeFrame" });
        Assert.DoesNotContain("grp/beta", main.ToJsonString(), StringComparison.Ordinal);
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
        var noRef = await Call(s, "v3.3", "files_at", new { project = "grp/alpha" });
        Assert.True(noRef["isError"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Scope_list_names_only_the_persons_scopes_and_scope_use_locks_the_session_to_another_they_may_use()
    {
        var s = await Session("v3.3");
        var list = await Call(s, "v3.3", "scope_list", new { });
        Assert.False(list["isError"]!.GetValue<bool>(), Text(list));
        var keys = list["structuredContent"]!["scopes"]!.AsArray().Select(x => x!["key"]!.GetValue<string>()).ToList();
        Assert.Equal(["product", "v3.3"], keys);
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
        Assert.Contains(_log.ToString().Split('\n'), l => l.Contains("\"scope_use\"", StringComparison.Ordinal) && l.Contains("product", StringComparison.Ordinal));
    }
}
