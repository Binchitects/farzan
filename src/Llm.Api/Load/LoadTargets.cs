// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;

namespace Llm.Api.Load;

/// <summary>What a failed answer is called: a kind, never what a server said (a message may carry a key or a person's words).</summary>
public static class LoadErrors
{
    public static string Status(int status) => status switch
    {
        408 => "timeout", 429 => "http_429", 503 => "http_503", >= 500 => "http_5xx", >= 400 => "http_4xx", _ => "http_other",
    };

    public static string Of(Exception e) => e switch
    {
        ChatGatewayException { Status: { } s } => Status(s),
        ChatGatewayException => "gateway",
        HttpRequestException { StatusCode: { } s } => Status((int)s),
        HttpRequestException { InnerException: System.Net.Sockets.SocketException } => "connection",
        HttpRequestException => "connection",
        IOException => "stream_cut",
        JsonException => "bad_stream",
        TaskCanceledException => "timeout",
        _ => "error",
    };
}

/// <summary>Asks through the app's own gateway as the admin who started the run: booked and routed like anyone's answer, tagged "benchmark".</summary>
public sealed class GatewayLoadTarget(GatewayChat gateway, string model, string email) : ILoadTarget
{
    public async Task<LoadReply> SendAsync(LoadCall request, Action firstToken, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model, ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = request.Prompt }), ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true }, ["max_tokens"] = request.MaxTokens, ["metadata"] = new JsonObject { ["tags"] = new JsonArray("benchmark") },
        };
        var words = 0;
        var tokens = 0;
        try
        {
            await foreach (var e in gateway.StreamAsync(body, email, ct))
            {
                switch (e)
                {
                    case ContentDelta or ReasoningDelta or ToolCallDelta:
                        if (words++ == 0)
                        {
                            firstToken();
                        }
                        break;
                    case UsageReport u:
                        tokens = u.Completion;
                        break;
                }
            }
        }
        catch (Exception e) when (e is ChatGatewayException or HttpRequestException or IOException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new LoadReply(0, LoadErrors.Of(e));
        }
        // An answer with no word is an error: an engine that took the question and said nothing did not answer it.
        return words == 0 ? new LoadReply(0, "empty") : new LoadReply(tokens > 0 ? tokens : words);
    }
}

/// <summary>
/// Asks an engine's OpenAI-style address straight, with a pool of its own (HTTP/1.1, as many connections as users: one answer
/// to a connection, so a stream limit of HTTP/2 does not show as the engine's latency). The key is only ever sent.
/// </summary>
public sealed class HttpLoadTarget : ILoadTarget, IDisposable
{
    private readonly HttpClient _client;
    private readonly string _url;
    private readonly string _model;

    public HttpLoadTarget(string baseUrl, string model, string? key, bool verifyTls, int connections, Func<System.Security.Cryptography.X509Certificates.X509Certificate?, System.Net.Security.SslPolicyErrors, bool>? trusts = null)
    {
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = Math.Max(1, connections), PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(30),
            AutomaticDecompression = DecompressionMethods.None, UseProxy = false,
        };
        if (!verifyTls)
        {
#pragma warning disable CA5359 // A server the admin chose not to check (Admin → Servers: Check the certificate off).
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
#pragma warning restore CA5359
        }
        else if (trusts is not null)
        {
            // The system's CAs and the company's, as every other client of the app.
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) => trusts(certificate, errors);
        }
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestVersion = HttpVersion.Version11, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        if (key is { Length: > 0 })
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        (_url, _model) = (baseUrl.TrimEnd('/') + "/chat/completions", model);
    }

    public void Dispose() => _client.Dispose();

    public async Task<LoadReply> SendAsync(LoadCall request, Action firstToken, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = _model, ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = request.Prompt }), ["max_tokens"] = request.MaxTokens, ["stream"] = request.Stream,
        };
        if (request.Stream)
        {
            body["stream_options"] = new JsonObject { ["include_usage"] = true };
        }
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
            using var res = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!res.IsSuccessStatusCode)
            {
                return new LoadReply(0, LoadErrors.Status((int)res.StatusCode));
            }
            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            if (!request.Stream)
            {
                var whole = await JsonNode.ParseAsync(stream, cancellationToken: ct);
                firstToken();
                return new LoadReply(whole?["usage"]?["completion_tokens"]?.GetValue<int>() ?? 0);
            }
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var (words, tokens, finished) = (0, 0, false);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    continue;
                }
                var data = line.AsSpan(5).Trim();
                if (data.SequenceEqual("[DONE]"))
                {
                    finished = true;
                    break;
                }
                var chunk = JsonNode.Parse(data.ToString());
                if (chunk?["usage"]?["completion_tokens"] is { } used)
                {
                    tokens = used.GetValue<int>();
                }
                if (chunk?["choices"] is JsonArray { Count: > 0 } choices && choices[0]?["delta"] is JsonObject delta
                    && (delta["content"]?.ToString() is { Length: > 0 } || delta["reasoning_content"]?.ToString() is { Length: > 0 } || delta["tool_calls"] is not null))
                {
                    if (words++ == 0)
                    {
                        firstToken();
                    }
                }
            }
            return !finished ? new LoadReply(tokens > 0 ? tokens : words, "stream_cut") : words == 0 ? new LoadReply(0, "empty") : new LoadReply(tokens > 0 ? tokens : words);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new LoadReply(0, LoadErrors.Of(e));
        }
    }
}

/// <summary>
/// A target whose model is asked only in its working hours: the run ends as they do. A request straight to an engine has nothing
/// else before it, and llama.cpp's router loads a model to answer one.
/// </summary>
public sealed class OpenHoursTarget(ILoadTarget target, string model, Models.WorkingHoursBook hours) : ILoadTarget
{
    public Task<LoadReply> SendAsync(LoadCall request, Action firstToken, CancellationToken ct) =>
        hours.Refuse(model, "load test") is { } closed ? throw new Models.ModelClosedException(closed) : target.SendAsync(request, firstToken, ct);
}
