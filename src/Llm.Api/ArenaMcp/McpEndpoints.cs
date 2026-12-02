// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using Llm.Api.Access;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Api.Chat.Tools;
using Llm.Api.Gateway;
using Llm.Api.Identity;
using Llm.Api.Settings;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Llm.Api.ArenaMcp;

/// <summary>Configuration section "Mcp": Arena MCP, each person's chat tools for outside agents (Settings → Arena MCP).</summary>
public sealed class McpOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// How long connecting (initialize) and listing wait for the tools that are a network round
    /// trip (core-intel, admins' MCP servers): they start together, and one that has not answered by
    /// then is listed as not available now, so an agent is never held by a slow or dead server.
    /// </summary>
    public int ListWaitSeconds { get; set; } = 10;
}

/// <summary>Calls running now, so a client's notifications/cancelled stops the one it means.</summary>
public sealed class McpCalls
{
    private readonly ConcurrentDictionary<(Guid User, string Session, string Request), CancellationTokenSource> _running = new();

    public IDisposable Track(Guid user, string session, string request, CancellationTokenSource call)
    {
        _running[(user, session, request)] = call;
        return new Untrack(() => _running.TryRemove(new((user, session, request), call)));
    }

    public void Cancel(Guid user, string session, string request)
    {
        if (_running.TryGetValue((user, session, request), out var call))
        {
            call.Cancel();
        }
    }

    private sealed class Untrack(Action done) : IDisposable
    {
        public void Dispose() => done();
    }
}

/// <summary>
/// Arena MCP: https://DOMAIN/mcp, the MCP server (streamable HTTP, 2025-06-18) that gives an
/// outside agent (Code Arena, Claude Code, Qwen Code, Continue...) the person's chat tools, signed
/// in with their own API key. Stateless: every request carries the key, a list is kept a minute,
/// and a session id is only a label (for cancelling a call). Requests answer as JSON; a tool call
/// answers as server-sent events, with its progress and a comment line while it runs. At
/// /mcp/code the same tools are served as code: search_tools and run_code in place of every
/// definition (McpTools.CodeCatalogAsync), the agent's choice by the address it is given.
/// </summary>
public static class McpEndpoints
{
    public const string Path = "/mcp";

    /// <summary>Tools as code: the address an agent is given to call the person's tools from a program.</summary>
    public const string CodePath = Path + "/code";

    /// <summary>The protocol versions served, newest first: the modern one (stateless, its version on every request) and the legacy ones (an initialize handshake).</summary>
    public static readonly string[] Versions = [Modern, "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05"];

    /// <summary>The revision that carries its version, client info and capabilities on every request (no initialize, no session).</summary>
    public const string Modern = "2026-07-28";

    /// <summary>The legacy versions, which open with initialize: what initialize may agree on.</summary>
    public static readonly string[] Legacy = [.. Versions.Skip(1)];

    /// <summary>The _meta keys of the modern revision.</summary>
    public const string MetaVersion = "io.modelcontextprotocol/protocolVersion", MetaServerInfo = "io.modelcontextprotocol/serverInfo",
        MetaClientInfo = "io.modelcontextprotocol/clientInfo", MetaCapabilities = "io.modelcontextprotocol/clientCapabilities";

    /// <summary>The modern revision's error codes (renumbered in it): headers that do not match the body, a version not served.</summary>
    public const int HeaderMismatch = -32020, UnsupportedVersion = -32022;

    /// <summary>How long a client may keep a list before asking again (the catalog is kept a minute here too).</summary>
    public const int ListTtlMs = 60_000;

    /// <summary>How often a running call says it is still running (proxies drop a silent connection).</summary>
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    public static void AddArenaMcp(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<McpOptions>(config.GetSection("Mcp"));
        services.AddMemoryCache();
        services.AddScoped<McpPeople>();
        services.AddScoped<McpTools>();
        services.AddScoped<McpResearch>();
        services.AddScoped<McpPrompts>();
        services.AddSingleton<McpCalls>();
    }

    public static void MapArenaMcp(this IEndpointRouteBuilder app)
    {
        foreach (var path in new[] { Path, CodePath })
        {
            app.MapPost(path, PostAsync).AllowAnonymous("Arena MCP: the person's API key or token is checked on each call.");
            // No stream of the server's own (it sends nothing unasked) and no sessions to end.
            app.MapMethods(path, ["GET", "DELETE"], (HttpContext http) =>
            {
                http.Response.Headers.Allow = "POST";
                return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
            }).AllowAnonymous("Says only that MCP takes POST.");
        }
        app.MapGet("/.well-known/mcp", Discovery).AllowAnonymous("MCP discovery: where the server is, nothing private.");
        app.MapGet("/api/account/mcp", InfoAsync).PersonOnly();
    }

    /// <summary>For clients that look: where the server is, and how to sign in to it.</summary>
    private static IResult Discovery(IOptionsMonitor<McpOptions> options, IOptions<AuthOptions> auth, IOptionsMonitor<BrandingOptions> branding) =>
        !options.CurrentValue.Enabled ? Results.NotFound() : Results.Ok(new
        {
            name = "arena",
            title = Product(branding),
            version = AppInfo.Current.Version,
            url = auth.Value.Origin + Path,
            codeUrl = auth.Value.Origin + CodePath,
            transport = "streamable-http",
            protocolVersions = Versions,
            authentication = new { type = "bearer", header = "Authorization: Bearer <your API key>", key = "Your API key (sk-…), from Your account → API key." },
            documentation = auth.Value.Origin + "/setup",
        });

    /// <summary>
    /// For the person's Connect your tools page: whether it is on, its address (and the one serving the tools as
    /// code, while Tools as code is theirs), the tools it serves them, and theirs it cannot serve now, with why (deep
    /// research while the web asks before each call).
    /// </summary>
    private static async Task<IResult> InfoAsync(ClaimsPrincipal p, UserManager<AppUser> users, McpTools tools, IOptionsMonitor<McpOptions> options, IOptions<AuthOptions> auth,
        CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        var enabled = options.CurrentValue.Enabled;
        var served = enabled ? await tools.ServedAsync(me, ct) : [];
        var noResearch = McpResearch.Refusal(served);
        return Results.Ok(new
        {
            enabled,
            url = auth.Value.Origin + Path,
            codeUrl = served.Any(t => t.Tool.Id == CodeTool.ToolId) ? auth.Value.Origin + CodePath : null,
            tools = served.Where(t => noResearch is null || t.Tool.Id != ResearchTool.ToolId).Select(t => new { id = t.Tool.Id, title = t.Tool.Title, askFirst = t.Setting.AskFirst }),
            notServed = served.Where(t => noResearch is not null && t.Tool.Id == ResearchTool.ToolId).Select(t => new { id = t.Tool.Id, title = t.Tool.Title, why = noResearch }),
        });
    }

    private static async Task PostAsync(HttpContext http, IOptionsMonitor<McpOptions> options, McpPeople people, McpTools tools, McpPrompts prompts, McpCalls calls,
        IOptionsMonitor<BrandingOptions> branding, Models.ModelPolicy policy, Chat.ChatModels models)
    {
        var ct = http.RequestAborted;
        if (!options.CurrentValue.Enabled)
        {
            await RefuseAsync(http, StatusCodes.Status404NotFound, "Arena MCP is turned off here (an admin turns it on under Settings → Arena MCP).");
            return;
        }
        McpCaller caller;
        caller = await people.FromHeaderAsync(http.Request.Headers.Authorization.ToString() is { Length: > 0 } h ? h : null, ct);
        if (caller.User is not { } user)
        {
            http.Response.Headers.WWWAuthenticate = "Bearer realm=\"arena\"";
            await RefuseAsync(http, StatusCodes.Status401Unauthorized, caller.Refusal!);
            return;
        }
        var said = http.Request.Headers["MCP-Protocol-Version"].ToString();

        using var reader = new StreamReader(http.Request.Body);
        var raw = await reader.ReadToEndAsync(ct);
        // Each message read as the chat reads a tool call's arguments: a key written twice keeps its
        // last value (JsonObject would throw on it).
        List<JsonObject?> batch;
        JsonValueKind kind;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            kind = doc.RootElement.ValueKind;
            batch = kind == JsonValueKind.Array
                ? [.. doc.RootElement.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Object ? ChatService.Arguments(e.GetRawText()) : null)]
                : [];
        }
        catch (JsonException)
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, Error(null, -32700, "The body is not JSON."));
            return;
        }
        // The model a new chat of theirs starts with: an agent with no model of its own takes it (Code Arena).
        async Task<string?> DefaultModelAsync(CancellationToken token) => (await policy.ForAsync(user, await models.ListAsync(token), token)).Default?.Name ?? models.DefaultName;
        var code = http.Request.Path.Equals(CodePath, StringComparison.OrdinalIgnoreCase);
        // The modern revision: the version in the request's own _meta, the headers checked against the body, no session.
        if (kind == JsonValueKind.Object && ChatService.Arguments(raw) is { } modern && (modern["params"] as JsonObject)?["_meta"] is JsonObject meta && meta[MetaVersion] is JsonValue mv
            && mv.TryGetValue<string>(out var asked))
        {
            await ModernAsync(http, modern, asked, said, new Handler(user, asked, "", code, tools, prompts, calls, Product(branding), DefaultModelAsync), ct);
            return;
        }
        if (said.Length > 0 && !Versions.Contains(said))
        {
            await RefuseAsync(http, StatusCodes.Status400BadRequest, $"MCP-Protocol-Version {said} is not served here; these are: {string.Join(", ", Versions)}.");
            return;
        }
        // Without the header, the client speaks 2025-03-26 (the specification says to assume so).
        var protocol = said.Length > 0 ? said : "2025-03-26";
        var session = http.Request.Headers["Mcp-Session-Id"].ToString();
        var handler = new Handler(user, protocol, session, code, tools, prompts, calls, Product(branding), DefaultModelAsync);

        // A batch (2025-03-26 allows them): each answered, together, as JSON.
        if (kind == JsonValueKind.Array)
        {
            var answers = new JsonArray();
            foreach (var item in batch)
            {
                if (item is null)
                {
                    answers.Add(Error(null, -32600, "A JSON-RPC message is an object."));
                }
                else if (IsRequest(item))
                {
                    answers.Add(await handler.AnswerAsync(item, null, ct));
                }
                else
                {
                    handler.Notice(item);
                }
            }
            if (answers.Count == 0)
            {
                http.Response.StatusCode = StatusCodes.Status202Accepted;
                return;
            }
            await WriteAsync(http, StatusCodes.Status200OK, answers);
            return;
        }
        if (kind != JsonValueKind.Object)
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, Error(null, -32600, "A JSON-RPC message is an object."));
            return;
        }
        var message = ChatService.Arguments(raw);
        if (!IsRequest(message))
        {
            // A notification, or an answer to a request this server never makes.
            handler.Notice(message);
            http.Response.StatusCode = StatusCodes.Status202Accepted;
            return;
        }
        var method = message["method"]!.GetValue<string>();
        if (method == "tools/call" && http.Request.Headers.Accept.ToString().Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await StreamAsync(http, handler, message, ct);
            return;
        }
        var answer = await handler.AnswerAsync(message, null, ct);
        if (method == "initialize")
        {
            // Only a label: it tells this client's calls from another's when one is cancelled.
            http.Response.Headers["Mcp-Session-Id"] = Guid.NewGuid().ToString("N");
        }
        await WriteAsync(http, StatusCodes.Status200OK, answer);
    }

    /// <summary>
    /// A request of the modern revision: its version served, MCP-Protocol-Version, Mcp-Method and Mcp-Name matching its body
    /// (400 and HeaderMismatch otherwise, a version not served 400 and UnsupportedProtocolVersion with the ones that are), a
    /// method not served 404; then answered as the legacy ones are, with resultType and the server's identity in each result,
    /// and never a session.
    /// </summary>
    private static async Task ModernAsync(HttpContext http, JsonObject message, string asked, string said, Handler handler, CancellationToken ct)
    {
        var id = message["id"];
        if (!IsRequest(message))
        {
            // This revision has no notifications from the client over HTTP: a closed stream cancels.
            http.Response.StatusCode = StatusCodes.Status202Accepted;
            return;
        }
        if (asked != Modern)
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, Error(id, UnsupportedVersion, "Unsupported protocol version",
                new JsonObject { ["supported"] = new JsonArray([.. Versions.Select(v => (JsonNode)v)]), ["requested"] = asked }));
            return;
        }
        var method = message["method"]!.GetValue<string>();
        var @params = message["params"] as JsonObject ?? [];
        var named = method is "tools/call" or "prompts/get" ? Str(@params, "name") : method == "resources/read" ? Str(@params, "uri") : null;
        var mismatch = said != asked ? $"MCP-Protocol-Version {(said.Length == 0 ? "is missing" : $"'{said}' does not match the body's {asked}")}"
            : http.Request.Headers["Mcp-Method"].ToString() is var hm && hm != method ? $"Mcp-Method {(hm.Length == 0 ? "is missing" : $"'{hm}' does not match the body's {method}")}"
            : named is not null && HeaderValue(http.Request.Headers["Mcp-Name"].ToString()) is var hn && hn != named
                ? $"Mcp-Name {(hn is null or "" ? "is missing" : $"'{hn}' does not match the body's {named}")}" : null;
        if (mismatch is not null)
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, Error(id, HeaderMismatch, $"Header mismatch: {mismatch}"));
            return;
        }
        if (!Served.Contains(method))
        {
            await WriteAsync(http, StatusCodes.Status404NotFound, Error(id, -32601, $"{method} is not served here."));
            return;
        }
        if (method == "tools/call" && http.Request.Headers.Accept.ToString().Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await StreamAsync(http, handler, message, ct);
            return;
        }
        var answer = await handler.AnswerAsync(message, null, ct);
        await WriteAsync(http, StatusCodes.Status200OK, answer);
    }

    /// <summary>The methods the modern revision may ask for here.</summary>
    private static readonly string[] Served = ["server/discover", "tools/list", "tools/call", "prompts/list", "prompts/get", "resources/list", "resources/templates/list", "resources/read"];

    /// <summary>A header value as sent: its "=?base64?…?=" form decoded.</summary>
    internal static string? HeaderValue(string value)
    {
        if (value.StartsWith("=?base64?", StringComparison.Ordinal) && value.EndsWith("?=", StringComparison.Ordinal) && value.Length >= 11)
        {
            try
            {
                return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(value[9..^2]));
            }
            catch (FormatException)
            {
                return null;
            }
        }
        return value;
    }

    /// <summary>A tool call as server-sent events: its progress as it comes, a comment line while it runs, then its answer.</summary>
    private static async Task StreamAsync(HttpContext http, Handler handler, JsonObject message, CancellationToken ct)
    {
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        // Tell proxies not to buffer: progress should reach the agent as it happens.
        http.Response.Headers["X-Accel-Buffering"] = "no";
        using var writing = new SemaphoreSlim(1, 1);
        async Task SendAsync(string text)
        {
            await writing.WaitAsync(ct);
            try
            {
                await http.Response.WriteAsync(text, ct);
                await http.Response.Body.FlushAsync(ct);
            }
            finally
            {
                writing.Release();
            }
        }
        try
        {
            await http.Response.Body.FlushAsync(ct);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var beats = Task.Run(async () =>
            {
                using var timer = new PeriodicTimer(Heartbeat);
                while (await timer.WaitForNextTickAsync(stop.Token))
                {
                    await SendAsync(": still working\n\n");
                }
            }, CancellationToken.None);
            JsonObject answer;
            try
            {
                answer = await handler.AnswerAsync(message, note => SendAsync("data: " + note.ToJsonString(Mcp.Plain) + "\n\n"), ct);
            }
            finally
            {
                await stop.CancelAsync();
                try
                {
                    await beats;
                }
                catch (OperationCanceledException)
                {
                    // The heartbeat stopped, as it should.
                }
            }
            await SendAsync("data: " + answer.ToJsonString(Mcp.Plain) + "\n\n");
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException && ct.IsCancellationRequested)
        {
            // The client went away: the call was stopped with it.
        }
    }

    /// <summary>One person's requests, as JSON-RPC; with <paramref name="code"/>, their tools served as code.</summary>
    private sealed class Handler(AppUser user, string protocol, string session, bool code, McpTools tools, McpPrompts prompts, McpCalls calls, string product,
        Func<CancellationToken, Task<string?>> defaultModel)
    {
        private bool IsModern => protocol == Modern;

        private Task<McpCatalog> CatalogAsync(bool fresh, CancellationToken ct) => code ? tools.CodeCatalogAsync(user, fresh, ct) : tools.CatalogAsync(user, fresh, ct);

        /// <summary>A notification: a cancelled call is stopped; the rest need nothing.</summary>
        public void Notice(JsonObject message)
        {
            if (message["method"]?.GetValue<string>() == "notifications/cancelled" && (message["params"] as JsonObject)?["requestId"] is { } request)
            {
                calls.Cancel(user.Id, session, request.ToJsonString());
            }
        }

        /// <param name="notify">Where a tool call's progress goes, when the client asked for it and can hear it.</param>
        public async Task<JsonObject> AnswerAsync(JsonObject message, Func<JsonObject, Task>? notify, CancellationToken ct)
        {
            var id = message["id"]!;
            var method = message["method"]!.GetValue<string>();
            var @params = message["params"] as JsonObject ?? [];
            var answer = await AnswerOfAsync(id, method, @params, notify, ct);
            // The modern revision: every result says what kind it is, and who answered; lists say how long they keep.
            if (IsModern && answer["result"] is JsonObject result)
            {
                result["resultType"] = "complete";
                var meta = result["_meta"] as JsonObject ?? [];
                meta[MetaServerInfo] = new JsonObject { ["name"] = "arena", ["title"] = product, ["version"] = AppInfo.Current.Version };
                result["_meta"] = meta;
                if (method is "server/discover" or "tools/list" or "prompts/list" or "resources/list" or "resources/templates/list" or "resources/read")
                {
                    result["ttlMs"] = ListTtlMs;
                    result["cacheScope"] = "private";
                }
            }
            return answer;
        }

        private async Task<JsonObject> AnswerOfAsync(JsonNode id, string method, JsonObject @params, Func<JsonObject, Task>? notify, CancellationToken ct)
        {
            return method switch
            {
                "initialize" => Result(id, await InitializeAsync(@params, ct)),
                "server/discover" => Result(id, await DiscoverAsync(ct)),
                "ping" => Result(id, []),
                "tools/list" => Result(id, new JsonObject { ["tools"] = Ordered((await CatalogAsync(fresh: false, ct)).Tools) }),
                "tools/call" => await CallAsync(id, @params, notify, ct),
                "prompts/list" => Result(id, new JsonObject { ["prompts"] = await prompts.ListAsync(user, ct) }),
                "prompts/get" => await prompts.GetAsync(user, Str(@params, "name") ?? "", @params["arguments"]?.DeepClone() as JsonObject ?? [], ct) is { } prompt
                    ? Result(id, prompt)
                    : Error(id, -32602, $"There is no prompt named {Str(@params, "name")} here."),
                "resources/list" => Result(id, new JsonObject { ["resources"] = new JsonArray() }),
                "resources/templates/list" => Result(id, new JsonObject { ["resourceTemplates"] = new JsonArray() }),
                "resources/read" => await tools.ReadAsync(user, Str(@params, "uri") ?? "", ct) is { } file
                    ? Result(id, file)
                    : Error(id, IsModern ? -32602 : -32002, $"There is no file of yours at {Str(@params, "uri")}."),
                _ => Error(id, -32601, $"{method} is not served here."),
            };
        }

        /// <summary>The tools in a fixed order (by name), so a client's cache and the model's prompt cache stay the same.</summary>
        private static JsonArray Ordered(JsonArray tools) =>
            [.. tools.OfType<JsonObject>().OrderBy(t => t["name"]?.GetValue<string>(), StringComparer.Ordinal).Select(t => (JsonNode)t.DeepClone())];

        /// <summary>server/discover: the versions served, what the server offers, and how to use it; any version may ask.</summary>
        private async Task<JsonObject> DiscoverAsync(CancellationToken ct)
        {
            var catalog = await CatalogAsync(fresh: true, ct);
            return new JsonObject
            {
                ["supportedVersions"] = new JsonArray([.. Versions.Select(v => (JsonNode)v)]),
                ["capabilities"] = Capabilities(),
                ["instructions"] = catalog.Instructions,
                ["ttlMs"] = ListTtlMs,
                ["cacheScope"] = "private",
                ["_meta"] = new JsonObject { ["arena/defaultModel"] = await defaultModel(ct) },
            };
        }

        private static JsonObject Capabilities() => new()
        {
            ["tools"] = new JsonObject { ["listChanged"] = false },
            ["prompts"] = new JsonObject { ["listChanged"] = false },
            ["resources"] = new JsonObject(),
        };

        private async Task<JsonObject> InitializeAsync(JsonObject @params, CancellationToken ct)
        {
            var asked = Str(@params, "protocolVersion");
            var catalog = await CatalogAsync(fresh: true, ct);
            return new JsonObject
            {
                // initialize is the legacy revisions' handshake: it agrees on one of them.
                ["protocolVersion"] = asked is not null && Legacy.Contains(asked) ? asked : Legacy[0],
                ["capabilities"] = Capabilities(),
                ["serverInfo"] = new JsonObject { ["name"] = "arena", ["title"] = product, ["version"] = AppInfo.Current.Version },
                ["instructions"] = catalog.Instructions,
                // MCP's place for what a client may use beyond the protocol: the person's default chat model.
                ["_meta"] = new JsonObject { ["arena/defaultModel"] = await defaultModel(ct) },
            };
        }

        private async Task<JsonObject> CallAsync(JsonNode id, JsonObject @params, Func<JsonObject, Task>? notify, CancellationToken ct)
        {
            var name = Str(@params, "name");
            if (string.IsNullOrEmpty(name))
            {
                return Error(id, -32602, "Say which tool to call in name.");
            }
            var arguments = @params["arguments"] switch
            {
                null => [],
                JsonObject given => (JsonObject)given.DeepClone(),
                _ => null,
            };
            if (arguments is null)
            {
                return Error(id, -32602, "The arguments are a JSON object.");
            }
            Func<McpProgress, Task>? progress = notify is not null && (@params["_meta"] as JsonObject)?["progressToken"] is { } token
                ? p => notify(new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "notifications/progress",
                    ["params"] = new JsonObject { ["progressToken"] = token.DeepClone(), ["progress"] = p.Progress, ["total"] = p.Total, ["message"] = p.Message },
                })
                : null;
            using var call = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var tracked = calls.Track(user.Id, session, id.ToJsonString(), call);
            ToolResult? result;
            try
            {
                result = code && name == McpTools.SearchFunction
                    ? await tools.SearchAsync(user, arguments, call.Token)
                    : await tools.CallAsync(user, name, arguments, progress, call.Token);
            }
            catch (OperationCanceledException) when (call.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                result = new ToolResult("The call was cancelled.", IsError: true);
            }
            return result is null ? Error(id, -32602, $"There is no tool named {name} here.") : Result(id, tools.Content(result, protocol));
        }
    }

    private static bool IsRequest(JsonObject message) => message["method"] is JsonValue m && m.TryGetValue<string>(out _) && message["id"] is JsonValue;

    private static string? Str(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static JsonObject Result(JsonNode id, JsonObject result) => new() { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message, JsonObject? data = null)
    {
        var error = new JsonObject { ["code"] = code, ["message"] = message };
        if (data is not null)
        {
            error["data"] = data;
        }
        return new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = error };
    }

    private static async Task WriteAsync(HttpContext http, int status, JsonNode body)
    {
        http.Response.StatusCode = status;
        http.Response.ContentType = "application/json";
        await http.Response.WriteAsync(body.ToJsonString(Mcp.Plain), http.RequestAborted);
    }

    /// <summary>Refused before any JSON-RPC: the reason, as the app's other refusals say it.</summary>
    private static async Task RefuseAsync(HttpContext http, int status, string error)
    {
        http.Response.StatusCode = status;
        await http.Response.WriteAsJsonAsync(new { error }, http.RequestAborted);
    }

    private static string Product(IOptionsMonitor<BrandingOptions> branding) =>
        string.IsNullOrWhiteSpace(branding.CurrentValue.ProductName) ? AppInfo.Current.Name : branding.CurrentValue.ProductName;
}
