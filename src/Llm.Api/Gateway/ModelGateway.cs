// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Llm.Api.Chat;
using Llm.Api.Models;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Gateway;

/// <summary>Who a call is for, as the ledger books it: the person, where in the app it came from, its tag, chat and project.</summary>
/// <param name="Source">What the model is used for: an agent, an automation, a review… Every call says it: there is no default, so a new feature that
/// asks a model cannot be built without saying what it is.</param>
/// <param name="Booked">Told the call's line once it is written for the ledger (an API key's tokens then count to its minute).</param>
/// <param name="ProjectSource">How <paramref name="Project"/> was named: header (X-Arena-Project), metadata (metadata.project); else a tag.</param>
/// <param name="Protocol">The API it was asked in: openai, anthropic, responses or completions.</param>
/// <param name="Memories">The company memories it was given, by their ids.</param>
/// <param name="Line">The request log's line for this call: the ledger's line takes its id, so the two are one request.</param>
public sealed record GatewayCaller(string Person, ModelSource Source, string Surface = "chat", string? Tag = null, Guid? Conversation = null, Guid? Project = null, string? KeyHash = null,
    string? KeyAlias = null, Action<GatewayRequest>? Booked = null, string? ProjectSource = null, string Protocol = "openai", Guid? Line = null, IReadOnlyList<string>? Memories = null);

/// <summary>
/// The app's own model gateway: a chat completion sent straight to where its model is answered (llama.cpp's router, a copy
/// of a vLLM or SGLang model, another GPU server), shaped for it (each engine's own fields only), balanced over a pool's
/// copies by what each is busy with, its fallback asked when the first cannot take it, and booked in the app's ledger
/// (gateway.requests) as it ends: tokens, cost at the model's prices, the first token's time, how it ended. The body passes
/// through as it comes; the usage is read beside it.
/// </summary>
public sealed partial class ModelGateway(IServiceScopeFactory scopes, IHttpClientFactory clients, IOptions<EngineOptions> engine,
    TimeProvider clock, ILogger<ModelGateway> logger, GatewayMetrics metrics, IOptionsMonitor<GatewayTimeoutOptions> timeouts, WorkingHoursBook hours) : IDisposable
{
    /// <summary>The client that checks certificates; and the one for an https server whose certificate is not checked (VerifyTls off).</summary>
    public const string Upstream = "gateway-upstream";
    public const string UpstreamUnchecked = "gateway-upstream-unchecked";

    /// <summary>How long a route table is used before it is built again (a change rebuilds it at once: <see cref="Invalidate"/>).</summary>
    public static readonly TimeSpan RoutesFor = TimeSpan.FromSeconds(30);

    private (List<Deployment> Routes, DateTimeOffset At)? _table;
    private readonly SemaphoreSlim _building = new(1, 1);
    private readonly ConcurrentDictionary<string, int> _busy = new(StringComparer.Ordinal);
    private readonly LedgerQueue _queue = new();

    private Channel<GatewayRequest> _ledger => _queue.Channel;

    /// <summary>
    /// The ledger's lines on their way: the channel the writer reads, and how many are booked and not saved yet (being
    /// counted, in it, or in a batch being saved): what FlushAsync waits for. A database that is away is waited for; past
    /// <see cref="MostWaiting"/> lines, new ones are dropped (and counted in the log).
    /// </summary>
    private sealed class LedgerQueue
    {
        public long Unsaved;
        public readonly Channel<GatewayRequest> Channel = System.Threading.Channels.Channel.CreateUnbounded<GatewayRequest>();
    }

    private const int MostWaiting = 200_000;
    private Task? _writer;

    /// <summary>A line for the ledger, counted for the metrics as it goes.</summary>
    private void Write(GatewayRequest row)
    {
        metrics.Booked(row);
        if (_ledger.Reader.Count >= MostWaiting)
        {
            LogNotBooked(logger, 1, "too many lines wait to be written");
            return;
        }
        Interlocked.Increment(ref _queue.Unsaved);
        if (!_ledger.Writer.TryWrite(row))
        {
            Interlocked.Decrement(ref _queue.Unsaved);
        }
    }

    /// <summary>The gateway's metrics as Prometheus reads them.</summary>
    public string Metrics() => metrics.Render(_busy.GroupBy(b => b.Key.Split('|')[0]).ToDictionary(g => g.Key, g => g.Sum(x => x.Value)), _ledger.Reader.Count);

    /// <summary>
    /// The model gateway's own health (Admin → Overview, Mode own): each server its routes send to asked as each kind is
    /// (llama.cpp, vLLM and SGLang: /health; another server: /v1/models): ok when every chat model's server answers.
    /// </summary>
    public async Task<(bool Ok, string Detail)> HealthAsync(CancellationToken ct)
    {
        List<Deployment> routes;
        try
        {
            routes = await TableAsync(false, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return (false, "its routes cannot be read: " + e.Message);
        }
        var servers = routes.Where(r => r.CopyOf is null || r.Mode == "chat").GroupBy(r => r.BaseUrl).Select(g => g.First()).ToList();
        var down = new List<string>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(servers.Select(async d =>
        {
            var root = d.BaseUrl.EndsWith("/v1", StringComparison.Ordinal) ? d.BaseUrl[..^3] : d.BaseUrl;
            var url = d.Kind is Deployment.LlamaCpp || Llm.Core.Models.EngineKinds.Priority(d.Kind) ? root + "/health" : d.BaseUrl.TrimEnd('/') + "/models";
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if ((d.EngineKey ? engine.Value.ApiKey : d.Key) is { Length: > 0 } bearer)
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                }
                using var res = await clients.CreateClient(d.VerifyTls == false ? UpstreamUnchecked : Upstream).SendAsync(req, limit.Token);
                if ((int)res.StatusCode >= 500 && d.Mode == "chat")
                {
                    lock (down)
                    {
                        down.Add(d.Name);
                    }
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                if (d.Mode == "chat")
                {
                    lock (down)
                    {
                        down.Add(d.Name);
                    }
                }
            }
        }));
        return down.Count == 0
            ? (true, $"in the app: {routes.Count(r => r.CopyOf is null)} models on {servers.Count} servers · {sw.ElapsedMilliseconds} ms")
            : (false, $"in the app: {string.Join(", ", down.Distinct().Order())} not answering");
    }

    public void Dispose()
    {
        _ledger.Writer.TryComplete();
        _building.Dispose();
    }

    /// <summary>A request refused before anything was sent, in the ledger with why (it counts as no request and no failure).</summary>
    /// <summary>A request that was let in and then failed away from the gateway (a key's media job): its line, costing nothing.</summary>
    public void Failed(GatewayCaller caller, string model, string call, string error)
    {
        EnsureWriter();
        var row = Row(caller, model, null, null, 1, clock.GetUtcNow());
        (row.Call, row.Status, row.HttpStatus, row.Error, row.EndedAt) = (call, GatewayRequest.Failed, 400, Short(error), row.StartedAt);
        Write(row);
    }

    public void Refused(GatewayCaller caller, string? model, int status, string reason, string message, string state = GatewayRequest.Refused)
    {
        EnsureWriter();
        var row = Row(caller, model ?? "", null, null, 0, clock.GetUtcNow());
        (row.Status, row.HttpStatus, row.Refusal, row.Error, row.EndedAt) = (state, (short)status, reason.Length <= 32 ? reason : reason[..32], Short(message), row.StartedAt);
        Write(row);
    }

    /// <summary>The routes are built again at the next call (a model loaded, a server or price changed).</summary>
    public void Invalidate() => _table = null;

    /// <summary>Every route now (the models API lists them).</summary>
    public Task<List<Deployment>> AllRoutesAsync(CancellationToken ct) => TableAsync(false, ct);

    /// <summary>The deployments answering a name, the table built again once when none does (a model just added).</summary>
    public async Task<List<Deployment>> RoutesForAsync(string name, CancellationToken ct)
    {
        var table = await TableAsync(false, ct);
        var found = table.Where(d => d.Name == name).ToList();
        if (found.Count == 0)
        {
            found = [.. (await TableAsync(true, ct)).Where(d => d.Name == name)];
        }
        return found;
    }

    private async Task<List<Deployment>> TableAsync(bool fresh, CancellationToken ct)
    {
        if (!fresh && _table is { } t && clock.GetUtcNow() - t.At < RoutesFor)
        {
            return t.Routes;
        }
        await _building.WaitAsync(ct);
        try
        {
            if (!fresh && _table is { } again && clock.GetUtcNow() - again.At < RoutesFor)
            {
                return again.Routes;
            }
            await using var scope = scopes.CreateAsyncScope();
            var routes = await scope.ServiceProvider.GetRequiredService<GatewayRoutes>().BuildAsync(ct);
            _table = (routes, clock.GetUtcNow());
            return routes;
        }
        finally
        {
            _building.Release();
        }
    }

    /// <summary>
    /// The copy a request goes to: of those not at their most at once, the least busy for its share (its weight); when all
    /// are full, the least busy all the same (the engine queues it).
    /// </summary>
    public Deployment Pick(IReadOnlyList<Deployment> copies)
    {
        // A copy that just refused a connection is passed over while others are up (all down: tried all the same).
        var now = clock.GetUtcNow();
        var up = copies.Where(d => !(_down.TryGetValue(Key(d), out var until) && until > now)).ToList();
        if (up.Count > 0)
        {
            copies = up;
        }
        Deployment? best = null;
        var score = double.MaxValue;
        foreach (var full in new[] { false, true })
        {
            foreach (var d in copies)
            {
                var busy = _busy.GetValueOrDefault(Key(d));
                if (!full && d.MaxParallel is { } most && busy >= most)
                {
                    continue;
                }
                var s = (double)busy / Math.Max(1, d.Weight);
                if (s < score)
                {
                    (best, score) = (d, s);
                }
            }
            if (best is not null)
            {
                return best;
            }
        }
        return copies[0];
    }

    private static string Key(Deployment d) => d.BaseUrl + "|" + d.Model;

    /// <summary>How long a copy that refused a connection is passed over (Pick), while the pool's other copies answer.</summary>
    public static TimeSpan DownFor { get; set; } = TimeSpan.FromSeconds(10);

    // The copies that refused a connection, and until when they are passed over.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _down = new(StringComparer.Ordinal);

    /// <summary>A model's working hours now, for the models API; null: it has none (always open).</summary>
    public JsonObject? HoursOf(string name, IEnumerable<Deployment> copies) => hours.View(name, copies.All(d => d.Kind == Deployment.Remote));

    /// <summary>
    /// Whether a model's copies answer: "available", or "unavailable" while every copy refused a connection lately (a request then goes to
    /// its fallback if it has one). Only what the gateway already holds: no engine is asked.
    /// </summary>
    public string StatusOf(IEnumerable<Deployment> copies)
    {
        var now = clock.GetUtcNow();
        return copies.Any(d => !(_down.TryGetValue(Key(d), out var until) && until > now)) ? "available" : "unavailable";
    }

    private void Down(Deployment d) => _down[Key(d)] = clock.GetUtcNow() + DownFor;

    /// <summary>A wait as people read it: "16 minutes", "45 seconds".</summary>
    internal static string Said(TimeSpan t) => t.TotalMinutes >= 1 && t.Seconds == 0
        ? $"{(int)t.TotalMinutes} minute{((int)t.TotalMinutes == 1 ? "" : "s")}"
        : (int)Math.Ceiling(t.TotalSeconds) is var n && n == 1 ? "1 second" : $"{(int)Math.Ceiling(t.TotalSeconds)} seconds";

    /// <summary>Every name a request gives its longest answer by: chat and text completions, Anthropic's messages, OpenAI's newer name, the Responses API.</summary>
    public static readonly string[] AnswerLimits = ["max_tokens", "max_completion_tokens", "max_output_tokens"];

    /// <summary>A whole number however it was given (parsed, or set from code as an int or a long); null for anything else.</summary>
    private static long? Whole(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number
            && long.TryParse(v.ToJsonString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>
    /// The body as this deployment takes it: its model's name there, only the fields its engine reads, usage on every
    /// stream, and a longest answer asked above the model's (its max_output_tokens) lowered to it, by whichever name it is
    /// asked: vLLM, SGLang and other servers write as long as asked, and refuse one past their window.
    /// </summary>
    public static JsonObject Shape(JsonObject body, Deployment d)
    {
        var shaped = (JsonObject)body.DeepClone();
        shaped["model"] = d.Model;
        shaped.Remove("metadata");
        shaped.Remove("fallbacks");
        if (d.Kind != Deployment.LlamaCpp)
        {
            // Only llama.cpp has slots.
            shaped.Remove("id_slot");
        }
        if (!Llm.Core.Models.EngineKinds.Priority(d.Kind))
        {
            // Only vLLM and SGLang take a priority.
            shaped.Remove("priority");
        }
        if (shaped["stream"] is JsonValue s && s.TryGetValue<bool>(out var streams) && streams)
        {
            var so = shaped["stream_options"] as JsonObject ?? new JsonObject();
            so["include_usage"] = true;
            shaped["stream_options"] = so;
            if (d.Kind == Deployment.LlamaCpp)
            {
                // Its counts with every chunk: a stream stopped early is booked with the engine's own numbers, not a guess.
                shaped["timings_per_token"] = true;
            }
        }
        if (Whole(d.Info["max_output_tokens"]) is { } most and > 0)
        {
            foreach (var name in AnswerLimits)
            {
                if (Whole(shaped[name]) is { } asked && asked > most)
                {
                    shaped[name] = most;
                }
            }
        }
        return shaped;
    }

    /// <summary>
    /// A chat completion for the app's own caller: sent to the model's deployment (else its fallbacks', in order), its
    /// response returned as it comes, booked when its stream ends or it is disposed. A refusal throws
    /// <see cref="ChatGatewayException"/> with the engine's words, after it is booked.
    /// </summary>
    public async Task<HttpResponseMessage> ChatAsync(JsonObject body, GatewayCaller caller, IReadOnlyList<string> fallbacks, CancellationToken ct, bool passErrors = false,
        string endpoint = "/chat/completions")
    {
        EnsureWriter();
        var asked = body["model"]?.GetValue<string>() ?? throw new ChatGatewayException("The request names no model.", 400);
        var names = new List<string> { asked };
        names.AddRange(fallbacks.Where(f => f != asked));
        var started = clock.GetUtcNow();
        string? lastError = null;
        int? lastStatus = null;
        short attempts = 0;
        Deployment? last = null;
        ClosedModel? shut = null;
        foreach (var name in names)
        {
            // Outside its working hours: nothing is sent, as llama.cpp's router would load it to answer.
            if (hours.ClosedNow(name) is { } closed)
            {
                shut ??= closed;
                continue;
            }
            var copies = await RoutesForAsync(name, ct);
            if (copies.Count == 0)
            {
                lastError ??= $"There is no model {name}.";
                lastStatus ??= 404;
                continue;
            }
            // Each copy of the model at most once: one not reached, or that cannot take it now (502, 503, 504), passes the
            // request to another before the model's fallback is asked. Never once its answer started.
            var tried = new HashSet<string>(StringComparer.Ordinal);
            var refused = false;
            while (!refused && copies.Where(c => !tried.Contains(Key(c))).ToList() is { Count: > 0 } left)
            {
                var d = Pick(left);
                tried.Add(Key(d));
                attempts++;
                last = d;
                var key = Key(d);
                _busy.AddOrUpdate(key, 1, (_, n) => n + 1);
                var released = false;
                void Release()
                {
                    if (!released)
                    {
                        released = true;
                        _busy.AddOrUpdate(key, 0, (_, n) => Math.Max(0, n - 1));
                    }
                }
                HttpResponseMessage res;
                // The longest wait for the answer to start (its prompt read, a long one too), then the longest pause in it.
                var (firstByte, idle) = (timeouts.CurrentValue.FirstByteTimeout, timeouts.CurrentValue.IdleTimeout);
                var sent = clock.GetUtcNow();
                // Timed by the gateway's clock (the system's; a test's own), as everything else here is.
                using var timer = new CancellationTokenSource(firstByte, clock);
                using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, d.BaseUrl.TrimEnd('/') + endpoint)
                    {
                        Content = new StringContent(Shape(body, d).ToJsonString(), Encoding.UTF8, "application/json"),
                    };
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                    if ((d.EngineKey ? engine.Value.ApiKey : d.Key) is { Length: > 0 } bearer)
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                    }
                    res = await clients.CreateClient(d.VerifyTls == false ? UpstreamUnchecked : Upstream).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, waiting.Token);
                }
                catch (HttpRequestException ex)
                {
                    // Not reached (the engine restarting, a server down): another copy, else its fallback, when there is one.
                    Release();
                    Down(d);
                    (lastError, lastStatus) = ($"The model server could not be reached: {ex.Message}", 502);
                    continue;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // No answer in time: another copy, else its fallback (nothing has reached the caller yet).
                    Release();
                    (lastError, lastStatus) = ($"The model did not start its answer within {Said(firstByte)}.", 504);
                    continue;
                }
                catch (OperationCanceledException)
                {
                    // The caller went away while the model read its prompt: asked of the engine, so booked.
                    Release();
                    var gone = Row(caller, name, d, name == asked ? null : asked, attempts, started);
                    (gone.Status, gone.HttpStatus) = (GatewayRequest.Stopped, 499);
                    if (endpoint != "/chat/completions")
                    {
                        gone.Call = "completion";
                    }
                    Book(gone, new SseMeter(clock), d, false, caller, body);
                    throw;
                }
                catch
                {
                    Release();
                    throw;
                }
                if (res.IsSuccessStatusCode)
                {
                    var meter = new SseMeter(clock);
                    var row = Row(caller, name, d, name == asked ? null : asked, attempts, started);
                    if (endpoint != "/chat/completions")
                    {
                        row.Call = "completion";
                    }
                    var inner = new TimedStream(await res.Content.ReadAsStreamAsync(ct), meter, clock, firstByte - (clock.GetUtcNow() - sent), firstByte, idle);
                    var metered = new MeteredStream(inner, meter, ended =>
                    {
                        Release();
                        Book(row, meter, d, ended, caller, body);
                    });
                    var content = new StreamContent(metered);
                    foreach (var h in res.Content.Headers)
                    {
                        content.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    }
                    res.Content = content;
                    return res;
                }
                string text;
                using (res)
                {
                    text = await res.Content.ReadAsStringAsync(ct);
                }
                Release();
                (lastError, lastStatus) = (text, (int)res.StatusCode);
                // A server that cannot take it now (restarting, overloaded, gone): another copy, else its fallback. Anything else is the request's.
                if ((int)res.StatusCode is 502 or 503 or 504)
                {
                    continue;
                }
                refused = true;
            }
            if (refused)
            {
                break;
            }
        }
        if (last is null && shut is not null)
        {
            throw OutOfHours(caller, shut);
        }
        var failed = Row(caller, asked, last, last is not null && last.Name != asked ? asked : null, attempts, started);
        failed.Status = GatewayRequest.Failed;
        failed.HttpStatus = (short)(lastStatus ?? 500);
        failed.Error = Short(RequestLogWriter.ErrorOf(lastError ?? "") ?? lastError);
        failed.EndedAt = clock.GetUtcNow();
        failed.DurationMs = (int)(failed.EndedAt - started).TotalMilliseconds;
        Write(failed);
        // An API caller gets the engine's own error as it came (its status and body: the context's size, its own words).
        if (passErrors && lastStatus is { } code and not 404 && lastError is { } said)
        {
            return new HttpResponseMessage((System.Net.HttpStatusCode)code) { Content = new StringContent(said, Encoding.UTF8, "application/json") };
        }
        throw lastStatus == 404 && lastError?.StartsWith("There is no model", StringComparison.Ordinal) == true
            ? new ChatGatewayException(lastError, 404)
            : ChatGatewayException.From(lastError ?? "", lastStatus);
    }

    /// <summary>A call for a model outside its working hours, in the ledger as refused and counted for the audit log.</summary>
    private ChatGatewayException OutOfHours(GatewayCaller caller, ClosedModel closed)
    {
        hours.Refuse(closed.Model, caller.Surface);
        Refused(caller, closed.Model, 503, "out_of_hours", closed.Message);
        return ChatGatewayException.OutOfHours(closed);
    }

    /// <summary>
    /// A picture, a transcription or speech: sent to the model's server (the app's picture or speech server), booked at its
    /// price (per picture made, per second of sound heard, per character read aloud) under its credit kind, once its answer
    /// has ended. A transcription's answer is read whole (its length prices it), a picture's too (the pictures in it are
    /// counted); speech passes on as it is made, and is booked when it ends: done, failed or stopped. A refusal throws
    /// <see cref="ChatGatewayException"/>, or, with <paramref name="passErrors"/>, comes back as the server sent it.
    /// </summary>
    public async Task<HttpResponseMessage> MediaAsync(string path, string model, Func<HttpContent> content, string accept, GatewayCaller caller, CancellationToken ct,
        int pictures = 0, int characters = 0, bool passErrors = false)
    {
        EnsureWriter();
        if (hours.ClosedNow(model) is { } closed)
        {
            throw OutOfHours(caller, closed);
        }
        var call = path.Contains("/images/", StringComparison.Ordinal) ? "image" : path.EndsWith("/speech", StringComparison.Ordinal) ? "speech" : "transcription";
        var started = clock.GetUtcNow();
        var row = Row(caller, model, null, null, 1, started);
        row.Call = call;
        row.CreditKind = call == "image" ? "pictures" : "speech";
        var booked = 0;
        void End(string status, int http, string? error = null)
        {
            if (Interlocked.Exchange(ref booked, 1) != 0)
            {
                return;
            }
            (row.Status, row.HttpStatus, row.Error, row.EndedAt) = (status, (short)http, Short(error), clock.GetUtcNow());
            row.DurationMs = (int)Math.Max(0, (row.EndedAt - started).TotalMilliseconds);
            Write(row);
            caller.Booked?.Invoke(row);
        }
        var copies = await RoutesForAsync(model, ct);
        if (copies.Count == 0)
        {
            End(GatewayRequest.Failed, 404, $"There is no model {model}.");
            throw new ChatGatewayException($"There is no model {model}.", 404);
        }
        try
        {
            // A copy not reached passes it to another (the body made again for each), as a chat's does.
            Deployment d;
            HttpResponseMessage res;
            var tried = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                d = Pick([.. copies.Where(c => !tried.Contains(Key(c)))]);
                tried.Add(Key(d));
                row.Attempts = (short)tried.Count;
                row.Deployment = Uri.TryCreate(d.BaseUrl, UriKind.Absolute, out var u) ? u.Authority : d.BaseUrl;
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, d.BaseUrl.TrimEnd('/') + (path.StartsWith("/v1/", StringComparison.Ordinal) ? path[3..] : path)) { Content = await RenameAsync(content(), d.Model) };
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
                    if ((d.EngineKey ? engine.Value.ApiKey : d.Key) is { Length: > 0 } bearer)
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                    }
                    res = await clients.CreateClient(d.VerifyTls == false ? UpstreamUnchecked : Upstream).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    break;
                }
                catch (HttpRequestException ex)
                {
                    Down(d);
                    if (tried.Count < copies.Count)
                    {
                        continue;
                    }
                    End(GatewayRequest.Failed, 502, ex.Message);
                    throw new ChatGatewayException("The model server could not be reached: " + ex.Message, 502);
                }
            }
            decimal Unit(string k) => d.Params[k] is JsonValue v && v.TryGetValue<decimal>(out var x) ? x : 0m;
            if (!res.IsSuccessStatusCode)
            {
                var said = await res.Content.ReadAsStringAsync(ct);
                res.Dispose();
                End(GatewayRequest.Failed, (int)res.StatusCode, RequestLogWriter.ErrorOf(said) ?? said);
                return passErrors ? new HttpResponseMessage(res.StatusCode) { Content = new StringContent(said, Encoding.UTF8, "application/json") } : throw ChatGatewayException.From(said, (int)res.StatusCode);
            }
            row.UnitPrice = Unit(call switch { "speech" => "input_cost_per_character", "image" => "input_cost_per_image", _ => "input_cost_per_second" });
            if (call == "speech")
            {
                row.Characters = characters;
                row.Cost = characters * Unit("input_cost_per_character");
                var type = res.Content.Headers.ContentType;
                var sound = new EndedStream(await res.Content.ReadAsStreamAsync(ct), (whole, failure) =>
                {
                    if (failure is not null)
                    {
                        row.Cost = 0;
                        End(GatewayRequest.Failed, 502, "The sound broke off: " + failure);
                    }
                    else
                    {
                        End(whole ? GatewayRequest.Done : GatewayRequest.Stopped, whole ? 200 : 499);
                    }
                });
                res.Content = new StreamContent(sound);
                res.Content.Headers.ContentType = type;
                return res;
            }
            if (call == "transcription" && res.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                // Words as they are heard: priced by the length the server's last event tells.
                var type = res.Content.Headers.ContentType;
                var heard = new MemoryStream();
                var events = new EndedStream(await res.Content.ReadAsStreamAsync(ct), (whole, failure) =>
                {
                    row.Seconds = MediaStreams.Transcript(heard.ToArray()).Seconds;
                    row.Cost = failure is null ? (decimal)(row.Seconds ?? 0) * Unit("input_cost_per_second") : 0;
                    row.UsageEstimated = row.Seconds is null;
                    End(failure is not null ? GatewayRequest.Failed : whole ? GatewayRequest.Done : GatewayRequest.Stopped, failure is not null ? 502 : whole ? 200 : 499,
                        failure is not null ? "The words broke off: " + failure : null);
                }) { Copy = heard };
                res.Content = new StreamContent(events);
                res.Content.Headers.ContentType = type;
                return res;
            }
            var bytes = await res.Content.ReadAsByteArrayAsync(ct);
            var headers = res.Content.Headers.ContentType;
            res.Content = new ByteArrayContent(bytes);
            res.Content.Headers.ContentType = headers;
            JsonNode? answer = null;
            try
            {
                answer = JsonNode.Parse(bytes);
            }
            catch (JsonException)
            {
                // Not JSON: priced by what was asked.
            }
            if (call == "transcription")
            {
                row.Seconds = answer?["duration"] is JsonValue dv && dv.TryGetValue<double>(out var seconds) ? seconds : null;
                row.Cost = (decimal)(row.Seconds ?? 0) * Unit("input_cost_per_second");
            }
            else
            {
                // The pictures that came back, not those asked for.
                row.Pictures = answer?["data"] is JsonArray made ? made.Count : Math.Max(1, pictures);
                row.Cost = row.Pictures.Value * Unit("input_cost_per_image");
            }
            End(GatewayRequest.Done, 200);
            return res;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            End(GatewayRequest.Stopped, 499);
            throw;
        }
        catch (IOException ex)
        {
            End(GatewayRequest.Failed, 502, ex.Message);
            throw new ChatGatewayException("The model server's answer broke off: " + ex.Message, 502);
        }
    }

    /// <summary>The request's model named as its server knows it: a JSON body's "model", a form's model field.</summary>
    private static async Task<HttpContent> RenameAsync(HttpContent content, string model)
    {
        switch (content)
        {
            case MultipartFormDataContent form:
                var renamed = new MultipartFormDataContent();
                foreach (var part in form)
                {
                    if (part.Headers.ContentDisposition?.Name?.Trim('"') == "model")
                    {
                        renamed.Add(new StringContent(model), "model");
                        continue;
                    }
                    renamed.Add(part);
                }
                return renamed;
            case StringContent or ByteArrayContent when content.Headers.ContentType?.MediaType == "application/json":
                var text = await content.ReadAsStringAsync();
                if (JsonNode.Parse(text) is JsonObject o)
                {
                    o["model"] = model;
                    return new StringContent(o.ToJsonString(), Encoding.UTF8, "application/json");
                }
                return content;
            default:
                return content;
        }
    }

    private static string? Short(string? s) => s is null ? null : s.Length <= 500 ? s : s[..499] + "…";

    private static GatewayRequest Row(GatewayCaller caller, string model, Deployment? d, string? fallbackFrom, short attempts, DateTimeOffset started) => new()
    {
        Id = caller.Line ?? Guid.CreateVersion7(), StartedAt = started, Surface = caller.Surface, Call = "chat", Protocol = caller.Protocol, CreditKind = caller.Surface is "api" or "studio" ? "api" : "chat",
        Person = caller.Person.Trim().ToLowerInvariant(),
        KeyHash = caller.KeyHash, KeyAlias = caller.KeyAlias ?? Chat.ChatKey.Alias, Tag = caller.Tag,
        SourceKind = caller.Source.Kind, SourceRef = caller.Source.Ref, SourceName = caller.Source.Name, SourceMemories = [.. caller.Memories ?? []], ConversationId = caller.Conversation, ProjectId = caller.Project,
        ProjectSource = caller.Project is null ? null : caller.ProjectSource,
        Model = model, Deployment = d is null ? null : Uri.TryCreate(d.BaseUrl, UriKind.Absolute, out var u) ? u.Authority : d.BaseUrl,
        FallbackFrom = fallbackFrom, Attempts = attempts, Status = GatewayRequest.Done, HttpStatus = 200,
    };

    /// <summary>
    /// The call's line in the ledger, as its answer ended (<paramref name="whole"/>: to its end, else the caller went away).
    /// The tokens are the engine's own (its usage, else llama.cpp's counts on the chunks that came); what it never said is
    /// counted by its tokenizer (else about four characters a token), and the line is marked estimated.
    /// </summary>
    private void Book(GatewayRequest row, SseMeter meter, Deployment d, bool whole, GatewayCaller caller, JsonObject asked)
    {
        row.EndedAt = clock.GetUtcNow();
        row.DurationMs = (int)Math.Max(0, (row.EndedAt - row.StartedAt).TotalMilliseconds);
        row.FirstTokenAt = meter.FirstToken;
        (row.PromptTokens, row.CachedTokens, row.CompletionTokens) = (meter.Prompt, meter.Cached, meter.Completion);
        row.ReasoningTokens = meter.Reasoning;
        row.UsageEstimated = !meter.Usage && !meter.Timed;
        if (meter.Error is null && whole && meter.CutShort)
        {
            meter.Fail("The answer broke off: the model server closed it before its end.");
        }
        if (meter.Error is { } error)
        {
            (row.Status, row.HttpStatus, row.Error) = (GatewayRequest.Failed, 502, Short(RequestLogWriter.ErrorOf(error) ?? error));
        }
        else if (!whole)
        {
            (row.Status, row.HttpStatus) = (GatewayRequest.Stopped, 499);
        }
        var count = row.UsageEstimated;
        var think = meter.Reasoning is null && meter.Thought.Length > 0;
        if (!count && !think)
        {
            Finish(row, d, caller);
            return;
        }
        Interlocked.Increment(ref _queue.Unsaved);
        _ = Task.Run(async () =>
        {
            try
            {
                if (count)
                {
                    row.PromptTokens = await CountPromptAsync(d, asked, CancellationToken.None) ?? Rough(PromptChars(asked));
                    var said = meter.Said + meter.Thought;
                    row.CompletionTokens = said.Length == 0 ? 0 : await CountTextAsync(d, said, CancellationToken.None) ?? Rough(meter.Characters);
                }
                if (think)
                {
                    row.ReasoningTokens = Math.Min(row.CompletionTokens, await CountTextAsync(d, meter.Thought, CancellationToken.None) ?? Rough(meter.Thought.Length));
                }
                Finish(row, d, caller);
            }
            finally
            {
                Interlocked.Decrement(ref _queue.Unsaved);
            }
        });
    }

    private void Finish(GatewayRequest row, Deployment d, GatewayCaller caller)
    {
        (row.PriceInput, row.PriceCached, row.PriceOutput) = (d.Price?.Input, d.Price?.CachedInput, d.Price?.Output);
        row.Cost = (d.Price ?? new TokenPrice(0, 0, 0)).Cost(row.PromptTokens, row.CachedTokens, row.CompletionTokens);
        Write(row);
        try
        {
            caller.Booked?.Invoke(row);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            LogNotBooked(logger, 1, ex.Message);
        }
    }

    private static int Rough(long characters) => (int)Math.Min(int.MaxValue, Math.Ceiling(characters / 4.0));

    /// <summary>A request's prompt in characters, its pictures and sound left out (their data is not words).</summary>
    private static long PromptChars(JsonObject asked)
    {
        long Count(JsonNode? n) => n switch
        {
            JsonValue v => v.TryGetValue<string>(out var t) && !t.StartsWith("data:", StringComparison.Ordinal) ? t.Length : 0,
            JsonArray a => a.Sum(Count),
            JsonObject o => o.Where(p => p.Key != "input_audio").Sum(p => Count(p.Value)),
            _ => 0,
        };
        return Count(asked["messages"]) + Count(asked["tools"]) + Count(asked["prompt"]);
    }

    /// <summary>
    /// A request's prompt as its engine counts it (llama.cpp: its chat template applied, then tokenized; vLLM and SGLang:
    /// tokenized with the messages); null when the server has no tokenizer to ask, or does not answer in time.
    /// </summary>
    public async Task<int?> CountPromptAsync(Deployment d, JsonObject chat, CancellationToken ct)
    {
        if (chat["messages"] is not JsonArray messages)
        {
            return chat["prompt"] is JsonValue v && v.TryGetValue<string>(out var text) ? await CountTextAsync(d, text, ct) : null;
        }
        var body = new JsonObject { ["model"] = d.Model, ["messages"] = messages.DeepClone() };
        if (chat["tools"] is { } tools)
        {
            body["tools"] = tools.DeepClone();
        }
        if (d.Kind == Deployment.LlamaCpp)
        {
            var prompt = (await AskAsync(d, "/apply-template", body, ct))?["prompt"]?.ToString();
            return prompt is null ? null : await CountTextAsync(d, prompt, ct);
        }
        return Llm.Core.Models.EngineKinds.Priority(d.Kind) ? (await AskAsync(d, "/tokenize", body, ct))?["count"]?.GetValue<int>() : null;
    }

    /// <summary>A text in its model's tokens; null when the server has no tokenizer to ask, or does not answer in time.</summary>
    public async Task<int?> CountTextAsync(Deployment d, string text, CancellationToken ct)
    {
        if (d.Kind == Deployment.LlamaCpp)
        {
            return ((await AskAsync(d, "/tokenize", new JsonObject { ["model"] = d.Model, ["content"] = text }, ct))?["tokens"] as JsonArray)?.Count;
        }
        return Llm.Core.Models.EngineKinds.Priority(d.Kind)
            ? (await AskAsync(d, "/tokenize", new JsonObject { ["model"] = d.Model, ["prompt"] = text }, ct))?["count"]?.GetValue<int>()
            : null;
    }

    /// <summary>A question to a model's server beside its completions; null when it does not answer it.</summary>
    private async Task<JsonNode?> AskAsync(Deployment d, string path, JsonObject body, CancellationToken ct)
    {
        if (!hours.MayLoad(d.Name))
        {
            // llama.cpp's router would load it to count (an answer cut at closing is booked after the model is gone).
            return null;
        }
        var root = d.BaseUrl.EndsWith("/v1", StringComparison.Ordinal) ? d.BaseUrl[..^3] : d.BaseUrl;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            using var req = new HttpRequestMessage(HttpMethod.Post, root + path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
            if ((d.EngineKey ? engine.Value.ApiKey : d.Key) is { Length: > 0 } bearer)
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            }
            using var res = await clients.CreateClient(d.VerifyTls == false ? UpstreamUnchecked : Upstream).SendAsync(req, limit.Token);
            return res.IsSuccessStatusCode ? JsonNode.Parse(await res.Content.ReadAsStringAsync(limit.Token)) : null;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private void EnsureWriter()
    {
        if (_writer is null)
        {
            lock (_ledger)
            {
                _writer ??= Task.Run(WriteAsync);
            }
        }
    }

    /// <summary>The ledger's lines written behind the calls, a few at a time: the person and the chat's project found as LedgerImport finds them.</summary>
    private async Task WriteAsync()
    {
        var batch = new List<GatewayRequest>();
        while (await _ledger.Reader.WaitToReadAsync())
        {
            batch.Clear();
            while (batch.Count < 200 && _ledger.Reader.TryRead(out var row))
            {
                batch.Add(row);
            }
            await SaveAsync(batch);
            Interlocked.Add(ref _queue.Unsaved, -batch.Count);
        }
    }

    /// <summary>How long to wait before asking the database again, and how many times, before a batch is given up on.</summary>
    public static TimeSpan RetryAfter { get; set; } = TimeSpan.FromSeconds(2);

    private const int Tries = 30;

    /// <summary>
    /// A batch saved: a database that does not answer is asked again (about five minutes in all), and a line it will not
    /// take is found by saving them one by one, so one bad line never costs the others.
    /// </summary>
    private async Task SaveAsync(List<GatewayRequest> batch)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var emails = batch.Select(r => r.Person).OfType<string>().Distinct().Select(e => e.ToUpperInvariant()).ToList();
                var people = await db.Users.AsNoTracking().Where(u => u.NormalizedEmail != null && emails.Contains(u.NormalizedEmail))
                    .Select(u => new { u.Id, u.NormalizedEmail }).ToDictionaryAsync(u => u.NormalizedEmail!, u => u.Id);
                // A line that knows its person by their id alone (ModelGateway.Direct).
                var ids = batch.Where(r => r.Person is null).Select(r => r.UserId).OfType<Guid>().Distinct().ToList();
                if (ids.Count > 0)
                {
                    foreach (var u in await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.NormalizedEmail != null).Select(u => new { u.Id, u.Email, u.NormalizedEmail }).ToListAsync())
                    {
                        people[u.NormalizedEmail!] = u.Id;
                        foreach (var r in batch.Where(r => r.Person is null && r.UserId == u.Id))
                        {
                            r.Person = u.Email!.ToLowerInvariant();
                        }
                    }
                }
                var tags = new List<(string?, string?)>();
                var named = batch.Select(r => (r.ConversationId, r.ProjectId, r.ProjectSource)).ToList();
                foreach (var r in batch)
                {
                    r.UserId = r.Person is { } p && people.TryGetValue(p.ToUpperInvariant(), out var id) ? id : null;
                    tags.Add((r.ConversationId?.ToString(), r.ProjectId?.ToString()));
                    (r.ConversationId, r.ProjectId) = (null, null);
                }
                try
                {
                    await Projects.ProjectTags.ResolveAsync(db, scope.ServiceProvider.GetRequiredService<Access.AccessService>(), batch, tags, default);
                }
                catch
                {
                    // Asked again, the line still names what it named.
                    for (var i = 0; i < batch.Count; i++)
                    {
                        (batch[i].ConversationId, batch[i].ProjectId, batch[i].ProjectSource) = named[i];
                    }
                    throw;
                }
                await scope.ServiceProvider.GetRequiredService<Billing>().ChargeAsync(batch, default);
                db.GatewayRequests.AddRange(batch);
                await db.SaveChangesAsync();
                return;
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { IsTransient: false })
            {
                if (batch.Count == 1)
                {
                    LogNotBooked(logger, 1, ex.InnerException.Message);
                    return;
                }
                foreach (var row in batch)
                {
                    await SaveAsync([row]);
                }
                return;
            }
            catch (Exception ex) when (ex is DbUpdateException or Npgsql.NpgsqlException or InvalidOperationException or TimeoutException)
            {
                if (attempt >= Tries)
                {
                    LogNotBooked(logger, batch.Count, ex.Message);
                    return;
                }
                await Task.Delay(RetryAfter < TimeSpan.FromSeconds(10) ? RetryAfter * Math.Min(attempt, 5) : RetryAfter);
            }
        }
    }

    /// <summary>Every line booked so far is in the ledger (tests, and a replica stopping).</summary>
    public async Task FlushAsync(CancellationToken ct)
    {
        // Until every line booked before now is saved (or given up on): counted, not guessed from the channel, which is
        // empty while a batch it gave is still being saved. A minute at most, should the database not answer.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (Interlocked.Read(ref _queue.Unsaved) > 0 && waited.Elapsed < TimeSpan.FromMinutes(1))
        {
            await Task.Delay(10, ct);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The gateway could not book {Count} requests in the ledger: {Reason}")]
    private static partial void LogNotBooked(ILogger logger, int count, string reason);
}

/// <summary>
/// What an OpenAI-style stream says as it passes: its usage (the last chunk's, with the cached tokens, else llama.cpp's
/// timings), when its first words came, how many characters of words, and an error chunk. Only data lines are read; the
/// bytes go on untouched.
/// </summary>
public sealed class SseMeter(TimeProvider clock)
{
    private readonly StringBuilder _line = new();
    private readonly Decoder _utf8 = Encoding.UTF8.GetDecoder();

    public int Prompt { get; private set; }
    public int Cached { get; private set; }
    public int Completion { get; private set; }
    public bool Usage { get; private set; }
    /// <summary>The counts are llama.cpp's own, from the last chunk that came (no usage followed: it was stopped early).</summary>
    public bool Timed { get; private set; }
    /// <summary>The reasoning tokens the engine says it wrote; null when it does not say.</summary>
    public int? Reasoning { get; private set; }
    public bool Done { get; private set; }
    private bool _finished;
    private readonly StringBuilder _said = new();
    private readonly StringBuilder _thought = new();

    /// <summary>The answer's words and tool calls, and its thinking (each at most a million characters), to count when the engine gives no usage.</summary>
    public string Said => _said.ToString();
    public string Thought => _thought.ToString();

    /// <summary>A stream that began and never said it was finished.</summary>
    public bool CutShort => _lines && !Done && !_finished && !Usage;

    private static void Keep(StringBuilder into, string text)
    {
        if (into.Length + text.Length <= 1_000_000)
        {
            into.Append(text);
        }
    }
    public long Characters { get; private set; }
    public DateTimeOffset? FirstToken { get; private set; }
    public string? Error { get; private set; }

    /// <summary>The answer ended by the gateway (a wait past its limit): booked as failed, with why.</summary>
    public void Fail(string why) => Error ??= why;

    // A body that is not a stream (one JSON answer): kept, up to 4 MB, and read at its end.
    private readonly StringBuilder _whole = new();
    private bool _lines;

    /// <summary>The body's end: a whole JSON answer (no stream) is read for its usage and words.</summary>
    public void Finish()
    {
        if (_line.Length > 0)
        {
            Line(_line.ToString().TrimEnd('\r'));
            _line.Clear();
        }
        if (_lines || _whole.Length == 0)
        {
            return;
        }
        try
        {
            if (JsonNode.Parse(_whole.ToString()) is JsonObject answer)
            {
                Usage_(answer["usage"] as JsonObject);
                if (answer["error"] is JsonObject err)
                {
                    Error = err.ToJsonString();
                }
                var choice = answer["choices"]?[0];
                var content = (choice?["message"]?["content"] as JsonValue)?.ToString() ?? (choice?["text"] as JsonValue)?.ToString() ?? "";
                var thought = (choice?["message"]?["reasoning_content"] as JsonValue)?.ToString() ?? "";
                Keep(_said, content);
                Keep(_thought, thought);
                Characters += content.Length + thought.Length;
                Done = true;
            }
        }
        catch (JsonException)
        {
            // Not JSON: nothing to read.
        }
    }

    private void Usage_(JsonObject? u)
    {
        if (u?["prompt_tokens"] is null)
        {
            return;
        }
        Usage = true;
        Prompt = Int(u["prompt_tokens"]);
        Completion = Int(u["completion_tokens"]);
        Cached = Int(u["prompt_tokens_details"]?["cached_tokens"]);
        if (u["completion_tokens_details"]?["reasoning_tokens"] is { } reasoning)
        {
            Reasoning = Int(reasoning);
        }
    }

    public void Read(ReadOnlySpan<byte> bytes)
    {
        Span<char> chars = stackalloc char[Math.Max(1, Encoding.UTF8.GetMaxCharCount(Math.Min(bytes.Length, 4096)))];
        while (bytes.Length > 0)
        {
            var take = Math.Min(bytes.Length, 4096);
            var n = _utf8.GetChars(bytes[..take], chars, flush: false);
            bytes = bytes[take..];
            if (!_lines && _whole.Length < 4_000_000)
            {
                _whole.Append(chars[..n]);
            }
            foreach (var c in chars[..n])
            {
                if (c == '\n')
                {
                    Line(_line.ToString().TrimEnd('\r'));
                    _line.Clear();
                }
                else if (_line.Length < 1_000_000)
                {
                    _line.Append(c);
                }
            }
        }
    }

    private void Line(string line)
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal))
        {
            return;
        }
        if (!_lines)
        {
            _lines = true;
            _whole.Clear();
        }
        var data = line[5..].Trim();
        if (data == "[DONE]")
        {
            Done = true;
            return;
        }
        JsonNode? chunk;
        try
        {
            chunk = JsonNode.Parse(data);
        }
        catch (JsonException)
        {
            return;
        }
        if (chunk?["error"] is JsonObject err)
        {
            Error = err.ToJsonString();
            return;
        }
        Usage_(chunk?["usage"] as JsonObject);
        if (chunk?["timings"] is JsonObject tm && !Usage)
        {
            if (tm["prompt_n"] is { } read && tm["predicted_n"] is { } written)
            {
                Timed = true;
                (Cached, Completion) = (Int(tm["cache_n"]), Int(written));
                Prompt = Int(read) + Cached;
            }
            else if (tm["cache_n"] is { } cacheN)
            {
                Cached = Int(cacheN);
            }
        }
        else if (chunk?["timings"] is JsonObject last && Cached == 0 && last["cache_n"] is { } lastCache)
        {
            Cached = Int(lastCache);
        }
        if (chunk?["choices"] is JsonArray { Count: > 0 } ends && ends[0]?["finish_reason"] is JsonValue)
        {
            _finished = true;
        }
        if (chunk?["choices"] is JsonArray { Count: > 0 } legacy && legacy[0]?["text"] is JsonValue words && words.ToString().Length > 0)
        {
            FirstToken ??= clock.GetUtcNow();
            Keep(_said, words.ToString());
            Characters += words.ToString().Length;
        }
        if (chunk?["choices"] is JsonArray { Count: > 0 } choices && choices[0]?["delta"] is JsonObject delta)
        {
            var content = (delta["content"] as JsonValue)?.ToString() ?? "";
            var thought = (delta["reasoning_content"] as JsonValue)?.ToString() ?? "";
            var calls = string.Concat((delta["tool_calls"] as JsonArray ?? []).Select(c => c?["function"]?["name"]?.ToString() + c?["function"]?["arguments"]?.ToString()));
            Keep(_said, content + calls);
            Keep(_thought, thought);
            var said = content.Length + thought.Length + (delta["tool_calls"]?.ToJsonString().Length ?? 0);
            if (said > 0)
            {
                FirstToken ??= clock.GetUtcNow();
                Characters += said;
            }
        }
    }

    private static int Int(JsonNode? n) => n is JsonValue v ? v.TryGetValue<int>(out var i) ? i : v.TryGetValue<double>(out var d) ? (int)d : 0 : 0;
}

/// <summary>The upstream's body as it is read, each piece shown to the meter; once, at its end or its disposal, <c>ended</c> is told whether it was read whole.</summary>
/// <summary>
/// Configuration section "Gateway": how long the gateway waits on a model (Settings → API keys), the app's own calls and
/// API keys' alike. Past either, the answer is stopped and booked as failed with why; before its first byte reached the
/// caller, another copy or the model's fallback is asked first.
/// </summary>
public sealed class GatewayTimeoutOptions
{
    /// <summary>Gateway:FirstByteTimeout: the longest wait for an answer to start (a long prompt read first).</summary>
    public TimeSpan FirstByteTimeout { get; set; } = TimeSpan.FromMinutes(16);

    /// <summary>Gateway:IdleTimeout: the longest pause in an answer once it started.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(16);
}

/// <summary>
/// A model's answer read with a limit on each wait: its first bytes within what is left of the first-byte wait, then no
/// pause longer than the idle wait. A wait past its limit ends the read with an error (the request is cancelled at the
/// server) and the meter says why, so the ledger books it as failed.
/// </summary>
internal sealed class TimedStream(Stream inner, SseMeter meter, TimeProvider clock, TimeSpan firstLeft, TimeSpan firstByte, TimeSpan idle) : Stream
{
    private bool _started;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var limit = _started ? idle : firstLeft < TimeSpan.Zero ? TimeSpan.Zero : firstLeft;
        using var timer = new CancellationTokenSource(limit, clock);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            var n = await inner.ReadAsync(buffer, wait.Token);
            _started |= n > 0;
            return n;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var why = _started ? $"The model paused its answer for more than {ModelGateway.Said(idle)}: it was stopped."
                : $"The model did not start its answer within {ModelGateway.Said(firstByte)}.";
            meter.Fail(why);
            throw new IOException(why);
        }
        catch (Exception e) when (e is IOException or HttpRequestException && !cancellationToken.IsCancellationRequested)
        {
            meter.Fail($"The answer broke off: {e.Message}");
            throw;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync();
        await base.DisposeAsync();
    }
}

internal sealed class MeteredStream(Stream inner, SseMeter meter, Action<bool> ended) : Stream
{
    private int _ended;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => Seen(inner.Read(buffer, offset, count), buffer.AsSpan(offset));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var n = await inner.ReadAsync(buffer, cancellationToken);
        return Seen(n, buffer.Span);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private int Seen(int n, Span<byte> buffer)
    {
        if (n > 0)
        {
            meter.Read(buffer[..n]);
        }
        else
        {
            End(true);
        }
        return n;
    }

    private void End(bool whole)
    {
        if (Interlocked.Exchange(ref _ended, 1) == 0)
        {
            meter.Finish();
            ended(whole || meter.Done);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            End(false);
            inner.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        End(false);
        await inner.DisposeAsync();
        await base.DisposeAsync();
    }
}

/// <summary>A stream whose end is told once: read to its end, disposed before it, or broken (with why).</summary>
internal sealed class EndedStream(Stream inner, Action<bool, string?> ended) : Stream
{
    private int _ended;

    /// <summary>Where what is read is also written.</summary>
    public Stream? Copy { get; init; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            var n = await inner.ReadAsync(buffer, cancellationToken);
            if (n > 0 && Copy is { } copy)
            {
                copy.Write(buffer.Span[..n]);
            }
            if (n == 0 && buffer.Length > 0)
            {
                End(true, null);
            }
            return n;
        }
        catch (Exception e) when (e is IOException or HttpRequestException && !cancellationToken.IsCancellationRequested)
        {
            End(false, e.Message);
            throw;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private void End(bool whole, string? failure)
    {
        if (Interlocked.Exchange(ref _ended, 1) == 0)
        {
            ended(whole, failure);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            End(false, null);
            inner.Dispose();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        End(false, null);
        await inner.DisposeAsync();
        await base.DisposeAsync();
    }
}
