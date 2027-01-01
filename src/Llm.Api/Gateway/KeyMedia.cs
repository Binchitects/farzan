// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Http.Features;

namespace Llm.Api.Gateway;

/// <summary>
/// API keys' pictures, speech and transcriptions through the app's own gateway: let in as a chat
/// completion is (Admission: the key, its person, the model, the minute's limits, credit), with the person's voice and
/// language as KeySpeech gives them, a picture model loaded first; then sent by ModelGateway to the picture or speech
/// server and booked at its price. A transcription is always asked as verbose_json (its length prices it) and given back
/// in the format asked: json, text, srt, vtt or verbose_json.
/// </summary>
public static class KeyMedia
{
    /// <summary>The longest picture or speech request read (a transcription's sound may be larger).</summary>
    private const long MostRead = 64L * 1024 * 1024;

    internal static Task ErrorAsync(HttpContext http, int status, string type, string message, int? retryAfter = null, IReadOnlyDictionary<string, string>? headers = null)
    {
        http.Response.StatusCode = status;
        if (retryAfter is { } after)
        {
            http.Response.Headers.RetryAfter = after.ToString(CultureInfo.InvariantCulture);
        }
        foreach (var (k, v) in headers ?? new Dictionary<string, string>())
        {
            http.Response.Headers[k] = v;
        }
        return http.Response.WriteAsJsonAsync(new { error = new { message, type, code = status.ToString(CultureInfo.InvariantCulture) } }, http.RequestAborted);
    }

    /// <summary>
    /// A browser's preflight answered by the app as OpenAI-compatible gateways answer it: any origin, the headers asked
    /// for, for a day. True when it was one.
    /// </summary>
    public static bool Preflight(HttpContext http)
    {
        var request = http.Request;
        if (!HttpMethods.IsOptions(request.Method))
        {
            return false;
        }
        var headers = http.Response.Headers;
        headers.AccessControlAllowOrigin = "*";
        headers.AccessControlAllowMethods = "GET, POST, DELETE, OPTIONS";
        headers.AccessControlAllowHeaders = request.Headers.AccessControlRequestHeaders.ToString() is { Length: > 0 } asked ? asked : "authorization, content-type, x-api-key";
        headers.AccessControlMaxAge = "86400";
        http.Response.StatusCode = StatusCodes.Status204NoContent;
        return true;
    }

    /// <summary>True when it answered the request (a POST of a picture, speech or transcription); false: not one of them.</summary>
    public static async Task<bool> TryAsync(HttpContext http)
    {
        var request = http.Request;
        var own = http.RequestServices.GetRequiredService<ModelGateway>();
        var path = request.Path.Value ?? "";
        var call = MediaKinds.At(path)?.Call;
        if (!HttpMethods.IsPost(request.Method) || call is null)
        {
            return false;
        }
        var ct = http.RequestAborted;
        http.Response.Headers.AccessControlAllowOrigin = "*";
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = 512L * 1024 * 1024;
        }
        var auth = request.Headers.Authorization.ToString();
        var key = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : null;
        var services = http.RequestServices;
        var media = services.GetRequiredService<Models.MediaControl>();
        var voices = services.GetRequiredService<VoiceCatalog>();

        JsonObject? json = null;
        IFormCollection? form = null;
        string? model;
        if (call == "transcription")
        {
            if (!request.HasFormContentType)
            {
                await ErrorAsync(http, 400, "invalid_request_error", "A transcription is a form: file and model.");
                return true;
            }
            form = await request.ReadFormAsync(ct);
            model = form["model"].ToString() is { Length: > 0 } m ? m : null;
        }
        else
        {
            using var whole = new MemoryStream();
            await request.Body.CopyToAsync(whole, ct);
            if (whole.Length > MostRead)
            {
                await ErrorAsync(http, 413, "invalid_request_error", "The request is too large.");
                return true;
            }
            try
            {
                json = JsonNode.Parse(whole.ToArray()) as JsonObject;
            }
            catch (JsonException)
            {
                json = null;
            }
            if (json is null)
            {
                await ErrorAsync(http, 400, "invalid_request_error", "The request is not a JSON object.");
                return true;
            }
            // The person's voice and speed, and its model, when the request names no voice.
            if (call == "speech" && key is { Length: > 0 } && await services.GetRequiredService<KeyBook>().ForAsync(key, ct) is { } speaker
                && await services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<AppUser>>().FindByIdAsync(speaker.UserId.ToString()) is { } person
                && await KeySpeech.WithVoiceAsync(Encoding.UTF8.GetBytes(json.ToJsonString()), person, voices, ct) is { } voiced)
            {
                json = JsonNode.Parse(voiced) as JsonObject ?? json;
            }
            model = json["model"]?.ToString();
        }

        var check = new JsonObject { ["model"] = model, ["messages"] = new JsonArray() };
        if (call == "image" && json?["prompt"]?.ToString() is { } prompt)
        {
            check["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt });
        }
        else if (call == "speech" && json?["input"]?.ToString() is { } input)
        {
            check["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = input });
        }
        var prompts = services.GetRequiredService<RequestLogWriter>();
        var (words, sent) = await AskedAsync(call, json, form, ct);
        var (admitted, refusal) = await services.GetRequiredService<Admission>().CheckAsync(key, check, ct, http.Connection.RemoteIpAddress);
        if (refusal is not null || admitted is null)
        {
            if (key is { Length: > 0 } && await services.GetRequiredService<KeyBook>().ForAsync(key, ct) is { } holder)
            {
                var refused = prompts.BeginMedia(holder.UserId, holder.Hash, model ?? "", words, sent);
                refused?.End(Llm.Core.Chat.RequestLogEntry.Refused, refusal!.Status, error: refusal.Message);
                own.Refused(new GatewayCaller(holder.Email, KeySource.Of(http.Request, holder), "api", KeyHash: holder.Hash, KeyAlias: holder.Alias, Line: refused?.Entry.Id), model, refusal!.Status, refusal.Reason, refusal.Message);
            }
            await ErrorAsync(http, refusal!.Status, refusal.Type, refusal.Message, refusal.RetryAfter, refusal.Headers);
            return true;
        }
        // The safeguards' masking of a picture's prompt or a text read aloud.
        if (call == "image" && check["messages"]![0]?["content"]?.ToString() is { } maskedPrompt)
        {
            json!["prompt"] = maskedPrompt;
        }
        else if (call == "speech" && check["messages"]![0]?["content"]?.ToString() is { } maskedInput)
        {
            json!["input"] = maskedInput;
        }
        // The words as they are sent on (masked where a rule says so).
        if (check["messages"] is JsonArray { Count: > 0 } said && said[0]?["content"]?.ToString() is { } masked)
        {
            words = masked;
        }
        var line = prompts.BeginMedia(admitted.User.Id, admitted.Key.Hash, model ?? "", words, sent);
        // A streamed transcription is read to its end whether the caller stays or not, so its line ends as it does.
        using var closing = call == "transcription" && form!["stream"].ToString() == "true" ? null : line?.Closing(ct);
        var caller = new GatewayCaller(admitted.Key.Email, KeySource.Of(http.Request, admitted.Key), admitted.Key.Kind == Llm.Core.Gateway.ApiKey.Studio ? "studio" : "api", KeyHash: admitted.Key.Hash,
            KeyAlias: admitted.Key.Alias, Line: line?.Entry.Id);

        if (call == "image" && model is not null && media.Find(model) is { Mode: Llm.Core.Models.MediaModes.Image } local)
        {
            // Its turn on the GPU as the chat's pictures take it, the model loaded first.
            http.Response.RegisterForDisposeAsync(await services.GetRequiredService<Models.GpuShare>().HoldAsync(local, ct));
            if (await media.ReadyAsync(model!, ct) is { } notReady)
            {
                line?.End(Llm.Core.Chat.RequestLogEntry.Failed, 503, error: notReady);
                await ErrorAsync(http, 503, "model_not_ready", notReady, 30);
                return true;
            }
        }
        else if (model is not null)
        {
            media.Touch(model);
        }

        var asked = form?["response_format"].ToString() is { Length: > 0 } f ? f : "json";
        // The language the person speaks, when the form names none.
        var language = call == "transcription" && string.IsNullOrEmpty(form!["language"].ToString()) ? await voices.LanguageOfAsync(admitted.User, ct) : null;
        HttpResponseMessage res;
        line?.Running();
        // A picture asked for as a stream: told it is being made, then each picture as an event (the server gives no partial ones).
        var events = call == "image" && json!["stream"] is JsonValue sv && sv.TryGetValue<bool>(out var streamed) && streamed;
        if (events)
        {
            json!.Remove("stream");
            json.Remove("partial_images");
            json["response_format"] = "b64_json";
        }
        try
        {
            var making = call switch
            {
                "transcription" => own.MediaAsync(path, model!, () => Transcription(form!, model!, language), "application/json", caller, ct,
                    passErrors: true),
                "image" => own.MediaAsync(path, model!, () => new StringContent(json!.ToJsonString(), Encoding.UTF8, "application/json"), "application/json", caller, ct,
                    pictures: json!["n"] is JsonValue n && n.TryGetValue<int>(out var count) ? Math.Clamp(count, 1, 10) : 1, passErrors: true),
                _ => own.MediaAsync(path, model!, () => new StringContent(json!.ToJsonString(), Encoding.UTF8, "application/json"), "audio/mpeg", caller, ct,
                    characters: json!["input"]?.ToString().Length ?? 0, passErrors: true),
            };
            if (events)
            {
                await PictureEventsAsync(http, making, line);
                return true;
            }
            res = await making;
        }
        catch (ChatGatewayException ex)
        {
            line?.End(Llm.Core.Chat.RequestLogEntry.Failed, ex.Status ?? 502, error: ex.Message);
            await ErrorAsync(http, ex.Status ?? 502, ex.Closed is not null ? Models.ClosedModel.Type : ex.Status == 404 ? "model_not_found" : "upstream_error", ex.Message, ex.Closed?.RetrySeconds, ex.Closed?.Headers);
            return true;
        }
        using (res)
        {
            http.Response.StatusCode = (int)res.StatusCode;
            var heard = call == "transcription" && res.Content.Headers.ContentType?.MediaType == "text/event-stream";
            if (call == "transcription" && res.IsSuccessStatusCode && !heard)
            {
                var verbose = await res.Content.ReadAsStringAsync(ct);
                var (text, type) = Render(verbose, asked);
                line?.End(Llm.Core.Chat.RequestLogEntry.Done, 200, Render(verbose, "text").Text);
                http.Response.ContentType = type;
                await http.Response.WriteAsync(text, ct);
                return true;
            }
            foreach (var (name, values) in res.Headers.Concat(res.Content.Headers))
            {
                if (name is not ("Transfer-Encoding" or "Connection" or "Keep-Alive"))
                {
                    http.Response.Headers[name] = values.ToArray();
                }
            }
            http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            await using var upstream = await res.Content.ReadAsStreamAsync(ct);
            // The sound (or the words) goes on as the speech server writes it. Words are read to their end even when the
            // caller has gone: their last event prices them.
            var gone = false;
            var buffer = new byte[16 * 1024];
            int read;
            // What went to the caller, for its line: held up to what is kept (pictures' answer, a few of them), else its size and print.
            using var held = new MemoryStream();
            using var print = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            var most = call == "image" ? MostRead : Llm.Core.Chat.RequestLogFile.MaxBytes;
            long total = 0;
            // (Words whose server has gone quiet are given up after five minutes.)
            using var quiet = new CancellationTokenSource();
            CancellationToken Waiting()
            {
                if (!heard)
                {
                    return ct;
                }
                quiet.CancelAfter(TimeSpan.FromMinutes(5));
                return quiet.Token;
            }
            while ((read = await upstream.ReadAsync(buffer, Waiting())) > 0)
            {
                total += read;
                print.AppendData(buffer, 0, read);
                if (line is not null && total <= most)
                {
                    held.Write(buffer, 0, read);
                }
                if (gone)
                {
                    continue;
                }
                try
                {
                    await http.Response.Body.WriteAsync(buffer.AsMemory(0, read), ct);
                    await http.Response.Body.FlushAsync(ct);
                }
                catch (Exception e) when (heard && e is OperationCanceledException or IOException)
                {
                    gone = true;
                }
            }
            if (line is not null)
            {
                if (!res.IsSuccessStatusCode)
                {
                    line.End(Llm.Core.Chat.RequestLogEntry.Failed, (int)res.StatusCode, error: RequestLogWriter.ErrorOf(Encoding.UTF8.GetString(held.ToArray())));
                }
                else if (heard)
                {
                    line.End(Llm.Core.Chat.RequestLogEntry.Done, 200, total <= most ? MediaStreams.Transcript(held.ToArray()).Text : "(a transcript too long to keep)");
                }
                else
                {
                    var (made, note) = total <= most ? Made(call, held.ToArray(), res.Content.Headers.ContentType?.MediaType,
                            model?.Contains("piper", StringComparison.OrdinalIgnoreCase) == true ? 22_050 : 24_000)
                        : ([], MediaFiles.NotKept(call == "image" ? "pictures" : "sound", total, print.GetHashAndReset()));
                    line.Attach(made);
                    line.End(Llm.Core.Chat.RequestLogEntry.Done, (int)res.StatusCode, note ?? (call == "image" ? made.Count == 1 ? "(a picture)" : $"({made.Count} pictures)" : "(speech)"));
                }
            }
        }
        return true;
    }

    /// <summary>A picture request's answer as OpenAI's image stream: comments while it is made, an event for each picture.</summary>
    private static async Task PictureEventsAsync(HttpContext http, Task<HttpResponseMessage> making, RequestLogWriter.Line? line)
    {
        var ct = http.RequestAborted;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        async Task Send(string text)
        {
            await http.Response.WriteAsync(text, ct);
            await http.Response.Body.FlushAsync(ct);
        }
        Task Event(string type, JsonObject data)
        {
            data["type"] = type;
            return Send($"event: {type}\ndata: {data.ToJsonString()}\n\n");
        }
        await Send(": making\n\n");
        while (await Task.WhenAny(making, Task.Delay(TimeSpan.FromSeconds(10), ct)) != making)
        {
            await Send(": making\n\n");
        }
        try
        {
            using var res = await making;
            var body = await res.Content.ReadAsByteArrayAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                var why = RequestLogWriter.ErrorOf(Encoding.UTF8.GetString(body)) ?? "The picture could not be made.";
                line?.End(Llm.Core.Chat.RequestLogEntry.Failed, (int)res.StatusCode, error: why);
                await Event("error", new JsonObject { ["error"] = new JsonObject { ["message"] = why, ["type"] = "upstream_error" } });
                return;
            }
            var (made, note) = Made("image", body, "application/json");
            line?.Attach(made);
            line?.End(Llm.Core.Chat.RequestLogEntry.Done, 200, note ?? (made.Count == 1 ? "(a picture)" : $"({made.Count} pictures)"));
            var answer = JsonNode.Parse(body);
            foreach (var picture in answer?["data"] as JsonArray ?? [])
            {
                await Event("image_generation.completed", new JsonObject { ["b64_json"] = picture?["b64_json"]?.DeepClone(), ["created_at"] = answer!["created"]?.DeepClone() });
            }
        }
        catch (ChatGatewayException ex)
        {
            line?.End(Llm.Core.Chat.RequestLogEntry.Failed, ex.Status ?? 502, error: ex.Message);
            await Event("error", new JsonObject { ["error"] = new JsonObject { ["message"] = ex.Message, ["type"] = "upstream_error" } });
        }
    }

    /// <summary>What a request asked, for its line: the prompt or the text, or the sound sent (kept with it).</summary>
    private static async Task<(string Words, IReadOnlyList<Llm.Core.Chat.RequestLogFile> Files)> AskedAsync(string call, JsonObject? json, IFormCollection? form, CancellationToken ct)
    {
        if (call != "transcription")
        {
            return ((json?[call == "image" ? "prompt" : "input"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : ""), []);
        }
        if (form!.Files is not [{ } file, ..])
        {
            return ("(no sound)", []);
        }
        var type = string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType;
        var name = "sound." + MediaFiles.Extension(type);
        await using var stream = file.OpenReadStream();
        if (file.Length > Llm.Core.Chat.RequestLogFile.MaxBytes)
        {
            return (MediaFiles.NotKept("sound", file.Length, await System.Security.Cryptography.SHA256.HashDataAsync(stream, ct)), []);
        }
        using var data = new MemoryStream();
        await stream.CopyToAsync(data, ct);
        return ($"(sound: {file.FileName})", [MediaFiles.Keep(name, type, data.ToArray()).File!]);
    }

    /// <summary>The files an answer made: each picture of a pictures answer, or the sound.</summary>
    internal static (IReadOnlyList<Llm.Core.Chat.RequestLogFile> Files, string? Note) Made(string call, byte[] answer, string? type, int rate = 24_000)
    {
        var files = new List<Llm.Core.Chat.RequestLogFile>();
        string? note = null;
        void Add(byte[] data, string of)
        {
            var (file, why) = MediaFiles.Keep($"{MediaFiles.Made}{files.Count + 1}.{MediaFiles.Extension(of)}", of, data);
            if (file is not null)
            {
                files.Add(file);
            }
            note ??= why;
        }
        if (call == "speech")
        {
            if (type == "text/event-stream")
            {
                // Its events carry bare PCM at the model's own rate (Piper's voices 22.05 kHz, Kokoro 24 kHz): kept as a WAV, to be played.
                Add(MediaStreams.Wav(MediaStreams.Speech(answer), rate), "audio/wav");
            }
            else
            {
                Add(answer, type ?? "audio/mpeg");
            }
            return (files, note);
        }
        try
        {
            foreach (var picture in (JsonNode.Parse(answer)?["data"] as JsonArray ?? []).Take(Llm.Core.Chat.RequestLogFile.MaxFiles))
            {
                if (picture?["b64_json"]?.GetValue<string>() is { } b64)
                {
                    var data = Convert.FromBase64String(b64);
                    Add(data, data is [0xFF, 0xD8, ..] ? "image/jpeg" : "image/png");
                }
            }
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
        {
            note = "(an answer that could not be read)";
        }
        return (files, note);
    }

    /// <summary>The form as the speech server is asked: verbose_json always (its length prices it), the person's language when the form names none.</summary>
    private static MultipartFormDataContent Transcription(IFormCollection form, string model, string? language)
    {
        var sent = new MultipartFormDataContent();
        if (language is not null)
        {
            sent.Add(new StringContent(language), "language");
        }
        foreach (var (name, values) in form.Where(f => f.Key is not ("response_format" or "model" or "file")))
        {
            foreach (var v in values)
            {
                sent.Add(new StringContent(v ?? ""), name);
            }
        }
        sent.Add(new StringContent(model), "model");
        sent.Add(new StringContent("verbose_json"), "response_format");
        foreach (var file in form.Files)
        {
            var part = new StreamContent(file.OpenReadStream());
            part.Headers.ContentType = MediaTypeHeaderValue.TryParse(file.ContentType, out var t) ? t : new MediaTypeHeaderValue("application/octet-stream");
            sent.Add(part, file.Name, file.FileName);
        }
        return sent;
    }

    /// <summary>A verbose_json transcription in the format asked: json ({"text"}), text, srt, vtt, or as it came.</summary>
    public static (string Text, string ContentType) Render(string verbose, string format)
    {
        JsonNode? answer;
        try
        {
            answer = JsonNode.Parse(verbose);
        }
        catch (JsonException)
        {
            return (verbose, "application/json");
        }
        var text = answer?["text"]?.ToString() ?? "";
        var segments = (answer?["segments"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(s => (Start: s["start"]?.GetValue<double>() ?? 0, End: s["end"]?.GetValue<double>() ?? 0, Text: (s["text"]?.ToString() ?? "").Trim())).ToList();
        if (segments.Count == 0 && text.Length > 0)
        {
            segments.Add((0, answer?["duration"]?.GetValue<double>() ?? 0, text.Trim()));
        }
        static string Time(double s, char comma)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, s));
            return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}{comma}{t.Milliseconds:000}";
        }
        switch (format)
        {
            case "text":
                return (text, "text/plain; charset=utf-8");
            case "srt":
                return (string.Concat(segments.Select((s, i) => $"{i + 1}\n{Time(s.Start, ',')} --> {Time(s.End, ',')}\n{s.Text}\n\n")), "application/x-subrip; charset=utf-8");
            case "vtt":
                return ("WEBVTT\n\n" + string.Concat(segments.Select(s => $"{Time(s.Start, '.')} --> {Time(s.End, '.')}\n{s.Text}\n\n")), "text/vtt; charset=utf-8");
            case "verbose_json":
                return (verbose, "application/json");
            default:
                return (new JsonObject { ["text"] = text }.ToJsonString(), "application/json");
        }
    }
}
