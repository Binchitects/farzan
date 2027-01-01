// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using Branding;
namespace Llm.Api.Chat;

/// <summary>An MCP server refused, failed, or could not be reached; the message says which.</summary>
public sealed class McpException(string message) : Exception(message)
{
    /// <summary>Its certificate was refused: the admin's test says why (Tools.ServerTls).</summary>
    public bool Certificate { get; init; }
}

/// <summary>How far a long tool call is, as its server reports it (MCP notifications/progress).</summary>
public sealed record McpProgress(double Progress, double? Total, string? Message);

/// <summary>A session with one MCP server, with the headers it was opened with (a token, whose it is).</summary>
public sealed class McpSession(McpEndpoint endpoint, string? sessionId, string protocol)
{
    private int _id = 10;

    public string? Instructions { get; init; }

    /// <summary>Longest one tool call may take; the server is told when it is given up on.</summary>
    public TimeSpan CallTimeout { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>The revision spoken with this server: the modern one carries its version on every request, and there is no session.</summary>
    public string Protocol => protocol;

    /// <summary>Each listed tool's x-mcp-header parameters (the modern revision): their paths in the arguments, and the header each goes in.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<(string[] Path, string Header)>> _headers = new(StringComparer.Ordinal);

    public async Task<JsonArray> ToolsAsync(CancellationToken ct)
    {
        using var limit = Mcp.SetupLimit(ct);
        try
        {
            var result = await Mcp.RequestAsync(endpoint, sessionId, protocol, Interlocked.Increment(ref _id), "tools/list", new JsonObject(), null, limit.Token);
            var tools = result?["tools"] as JsonArray ?? [];
            if (protocol != Mcp.Modern)
            {
                return tools;
            }
            // A tool whose x-mcp-header marks are not valid is left out (the revision says so); the rest are kept with theirs.
            var kept = new JsonArray();
            foreach (var tool in tools.OfType<JsonObject>())
            {
                if (Mcp.ParamHeaders(tool["inputSchema"] as JsonObject) is { } marks && tool["name"]?.GetValue<string>() is { } name)
                {
                    _headers[name] = marks;
                    kept.Add(tool.DeepClone());
                }
            }
            return kept;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new McpException($"{endpoint.Server} did not list its tools within {Mcp.Describe(Mcp.SetupTimeout)}.");
        }
    }

    /// <param name="progress">Told how far the call is, when the server says (it may never).</param>
    /// <returns>The tool's answer, and whether the tool reported an error.</returns>
    public async Task<(string Text, bool IsError)> CallAsync(string name, JsonObject arguments, Func<McpProgress, Task>? progress, CancellationToken ct)
    {
        var id = Interlocked.Increment(ref _id);
        var token = $"call-{id}";
        // A copy when they belong to another object already (a node has one parent): the caller's are never taken.
        var @params = new JsonObject { ["name"] = name, ["arguments"] = arguments.Parent is null ? arguments : arguments.DeepClone() };
        if (progress is not null)
        {
            @params["_meta"] = new JsonObject { ["progressToken"] = token };
        }
        Func<JsonObject, Task>? onProgress = progress is null ? null : async note =>
        {
            if (note["method"]?.GetValue<string>() == "notifications/progress" && note["params"] is JsonObject p && p["progressToken"]?.ToString() == token
                && p["progress"] is JsonValue v && v.TryGetValue<double>(out var done))
            {
                var total = p["total"] is JsonValue t && t.TryGetValue<double>(out var all) ? all : (double?)null;
                var message = p["message"] is JsonValue m && m.TryGetValue<string>(out var text) ? text[..Math.Min(300, text.Length)] : null;
                await progress(new McpProgress(done, total, message));
            }
        };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CallTimeout);
        JsonNode? result;
        try
        {
            result = await Mcp.RequestAsync(endpoint, sessionId, protocol, id, "tools/call", @params, onProgress, limit.Token,
                _headers.TryGetValue(name, out var marks) ? Mcp.ParamValues(marks, arguments) : null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await Mcp.CancelAsync(endpoint, sessionId, protocol, id, "It ran longer than the chat allows.");
            throw new McpException($"{endpoint.Server} did not finish within {Mcp.Describe(CallTimeout)}. An admin can allow longer calls (Admin → Tools).");
        }
        catch (OperationCanceledException)
        {
            await Mcp.CancelAsync(endpoint, sessionId, protocol, id, "The answer was stopped.");
            throw;
        }
        var isError = result?["isError"]?.GetValue<bool>() == true;
        return (isError ? TextOf(result) : StructuredOf(result) ?? TextOf(result), isError);
    }

    private static string TextOf(JsonNode? result) =>
        string.Join("\n", (result?["content"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(c => c["type"]?.GetValue<string>() == "text")
            .Select(c => c["text"]?.GetValue<string>() ?? ""));

    /// <summary>
    /// The answer as one JSON value. For a list, FastMCP's text is one block per
    /// row, which joined is not JSON; its structuredContent is the list, wrapped
    /// as {"result": …}. Compact, it also costs the model fewer tokens.
    /// </summary>
    private static string? StructuredOf(JsonNode? result)
    {
        if (result?["structuredContent"] is not JsonObject structured)
        {
            return null;
        }
        var value = structured.Count == 1 && structured.ContainsKey("result") ? structured["result"] : structured;
        return value?.ToJsonString(Mcp.Plain) ?? "null";
    }
}

/// <summary>Where an MCP server is, the headers every request carries, and its name for messages ("core-intel refused: …").</summary>
public sealed record McpEndpoint(HttpClient Http, Uri Url, IReadOnlyDictionary<string, string> Headers, string Server);

/// <summary>
/// The smallest MCP client that does the job: streamable HTTP, JSON-RPC, answers
/// as JSON or as server-sent events read as they come. A call may run for an hour:
/// the HTTP client has no timeout of its own (each request has its limit), progress
/// is passed on, a dropped stream is resumed where it broke (Last-Event-ID), and a
/// call given up on is cancelled at the server.
/// </summary>
public static class Mcp
{
    /// <summary>The legacy revision asked for in initialize, when a server does not speak the modern one.</summary>
    public const string Protocol = "2025-11-25";

    /// <summary>The modern revision: tried first (server/discover); stateless, its version and the client's on every request.</summary>
    public const string Modern = "2026-07-28";

    /// <summary>Opening a session and listing its tools: a server that takes longer is not up.</summary>
    public static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Times a broken stream is picked up again before the call fails.</summary>
    private const int Resumes = 5;

    /// <summary>
    /// JSON as written for the model and the page: code keeps its &lt; &amp; + and
    /// other languages their letters, instead of \u escapes. It never goes into HTML.
    /// </summary>
    public static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The MCP clients' connections: no overall timeout (calls set their own), TCP keep-alive, so a
    /// firewall does not drop a connection that waits an hour for its answer, and the system's CAs
    /// deciding a server's certificate, a refusal told apart (Tools.ServerTls.Strict).
    /// </summary>
    public static SocketsHttpHandler Handler() => new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        ConnectTimeout = TimeSpan.FromSeconds(15),
        SslOptions = { RemoteCertificateValidationCallback = Tools.ServerTls.Strict },
        ConnectCallback = async (context, ct) =>
        {
            var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
            socket.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Socket, System.Net.Sockets.SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Tcp, System.Net.Sockets.SocketOptionName.TcpKeepAliveTime, 60);
            socket.SetSocketOption(System.Net.Sockets.SocketOptionLevel.Tcp, System.Net.Sockets.SocketOptionName.TcpKeepAliveInterval, 15);
            try
            {
                await socket.ConnectAsync(context.DnsEndPoint, ct);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    internal static CancellationTokenSource SetupLimit(CancellationToken ct)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(SetupTimeout);
        return limit;
    }

    /// <summary>"90 minutes", "1 minute".</summary>
    internal static string Describe(TimeSpan t) => t.TotalMinutes >= 1
        ? $"{t.TotalMinutes:0.#} minute{(Math.Abs(t.TotalMinutes - 1) < 0.01 ? "" : "s")}"
        : $"{t.TotalSeconds:0} seconds";

    /// <param name="server">The server's name, for messages ("core-intel refused: …").</param>
    /// <param name="callTimeout">Longest one tool call may take (default: an hour).</param>
    public static async Task<McpSession> ConnectAsync(HttpClient http, Uri url, IReadOnlyDictionary<string, string> headers, string server, CancellationToken ct, TimeSpan? callTimeout = null)
    {
        var endpoint = new McpEndpoint(http, url, headers, server);
        using var limit = SetupLimit(ct);
        try
        {
            if (await DiscoverAsync(endpoint, limit.Token) is { } discovered)
            {
                return new McpSession(endpoint, null, Modern)
                {
                    Instructions = discovered["instructions"]?.GetValue<string>(),
                    CallTimeout = callTimeout ?? TimeSpan.FromMinutes(60),
                };
            }
            using var req = Build(endpoint, null, null, new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize",
                ["params"] = new JsonObject
                {
                    ["protocolVersion"] = Protocol,
                    ["capabilities"] = new JsonObject(),
                    ["clientInfo"] = new JsonObject { ["name"] = "llm-app", ["version"] = AppInfo.Current.Version },
                },
            });
            using var res = await SendAsync(endpoint, req, limit.Token);
            var session = res.Headers.TryGetValues("mcp-session-id", out var ids) ? ids.First() : null;
            var (found, result) = await ReadAsync(endpoint, res, 1, session, null, null, new StreamPosition(), limit.Token);
            if (!found)
            {
                throw new McpException($"{server} sent no answer to the request.");
            }
            var protocol = result?["protocolVersion"]?.GetValue<string>() ?? Protocol;
            using (var note = Build(endpoint, session, protocol, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/initialized" }))
            using (await SendAsync(endpoint, note, limit.Token))
            {
            }
            return new McpSession(endpoint, session, protocol)
            {
                Instructions = result?["instructions"]?.GetValue<string>(),
                CallTimeout = callTimeout ?? TimeSpan.FromMinutes(60),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new McpException($"{server} did not answer within {Describe(SetupTimeout)}.");
        }
    }

    /// <summary>
    /// The modern revision, asked first: server/discover as it asks every request (its _meta and headers). A server that lists
    /// the modern revision is spoken to so; anything else (a legacy server's 400, 404 or 405, or its silence) is answered by
    /// the initialize handshake. Null: legacy.
    /// </summary>
    private static async Task<JsonObject?> DiscoverAsync(McpEndpoint endpoint, CancellationToken ct)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probe.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var req = Build(endpoint, null, Modern, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "server/discover", ["params"] = new JsonObject() });
            using var res = await endpoint.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, probe.Token);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }
            var (found, result) = await ReadAsync(endpoint, res, 1, null, Modern, null, new StreamPosition(), probe.Token);
            return found && result is JsonObject r && r["supportedVersions"] is JsonArray versions && versions.Any(v => v?.ToString() == Modern) ? r : null;
        }
        catch (HttpRequestException ex) when (Tools.ServerTls.IsCertificateError(ex))
        {
            throw new McpException($"{endpoint.Server}'s certificate is not trusted.") { Certificate = true };
        }
        catch (Exception ex) when (ex is HttpRequestException or McpException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>
    /// A tool's x-mcp-header marks (the modern revision): each the path of properties to a primitive parameter and its header
    /// name; null when one is not valid (an empty or non-token name, one used twice, not reached by properties alone, not
    /// a string, integer or boolean), which leaves the tool out.
    /// </summary>
    public static IReadOnlyList<(string[] Path, string Header)>? ParamHeaders(JsonObject? schema)
    {
        var found = new List<(string[], string)>();
        bool Walk(JsonObject node, string[] path)
        {
            foreach (var (key, value) in node)
            {
                if (key == "properties" && value is JsonObject props)
                {
                    foreach (var (name, prop) in props)
                    {
                        if (prop is JsonObject p && !Walk(p, [.. path, name]))
                        {
                            return false;
                        }
                    }
                }
                else if (key == "x-mcp-header")
                {
                    var header = value is JsonValue hv && hv.TryGetValue<string>(out var h) ? h : null;
                    var type = node["type"]?.ToString();
                    if (header is not { Length: > 0 } || path.Length == 0 || !header.All(c => c > 32 && c < 127 && "()<>@,;:\\\"/[]?={}".IndexOf(c) < 0)
                        || type is not ("string" or "integer" or "boolean") || found.Any(f => string.Equals(f.Item2, header, StringComparison.OrdinalIgnoreCase)))
                    {
                        return false;
                    }
                    found.Add((path, header));
                }
                else if (value is JsonObject inner && key is not "properties" && path.Length > 0 && inner.ContainsKey("x-mcp-header"))
                {
                    return false;
                }
            }
            return true;
        }
        if (schema is not null && !Walk(schema, []))
        {
            return null;
        }
        // A mark anywhere else (items, anyOf, $ref…): not reached by properties alone.
        var marks = schema?.ToJsonString().Split("\"x-mcp-header\"").Length - 1 ?? 0;
        return marks == found.Count ? found : null;
    }

    /// <summary>The Mcp-Param-* headers of a call: each marked parameter's value, encoded; absent or null values left out.</summary>
    public static Dictionary<string, string> ParamValues(IReadOnlyList<(string[] Path, string Header)> marks, JsonObject arguments)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, header) in marks)
        {
            JsonNode? at = arguments;
            foreach (var step in path)
            {
                at = at is JsonObject o ? o[step] : null;
            }
            if (at is JsonValue v)
            {
                var text = v.TryGetValue<bool>(out var b) ? (b ? "true" : "false") : v.TryGetValue<string>(out var str) ? str : v.ToJsonString();
                headers["Mcp-Param-" + header] = HeaderSafe(text);
            }
        }
        return headers;
    }

    /// <summary>A header value as the revision sends it: plain visible ASCII as is, anything else as =?base64?…?=.</summary>
    public static string HeaderSafe(string value) =>
        value.Length > 0 && value.All(c => c >= 0x20 && c <= 0x7E) && value[0] != ' ' && value[^1] != ' '
            && !(value.StartsWith("=?base64?", StringComparison.Ordinal) && value.EndsWith("?=", StringComparison.Ordinal))
            ? value
            : "=?base64?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "?=";

    /// <summary>
    /// One request and its answer. Notifications on the way (progress) go to
    /// <paramref name="onNotification"/>; a stream that breaks before the answer is
    /// resumed from its last event, when the server numbers its events.
    /// </summary>
    internal static async Task<JsonNode?> RequestAsync(McpEndpoint endpoint, string? session, string protocol,
        int id, string method, JsonObject @params, Func<JsonObject, Task>? onNotification, CancellationToken ct, IReadOnlyDictionary<string, string>? extra = null)
    {
        using var req = Build(endpoint, session, protocol, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = @params });
        foreach (var (name, value) in extra ?? new Dictionary<string, string>())
        {
            req.Headers.TryAddWithoutValidation(name, value);
        }
        var res = await SendAsync(endpoint, req, ct);
        var position = new StreamPosition();
        for (var resumed = 0; ; resumed++)
        {
            try
            {
                var (found, result) = await ReadAsync(endpoint, res, id, session, protocol, onNotification, position, ct);
                if (found)
                {
                    return result;
                }
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException && !ct.IsCancellationRequested)
            {
                // The connection broke mid-stream: resumed below, if the server allows it.
            }
            finally
            {
                res.Dispose();
            }
            if (session is null || position.LastEvent is not { } lastEvent || resumed >= Resumes)
            {
                throw new McpException($"{endpoint.Server} closed the connection before it answered.");
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 1 << resumed)), ct);
            using var again = new HttpRequestMessage(HttpMethod.Get, endpoint.Url);
            Headers(again, endpoint, session, protocol);
            again.Headers.Accept.ParseAdd("text/event-stream");
            again.Headers.Add("Last-Event-ID", lastEvent);
            res = await SendAsync(endpoint, again, ct);
        }
    }

    /// <summary>Tells the server a call is given up on, so it can stop the work (best effort: a few seconds).</summary>
    internal static async Task CancelAsync(McpEndpoint endpoint, string? session, string protocol, int id, string reason)
    {
        // The modern revision: the closed response stream is the cancellation; there is no notification to send.
        if (protocol == Modern)
        {
            return;
        }
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var req = Build(endpoint, session, protocol, new JsonObject
            {
                ["jsonrpc"] = "2.0", ["method"] = "notifications/cancelled",
                ["params"] = new JsonObject { ["requestId"] = id, ["reason"] = reason },
            });
            using var _ = await endpoint.Http.SendAsync(req, limit.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // The server is gone or slow: nothing more to tell it.
        }
    }

    private static HttpRequestMessage Build(McpEndpoint endpoint, string? session, string? protocol, JsonObject body)
    {
        // The modern revision: the version, the client and its capabilities in each request's _meta, mirrored into headers.
        if (protocol == Modern && body["method"]?.GetValue<string>() is { } method && body["id"] is not null)
        {
            var p = body["params"] as JsonObject ?? [];
            var meta = p["_meta"] as JsonObject ?? [];
            meta["io.modelcontextprotocol/protocolVersion"] = Modern;
            meta["io.modelcontextprotocol/clientInfo"] = new JsonObject { ["name"] = "llm-app", ["version"] = AppInfo.Current.Version };
            meta["io.modelcontextprotocol/clientCapabilities"] = new JsonObject();
            p["_meta"] = meta;
            body["params"] = p;
        }
        var req = new HttpRequestMessage(HttpMethod.Post, endpoint.Url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        Headers(req, endpoint, session, protocol);
        if (protocol == Modern)
        {
            Standard(req, body);
        }
        return req;
    }

    private static void Headers(HttpRequestMessage req, McpEndpoint endpoint, string? session, string? protocol)
    {
        foreach (var (name, value) in endpoint.Headers)
        {
            if (string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase) && value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", value[7..]);
            }
            else
            {
                req.Headers.TryAddWithoutValidation(name, value);
            }
        }
        if (session is not null)
        {
            req.Headers.Add("mcp-session-id", session);
        }
        if (protocol is not null)
        {
            req.Headers.Add("MCP-Protocol-Version", protocol);
        }
    }

    /// <summary>The modern revision's standard headers: the method, and the name (a tool's or prompt's, a resource's address) it acts on.</summary>
    private static void Standard(HttpRequestMessage req, JsonObject body)
    {
        if (body["method"]?.GetValue<string>() is not { } method || body["id"] is null)
        {
            return;
        }
        req.Headers.TryAddWithoutValidation("Mcp-Method", method);
        var p = body["params"] as JsonObject;
        if ((method is "tools/call" or "prompts/get" ? p?["name"] : method == "resources/read" ? p?["uri"] : null) is JsonValue v && v.TryGetValue<string>(out var name))
        {
            req.Headers.TryAddWithoutValidation("Mcp-Name", HeaderSafe(name));
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(McpEndpoint endpoint, HttpRequestMessage req, CancellationToken ct)
    {
        HttpResponseMessage res;
        try
        {
            res = await endpoint.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex) when (Tools.ServerTls.IsCertificateError(ex))
        {
            throw new McpException($"{endpoint.Server}'s certificate is not trusted.") { Certificate = true };
        }
        catch (HttpRequestException ex) when (Tools.ServerTls.HandshakeFailed(endpoint.Server, ex) is { } handshake)
        {
            throw new McpException(handshake);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new McpException($"{endpoint.Server} did not answer.");
        }
        if (!res.IsSuccessStatusCode)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            res.Dispose();
            // A 401 from core-intel names the reason (unknown person, no GitLab account): pass it on.
            var reason = TryError(body) ?? $"HTTP {(int)res.StatusCode}";
            throw new McpException($"{endpoint.Server} refused: {reason}");
        }
        return res;
    }

    /// <summary>The last event read from a stream: where to pick it up again if it breaks.</summary>
    private sealed class StreamPosition
    {
        public string? LastEvent { get; set; }
    }

    /// <summary>
    /// Reads messages until the answer to <paramref name="id"/>: notifications go to
    /// <paramref name="onNotification"/>, a ping from the server is answered. Not found:
    /// the stream ended first; <paramref name="position"/> says where to pick it up.
    /// </summary>
    private static async Task<(bool Found, JsonNode? Result)> ReadAsync(McpEndpoint endpoint, HttpResponseMessage res, int id, string? session, string? protocol,
        Func<JsonObject, Task>? onNotification, StreamPosition position, CancellationToken ct)
    {
        await foreach (var (data, eventId) in MessagesAsync(res, ct))
        {
            position.LastEvent = eventId ?? position.LastEvent;
            JsonObject? message;
            try
            {
                message = JsonNode.Parse(data) as JsonObject;
            }
            catch (JsonException)
            {
                continue;
            }
            if (message is null)
            {
                continue;
            }
            if (message["method"] is JsonValue)
            {
                if (message["id"] is { } requestId)
                {
                    await AnswerServerAsync(endpoint, session, protocol, requestId, message["method"]!.GetValue<string>(), ct);
                }
                else if (onNotification is not null)
                {
                    await onNotification(message);
                }
                continue;
            }
            if (message["id"] is not JsonValue v || !v.TryGetValue<int>(out var answered) || answered != id)
            {
                continue;
            }
            if (message["error"] is JsonObject err)
            {
                throw new McpException(err["message"]?.GetValue<string>() ?? $"{endpoint.Server} reported an error.");
            }
            // A result asking for more (the modern revision's input requests: a person's answer, a model's, the folders): not given from a chat.
            if (message["result"]?["resultType"]?.GetValue<string>() is "input_required")
            {
                throw new McpException($"{endpoint.Server} asked for input before it answers (elicitation, sampling or roots), which Arena does not give its tools.");
            }
            return (true, message["result"]);
        }
        return (false, null);
    }

    /// <summary>A request from the server mid-call: a ping is answered (or it may give up on us); nothing else is offered.</summary>
    private static async Task AnswerServerAsync(McpEndpoint endpoint, string? session, string? protocol, JsonNode requestId, string method, CancellationToken ct)
    {
        var reply = method == "ping"
            ? new JsonObject { ["jsonrpc"] = "2.0", ["id"] = requestId.DeepClone(), ["result"] = new JsonObject() }
            : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = requestId.DeepClone(), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = $"{method} is not supported." } };
        try
        {
            using var req = Build(endpoint, session, protocol, reply);
            using var _ = await endpoint.Http.SendAsync(req, ct);
        }
        catch (HttpRequestException)
        {
            // The answer to the call is what matters.
        }
    }

    /// <summary>The JSON-RPC messages of a response: its body, or its server-sent events as they arrive (with their ids).</summary>
    private static async IAsyncEnumerable<(string Data, string? EventId)> MessagesAsync(HttpResponseMessage res, [EnumeratorCancellation] CancellationToken ct)
    {
        if (res.Content.Headers.ContentType?.MediaType != "text/event-stream")
        {
            yield return (await res.Content.ReadAsStringAsync(ct), null);
            yield break;
        }
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var data = new StringBuilder();
        string? id = null;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0)
            {
                if (data.Length > 0)
                {
                    yield return (data.ToString(), id);
                    data.Clear();
                }
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0)
                {
                    data.Append('\n');
                }
                data.Append(line.AsSpan(line.Length > 5 && line[5] == ' ' ? 6 : 5));
            }
            else if (line.StartsWith("id:", StringComparison.Ordinal))
            {
                id = line[(line.Length > 3 && line[3] == ' ' ? 4 : 3)..];
            }
        }
        if (data.Length > 0)
        {
            yield return (data.ToString(), id);
        }
    }

    private static string? TryError(string body)
    {
        try
        {
            var n = JsonNode.Parse(body);
            return n?["error"]?.ToString() ?? n?["detail"]?.ToString();
        }
        catch (JsonException)
        {
            return body.Length > 0 ? body[..Math.Min(200, body.Length)] : null;
        }
    }

    /// <summary>MCP tools, as the OpenAI tool definitions the model expects, optionally renamed.</summary>
    public static JsonArray ToOpenAiTools(JsonArray mcpTools, Func<string, string>? rename = null) =>
        [.. mcpTools.OfType<JsonObject>().Select(t => (JsonNode)new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = rename is null ? t["name"]?.DeepClone() : rename(t["name"]?.GetValue<string>() ?? ""),
                ["description"] = t["description"]?.DeepClone() ?? "",
                ["parameters"] = t["inputSchema"]?.DeepClone() ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
            },
        })];
}

/// <summary>
/// core-intel's MCP server, as the chat uses it: the chat token and the person's
/// email beside it, accepted only from inside the network. core-intel answers with
/// that person's GitLab access.
/// </summary>
public sealed class CoreIntelMcp(HttpClient http, IOptions<CoreIntelOptions> coreIntel, IOptionsMonitor<ChatOptions> chat, IServiceScopeFactory scopes, IOptions<Identity.AuthOptions> auth)
{
    public const string EmailHeader = "x-llm-user-email";

    /// <summary>The scope a session is locked to (its key or id), on every request of it; Core Intel answers only from it.</summary>
    public const string ScopeHeader = "Core-Intel-Scope";
    /// <summary>A person's own GitHub or Gitea token, kept as a person credential "codehost:github" or "codehost:gitea".</summary>
    public const string CodeHostPrefix = "codehost:";
    public static readonly string[] CodeHosts = ["github", "gitea"];

    /// <summary>The header core-intel reads a person's own token for that host from (src/core-intel/CodeHosts/ForeignHosts.cs).</summary>
    public static string TokenHeader(string kind) => $"x-llm-{kind}-token";

    /// <summary>The chat's credential at core-intel: its own when set, else CORE_INTEL_KEY (core-intel takes it as both).</summary>
    private string? Token => chat.CurrentValue.CoreIntelChatToken is { Length: > 0 } own ? own : coreIntel.Value.AdminToken;

    public bool Enabled => !string.IsNullOrWhiteSpace(coreIntel.Value.Url) && !string.IsNullOrWhiteSpace(Token);

    /// <summary>A session as the person: their email, and their own GitHub and Gitea tokens when they linked them (Account → Code hosts).</summary>
    /// <param name="scope">The Core Intel scope the session is locked to (its id): Core Intel asks the app what it holds for the person, and answers only from it.</param>
    public async Task<McpSession> ConnectAsync(Guid userId, string email, CancellationToken ct, Guid? scope = null)
    {
        var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer " + Token, [EmailHeader] = email };
        if (scope is { } s)
        {
            headers[ScopeHeader] = s.ToString();
        }
        foreach (var (kind, token) in await CodeHostTokensAsync(userId, ct))
        {
            headers[TokenHeader(kind)] = token;
        }
        return await Mcp.ConnectAsync(http, new Uri(coreIntel.Value.Url.TrimEnd('/') + "/mcp"), headers, $"{Brand.CoreIntel}", ct, chat.CurrentValue.ToolCallTimeout);
    }

    /// <summary>The person's own code host tokens, decrypted: { "github": "...", "gitea": "..." }; none without APP_DATA_KEY.</summary>
    public async Task<Dictionary<string, string>> CodeHostTokensAsync(Guid userId, CancellationToken ct)
    {
        if (auth.Value.DataKey is not { Length: > 0 } key)
        {
            return [];
        }
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Core.Data.AppDbContext>();
        var saved = await db.PersonCredentials.AsNoTracking().Where(c => c.UserId == userId && c.ToolId.StartsWith(CodeHostPrefix)).ToListAsync(ct);
        return saved.Where(c => CodeHosts.Contains(c.ToolId[CodeHostPrefix.Length..]))
            .Select(c => (Kind: c.ToolId[CodeHostPrefix.Length..], Token: Settings.SettingsCrypto.Decrypt(c.SecretEncrypted, key)))
            .Where(t => t.Token is { Length: > 0 }).ToDictionary(t => t.Kind, t => t.Token!);
    }

    /// <summary>Who a GitHub or Gitea token is, asked of core-intel (which reads the host); else why not.</summary>
    public async Task<(string? Login, string? Problem)> HostUserAsync(string email, string kind, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{coreIntel.Value.Url.TrimEnd('/')}/review/host_user?kind={Uri.EscapeDataString(kind)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        request.Headers.Add(EmailHeader, email);
        request.Headers.Add(TokenHeader(kind), token);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await http.SendAsync(request, timeout.Token);
            var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return response.IsSuccessStatusCode && answer?["login"]?.GetValue<string>() is { Length: > 0 } login
                ? (login, null)
                : (null, answer?["error"]?.GetValue<string>() ?? $"{Brand.CoreIntel} answered {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (null, $"{Brand.CoreIntel} could not be reached: try again in a moment.");
        }
    }

    /// <summary>
    /// The wiki's code search, as the person (core-intel's /review/search): a page of names, files and words with the whole
    /// count and the facets. core-intel's own words when it refuses the search; an exception when it cannot be reached.
    /// </summary>
    /// <param name="scope">Only inside this scope (its id), as Core Intel asks the app.</param>
    public async Task<(JsonObject? Found, string? Problem)> SearchAsync(string email, IReadOnlyDictionary<string, string?> query, CancellationToken ct, Guid? scope = null)
    {
        var args = string.Join("&", query.Where(q => !string.IsNullOrWhiteSpace(q.Value)).Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value!)}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{coreIntel.Value.Url.TrimEnd('/')}/review/search?{args}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        request.Headers.Add(EmailHeader, email);
        if (scope is { } s)
        {
            request.Headers.Add(ScopeHeader, s.ToString());
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await http.SendAsync(request, timeout.Token);
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(timeout.Token)) as JsonObject;
        return response.IsSuccessStatusCode && answer is not null
            ? (answer, null)
            : (null, answer?["error"]?.GetValue<string>() ?? $"{Brand.CoreIntel} answered {(int)response.StatusCode}.");
    }

    /// <summary>The longest making a copy may take: core-intel's own limit, and a little for its answer.</summary>
    private static readonly TimeSpan CopyTime = TimeSpan.FromMinutes(12);

    /// <summary>
    /// A temporary copy of a repository core-intel keeps no mirror of (github:owner/repo, gitea:owner/repo, or a public https address),
    /// made as the person with this ref in it: the commit it is, and the ref's name. Or why there is none, in core-intel's words.
    /// The review tools read it by the same name until <see cref="DropCopyAsync"/>. With <paramref name="history"/>, every commit the ref reaches too.
    /// </summary>
    public async Task<(string? Commit, string? Ref, string? Problem)> MakeCopyAsync(Guid userId, string email, string project, string? @ref, CancellationToken ct, bool history = false)
    {
        var body = new JsonObject { ["project"] = project };
        if (history)
        {
            body["history"] = true;
        }
        if (@ref is not null)
        {
            body["ref"] = @ref;
        }
        using var request = CopyRequest(HttpMethod.Post, "", email);
        request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        foreach (var (kind, token) in await CodeHostTokensAsync(userId, ct))
        {
            request.Headers.Add(TokenHeader(kind), token);
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CopyTime);
            using var response = await http.SendAsync(request, timeout.Token);
            var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return response.IsSuccessStatusCode && answer?["sha"]?.ToString() is { Length: > 0 and <= 64 } sha
                ? (sha, answer["ref"]?.ToString(), null)
                : (null, null, answer?["error"]?.ToString() ?? $"{Brand.CoreIntel} answered {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (null, null, $"{Brand.CoreIntel} could not be reached, or took too long to copy it.");
        }
    }

    /// <summary>The person's temporary copy of a repository removed. One that cannot be is removed by core-intel itself, once unused for some hours.</summary>
    public async Task DropCopyAsync(string email, string project)
    {
        using var request = CopyRequest(HttpMethod.Delete, $"?project={Uri.EscapeDataString(project)}", email);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var response = await http.SendAsync(request, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // core-intel is away: it drops its copies as it starts.
        }
    }

    private HttpRequestMessage CopyRequest(HttpMethod method, string query, string email)
    {
        var request = new HttpRequestMessage(method, $"{coreIntel.Value.Url.TrimEnd('/')}/review/copy{query}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        request.Headers.Add(EmailHeader, email);
        return request;
    }

    /// <summary>core-intel's words when something exists but the person cannot read it (src/core-intel/Access/Acl.cs).</summary>
    public const string NoAccessMarker = "Nothing you have access to matches this";

    public static bool IsNoAccess(string toolText) => toolText.Contains(NoAccessMarker, StringComparison.Ordinal);
}
