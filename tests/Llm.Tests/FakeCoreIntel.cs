// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text;
using System.Text.Json;

namespace Llm.Tests;

/// <summary>core-intel's /admin surface, answering with the shapes the real one returns (src/core-intel/Server/CoreIntelServer.cs).</summary>
public sealed class FakeCoreIntel : HttpMessageHandler
{
    public const string Token = "core-intel-admin-token-for-tests";
    public const string ChatToken = "core-intel-chat-token-for-tests";
    public const string Instructions = "Look things up in the organisation's code before answering.";
    public bool McpDown { get; set; }

    public List<(string Method, string PathAndQuery, string? Token, JsonElement? Body)> Calls { get; } = [];
    public bool IndexRunning { get; set; }
    /// <summary>The bytes of packs the app passed on.</summary>
    public long UploadedBytes { get; private set; }
    /// <summary>The webhook secret's SHA-256 as the app last gave it ("" = off).</summary>
    public string WebhookHash { get; private set; } = "";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // A file passed on (a pack from the browser) is bytes, not JSON: only its size is kept.
        var raw = request.Content?.Headers.ContentType?.MediaType == "application/octet-stream";
        if (raw) UploadedBytes += (await request.Content!.ReadAsByteArrayAsync(cancellationToken)).Length;
        var body = request.Content is null || raw ? (JsonElement?)null : JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken)).RootElement;
        var token = request.Headers.TryGetValues("X-Core-Intel-Admin-Token", out var v) ? v.Single() : null;
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/mcp")
        {
            return Mcp(request, body);
        }
        if (path == "/review/host_user")
        {
            // A person's GitHub token, as core-intel checks it with GitHub: only this one is taken.
            var good = request.Headers.Authorization?.Parameter == ChatToken && request.Headers.TryGetValues(Llm.Api.Chat.CoreIntelMcp.TokenHeader("github"), out var gh) && gh.Single() == GoodGitHubToken;
            return good ? Json(HttpStatusCode.OK, """{"kind":"github","login":"octocat"}""") : Json(HttpStatusCode.Forbidden, """{"error":"GitHub does not take this token."}""");
        }
        if (path == "/review/copy")
        {
            // A repository copied for a code review, with the tokens the app sent, and removed after.
            var who = request.Headers.TryGetValues(Llm.Api.Chat.CoreIntelMcp.EmailHeader, out var mail) ? mail.Single() : null;
            var token_ = request.Headers.TryGetValues(Llm.Api.Chat.CoreIntelMcp.TokenHeader("github"), out var own) ? own.Single() : null;
            var project = body?.GetProperty("project").GetString() ?? Uri.UnescapeDataString(request.RequestUri.Query.Replace("?project=", "", StringComparison.Ordinal));
            var at = body is { } copy && copy.TryGetProperty("ref", out var named) ? named.GetString() : null;
            Copies.Enqueue((request.Method.Method, who, project, at, token_, body?.TryGetProperty("history", out var whole) == true && whole.GetBoolean()));
            return request.Headers.Authorization?.Parameter != ChatToken ? Json(HttpStatusCode.Unauthorized, """{"error":"no"}""")
                : request.Method == HttpMethod.Delete ? Json(HttpStatusCode.OK, """{"dropped":true}""")
                : Copy?.Invoke(project, at) is { } made ? Json(HttpStatusCode.OK, made) : Json(HttpStatusCode.BadRequest, $$"""{"error":"{{project}} is not a repository that is there."}""");
        }
        if (path == "/review/search")
        {
            // The wiki's search as the person: the chat token and their email, answered by the test.
            var email = request.Headers.TryGetValues(Llm.Api.Chat.CoreIntelMcp.EmailHeader, out var e) ? e.Single() : null;
            Searches.Enqueue((email, request.RequestUri.Query));
            SearchScopes.Enqueue(request.Headers.TryGetValues("Core-Intel-Scope", out var scoped) ? scoped.Single() : null);
            return request.Headers.Authorization?.Parameter == ChatToken && SearchAnswer is { } answer
                ? Json(HttpStatusCode.OK, answer(request.RequestUri.Query))
                : Json(HttpStatusCode.BadRequest, """{"error":"That branch is not indexed."}""");
        }
        Calls.Add((request.Method.Method, request.RequestUri.PathAndQuery, token, body));
        if (token != Token)
        {
            return Json(HttpStatusCode.Forbidden, """{"error":"forbidden"}""");
        }
        return (request.Method.Method, path) switch
        {
            ("GET", "/admin/index/status") => Json(HttpStatusCode.OK, """
                {"job":{"state":"idle","branches":["main"],"started":1790000000,"finished":1790000100,"returncode":0,"tail":["done"],"trigger":"schedule"},
                 "repos":[{"repo":"group/app","branch":"main","default_branch":"main","last_run_at":1790000090,"timed_out":false,"symbols_failed":0}],
                 "index":{"repos":1,"stale":0,"errored":0,"stale_after":86400,"version":"2.9.0","never_run":0,"files":12,"symbols":340,"stale_names":[]},
                 "interval":900,"webhook":false,"pending":[]}
                """),
            ("POST", "/admin/index") when body is { } b && b.TryGetProperty("repo", out var repo) => Json(HttpStatusCode.OK, $$"""{"status":"queued","repo":"{{repo.GetString()}}","queued":1}"""),
            ("GET", "/admin/repos") => Json(HttpStatusCode.OK, """
                {"new_repos":"include","global_branches":[],"repos":[{"gitlab_id":7,"repo":"group/app","default_branch":"main","included":true,"branches":["develop"],
                 "seen_at":1790000000,"changed_at":null,"indexed":[{"branch":"main","default":true,"sha":"0123456789abcdef","message":"Fix the decoder","committed_at":1789999000,
                 "indexed_at":1790000090,"last_run_at":1790000090,"stale":false,"timed_out":false,"symbols_failed":false,"error":null,"files":12,"symbols":340}]}]}
                """),
            ("PATCH", "/admin/repos/7") => Json(HttpStatusCode.OK, """{"status":"saved","repo":"group/app","included":false,"removed":1,"deferred":false,"schedule":""}"""),
            ("POST", "/admin/repos/batch") => Json(HttpStatusCode.OK, """
                {"action":"schedule","results":[{"gitlab_id":7,"repo":"group/app","ok":true,"message":"Schedule: Every day at 02:30."},
                 {"gitlab_id":8,"repo":null,"ok":false,"message":"No such repository: refresh the list."}]}
                """),
            ("GET", "/admin/repos/7/log") => Json(HttpStatusCode.OK, """
                {"gitlab_id":7,"repo":"group/app","progress":null,"lines":[{"run":1790000000000,"at":1790000000.5,"level":"info","text":"Run started by an admin."},
                 {"run":1790000000000,"at":1790000003.1,"level":"warning","text":"main: 2 files could not be read or stored; each is tried again on the next runs (up to 3 times)."}]}
                """),
            ("PATCH", _) => Json(HttpStatusCode.NotFound, """{"error":"no such repository"}"""),
            ("GET", "/admin/repos/7/branches") => Json(HttpStatusCode.OK, """[{"name":"main","sha":"0123","message":"Fix","committed_at":"2026-09-30T10:00:00Z","default":true,"protected":true}]"""),
            ("PUT", "/admin/repos/settings") => Json(HttpStatusCode.OK, """{"status":"saved","new_repos":"exclude"}"""),
            ("POST", "/admin/repos/discover") => Json(HttpStatusCode.OK, """{"new_repos":"include","global_branches":[],"repos":[]}"""),
            ("POST", "/admin/index") when IndexRunning => Json(HttpStatusCode.Conflict, """{"error":"an index run is already in progress","started":1790000000}"""),
            ("POST", "/admin/index") => Json(HttpStatusCode.OK, """{"status":"started","branches":[],"allow_partial":false}"""),
            ("POST", "/admin/scan-files") => ScanFiles is { } scan ? Json(HttpStatusCode.OK, scan(body!.Value))
                : Json(HttpStatusCode.ServiceUnavailable, """{"error":"No security scanners are installed here: an admin turns the scanners feature on (./arenactl repair --with scanners, or sh arena-VERSION-offline.run repair --with scanners)."}"""),
            ("GET", "/admin/packs") when PacksAnswer is { } packs => Json(HttpStatusCode.OK, packs),
            ("GET", "/admin/packs") => Json(HttpStatusCode.OK, """
                {"packs":[{"name":"dotnet-docs","version":"1.2.0","model":"nomic-embed-text","dim":768,"size_bytes":1048576,"license":"MIT","commit":"abc","compatible":true,"incompatible_reason":null}],
                 "job":{"state":"idle","action":null,"target":null,"started":null,"finished":null,"returncode":null,"tail":[]},
                 "index_url":null,"packs_dir":"/var/lib/core-intel/packs"}
                """),
            ("GET", "/admin/storage") => Json(HttpStatusCode.OK, """
                {"data_dir":"/var/lib/core-intel","index_bytes":5000000,"mirrors_bytes":20000000,"trees_bytes":3000000,"packs_bytes":1048576,"other_bytes":1000,
                 "library_dir":null,"library_bytes":null,"measured_at":1790000000,"disk":{"size_bytes":1000000000000,"free_bytes":400000000000}}
                """),
            ("POST", "/admin/packs/upload") => Json(HttpStatusCode.OK, """
                {"upload":"0123456789abcdef0123456789abcdef","kind":"pack","files":[],"warnings":[],
                 "packs":[{"file":"web.kpack","name":"web","version":"2026.12.20","pages":900,"size_bytes":4,"checksum":"none","change":"new","blocked":false}]}
                """),
            ("POST", "/admin/packs/upload/0123456789abcdef0123456789abcdef/apply") => Json(HttpStatusCode.OK, """{"status":"installed","installed":[{"name":"web","version":"2026.12.20","change":"new","from":null}]}"""),
            ("POST", "/admin/packs/remove") => body?.GetProperty("name").GetString() == "dotnet-docs"
                ? Json(HttpStatusCode.OK, """{"status":"removed","name":"dotnet-docs"}""")
                : Json(HttpStatusCode.NotFound, """{"error":"no installed pack named 'x'"}"""),
            ("GET", "/admin/webhook") => Json(HttpStatusCode.OK, $$"""
                {"enabled":{{(WebhookHash.Length > 0 ? "true" : "false")}},"from_env":false,"path":"/hook/gitlab","header":"x-gitlab-token",
                 "deliveries":[{"at":1790000000,"event":"merge","repo":"group/app","outcome":"started"}]}
                """),
            ("PUT", "/admin/webhook") => Webhook(body!.Value.GetProperty("token_sha256").GetString()!),
            ("GET", "/admin/explore") => Json(HttpStatusCode.OK, """
                {"repos":[{"repo_id":1,"path_with_namespace":"group/app","branch":"main","files":12,"symbols":340,"public_symbols":80}],
                 "symbols":{"rows":[{"name":"ParseHeader","kind":"function","path":"src/parse.c","line":10,"path_with_namespace":"group/app","branch":"main"}],"capped":false,"limit":50},
                 "files":{"rows":[],"capped":false,"limit":50},"query":"Parse","repo":""}
                """),
            _ => Json(HttpStatusCode.NotFound, """{"error":"not found"}"""),
        };
    }

    private HttpResponseMessage Webhook(string hash)
    {
        WebhookHash = hash;
        return Json(HttpStatusCode.OK, hash.Length > 0 ? """{"enabled":true}""" : """{"enabled":false}""");
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public List<(string Method, string? Email, string? Session, JsonElement? Params)> McpCalls { get; } = [];

    /// <summary>The GitHub token core-intel takes in these tests (as a person's own, linked in Account → Code hosts).</summary>
    public const string GoodGitHubToken = "ghp-test-token-read-only";

    /// <summary>Each MCP request's GitHub token header, by the person's email (null: none came).</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string? Email, string? GitHub)> HostTokens { get; } = new();

    /// <summary>Tools answered with this structured content (JSON), by name: the merge request tools a review reads.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, string> Answers { get; } = new();

    /// <summary>What /review/copy answers for a repository at a ref (JSON); none: there is no such repository.</summary>
    public Func<string, string?, string?>? Copy { get; set; }

    /// <summary>Each copy asked for (POST) and removed (DELETE): the person, the repository, the ref, and the person's GitHub token.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string Method, string? Email, string Project, string? Ref, string? GitHubToken, bool History)> Copies { get; } = new();

    /// <summary>/review/search's answer (JSON) by its query string; none: core-intel refuses the search.</summary>
    public Func<string, string>? SearchAnswer { get; set; }

    /// <summary>Each wiki search core-intel was asked: the person's email and the query string.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string? Email, string Query)> Searches { get; } = new();

    /// <summary>Each MCP request's method and the scope it was asked within (its Core-Intel-Scope header), or null.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string Method, string? Scope)> McpScopes { get; } = new();

    /// <summary>The scope each search was asked within (its Core-Intel-Scope header), or null.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string?> SearchScopes { get; } = new();

    /// <summary>/admin/packs' answer instead of the usual one (a test's packs).</summary>
    public string? PacksAnswer { get; set; }

    /// <summary>/admin/scan-files' answer by what it is sent (the scanners' JSON); none: no scanners are installed.</summary>
    public Func<JsonElement, string>? ScanFiles { get; set; }

    /// <summary>Tools answered by what they are asked (their arguments to the structured content, JSON): before <see cref="Answers"/>.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, Func<JsonElement, string>> Handlers { get; } = new();

    /// <summary>What a handler answers; one that looks up what it does not have refuses, as the service does.</summary>
    private static string Handled(Func<JsonElement, string> handler, JsonElement args)
    {
        try
        {
            return $$"""{"content":[{"type":"text","text":"(structured)"}],"structuredContent":{{handler(args)}},"isError":false}""";
        }
        catch (KeyNotFoundException)
        {
            return """{"content":[{"type":"text","text":"Nothing by that name here."}],"isError":true}""";
        }
    }

    /// <summary>Projects nobody may read ("group/project"), or one person may not ("email|group/project"): a tool asked about one says so, as core-intel does for a project the person is no member of.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, bool> Unreadable { get; } = new();
    /// <summary>The repositories each person may read, by email (what index_status answers them): their paths.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, string[]> ReadableRepos { get; } = new();

    /// <summary>core-intel's MCP endpoint, as the chat sees it: the chat token, the person's email, a session.</summary>
    private HttpResponseMessage Mcp(HttpRequestMessage request, JsonElement? body)
    {
        if (McpDown)
        {
            throw new HttpRequestException("connection refused (test)");
        }
        var auth = request.Headers.Authorization?.Parameter;
        var email = request.Headers.TryGetValues(Llm.Api.Chat.CoreIntelMcp.EmailHeader, out var e) ? e.Single() : null;
        var session = request.Headers.TryGetValues("mcp-session-id", out var s) ? s.Single() : null;
        var method = body!.Value.GetProperty("method").GetString()!;
        // A legacy server (2025-06-18): the modern revision's probe has no session, and is refused as such servers refuse it.
        if (method == "server/discover")
        {
            return Json(HttpStatusCode.BadRequest, """{"jsonrpc":"2.0","id":null,"error":{"code":-32000,"message":"Bad Request: No valid session ID provided"}}""");
        }
        McpCalls.Add((method, email, session, body.Value.TryGetProperty("params", out var p) ? p : null));
        HostTokens.Enqueue((email, request.Headers.TryGetValues(Llm.Api.Chat.CoreIntelMcp.TokenHeader("github"), out var gt) ? gt.Single() : null));
        McpScopes.Enqueue((method, request.Headers.TryGetValues(Llm.Api.Chat.CoreIntelMcp.ScopeHeader, out var ms) ? ms.Single() : null));
        if (auth != ChatToken)
        {
            return Json(HttpStatusCode.Unauthorized, """{"error":"unknown token"}""");
        }
        if (method == "notifications/initialized")
        {
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
        var id = body.Value.GetProperty("id").GetInt32();
        string result = method switch
        {
            "initialize" => $$$"""{"protocolVersion":"2025-06-18","capabilities":{"tools":{}},"serverInfo":{"name":"core-intel","version":"2.9.0"},"instructions":"{{{Instructions}}}"}""",
            "tools/list" => """{"tools":[{"name":"find_symbol","description":"Find where a symbol is defined","inputSchema":{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}}]}""",
            "tools/call" when p.GetProperty("arguments").TryGetProperty("project", out var asked) && (Unreadable.ContainsKey(asked.GetString()!) || Unreadable.ContainsKey($"{email}|{asked.GetString()}")) =>
                """{"content":[{"type":"text","text":"No project by that path is visible to you."}],"isError":true}""",
            "tools/call" when p.GetProperty("name").GetString() == "index_status" && email is not null && ReadableRepos.TryGetValue(email, out var readable) =>
                $$"""{"content":[{"type":"text","text":"(structured)"}],"structuredContent":{"result":[{{string.Join(",", readable.SelectMany(r => new[] { $$"""{"repo_id":1,"path_with_namespace":"{{r}}","branch":"main","default_branch":"main","files":3}""", $$"""{"repo_id":1,"path_with_namespace":"{{r}}","branch":"dev","default_branch":"main","files":3}""" }))}}]},"isError":false}""",
            "tools/call" when Handlers.TryGetValue(p.GetProperty("name").GetString()!, out var handler) =>
                Handled(handler, p.GetProperty("arguments")),
            "tools/call" when Answers.TryGetValue(p.GetProperty("name").GetString()!, out var answer) =>
                $$"""{"content":[{"type":"text","text":"(structured)"}],"structuredContent":{{answer}},"isError":false}""",
            "tools/call" => p.GetProperty("arguments").TryGetProperty("name", out var named) && named.GetString() == "SecretThing"
                ? $$"""{"content":[{"type":"text","text":"Nothing you have access to matches this, but it does exist in 1 repository you cannot read:\n- secret/vault (2 matches) -- maintainers: alice\nTell the person asking that they do not have access, and that they can ask a maintainer listed above to add them in GitLab with at least Reporter access. {{Branding.Brand.CoreIntel}} picks the change up within 10 minutes."}],"isError":false}"""
                // As FastMCP answers a list: one text block per row, and the list itself as structuredContent.
                : """
                  {"content":[{"type":"text","text":"{\n  \"path\": \"src/parse.c\"\n}"},{"type":"text","text":"{\n  \"path\": \"include/parse.h\"\n}"}],
                   "structuredContent":{"result":[
                     {"repo_id":1,"path_with_namespace":"group/app","path":"src/parse.c","name":"ParseHeader","kind":"function","line":10,"end_line":24,"signature":"int ParseHeader(const char *buf)","scope":null,"is_public":1,"doc":null},
                     {"repo_id":1,"path_with_namespace":"group/app","path":"include/parse.h","name":"ParseHeader","kind":"prototype","line":3,"end_line":3,"signature":"int ParseHeader(const char *buf);","scope":null,"is_public":1,"doc":null}]},
                   "isError":false}
                  """,
            _ => throw new InvalidOperationException(method),
        };
        // Answer as SSE, as streamable HTTP servers may.
        var res = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"event: message\ndata: {{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{result.ReplaceLineEndings("")}}}\n\n", Encoding.UTF8, "text/event-stream"),
        };
        if (method == "initialize")
        {
            res.Headers.Add("mcp-session-id", "session-" + email);
        }
        return res;
    }
}
