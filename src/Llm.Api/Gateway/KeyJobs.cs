// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Media;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Media;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Gateway;

/// <summary>
/// The media work that is a job, with API keys: video (OpenAI's /v1/videos shape) and music, made in the background and
/// asked for; a picture changed, cut out or enlarged, answered when it is made. Each is let in as any key's request
/// (Admission), made by the media studio's own machinery (credit, room, safeguards, its turn on the GPU, the mark that a
/// model made it), booked to the key and written to the request log. What it made is kept for a day, outside the
/// person's gallery.
/// </summary>
public static class KeyJobs
{
    /// <summary>How long a job's result can be fetched.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromHours(24);

    /// <summary>The largest input file a request may carry (a picture to change or start from).</summary>
    public const long MostInput = 20L * 1024 * 1024;

    private static readonly (string Path, string Action)[] Kinds =
    [
        ("/videos", MediaJob.Move), ("/audio/music", MediaJob.Music), ("/images/edits", MediaJob.Edit), ("/images/cutout", MediaJob.Cutout),
        ("/images/upscale", MediaJob.Enlarge), ("/3d/generations", MediaJob.Model3d),
    ];

    public static void MapKeyJobs(this IEndpointRouteBuilder app)
    {
        foreach (var prefix in new[] { "/v1", "" })
        {
            foreach (var (path, action) in Kinds)
            {
                app.MapMethods(prefix + path, ["POST", "OPTIONS"], (HttpContext http) => CreateAsync(http, action))
                    .AllowAnonymous("The OpenAI-style API: the key is checked.").DisableAntiforgery();
            }
            foreach (var (path, action) in Kinds.Where(k => IsJob(k.Action)))
            {
                app.MapMethods(prefix + path + "/{id}", ["GET", "DELETE", "OPTIONS"], (HttpContext http, string id) => OneAsync(http, action, id))
                    .AllowAnonymous("The OpenAI-style API: the key is checked.").DisableAntiforgery();
                app.MapMethods(prefix + path + "/{id}/content", ["GET", "OPTIONS"], (HttpContext http, string id) => ContentAsync(http, action, id))
                    .AllowAnonymous("The OpenAI-style API: the key is checked.");
                app.MapMethods(prefix + path + "/{id}/events", ["GET", "OPTIONS"], (HttpContext http, string id) => EventsAsync(http, action, id))
                    .AllowAnonymous("The OpenAI-style API: the key is checked.");
            }
        }
    }

    private static Task ErrorAsync(HttpContext http, int status, string type, string message, int? retryAfter = null, IReadOnlyDictionary<string, string>? headers = null) =>
        KeyMedia.ErrorAsync(http, status, type, message, retryAfter, headers);

    private static string? Key(HttpContext http) =>
        http.Request.Headers.Authorization.ToString() is var auth && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : null;

    /// <summary>Asked for and fetched (a picture's change is answered at once).</summary>
    private static bool IsJob(string action) => action is MediaJob.Move or MediaJob.Music or MediaJob.Model3d;

    private static string Object(string action) => action switch { MediaJob.Move => "video", MediaJob.Music => "music", _ => "model" };

    private static string Prefix(string action) => Object(action) + "_";

    /// <summary>A job as the API shows it.</summary>
    private static JsonObject View(MediaJob job)
    {
        var options = JsonNode.Parse(job.Options);
        var status = job.Status switch
        {
            MediaJob.Done => "completed", MediaJob.Failed => "failed",
            _ => job.Phase is null or "Starting" || job.Phase.StartsWith("Waiting", StringComparison.Ordinal) ? "queued" : "in_progress",
        };
        var view = new JsonObject
        {
            ["id"] = Prefix(job.Action) + job.Id.ToString("N"), ["object"] = Object(job.Action), ["model"] = job.Model,
            ["status"] = status, ["progress"] = status == "completed" ? 100 : job.Progress, ["created_at"] = job.CreatedAt.ToUnixTimeSeconds(),
            ["completed_at"] = job.FinishedAt?.ToUnixTimeSeconds(), ["expires_at"] = job.FinishedAt is { } f ? (f + Kept).ToUnixTimeSeconds() : null,
        };
        if (options?["seconds"] is { } s)
        {
            view["seconds"] = s.ToJsonString();
        }
        if (job.Status == MediaJob.Working && job.Phase is { } phase)
        {
            view["phase"] = phase;
        }
        if (job.Error is { } error)
        {
            view["error"] = new JsonObject { ["code"] = "generation_failed", ["message"] = error };
        }
        return view;
    }

    /// <summary>The request's fields and its files, from JSON or a form.</summary>
    private static async Task<(Dictionary<string, string> Fields, Dictionary<string, (byte[] Data, string Type)> Files)?> ReadAsync(HttpContext http, CancellationToken ct)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var files = new Dictionary<string, (byte[], string)>(StringComparer.Ordinal);
        if (http.Request.HasFormContentType)
        {
            var form = await http.Request.ReadFormAsync(ct);
            foreach (var (name, values) in form)
            {
                fields[name] = values.ToString();
            }
            foreach (var file in form.Files)
            {
                if (file.Length > MostInput)
                {
                    return null;
                }
                using var data = new MemoryStream();
                await file.CopyToAsync(data, ct);
                files[file.Name.TrimEnd('[', ']')] = (data.ToArray(), string.IsNullOrEmpty(file.ContentType) ? "application/octet-stream" : file.ContentType);
            }
            return (fields, files);
        }
        JsonObject? json;
        try
        {
            json = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: ct) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        foreach (var (name, value) in json ?? [])
        {
            if (value is JsonValue v)
            {
                fields[name] = v.TryGetValue<string>(out var s) ? s : v.ToJsonString();
            }
        }
        return json is null ? null : (fields, files);
    }

    private static async Task CreateAsync(HttpContext http, string action)
    {
        if (KeyMedia.Preflight(http))
        {
            return;
        }
        http.Response.Headers.AccessControlAllowOrigin = "*";
        var ct = http.RequestAborted;
        var services = http.RequestServices;
        if (await ReadAsync(http, ct) is not var (fields, files))
        {
            await ErrorAsync(http, 400, "invalid_request_error", "The request is not a JSON object or a form, or a file in it is over 20 MB.");
            return;
        }
        var key = Key(http);
        var prompt = fields.GetValueOrDefault("prompt")?.Trim() ?? "";
        var model = fields.GetValueOrDefault("model") is { Length: > 0 } named ? named : action switch
        {
            MediaJob.Music => StudioServer.MusicModel, MediaJob.Cutout => StudioServer.CutoutModel,
            // 3D: the library's default model.
            MediaJob.Model3d => (await Llm.Api.Models.Models3d.FindAsync(services.GetRequiredService<AppDbContext>(), null, ct))?.Name, _ => null,
        };
        if (model is null)
        {
            await ErrorAsync(http, 400, "invalid_request_error", "There is no 3D model in the library (Admin → Models → 3D models).");
            return;
        }
        var picture = files.TryGetValue("image", out var sent) || files.TryGetValue("input_reference", out sent) ? sent.Data : null;
        var mask = files.TryGetValue("mask", out var m) ? m.Data : null;
        if (prompt.Length > 4000)
        {
            await ErrorAsync(http, 400, "invalid_request_error", "The prompt is over 4000 characters.");
            return;
        }
        if (action is MediaJob.Edit or MediaJob.Cutout or MediaJob.Enlarge && picture is null)
        {
            await ErrorAsync(http, 400, "invalid_request_error", "Send the picture as a form's file named image.");
            return;
        }
        if (action is MediaJob.Edit or MediaJob.Music or MediaJob.Move or MediaJob.Model3d && prompt.Length == 0
            && !(action is MediaJob.Move or MediaJob.Model3d && picture is not null))
        {
            await ErrorAsync(http, 400, "invalid_request_error", "Give a prompt.");
            return;
        }

        // Let in as a chat completion is: the key, its person, the model, the minute's limits, credit, the safeguards on the words.
        var check = new JsonObject { ["model"] = model, ["messages"] = prompt.Length > 0 ? new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }) : [] };
        var log = services.GetRequiredService<RequestLogWriter>();
        var own = services.GetRequiredService<ModelGateway>();
        var input = files.Select(f => MediaFiles.Keep($"{f.Key}.{MediaFiles.Extension(f.Value.Type)}", f.Value.Type, f.Value.Data).File).OfType<RequestLogFile>().ToList();
        var words = prompt.Length > 0 ? prompt : "(a picture)";
        var (admitted, refusal) = await services.GetRequiredService<Admission>().CheckAsync(key, check, ct, http.Connection.RemoteIpAddress);
        if (refusal is not null || admitted is null)
        {
            if (key is { Length: > 0 } && await services.GetRequiredService<KeyBook>().ForAsync(key, ct) is { } holder)
            {
                var refused = log.BeginMedia(holder.UserId, holder.Hash, model ?? "", words, input);
                refused?.End(RequestLogEntry.Refused, refusal!.Status, error: refusal.Message);
                own.Refused(new GatewayCaller(holder.Email, KeySource.Of(http.Request, holder), "api", KeyHash: holder.Hash, KeyAlias: holder.Alias, Line: refused?.Entry.Id), model, refusal!.Status, refusal.Reason, refusal.Message);
            }
            await ErrorAsync(http, refusal!.Status, refusal.Type, refusal.Message, refusal.RetryAfter, refusal.Headers);
            return;
        }
        var routes = await own.RoutesForAsync(model!, ct);
        var wanted = MediaKinds.ModeOf(action);
        if (routes.Count == 0 || !routes.Any(r => r.Mode == wanted))
        {
            await ErrorAsync(http, 400, "invalid_request_error", $"{model} does not do this. GET /v1/models says what each model does.");
            return;
        }
        prompt = check["messages"] is JsonArray { Count: > 0 } said && said[0]?["content"]?.ToString() is { } masked ? masked : prompt;

        var db = services.GetRequiredService<AppDbContext>();
        var user = admitted.User.Id;
        if (await db.MediaJobs.CountAsync(j => j.OwnerId == user && j.Status == MediaJob.Working && j.CreatedAt > DateTimeOffset.UtcNow - MediaJobs.Lost, ct) >= MediaJobs.MostGoing)
        {
            await ErrorAsync(http, 429, "rate_limit_error", $"You have {MediaJobs.MostGoing} media jobs going already. Wait for one to finish.");
            return;
        }
        Guid? source = null;
        if (picture is not null)
        {
            var type = files.TryGetValue("image", out var f) || files.TryGetValue("input_reference", out f) ? f.Type : "image/png";
            var attachment = new ChatAttachment
            {
                UserId = user, FileName = "input." + MediaFiles.Extension(type), ContentType = type, Size = picture.Length, Kind = "image", Data = picture, Text = "",
                Origin = MediaJob.Api,
            };
            db.ChatAttachments.Add(attachment);
            source = attachment.Id;
        }
        Painted? painted = null;
        if (action == MediaJob.Edit && mask is not null)
        {
            try
            {
                painted = new Painted(picture!, Mask(picture!, mask));
            }
            catch (InvalidDataException e)
            {
                await ErrorAsync(http, 400, "invalid_request_error", e.Message);
                return;
            }
        }
        var options = new JsonObject();
        foreach (var name in new[] { "seconds", "width", "height", "strength" })
        {
            if (double.TryParse(fields.GetValueOrDefault(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                options[name] = number;
            }
        }
        if (fields.GetValueOrDefault("size")?.Split('x') is [var wide, var high] && int.TryParse(wide, out var w) && int.TryParse(high, out var h))
        {
            (options["width"], options["height"]) = (w, h);
        }
        if (fields.GetValueOrDefault("lyrics") is { Length: > 0 } lyrics)
        {
            options["lyrics"] = lyrics;
        }
        var line = log.BeginMedia(user, admitted.Key.Hash, model!, words, input);
        var job = new MediaJob
        {
            OwnerId = user, Action = action, Prompt = prompt.Length > 0 ? prompt : null, SourceId = source, Count = 1, Options = options.ToJsonString(), Phase = "Starting",
            Surface = MediaJob.Api, Model = model, KeyHash = admitted.Key.Hash, KeyAlias = admitted.Key.Alias, LineId = line?.Entry.Id,
        };
        db.MediaJobs.Add(job);
        await db.SaveChangesAsync(ct);
        var jobs = services.GetRequiredService<MediaJobs>();
        jobs.Go(job.Id, painted, line, KeySource.Of(http.Request, admitted.Key));

        // A picture is answered when it is made; a clip or music is asked for.
        if (IsJob(action))
        {
            await http.Response.WriteAsJsonAsync(View(job), ct);
            return;
        }
        await jobs.Finished(job.Id).WaitAsync(ct);
        var done = await db.MediaJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id, ct);
        if (done.Status != MediaJob.Done)
        {
            await ErrorAsync(http, 400, "generation_failed", done.Error ?? "It could not be made.");
            return;
        }
        var made = await MadeAsync(db, done, ct);
        await http.Response.WriteAsJsonAsync(new JsonObject
        {
            ["created"] = done.CreatedAt.ToUnixTimeSeconds(), ["data"] = new JsonArray([.. made.Select(a => (JsonNode)new JsonObject { ["b64_json"] = Convert.ToBase64String(a.Data!) })]),
        }, ct);
    }

    /// <summary>
    /// OpenAI's mask (a PNG of the picture's size, transparent where it is to change) as the studio's: white where it is to change.
    /// </summary>
    private static byte[] Mask(byte[] picture, byte[] mask)
    {
        var original = Png.Decode(picture);
        var given = Png.Decode(mask);
        if (given.Width != original.Width || given.Height != original.Height)
        {
            throw new InvalidDataException("The mask must be a PNG of the picture's size.");
        }
        var painted = new byte[given.Rgba.Length];
        for (var i = 0; i < painted.Length; i += 4)
        {
            var change = given.Rgba[i + 3] < 128 ? (byte)255 : (byte)0;
            (painted[i], painted[i + 1], painted[i + 2], painted[i + 3]) = (change, change, change, 255);
        }
        return Png.Encode(new Png.Image(given.Width, given.Height, painted));
    }

    private static async Task<List<ChatAttachment>> MadeAsync(AppDbContext db, MediaJob job, CancellationToken ct)
    {
        var ids = JsonSerializer.Deserialize<List<Guid>>(job.Items) ?? [];
        return await db.ChatAttachments.AsNoTracking().Where(a => ids.Contains(a.Id) && a.UserId == job.OwnerId).ToListAsync(ct);
    }

    /// <summary>The caller's own job by its id, or null after answering why not: another person's is as one that is not there.</summary>
    private static async Task<MediaJob?> MineAsync(HttpContext http, string action, string id)
    {
        http.Response.Headers.AccessControlAllowOrigin = "*";
        var ct = http.RequestAborted;
        var services = http.RequestServices;
        var holder = Key(http) is { Length: > 0 } key ? await services.GetRequiredService<KeyBook>().ForAsync(key, ct) : null;
        if (holder is null || holder.ExpiredAt(services.GetRequiredService<TimeProvider>().GetUtcNow()) || holder.Disabled || holder.ApiOff
            || Oidc.NetworkAccess.KeyRefusal(services.GetRequiredService<IConfiguration>(), http.Connection.RemoteIpAddress, holder) is not null)
        {
            await ErrorAsync(http, 401, "invalid_api_key", "Authentication Error: this API key is not known.");
            return null;
        }
        var job = id.StartsWith(Prefix(action), StringComparison.Ordinal) && Guid.TryParseExact(id[Prefix(action).Length..], "N", out var guid)
            ? await services.GetRequiredService<AppDbContext>().MediaJobs.AsNoTracking()
                .FirstOrDefaultAsync(j => j.Id == guid && j.OwnerId == holder.UserId && j.Surface == MediaJob.Api && j.Action == action, ct)
            : null;
        if (job is null)
        {
            await ErrorAsync(http, 404, "not_found", "There is no such job.");
        }
        return job;
    }

    private static async Task OneAsync(HttpContext http, string action, string id)
    {
        if (KeyMedia.Preflight(http) || await MineAsync(http, action, id) is not { } job)
        {
            return;
        }
        var ct = http.RequestAborted;
        if (HttpMethods.IsDelete(http.Request.Method))
        {
            if (job.Status == MediaJob.Working)
            {
                await ErrorAsync(http, 409, "invalid_request_error", "It is still being made.");
                return;
            }
            var db = http.RequestServices.GetRequiredService<AppDbContext>();
            var ids = JsonSerializer.Deserialize<List<Guid>>(job.Items) ?? [];
            await db.ChatAttachments.Where(a => ids.Contains(a.Id) || a.Id == job.SourceId && a.Origin == MediaJob.Api).ExecuteDeleteAsync(ct);
            await db.MediaJobs.Where(j => j.Id == job.Id).ExecuteDeleteAsync(ct);
            await http.Response.WriteAsJsonAsync(new { id, @object = Object(action) + ".deleted", deleted = true }, ct);
            return;
        }
        await http.Response.WriteAsJsonAsync(View(job), ct);
    }

    private static async Task ContentAsync(HttpContext http, string action, string id)
    {
        if (KeyMedia.Preflight(http) || await MineAsync(http, action, id) is not { } job)
        {
            return;
        }
        var made = job.Status == MediaJob.Done ? await MadeAsync(http.RequestServices.GetRequiredService<AppDbContext>(), job, http.RequestAborted) : [];
        if (made is not [{ Data: { } data } file, ..])
        {
            await ErrorAsync(http, 404, "not_found", job.Status == MediaJob.Done ? "Its result is no longer kept." : "It is not made yet.");
            return;
        }
        var type = file.ContentType;
        // A 3D model also as an STL to print (?format=stl&millimetres=100).
        if (action == MediaJob.Model3d && http.Request.Query["format"] == "stl")
        {
            var side = int.TryParse(http.Request.Query["millimetres"], out var mm) ? Math.Clamp(mm, 10, 1000) : 100;
            if (await http.RequestServices.GetRequiredService<StudioServer>().PrintAsync(data, side, http.RequestAborted) is not { } stl)
            {
                await ErrorAsync(http, 503, "unavailable", "The studio server did not make the STL.");
                return;
            }
            (data, type) = (AiMark.Mark(stl, "model/stl"), "model/stl");
        }
        http.Response.ContentType = type;
        http.Response.ContentLength = data.Length;
        await http.Response.Body.WriteAsync(data, http.RequestAborted);
    }

    /// <summary>The job's progress as server-sent events, until it ends: read from its row, so any replica can tell it.</summary>
    private static async Task EventsAsync(HttpContext http, string action, string id)
    {
        if (KeyMedia.Preflight(http) || await MineAsync(http, action, id) is not { } job)
        {
            return;
        }
        var ct = http.RequestAborted;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        var db = http.RequestServices.GetRequiredService<AppDbContext>();
        var said = "";
        var quiet = 0;
        while (true)
        {
            var view = View(job);
            var now = view.ToJsonString();
            if (now != said)
            {
                said = now;
                quiet = 0;
                var type = $"{view["object"]}.{view["status"]}";
                await http.Response.WriteAsync($"event: {type}\ndata: {new JsonObject { ["type"] = type, [view["object"]!.ToString()] = view.DeepClone() }.ToJsonString()}\n\n", ct);
                await http.Response.Body.FlushAsync(ct);
            }
            else if (++quiet % 15 == 0)
            {
                await http.Response.WriteAsync(": waiting\n\n", ct);
                await http.Response.Body.FlushAsync(ct);
            }
            if (job.Status != MediaJob.Working || DateTimeOffset.UtcNow - job.CreatedAt > MediaJobs.Lost)
            {
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            job = await db.MediaJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == job.Id, ct) ?? job;
        }
    }
}
