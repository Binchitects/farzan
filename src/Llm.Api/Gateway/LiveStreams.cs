// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Llm.Core.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Gateway;

/// <summary>
/// Live sessions: input for as long as one is open (log lines, frames, sound written down as it comes), the model's answers
/// read as server-sent events. A turn is made only while someone reads, over what came since the last one, and is let in,
/// booked and logged as any request is. With keys at /v1/streams; the person's own page at /api/streams.
/// </summary>
public static class LiveStreams
{
    public const int MostOpen = 3, MostText = 32 * 1024, MostFile = 4 * 1024 * 1024, MostItems = 5_000, Window = 24_000, Frames = 2;
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(15), Longest = TimeSpan.FromHours(4), Between = TimeSpan.FromSeconds(3), Claim = TimeSpan.FromMinutes(5);

    /// <summary>What the model answers when there is nothing worth saying: no event is sent.</summary>
    private const string Nothing = "NOTHING";

    public static void MapLiveStreams(this IEndpointRouteBuilder app)
    {
        foreach (var prefix in new[] { "/v1/streams", "/streams" })
        {
            app.MapMethods(prefix, ["POST", "OPTIONS"], (HttpContext http) => Keyed(http, OpenAsync))
                .AllowAnonymous("The OpenAI-style API: the key is checked.").DisableAntiforgery();
            app.MapMethods(prefix + "/{id:guid}/input", ["POST", "OPTIONS"], (HttpContext http, Guid id) => Keyed(http, (h, who) => InputAsync(h, who, id)))
                .AllowAnonymous("The OpenAI-style API: the key is checked.").DisableAntiforgery();
            app.MapMethods(prefix + "/{id:guid}/events", ["GET", "OPTIONS"], (HttpContext http, Guid id) => Keyed(http, (h, who) => EventsAsync(h, who, id)))
                .AllowAnonymous("The OpenAI-style API: the key is checked.");
            app.MapMethods(prefix + "/{id:guid}", ["DELETE", "OPTIONS"], (HttpContext http, Guid id) => Keyed(http, (h, who) => CloseAsync(h, who, id)))
                .AllowAnonymous("The OpenAI-style API: the key is checked.").DisableAntiforgery();
        }
        var mine = app.MapGroup("/api/streams").PersonOnly();
        mine.MapPost("", (HttpContext http) => Mine(http, OpenAsync));
        mine.MapPost("/{id:guid}/input", (HttpContext http, Guid id) => Mine(http, (h, who) => InputAsync(h, who, id)));
        mine.MapGet("/{id:guid}/events", (HttpContext http, Guid id) => Mine(http, (h, who) => EventsAsync(h, who, id)));
        mine.MapDelete("/{id:guid}", (HttpContext http, Guid id) => Mine(http, (h, who) => CloseAsync(h, who, id)));
    }

    /// <summary>Who is asking: the key's holder, or the signed-in person as the chat acts for them.</summary>
    private static async Task Keyed(HttpContext http, Func<HttpContext, KeyHolder, Task> then)
    {
        if (KeyMedia.Preflight(http))
        {
            return;
        }
        http.Response.Headers.AccessControlAllowOrigin = "*";
        var auth = http.Request.Headers.Authorization.ToString();
        var key = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : null;
        var services = http.RequestServices;
        var holder = key is { Length: > 0 } ? await services.GetRequiredService<KeyBook>().ForAsync(key, http.RequestAborted) : null;
        if (holder is null || holder.ExpiredAt(services.GetRequiredService<TimeProvider>().GetUtcNow()) || holder.Disabled || holder.ApiOff
            || Oidc.NetworkAccess.KeyRefusal(services.GetRequiredService<IConfiguration>(), http.Connection.RemoteIpAddress, holder) is not null)
        {
            await ErrorAsync(http, 401, "invalid_api_key", "Authentication Error: this API key is not known.");
            return;
        }
        await then(http, holder);
    }

    private static async Task Mine(HttpContext http, Func<HttpContext, KeyHolder, Task> then)
    {
        var services = http.RequestServices;
        var user = await services.GetRequiredService<UserManager<AppUser>>().GetUserAsync(http.User);
        if (user is null)
        {
            await ErrorAsync(http, 401, "unauthorized", "Sign in.");
            return;
        }
        await then(http, await PersonAsync(services, user, http.RequestAborted));
    }

    private static async Task<KeyHolder> PersonAsync(IServiceProvider services, AppUser user, CancellationToken ct) =>
        new("chat:" + user.Id.ToString("N"), user.Id, user.Email ?? "", user.UserName ?? "", LiveSession.Chat, Chat.ChatKey.Alias, null, null, user.IsDisabled, false, false,
            await services.GetRequiredService<Models.KeyAccess>().ListForAsync(user, ct));

    private static Task ErrorAsync(HttpContext http, int status, string type, string message, int? retryAfter = null, IReadOnlyDictionary<string, string>? headers = null) =>
        KeyMedia.ErrorAsync(http, status, type, message, retryAfter, headers);

    private static async Task<JsonObject?> BodyAsync(HttpContext http)
    {
        try
        {
            return await JsonNode.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Said(JsonObject body, string name) => body[name] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static JsonObject View(LiveSession s) => new()
    {
        ["id"] = s.Id, ["object"] = "stream", ["model"] = s.Model, ["created_at"] = s.CreatedAt.ToUnixTimeSeconds(),
        ["status"] = s.ClosedAt is null ? "open" : "closed", ["turns"] = s.Turns,
    };

    private static async Task OpenAsync(HttpContext http, KeyHolder who)
    {
        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var body = await BodyAsync(http);
        if (body is null || Said(body, "model") is not { } model || Said(body, "watch") is not { Length: <= 4000 } watch)
        {
            await ErrorAsync(http, 400, "invalid_request_error", "Give model, and watch (what to watch for, up to 4000 characters).");
            return;
        }
        var check = new JsonObject { ["model"] = model, ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = watch }) };
        var (admitted, refusal) = await services.GetRequiredService<Admission>().CheckAsync(who, check, ct, http.Connection.RemoteIpAddress);
        if (refusal is not null || admitted is null)
        {
            await ErrorAsync(http, refusal!.Status, refusal.Type, refusal.Message, refusal.RetryAfter, refusal.Headers);
            return;
        }
        var listener = Said(body, "listener");
        var db = services.GetRequiredService<AppDbContext>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        await SweepAsync(db, now, ct);
        if (await db.LiveSessions.CountAsync(s => s.UserId == who.UserId && s.ClosedAt == null, ct) >= MostOpen)
        {
            await ErrorAsync(http, 429, "rate_limit_error", $"You have {MostOpen} live sessions open already. Close one.");
            return;
        }
        var session = new LiveSession
        {
            UserId = who.UserId, Surface = who.Kind == LiveSession.Chat ? LiveSession.Chat : LiveSession.Api, KeyHash = who.Kind == LiveSession.Chat ? null : who.Hash,
            Model = model, Listener = listener, Watch = check["messages"]![0]!["content"]!.ToString(), CreatedAt = now, LastInputAt = now,
        };
        db.LiveSessions.Add(session);
        await db.SaveChangesAsync(ct);
        await http.Response.WriteAsJsonAsync(View(session), ct);
    }

    /// <summary>Sessions idle or open too long are closed; what closed ones held goes after a day.</summary>
    public static async Task SweepAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var (quiet, old, gone) = (now - Idle, now - Longest, now - TimeSpan.FromHours(24));
        await db.LiveSessions.Where(s => s.ClosedAt == null && (s.LastInputAt < quiet || s.CreatedAt < old))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.ClosedAt, now), ct);
        await db.LiveSessions.Where(s => s.ClosedAt < gone && db.Users.Any(u => u.Id == s.UserId && u.LegalHoldSince == null)).ExecuteDeleteAsync(ct);
    }

    /// <summary>The person's own session, or null after answering why not: another's is as one that is not there.</summary>
    private static async Task<LiveSession?> FindAsync(HttpContext http, KeyHolder who, Guid id)
    {
        var session = await http.RequestServices.GetRequiredService<AppDbContext>().LiveSessions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == id && s.UserId == who.UserId, http.RequestAborted);
        if (session is null)
        {
            await ErrorAsync(http, 404, "not_found", "There is no such session.");
        }
        return session;
    }

    private static async Task InputAsync(HttpContext http, KeyHolder who, Guid id)
    {
        if (await FindAsync(http, who, id) is not { } session)
        {
            return;
        }
        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var db = services.GetRequiredService<AppDbContext>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        if (session.ClosedAt is not null || now - session.LastInputAt > Idle || now - session.CreatedAt > Longest)
        {
            await ErrorAsync(http, 409, "invalid_request_error", "The session is closed.");
            return;
        }
        if (await db.LiveItems.CountAsync(i => i.SessionId == id, ct) >= MostItems)
        {
            await ErrorAsync(http, 409, "invalid_request_error", "The session is full. Open another.");
            return;
        }
        var type = http.Request.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
        LiveItem item;
        if (type.StartsWith("audio/", StringComparison.Ordinal))
        {
            // Sound as it comes: a whole file, or raw 16-bit mono PCM (audio/pcm;rate=16000), written down by the listener.
            using var sound = new MemoryStream();
            await http.Request.Body.CopyToAsync(sound, ct);
            if (sound.Length is 0 or > MostFile)
            {
                await ErrorAsync(http, 400, "invalid_request_error", "A piece of sound is up to 4 MB.");
                return;
            }
            var data = sound.ToArray();
            if (type == "audio/pcm")
            {
                var rate = MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var parsed)
                    && int.TryParse(parsed.Parameters.FirstOrDefault(p => p.Name == "rate")?.Value, out var r) && r is >= 8000 and <= 48_000 ? r : 16_000;
                (data, type) = (MediaStreams.Wav(data, rate), "audio/wav");
            }
            if (await HearAsync(http, who, session, data, type) is not { } words)
            {
                return;
            }
            if (words.Length == 0)
            {
                await db.LiveSessions.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastInputAt, now), ct);
                await http.Response.WriteAsJsonAsync(new { heard = "" }, ct);
                return;
            }
            item = new() { SessionId = id, Type = LiveItem.Heard, Body = words, At = now };
        }
        else
        {
            var body = await BodyAsync(http);
            if (body is not null && Said(body, "text") is { Length: <= MostText } text)
            {
                item = new() { SessionId = id, Type = LiveItem.Text, Body = text, At = now };
            }
            else if (body is not null && Said(body, "image") is { } url && Picture(url) is var (bytes, kind))
            {
                if (!(await services.GetRequiredService<ModelGateway>().RoutesForAsync(session.Model, ct)).Any(SeesPictures))
                {
                    await ErrorAsync(http, 400, "invalid_request_error", $"{session.Model} does not see pictures.");
                    return;
                }
                item = new() { SessionId = id, Type = LiveItem.Image, Body = kind, Data = bytes, At = now };
            }
            else
            {
                await ErrorAsync(http, 400, "invalid_request_error", "Send text (up to 32 KB), image (a data: URL up to 4 MB), or sound as the body with an audio/ type.");
                return;
            }
        }
        db.LiveItems.Add(item);
        await db.SaveChangesAsync(ct);
        await db.LiveSessions.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastInputAt, now), ct);
        await http.Response.WriteAsJsonAsync(item.Type == LiveItem.Heard ? new { seq = item.Seq, heard = (string?)item.Body } : new { seq = item.Seq, heard = (string?)null }, ct);
    }

    private static bool SeesPictures(Deployment d) => d.Info["supports_vision"] is JsonValue v && v.TryGetValue<bool>(out var yes) && yes;

    private static (byte[] Data, string Type)? Picture(string url)
    {
        if (!url.StartsWith("data:image/", StringComparison.Ordinal) || url.IndexOf(";base64,", StringComparison.Ordinal) is not (> 0 and var at))
        {
            return null;
        }
        try
        {
            var data = Convert.FromBase64String(url[(at + 8)..]);
            return data.Length is > 0 and <= MostFile ? (data, url[5..at]) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>A piece of sound written down, as a transcription of its own (let in, booked, logged); null after answering why not.</summary>
    private static async Task<string?> HearAsync(HttpContext http, KeyHolder who, LiveSession session, byte[] data, string type)
    {
        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var own = services.GetRequiredService<ModelGateway>();
        var listener = session.Listener;
        if (listener is null)
        {
            listener = (await own.AllRoutesAsync(ct)).Where(d => d.Mode == MediaModes.Transcription && (who.Models.Count == 0 || who.Models.Contains(d.Name))).Select(d => d.Name).FirstOrDefault();
        }
        if (listener is null)
        {
            await ErrorAsync(http, 400, "invalid_request_error", "No model here writes down sound.");
            return null;
        }
        var (admitted, refusal) = await services.GetRequiredService<Admission>().CheckAsync(who, new JsonObject { ["model"] = listener, ["messages"] = new JsonArray() }, ct,
            http.Connection.RemoteIpAddress);
        if (refusal is not null || admitted is null)
        {
            await ErrorAsync(http, refusal!.Status, refusal.Type, refusal.Message, refusal.RetryAfter, refusal.Headers);
            return null;
        }
        var log = services.GetRequiredService<RequestLogWriter>();
        var name = "sound." + MediaFiles.Extension(type);
        var line = log.BeginMedia(who.UserId, session.KeyHash, listener, "(live sound)", MediaFiles.Keep(name, type, data).File is { } file ? [file] : []);
        using var closing = line?.Closing(ct);
        var language = await services.GetRequiredService<Chat.VoiceCatalog>().LanguageOfAsync(admitted.User, ct);
        HttpContent Form()
        {
            var form = new MultipartFormDataContent { { new StringContent(listener), "model" }, { new StringContent("verbose_json"), "response_format" } };
            if (language is not null)
            {
                form.Add(new StringContent(language), "language");
            }
            form.Add(new ByteArrayContent(data) { Headers = { ContentType = new MediaTypeHeaderValue(type) } }, "file", name);
            return form;
        }
        try
        {
            using var res = await own.MediaAsync("/v1/audio/transcriptions", listener, Form, "application/json", Caller(who, session, line, KeySource.Of(http.Request, who)), ct);
            var words = KeyMedia.Render(await res.Content.ReadAsStringAsync(ct), "text").Text.Trim();
            line?.End(RequestLogEntry.Done, 200, words);
            return words;
        }
        catch (ChatGatewayException ex)
        {
            line?.End(RequestLogEntry.Failed, ex.Status ?? 502, error: ex.Message);
            await ErrorAsync(http, ex.Status ?? 502, ex.Closed is null ? "upstream_error" : Models.ClosedModel.Type, ex.Message, ex.Closed?.RetrySeconds, ex.Closed?.Headers);
            return null;
        }
    }

    private static GatewayCaller Caller(KeyHolder who, LiveSession session, RequestLogWriter.Line? line, ModelSource source) =>
        new(who.Email, source, session.Surface, KeyHash: session.KeyHash, KeyAlias: who.Alias, Line: line?.Entry.Id);

    private static async Task CloseAsync(HttpContext http, KeyHolder who, Guid id)
    {
        if (await FindAsync(http, who, id) is not { } session)
        {
            return;
        }
        var ct = http.RequestAborted;
        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        var now = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        await db.LiveSessions.Where(s => s.Id == id && s.ClosedAt == null).ExecuteUpdateAsync(s => s.SetProperty(x => x.ClosedAt, now), ct);
        // What went in is not kept past the session (the request log has each turn, by its own rules).
        await db.LiveItems.Where(i => i.SessionId == id && i.Type != LiveItem.Answer && i.Type != LiveItem.Error).ExecuteDeleteAsync(ct);
        session.ClosedAt ??= now;
        await http.Response.WriteAsJsonAsync(View(session), ct);
    }

    /// <summary>The session's answers as server-sent events (after Last-Event-ID), and the turns made while this is read.</summary>
    private static async Task EventsAsync(HttpContext http, KeyHolder who, Guid id)
    {
        if (await FindAsync(http, who, id) is not { } session)
        {
            return;
        }
        var ct = http.RequestAborted;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        var scopes = http.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var clock = http.RequestServices.GetRequiredService<TimeProvider>();
        var cursor = long.TryParse(http.Request.Headers["Last-Event-ID"].ToString() is { Length: > 0 } h ? h : http.Request.Query["after"].ToString(), out var a) ? a : 0;
        async Task Send(string text)
        {
            await http.Response.WriteAsync(text, ct);
            await http.Response.Body.FlushAsync(ct);
        }
        await Send(": listening\n\n");
        var lastTurn = DateTimeOffset.MinValue;
        var quiet = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = clock.GetUtcNow();
                var current = await db.LiveSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
                var closed = current is null || current.ClosedAt is not null || now - current.LastInputAt > Idle || now - current.CreatedAt > Longest;
                if (!closed && now - lastTurn >= Between && await TurnAsync(scope.ServiceProvider, who, current!, ct))
                {
                    lastTurn = clock.GetUtcNow();
                }
                var news = await db.LiveItems.AsNoTracking()
                    .Where(i => i.SessionId == id && i.Seq > cursor && (i.Type == LiveItem.Answer || i.Type == LiveItem.Error || i.Type == LiveItem.Heard))
                    .OrderBy(i => i.Seq).Select(i => new { i.Seq, i.Type, i.Body, i.At }).ToListAsync(ct);
                foreach (var item in news)
                {
                    cursor = item.Seq;
                    var type = "stream." + item.Type;
                    var data = new JsonObject { ["type"] = type, ["text"] = item.Body, ["at"] = item.At.ToUnixTimeSeconds() };
                    await Send($"id: {item.Seq}\nevent: {type}\ndata: {data.ToJsonString()}\n\n");
                }
                if (closed)
                {
                    await Send("event: stream.closed\ndata: {\"type\":\"stream.closed\"}\n\n");
                    return;
                }
                if (news.Count == 0 && ++quiet % 15 == 0)
                {
                    await Send(": listening\n\n");
                }
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The reader left.
        }
    }

    /// <summary>One turn over what came since the last, when something did and no one else is making one. True when the model was asked.</summary>
    private static async Task<bool> TurnAsync(IServiceProvider services, KeyHolder who, LiveSession session, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var clock = services.GetRequiredService<TimeProvider>();
        var id = session.Id;
        if (!await db.LiveItems.AnyAsync(i => i.SessionId == id && i.Seq > session.Seen && i.Type != LiveItem.Answer && i.Type != LiveItem.Error, ct))
        {
            return false;
        }
        var (now, until) = (clock.GetUtcNow(), clock.GetUtcNow() + Claim);
        if (await db.LiveSessions.Where(s => s.Id == id && (s.ClaimedUntil == null || s.ClaimedUntil < now)).ExecuteUpdateAsync(s => s.SetProperty(x => x.ClaimedUntil, until), ct) == 0)
        {
            return false;
        }
        var seen = session.Seen;
        try
        {
            seen = await db.LiveSessions.Where(s => s.Id == id).Select(s => s.Seen).SingleAsync(ct);
            var fresh = await db.LiveItems.AsNoTracking()
                .Where(i => i.SessionId == id && i.Seq > seen && i.Type != LiveItem.Answer && i.Type != LiveItem.Error)
                .OrderBy(i => i.Seq).Select(i => new { i.Seq, i.Type, i.Body }).ToListAsync(ct);
            if (fresh.Count == 0)
            {
                return false;
            }
            var last = fresh[^1].Seq;
            var words = new StringBuilder();
            foreach (var item in fresh.Where(i => i.Type != LiveItem.Image))
            {
                words.Append(item.Type == LiveItem.Heard ? "[heard] " : "").AppendLine(item.Body);
            }
            var text = words.Length > Window ? words.ToString(words.Length - Window, Window) : words.ToString();
            var frames = fresh.Where(i => i.Type == LiveItem.Image).Select(i => i.Seq).TakeLast(Frames).ToList();
            var pictures = await db.LiveItems.AsNoTracking().Where(i => frames.Contains(i.Seq)).OrderBy(i => i.Seq).Select(i => new { i.Body, i.Data }).ToListAsync(ct);
            var before = await db.LiveItems.AsNoTracking().Where(i => i.SessionId == id && i.Type == LiveItem.Answer).OrderByDescending(i => i.Seq).Take(5)
                .Select(i => i.Body).ToListAsync(ct);

            var system = $"You are watching a live feed for someone. What to watch for:\n{session.Watch}\n\nEach message is what came since your last answer. "
                + $"Answer only about what is worth telling them now, briefly. If nothing is, answer exactly {Nothing}."
                + (before.Count > 0 ? "\n\nYou have told them already:\n" + string.Join('\n', Enumerable.Reverse(before)) : "");
            var said = text.Length > 0 ? text : "(pictures)";
            JsonNode content = said;
            if (pictures.Count > 0)
            {
                content = new JsonArray([new JsonObject { ["type"] = "text", ["text"] = said },
                    .. pictures.Select(p => (JsonNode)new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = $"data:{p.Body};base64,{Convert.ToBase64String(p.Data!)}" } })]);
            }
            var request = new JsonObject
            {
                ["model"] = session.Model, ["max_tokens"] = 1000,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system }, new JsonObject { ["role"] = "user", ["content"] = content }),
            };
            var (admitted, refusal) = await services.GetRequiredService<Admission>().CheckAsync(who, request, ct);
            if (refusal is not null || admitted is null)
            {
                // Said once; what was refused is not tried again (more input starts another turn).
                await AddAsync(db, id, LiveItem.Error, refusal!.Message, clock, ct);
                seen = last;
                return true;
            }
            var line = services.GetRequiredService<RequestLogWriter>().Begin(who.UserId, session.KeyHash, request);
            using var closing = line?.Closing(ct);
            line?.Running();
            var own = services.GetRequiredService<ModelGateway>();
            try
            {
                using var res = await own.ChatAsync(request, Caller(who, session, line, new ModelSource(SourceKind.ApiKey, session.Id, "Live stream")), [], ct);
                var answer = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) as JsonObject;
                line?.End(RequestLogEntry.Done, 200, completion: answer);
                var reply = answer?["choices"]?[0]?["message"]?["content"]?.ToString().Trim() ?? "";
                if (reply.Length > 0 && !reply.TrimEnd('.', '!').Equals(Nothing, StringComparison.OrdinalIgnoreCase))
                {
                    await AddAsync(db, id, LiveItem.Answer, reply, clock, ct);
                }
            }
            catch (ChatGatewayException ex)
            {
                line?.End(RequestLogEntry.Failed, ex.Status ?? 502, error: ex.Message);
                await AddAsync(db, id, LiveItem.Error, ex.Message, clock, ct);
            }
            seen = last;
            await db.LiveSessions.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Turns, x => x.Turns + 1), ct);
            return true;
        }
        finally
        {
            // Released whether it was made or the reader left (then another reader makes it).
            await db.LiveSessions.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.Seen, seen).SetProperty(x => x.ClaimedUntil, (DateTimeOffset?)null), CancellationToken.None);
        }
    }

    private static async Task AddAsync(AppDbContext db, Guid session, string type, string body, TimeProvider clock, CancellationToken ct)
    {
        db.LiveItems.Add(new LiveItem { SessionId = session, Type = type, Body = body, At = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
    }
}
