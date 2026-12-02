// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.ArenaMcp;
using Llm.Api.Chat;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Llm.Tests;

/// <summary>
/// MCP's 2026-07-28 revision: Arena's endpoint answers it statelessly (its version and the client's on every request, the
/// headers checked against the body, server/discover, resultType, cache hints, no session) beside the legacy revisions;
/// and Arena's client speaks it to a server that does, falling back to initialize for one that does not.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class McpModernTests(AppFixture app)
{
    private static readonly Uri Endpoint = new($"https://{AppFixture.Domain}/mcp");

    private WebApplicationFactory<Program> NewApp() =>
        app.Create(app.ConnectionStringFor("mcpm_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?> { ["Auth:DataKey"] = "a-data-key-for-mcp-tests" });

    private static async Task<string> KeyAsync(WebApplicationFactory<Program> f)
    {
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "mm" + Guid.NewGuid().ToString("N")[..8];
        return (await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }))).GetProperty("apiKey").GetString()!;
    }

    /// <summary>A modern request: its _meta, and the headers mirrored from it (each overridable to test a mismatch).</summary>
    private static async Task<(HttpResponseMessage Res, JsonElement Body)> ModernAsync(WebApplicationFactory<Program> f, string key, string method, JsonObject? @params = null,
        string version = McpEndpoints.Modern, Dictionary<string, string?>? headers = null)
    {
        var http = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{AppFixture.Domain}"), HandleCookies = false });
        var p = @params ?? [];
        p["_meta"] = new JsonObject
        {
            [McpEndpoints.MetaVersion] = version,
            [McpEndpoints.MetaClientInfo] = new JsonObject { ["name"] = "test", ["version"] = "1" },
            [McpEndpoints.MetaCapabilities] = new JsonObject(),
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = JsonContent.Create(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 7, ["method"] = method, ["params"] = p }) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Headers.Accept.ParseAdd("application/json");
        var sent = new Dictionary<string, string?> { ["MCP-Protocol-Version"] = version, ["Mcp-Method"] = method };
        if (p["name"] is JsonValue n)
        {
            sent["Mcp-Name"] = n.ToString();
        }
        foreach (var (k, v) in headers ?? [])
        {
            sent[k] = v;
        }
        foreach (var (k, v) in sent.Where(h => h.Value is not null))
        {
            req.Headers.TryAddWithoutValidation(k, v);
        }
        var res = await http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        return (res, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    [Fact]
    public async Task Arena_answers_the_modern_revision_statelessly_with_discover_result_types_cache_hints_and_its_identity()
    {
        await using var f = NewApp();
        var key = await KeyAsync(f);
        var (res, discover) = await ModernAsync(f, key, "server/discover");
        await StatusAssert.Is(HttpStatusCode.OK, res);
        var r = discover.GetProperty("result");
        Assert.Equal(McpEndpoints.Versions, r.GetProperty("supportedVersions").EnumerateArray().Select(v => v.GetString()!));
        Assert.Equal("complete", r.GetProperty("resultType").GetString());
        Assert.Equal(("private", McpEndpoints.ListTtlMs), (r.GetProperty("cacheScope").GetString(), r.GetProperty("ttlMs").GetInt32()));
        Assert.Equal("arena", r.GetProperty("_meta").GetProperty(McpEndpoints.MetaServerInfo).GetProperty("name").GetString());
        Assert.False(res.Headers.Contains("Mcp-Session-Id"));

        // Tools in a fixed order, each result saying what it is.
        var (_, list) = await ModernAsync(f, key, "tools/list");
        var names = list.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToList();
        Assert.Equal(names.Order(StringComparer.Ordinal), names);
        Assert.Contains("calculate", names);
        var (called, answer) = await ModernAsync(f, key, "tools/call", new JsonObject { ["name"] = "calculate", ["arguments"] = new JsonObject { ["expression"] = "6*7" } });
        await StatusAssert.Is(HttpStatusCode.OK, called);
        Assert.Equal("complete", answer.GetProperty("result").GetProperty("resultType").GetString());
        Assert.Contains("42", answer.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        // A name sent base64-encoded is read so.
        var (encoded, _) = await ModernAsync(f, key, "tools/call", new JsonObject { ["name"] = "calculate", ["arguments"] = new JsonObject { ["expression"] = "1+1" } },
            headers: new() { ["Mcp-Name"] = "=?base64?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("calculate")) + "?=" });
        await StatusAssert.Is(HttpStatusCode.OK, encoded);
    }

    [Theory]
    [InlineData("Mcp-Method", null, "Mcp-Method is missing")]
    [InlineData("Mcp-Method", "tools/list", "does not match the body's tools/call")]
    [InlineData("Mcp-Name", "current_time", "does not match the body's calculate")]
    [InlineData("MCP-Protocol-Version", "2025-06-18", "does not match the body's 2026-07-28")]
    public async Task Headers_that_do_not_match_the_body_are_refused_as_a_header_mismatch(string header, string? value, string said)
    {
        await using var f = NewApp();
        var key = await KeyAsync(f);
        var (res, body) = await ModernAsync(f, key, "tools/call", new JsonObject { ["name"] = "calculate", ["arguments"] = new JsonObject { ["expression"] = "1" } },
            headers: new() { [header] = value });
        await StatusAssert.Is(HttpStatusCode.BadRequest, res);
        Assert.Equal(McpEndpoints.HeaderMismatch, body.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains(said, body.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_version_not_served_says_which_are_and_a_method_not_served_is_404()
    {
        await using var f = NewApp();
        var key = await KeyAsync(f);
        var (res, body) = await ModernAsync(f, key, "tools/list", version: "2099-01-01");
        await StatusAssert.Is(HttpStatusCode.BadRequest, res);
        var error = body.GetProperty("error");
        Assert.Equal(McpEndpoints.UnsupportedVersion, error.GetProperty("code").GetInt32());
        Assert.Equal("2099-01-01", error.GetProperty("data").GetProperty("requested").GetString());
        Assert.Contains(McpEndpoints.Modern, error.GetProperty("data").GetProperty("supported").EnumerateArray().Select(v => v.GetString()));
        var (missing, notServed) = await ModernAsync(f, key, "sampling/createMessage");
        await StatusAssert.Is(HttpStatusCode.NotFound, missing);
        Assert.Equal(-32601, notServed.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Arenas_client_speaks_the_modern_revision_to_Arena_itself()
    {
        await using var f = NewApp();
        var key = await KeyAsync(f);
        var http = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{AppFixture.Domain}"), HandleCookies = false });
        var session = await Mcp.ConnectAsync(http, Endpoint, new Dictionary<string, string> { ["Authorization"] = "Bearer " + key }, "Arena", CancellationToken.None);
        Assert.Equal(Mcp.Modern, session.Protocol);
        Assert.Contains("calculate", (await session.ToolsAsync(CancellationToken.None)).Select(t => t!["name"]!.GetValue<string>()));
        var (text, isError) = await session.CallAsync("calculate", new JsonObject { ["expression"] = "2+3" }, null, CancellationToken.None);
        Assert.False(isError);
        Assert.Contains("5", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task To_a_modern_server_the_client_sends_its_meta_and_headers_mirrors_marked_parameters_and_leaves_out_a_tool_marked_wrong()
    {
        var server = new ModernServer();
        var session = await Mcp.ConnectAsync(new HttpClient(server), new Uri("https://tools.example.test/mcp"), new Dictionary<string, string>(), "Spanner", CancellationToken.None);
        Assert.Equal(Mcp.Modern, session.Protocol);
        Assert.Equal("Query with care.", session.Instructions);
        var tools = await session.ToolsAsync(CancellationToken.None);
        Assert.Equal(["execute_sql"], tools.Select(t => t!["name"]!.GetValue<string>()));
        var (text, _) = await session.CallAsync("execute_sql", new JsonObject { ["region"] = "مرکز", ["query"] = "select 1" }, null, CancellationToken.None);
        Assert.Equal("ok", text);
        var call = server.Seen.Last();
        Assert.Equal(("tools/call", "execute_sql", McpEndpoints.Modern), (call.Header("Mcp-Method"), call.Header("Mcp-Name"), call.Header("MCP-Protocol-Version")));
        Assert.Equal("=?base64?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("مرکز")) + "?=", call.Header("Mcp-Param-Region"));
        Assert.Equal(McpEndpoints.Modern, call.Body["params"]!["_meta"]![McpEndpoints.MetaVersion]!.GetValue<string>());
        Assert.Null(call.Header("mcp-session-id"));
        Assert.DoesNotContain(server.Seen, s => s.Body["method"]?.GetValue<string>() == "initialize");
    }

    [Theory]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","x-mcp-header":"A"}}}""", true)]
    [InlineData("""{"type":"object","properties":{"o":{"type":"object","properties":{"b":{"type":"integer","x-mcp-header":"B"}}}}}""", true)]
    [InlineData("""{"type":"object","properties":{"a":{"type":"number","x-mcp-header":"A"}}}""", false)]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","x-mcp-header":"A"},"b":{"type":"string","x-mcp-header":"a"}}}""", false)]
    [InlineData("""{"type":"object","properties":{"l":{"type":"array","items":{"type":"string","x-mcp-header":"L"}}}}""", false)]
    [InlineData("""{"type":"object","properties":{"a":{"type":"string","x-mcp-header":"Bad Name"}}}""", false)]
    public void A_tools_header_marks_are_valid_only_on_primitives_reached_by_properties_with_unique_token_names(string schema, bool valid) =>
        Assert.Equal(valid, Mcp.ParamHeaders(JsonNode.Parse(schema)!.AsObject()) is not null);

    /// <summary>A server of the modern revision only: discover, a list with one tool marked well and one marked wrong, and a call.</summary>
    private sealed class ModernServer : HttpMessageHandler
    {
        public sealed record Request(JsonObject Body, HttpRequestHeaders Headers)
        {
            public string? Header(string name) => Headers.TryGetValues(name, out var v) ? v.Single() : null;
        }

        public List<Request> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            lock (Seen)
            {
                Seen.Add(new Request(body, request.Headers));
            }
            var id = body["id"]?.ToJsonString() ?? "null";
            if (body["params"]?["_meta"]?[McpEndpoints.MetaVersion]?.GetValue<string>() != McpEndpoints.Modern)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent($$$"""{"jsonrpc":"2.0","id":{{{id}}},"error":{"code":-32022,"message":"Unsupported protocol version"}}""") };
            }
            var result = body["method"]!.GetValue<string>() switch
            {
                "server/discover" => """{"resultType":"complete","supportedVersions":["2026-07-28"],"capabilities":{"tools":{}},"instructions":"Query with care.","ttlMs":0,"cacheScope":"public"}""",
                "tools/list" => """
                    {"resultType":"complete","ttlMs":0,"cacheScope":"public","tools":[
                      {"name":"execute_sql","inputSchema":{"type":"object","properties":{"region":{"type":"string","x-mcp-header":"Region"},"query":{"type":"string"}}}},
                      {"name":"broken","inputSchema":{"type":"object","properties":{"n":{"type":"number","x-mcp-header":"N"}}}}]}
                    """,
                "tools/call" => """{"resultType":"complete","content":[{"type":"text","text":"ok"}],"isError":false}""",
                _ => null,
            };
            return result is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent($$$"""{"jsonrpc":"2.0","id":{{{id}}},"error":{"code":-32601,"message":"not found"}}""") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$$"""{"jsonrpc":"2.0","id":{{{id}}},"result":{{{result.ReplaceLineEndings("")}}}}""", Encoding.UTF8, "application/json") };
        }
    }
}
