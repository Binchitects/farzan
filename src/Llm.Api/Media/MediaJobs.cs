// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Api.Models;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Media;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Media;

/// <summary>A painted edit's two pictures from the page, the same size: the picture as it was drawn there, and where it was painted (white).</summary>
/// <param name="Beyond">What is white is beyond the picture's edges: drawn new, to go with the rest, not changed by reference.</param>
public sealed record Painted(byte[] Picture, byte[] Mask, bool Beyond = false);

/// <summary>
/// The media studio's work, in the background: each job checks the person's credit, room, daily pictures and safeguards,
/// waits its turn on the GPU (the model loaded when it is not), has the picture or video server make it, keeps what was made
/// as the person's files and the studio's items, and books its cost in the gateway's log as the chat's. A job that takes a
/// while says so in the bell when done.
/// </summary>
public sealed partial class MediaJobs(IServiceScopeFactory scopes, TimeProvider clock, ILogger<MediaJobs> logger)
{
    /// <summary>Jobs a person may have going at once.</summary>
    public const int MostGoing = 3;
    /// <summary>A job still working after this was lost (its app stopped): it is shown as failed.</summary>
    public static readonly TimeSpan Lost = TimeSpan.FromMinutes(45);
    /// <summary>The thumbnails' longer side, in pixels.</summary>
    public const int ThumbSide = 384;
    /// <summary>A picture enlarged at most to this, a side (the upscaler makes it four times as large).</summary>
    public const int MostEnlarged = 8192;

    private readonly ConcurrentDictionary<Guid, Task> _running = new();

    public Task Finished(Guid job) => _running.TryGetValue(job, out var t) ? t : Task.CompletedTask;

    /// <param name="line">A key's job's line in the request log, held open while it runs.</param>
    /// <param name="source">What a key's caller said the job is for.</param>
    public void Go(Guid job, Painted? painted = null, Gateway.RequestLogWriter.Line? line = null, ModelSource? source = null)
    {
        _running[job] = Task.Run(async () =>
        {
            try
            {
                await RunAsync(job, painted, line, source, CancellationToken.None);
            }
            catch (Exception ex)
            {
                JobFailed(logger, job, ex);
                await FailAsync(job, "It stopped unexpectedly. Try again.");
                line?.End(Llm.Core.Chat.RequestLogEntry.Failed, 500, error: "It stopped unexpectedly.");
            }
            finally
            {
                _running.TryRemove(job, out _);
            }
        });
    }

    private sealed class Refused(string message) : Exception(message);

    /// <summary>The options a job was given (its JSON), read leniently.</summary>
    private static double? Number(JsonNode? o, string key) => o?[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    private async Task RunAsync(Guid id, Painted? painted, Gateway.RequestLogWriter.Line? line, ModelSource? source, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var job = await db.MediaJobs.SingleAsync(j => j.Id == id, ct);
        var me = await db.Users.AsNoTracking().SingleAsync(u => u.Id == job.OwnerId, ct);
        var started = clock.GetUtcNow();
        var api = job.Surface == MediaJob.Api;
        line?.Running();
        job.Source = source;
        // The id its ledger line and its log line share.
        job.LineId ??= Guid.CreateVersion7();
        try
        {
            var made = await MakeAsync(sp, db, job, me, painted, ct);
            // A key's job answers with its files; the studio's with its gallery's items.
            job.Items = JsonSerializer.Serialize(made.Select(i => api ? i.AttachmentId : i.Id));
            job.Status = MediaJob.Done;
            job.Phase = null;
        }
        catch (Exception ex) when (ex is Refused or SdServer.SdException or HttpRequestException or JsonException or InvalidDataException or TaskCanceledException
            or Vector.VectorRefusedException or Vector.SvgException or Chat.Tools.SandboxException or Chat.Tools.Browser.CdpException)
        {
            job.Status = MediaJob.Failed;
            job.Phase = null;
            var what = job.Action switch { MediaJob.Move => "clip", MediaJob.Speak => "speech", MediaJob.Music => "music", MediaJob.Export => "export", _ when MediaJob.OnVector(job.Action) => "drawing", _ => "picture" };
            var why = ex is Refused or Vector.VectorRefusedException ? ex.Message : $"The {what} could not be made: {ex.Message}";
            job.Error = why.Length > 2000 ? why[..2000] : why;
        }
        job.FinishedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(CancellationToken.None);
        // The studio's own work is in the log as a key's is (a key's line was there from the start).
        if (line is null && !api && job.Model is not null)
        {
            var log = sp.GetRequiredService<Gateway.RequestLogWriter>();
            var sent = job.SourceId is not { } from ? null : job.Plugin is not null
                ? await db.ChatAttachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == from, CancellationToken.None)
                : await db.MediaItems.AsNoTracking().Where(i => i.Id == from).Join(db.ChatAttachments, i => i.AttachmentId, a => a.Id, (_, a) => a)
                    .FirstOrDefaultAsync(CancellationToken.None);
            var input = sent?.Data is { } bytes ? Gateway.MediaFiles.Keep("input." + Gateway.MediaFiles.Extension(sent.ContentType), sent.ContentType, bytes).File : null;
            line = await log.BeginMediaAsync(me.Email, me.Id, job.Model, job.Prompt ?? $"({job.Action})", input is null ? [] : [input], job.LineId);
        }
        if (line is not null)
        {
            await LogAsync(db, job, line);
        }
        await ToldAsync(sp, db, job);
        if (api && job.Status != MediaJob.Done)
        {
            Unmade(sp, me, job);
        }
        if (api)
        {
            return;
        }
        // Work that took a while is said in the bell: the person may have left the page.
        if (job.FinishedAt - started > TimeSpan.FromSeconds(45))
        {
            var what = job.Action switch
            {
                MediaJob.Move => "clip", MediaJob.Speak => "speech", MediaJob.Music => "music", MediaJob.Cutout => "picture", MediaJob.Export => "export",
                _ when MediaJob.OnVector(job.Action) => "drawing", _ => "pictures",
            };
            await sp.GetRequiredService<Notifications.Notifier>().SendAsync(job.OwnerId, job.Status == MediaJob.Done
                ? new Notifications.News("media", $"Your {what} {(what == "pictures" ? "are" : "is")} ready", job.Prompt, "/media")
                : new Notifications.News("media", $"Your {what} could not be made", job.Error, "/media"), CancellationToken.None);
        }
    }

    /// <summary>A key's failed job has its line in the ledger too, as a failed media request does.</summary>
    private static void Unmade(IServiceProvider sp, AppUser me, MediaJob job) =>
        sp.GetRequiredService<Gateway.ModelGateway>().Failed(new(me.Email ?? "", SourceOf(job), MediaJob.Api, KeyHash: job.KeyHash, KeyAlias: job.KeyAlias, Line: job.LineId), job.Model ?? "",
            job.Action is MediaJob.Move ? "video" : job.Action is MediaJob.Music ? "music" : "image", job.Error ?? "It could not be made.");

    /// <summary>A key's job's end in the request log: what it made, or why not.</summary>
    private static async Task LogAsync(AppDbContext db, MediaJob job, Gateway.RequestLogWriter.Line line)
    {
        if (job.Status != MediaJob.Done)
        {
            line.End(Llm.Core.Chat.RequestLogEntry.Failed, 400, error: job.Error);
            return;
        }
        var ids = JsonSerializer.Deserialize<List<Guid>>(job.Items) ?? [];
        if (job.Surface != MediaJob.Api)
        {
            ids = await db.MediaItems.AsNoTracking().Where(i => ids.Contains(i.Id)).Select(i => i.AttachmentId).ToListAsync();
        }
        var files = new List<Llm.Core.Chat.RequestLogFile>();
        var notes = new List<string>();
        foreach (var made in await db.ChatAttachments.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync())
        {
            var (file, note) = Gateway.MediaFiles.Keep($"{Gateway.MediaFiles.Made}{files.Count + 1}.{Gateway.MediaFiles.Extension(made.ContentType)}", made.ContentType, made.Data!);
            if (file is not null)
            {
                files.Add(file);
            }
            if (note is not null)
            {
                notes.Add(note);
            }
        }
        line.Attach(files);
        line.End(Llm.Core.Chat.RequestLogEntry.Done, 200, notes.Count > 0 ? string.Join(' ', notes) : "(made)");
    }

    /// <summary>The kind a plugin knows the work by.</summary>
    public static string KindOf(string action) => action switch
    {
        MediaJob.Move => "video", MediaJob.Speak => "speech", MediaJob.Music => "music", MediaJob.Model3d or MediaJob.Refine3d => "model3d", _ => "picture",
    };

    /// <summary>A plugin's job's files, as the person's files (the studio's gallery holds them).</summary>
    public static async Task<List<ChatAttachment>> FilesOfAsync(AppDbContext db, MediaJob job, CancellationToken ct)
    {
        var items = job.Status == MediaJob.Done ? JsonSerializer.Deserialize<List<Guid>>(job.Items) ?? [] : [];
        var ids = await db.MediaItems.AsNoTracking().Where(i => items.Contains(i.Id)).Select(i => i.AttachmentId).ToListAsync(ct);
        return await db.ChatAttachments.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(ct);
    }

    private static async Task ToldAsync(IServiceProvider sp, AppDbContext db, MediaJob job)
    {
        if (job.Plugin is null)
        {
            return;
        }
        var files = await FilesOfAsync(db, job, CancellationToken.None);
        await sp.GetRequiredService<Plugins.PluginEvents>().EmitAsync("media.finished", new JsonObject
        {
            ["jobId"] = job.Id.ToString(), ["kind"] = KindOf(job.Action), ["status"] = job.Status,
            ["fileIds"] = new JsonArray([.. files.Select(f => (JsonNode)f.Id.ToString())]),
        }, job.OwnerId, CancellationToken.None, job.Plugin);
    }

    private async Task FailAsync(Guid id, string why)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.MediaJobs.SingleOrDefaultAsync(j => j.Id == id && j.Status == MediaJob.Working) is { } job)
            {
                (job.Status, job.Phase, job.Error, job.FinishedAt) = (MediaJob.Failed, null, why, clock.GetUtcNow());
                await db.SaveChangesAsync();
                await ToldAsync(scope.ServiceProvider, db, job);
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or Npgsql.NpgsqlException)
        {
            JobFailed(logger, id, ex);
        }
    }

    private static async Task PhaseAsync(AppDbContext db, MediaJob job, string phase)
    {
        (job.Phase, job.Progress) = (phase, 0);
        await db.SaveChangesAsync();
    }

    /// <summary>How far the server's drawing is, after what it is doing: the studio and the job's events show it.</summary>
    /// <summary>The seed the job was asked to draw with; null: a new one.</summary>
    private static long? Seed(JsonNode? options) => options?["seed"] is JsonValue v && v.TryGetValue<long>(out var seed) ? seed : null;

    private static Func<int, int, Task> Steps(AppDbContext db, MediaJob job)
    {
        var doing = job.Phase;
        return async (done, total) =>
        {
            (job.Phase, job.Progress) = ($"{doing}: step {done} of {total}", Math.Min(99, done * 100 / total));
            await db.SaveChangesAsync();
        };
    }

    private static async Task<MediaControl.Model> ModelAsync(IServiceProvider sp, AppUser me, string mode, string? named, CancellationToken ct)
    {
        var media = sp.GetRequiredService<MediaControl>();
        var ours = media.All.Where(m => m.Mode == mode).Select(m => m.Name).ToList();
        var allowed = await sp.GetRequiredService<ModelPolicy>().AllowedAsync(me, ours, ct);
        if (named is not null)
        {
            return media.All.FirstOrDefault(m => m.Mode == mode && m.Name == named && allowed.Contains(m.Name)) ?? throw new Refused($"You may not use {named} for this.");
        }
        return media.Pick(mode, null, allowed)
            ?? throw new Refused(mode == Llm.Core.Models.MediaModes.Video ? "There is no video model you may use (Admin → Models)." : "There is no picture model you may use (Admin → Models).");
    }

    private static async Task<IReadOnlyList<MediaItem>> MakeAsync(IServiceProvider sp, AppDbContext db, MediaJob job, AppUser me, Painted? painted, CancellationToken ct)
    {
        if (MediaJob.OnStudio(job.Action))
        {
            return await StudioAsync(sp, db, job, me, ct);
        }
        if (MediaJob.OnVector(job.Action))
        {
            return await Vector.VectorJobs.RunAsync(sp, db, job, me, phase => PhaseAsync(db, job, phase), ct);
        }
        var video = job.Action == MediaJob.Move;
        var options = JsonNode.Parse(job.Options);
        var api = job.Surface == MediaJob.Api;
        var model = await ModelAsync(sp, me, video ? Llm.Core.Models.MediaModes.Video : Llm.Core.Models.MediaModes.Image, job.Model, ct);
        job.Model = model.Name;
        var source = await SourceAsync(db, job, me, ct);
        var file = source is null ? null : await db.ChatAttachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == source.AttachmentId, ct);
        // A key may ask for a clip from words alone.
        if (job.Action != MediaJob.Make && file?.Data is null && !(api && job.Action == MediaJob.Move && job.SourceId is null))
        {
            throw new Refused("The picture it works on is gone.");
        }
        var size = file?.Data is { } d ? Png.SizeOf(d) : null;
        if (job.Action == MediaJob.Enlarge && size is { } s && Math.Max(s.Width, s.Height) * 4 > MostEnlarged)
        {
            throw new Refused($"This picture is large already: enlarging makes it four times as large, at most {MostEnlarged:N0} pixels a side.");
        }

        // What the person may: credit, room, today's pictures, and the safeguards on their words.
        if (await sp.GetRequiredService<Gateway.Credit>().RefusalAsync(me, video ? Llm.Core.Access.CreditKind.Video : Llm.Core.Access.CreditKind.Pictures, ct) is { } spent)
        {
            throw new Refused(spent);
        }
        if (await sp.GetRequiredService<Storage.StorageQuotas>().RefusalAsync(me.Id, 0, ct) is { } full)
        {
            throw new Refused(full);
        }
        var safeguards = sp.GetRequiredService<Safeguards.Safeguards>();
        var count = job.Action is MediaJob.Make or MediaJob.Vary ? Math.Clamp(job.Count, 1, 4) : 1;
        for (var i = 0; i < count; i++)
        {
            if (await safeguards.TakeImageAsync(me.Id, ct) is { } limit)
            {
                count = i == 0 ? throw new Refused(limit) : i;
                break;
            }
        }
        var prompt = job.Prompt ?? source?.Prompt ?? "";
        if (job.Prompt is { Length: > 0 } words)
        {
            var verdict = await safeguards.CheckMessageAsync(me, words, 0, false, model.Name, ct);
            if (!verdict.Allowed)
            {
                throw new Refused(verdict.Reason ?? "A rule here stopped these words.");
            }
            prompt = verdict.Text ?? words;
        }
        // What to leave out is the person's words as well: the same rules read it.
        var negative = options?["negative"]?.GetValue<string>();
        if (negative is not null)
        {
            var verdict = await safeguards.CheckMessageAsync(me, negative, 0, false, model.Name, ct);
            if (!verdict.Allowed)
            {
                throw new Refused(verdict.Reason ?? "A rule here stopped these words.");
            }
            negative = verdict.Text ?? negative;
        }
        // LoRAs and an upscaler are files of the library: named, never a path.
        var media = sp.GetRequiredService<MediaControl>();
        var loras = (options?["loras"] as JsonArray ?? []).Select(l => new SdServer.Lora(l!["name"]!.GetValue<string>(), l["weight"]!.GetValue<double>())).ToList();
        if (loras.FirstOrDefault(l => !media.Loras.Contains(l.Name)) is { } absent)
        {
            throw new Refused($"There is no LoRA named {absent.Name} in the library (Admin → Models → Find on Hugging Face, LoRAs).");
        }
        var upscaler = options?["upscaler"]?.GetValue<string>();
        if (upscaler is not null && !media.Upscalers.Contains(upscaler))
        {
            throw new Refused($"There is no upscaler named {upscaler} in the library (Admin → Models → Find on Hugging Face, Upscalers).");
        }
        var extra = new SdServer.Extra(negative, options?["detail"]?.GetValue<string>(), (int?)Number(options, "steps"), Number(options, "cfg"), options?["sampler"]?.GetValue<string>(),
            options?["scheduler"]?.GetValue<string>(), loras, Number(options, "refine") is { } larger ? new(larger, Number(options, "refineStrength") ?? 0.4, upscaler) : null);
        var others = new List<string>();
        foreach (var id in (options?["more"] as JsonArray ?? []).Select(x => Guid.Parse(x!.GetValue<string>())))
        {
            var other = await db.MediaItems.AsNoTracking().Where(i => i.Id == id && i.OwnerId == me.Id).Join(db.ChatAttachments, i => i.AttachmentId, a => a.Id, (_, a) => new { a.Data, a.ContentType })
                .SingleOrDefaultAsync(ct);
            others.Add(SdServer.DataUrl(other?.Data ?? throw new Refused("A picture it works from is gone."), other.ContentType));
        }

        // Its turn on the GPU (one picture or video at a time, room made for it when short), then the model loaded.
        await PhaseAsync(db, job, "Waiting for its turn on the GPU");
        var gpu = sp.GetRequiredService<GpuShare>();
        var server = sp.GetRequiredService<SdServer>();
        await using var hold = await gpu.HoldAsync(model, ct);
        await PhaseAsync(db, job, $"Loading {model.Name}");
        if (await media.ReadyAsync(model.Name, ct) is { } notReady)
        {
            throw new Refused(notReady);
        }
        var began = DateTimeOffset.UtcNow;
        var (w, h) = Fit(Number(options, "width") ?? size?.Width ?? 1024, Number(options, "height") ?? size?.Height ?? 1024);
        var results = new List<(byte[] Data, string Type, int? Width, int? Height, double? Seconds)>();
        // A server that restarted meanwhile (its settings changed, a new upscaler) is waited for once more, and asked again.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                results.Clear();
                switch (job.Action)
                {
                    case MediaJob.Make:
                        await PhaseAsync(db, job, count == 1 ? "Drawing" : $"Drawing {count} pictures");
                        results.AddRange((await server.PicturesAsync(model, prompt, w, h, count, ct, steps: Steps(db, job), seed: Seed(options), extra: extra))
                            .Select(p => (p, "image/png", Png.SizeOf(p)?.Width ?? (int?)w, Png.SizeOf(p)?.Height ?? (int?)h, (double?)null)));
                        break;
                    case MediaJob.Vary:
                        await PhaseAsync(db, job, count == 1 ? "Drawing a variation" : $"Drawing {count} variations");
                        results.AddRange((await server.PicturesAsync(model, prompt, w, h, count, ct, start: SdServer.DataUrl(file!.Data!, file.ContentType),
                            strength: Math.Clamp(Number(options, "strength") ?? 0.55, 0.2, 0.9), steps: Steps(db, job), seed: Seed(options), extra: extra)).Select(p => (p, "image/png", (int?)w, (int?)h, (double?)null)));
                        break;
                    case MediaJob.Edit:
                        await PhaseAsync(db, job, "Changing it");
                        if (painted is { Beyond: true })
                        {
                            // Drawn from noise where the mask is white, the rest held as it is at each step: a reference with a filler
                            // in it comes back with its filler. All that is a little white is drawn, then blended by the soft mask.
                            var original = Png.Decode(painted.Picture);
                            var mask = Png.Decode(painted.Mask);
                            var (tw, th) = DrawSize(original.Width, original.Height);
                            var drawn = (await server.PicturesAsync(model, prompt, tw, th, 1, ct, start: SdServer.DataUrl(Png.Encode(Png.Resize(original, tw, th))), strength: 1,
                                mask: SdServer.DataUrl(Png.Encode(Png.Resize(Png.Hard(mask), tw, th))), steps: Steps(db, job), seed: Seed(options), extra: extra))[0];
                            var blended = Png.Blend(original, Png.Resize(Png.Decode(drawn), original.Width, original.Height), mask);
                            results.Add((Png.Encode(blended), "image/png", blended.Width, blended.Height, null));
                        }
                        else if (painted is not null)
                        {
                            // Only the painted part and some of what is around it, drawn again by reference (what this model does well)
                            // at a size it works well at; put back in its place, and only the painted part kept, its edge soft.
                            var original = Png.Decode(painted.Picture);
                            var mask = Png.Decode(painted.Mask);
                            var area = Png.AreaAround(mask, MinArea) ?? throw new Refused("Paint over the part to change first.");
                            var part = Png.Crop(original, area);
                            var (tw, th) = DrawSize(area.Width, area.Height);
                            var drawn = (await server.PicturesAsync(model, prompt, tw, th, 1, ct, references: [SdServer.DataUrl(Png.Encode(part))], steps: Steps(db, job), seed: Seed(options), extra: extra))[0];
                            var changed = Png.Paste(original, Png.Resize(Png.Decode(drawn), area.Width, area.Height), area.X, area.Y);
                            var blended = Png.Blend(original, changed, mask);
                            results.Add((Png.Encode(blended), "image/png", blended.Width, blended.Height, null));
                        }
                        else
                        {
                            results.AddRange((await server.PicturesAsync(model, prompt, w, h, 1, ct, references: [SdServer.DataUrl(file!.Data!, file.ContentType), .. others], steps: Steps(db, job), seed: Seed(options), extra: extra))
                                .Select(p => (p, "image/png", (int?)w, (int?)h, (double?)null)));
                        }
                        break;
                    case MediaJob.Enlarge:
                        await PhaseAsync(db, job, "Enlarging");
                        var (big, bw, bh) = await server.EnlargeAsync(model, file!.Data!, ct, upscaler);
                        results.Add((big, "image/jpeg", bw, bh, null));
                        break;
                    case MediaJob.Move:
                        var seconds = (int)Math.Clamp(Number(options, "seconds") ?? 3, 1, Math.Max(1, model.Row.MaxSeconds ?? 5));
                        await PhaseAsync(db, job, $"Making a {seconds}-second clip (a few minutes)");
                        var (clip, type) = await server.VideoAsync(model, prompt.Length > 0 ? prompt : "gentle natural motion, the camera still", seconds, ct,
                            start: file is null ? null : SdServer.DataUrl(file.Data!, file.ContentType), size: SdServer.VideoSize(model, size?.Width ?? w, size?.Height ?? h), steps: Steps(db, job), seed: Seed(options), extra: extra);
                        results.Add((clip, type, null, null, seconds));
                        break;
                    default:
                        throw new Refused("Unknown work.");
                }
                break;
            }
            catch (HttpRequestException) when (attempt == 1)
            {
                await PhaseAsync(db, job, $"Waiting for {model.Name} to start again");
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
                if (await media.ReadyAsync(model.Name, ct) is { } stillNot)
                {
                    throw new Refused(stillNot);
                }
            }
        }
        media.Touch(model.Name);
        await PhaseAsync(db, job, "Keeping it");

        var bytes = results.Sum(r => (long)r.Data.Length);
        if (await sp.GetRequiredService<Storage.StorageQuotas>().RefusalAsync(me.Id, bytes, ct) is { } noRoom)
        {
            throw new Refused(noRoom);
        }
        var items = new List<MediaItem>();
        var stem = Path.GetFileNameWithoutExtension(Chat.Tools.ImageTool.FileName(prompt.Length > 0 ? prompt : source?.Prompt ?? job.Action));
        foreach (var (made, type, rw, rh, secs) in results)
        {
            // Marked as made by a model, in its own metadata where the format has a place for it (AI Act Art. 50(2)).
            var data = AiMark.Mark(made, type, composite: source is not null);
            var attachment = new ChatAttachment
            {
                UserId = me.Id, FileName = stem + type switch { "image/png" => ".png", "image/jpeg" => ".jpg", "video/webm" => ".webm", _ => ".avi" }, ContentType = type, Size = data.Length,
                Kind = video ? "video" : "image", Data = data, Text = "", Seconds = secs, Origin = api ? MediaJob.Api : video ? "video" : "picture",
            };
            db.ChatAttachments.Add(attachment);
            var item = new MediaItem
            {
                OwnerId = me.Id, AttachmentId = attachment.Id, Kind = video ? MediaItem.Video : MediaItem.Picture, Action = job.Action,
                Prompt = prompt.Length > 0 ? prompt : null, // A plugin's starts from a file of the person's, not from a picture of the gallery.
                ParentId = job.Plugin is null ? source?.Id : null, Width = rw, Height = rh, Seconds = secs, Model = model.Name,
                // An enlargement looks as its picture did, small; a clip, as the picture it starts from.
                Thumb = type == "image/png" ? Thumb(data) : source?.Thumb,
            };
            if (!api)
            {
                db.MediaItems.Add(item);
            }
            items.Add(item);
        }
        await db.SaveChangesAsync(ct);

        // Booked as the chat's request (its key, the person), at the model's price.
        var prices = sp.GetRequiredService<Gateway.PriceBook>();
        var spendLog = sp.GetRequiredService<Gateway.SpendLog>();
        if (video)
        {
            var secs = results[0].Seconds ?? 0;
            await spendLog.BookVideoAsync(me.Email ?? "", model.Name, secs, (model.Row.UnitPrice ?? prices.Defaults.PerVideoSecond) * (decimal)secs, began, DateTimeOffset.UtcNow, SourceOf(job), ct, BookerOf(job));
        }
        else
        {
            await spendLog.BookPicturesAsync(me.Email ?? "", model.Name, results.Count, (model.Row.UnitPrice ?? prices.Defaults.PerImage) * results.Count, began, DateTimeOffset.UtcNow, SourceOf(job), ct,
                BookerOf(job));
        }
        return items;
    }

    /// <summary>What the job is in the ledger: what its key's caller said of it, else the studio's work.</summary>
    internal static ModelSource SourceOf(MediaJob job) => job.Source ?? new ModelSource(SourceKind.Media, job.Id);

    /// <summary>Whose call it is in the ledger: a key's job's, with its line in the request log; else the chat's.</summary>
    private static Gateway.Booker BookerOf(MediaJob job) => job.Surface == MediaJob.Api ? new(MediaJob.Api, job.KeyHash, job.KeyAlias, job.LineId)
        : new("media", null, Chat.ChatKey.Alias, job.LineId, job.Plugin is null ? null : "plugin:" + job.Plugin);

    /// <summary>What the job works on: the person's gallery item, or the file a key sent.</summary>
    private static async Task<MediaItem?> SourceAsync(AppDbContext db, MediaJob job, AppUser me, CancellationToken ct)
    {
        if (job.SourceId is not { } id)
        {
            return null;
        }
        return job.Surface == MediaJob.Api || job.Plugin is not null
            ? new MediaItem { Id = id, OwnerId = me.Id, AttachmentId = id, Kind = MediaItem.Picture, Action = "upload" }
            : await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == me.Id, ct);
    }

    /// <summary>The least a painted change's area is, a side (with what is around the painting): the model needs to see where it is.</summary>
    public const int MinArea = 256;

    /// <summary>The size a painted change's area is drawn at: its longer side 768 to 1024 pixels (a small area made larger), each a multiple of 16.</summary>
    public static (int Width, int Height) DrawSize(int width, int height)
    {
        var longer = Math.Max(width, height);
        var scale = Math.Clamp(longer, 768, 1024) / (double)longer;
        return Fit(width * scale, height * scale);
    }

    /// <summary>
    /// Work for the studio server: a picture's background taken away, words spoken (in a voice from a sample of the person's,
    /// which they said they may use), music. Credit, room, safeguards first; the server's turn; kept and booked as the rest.
    /// </summary>
    private static async Task<IReadOnlyList<MediaItem>> StudioAsync(IServiceProvider sp, AppDbContext db, MediaJob job, AppUser me, CancellationToken ct)
    {
        var options = JsonNode.Parse(job.Options);
        var server = sp.GetRequiredService<StudioServer>();
        var api = job.Surface == MediaJob.Api;
        var source = await SourceAsync(db, job, me, ct);
        var file = source is null ? null : await db.ChatAttachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == source.AttachmentId, ct);
        if (file?.Data is null && (job.Action == MediaJob.Cutout || job.Action == MediaJob.Model3d && job.SourceId is not null))
        {
            throw new Refused("The picture it works on is gone.");
        }
        // The picture a 3D model is refined from: the one chosen, else the one it was made of, else the small one it is shown with
        // (all that is kept of a model made from words).
        byte[]? shown = null;
        if (job.Action == MediaJob.Refine3d)
        {
            if (source is null || file?.Data is null)
            {
                throw new Refused("The 3D model it works on is gone.");
            }
            shown = await SeenAsync(db, me.Id, source, options, ct) ?? throw new Refused("Choose the picture this 3D model is of: none was kept with it.");
        }
        byte[]? voice = null;
        if (job.Action == MediaJob.Speak && options?["voice"]?.GetValue<string>() is { } v && Guid.TryParse(v, out var voiceId))
        {
            voice = await db.ChatAttachments.AsNoTracking().Where(a => a.Id == voiceId && a.UserId == me.Id && (a.Kind == "audio" || a.Kind == "video"))
                .Select(a => a.Kind == "video" ? a.Sound : a.Data).SingleOrDefaultAsync(ct) ?? throw new Refused("The voice sample is gone.");
        }
        var credit = job.Action is MediaJob.Cutout or MediaJob.Model3d or MediaJob.Refine3d ? Llm.Core.Access.CreditKind.Pictures : Llm.Core.Access.CreditKind.Speech;
        if (await sp.GetRequiredService<Gateway.Credit>().RefusalAsync(me, credit, ct) is { } spent)
        {
            throw new Refused(spent);
        }
        if (await sp.GetRequiredService<Storage.StorageQuotas>().RefusalAsync(me.Id, 0, ct) is { } full)
        {
            throw new Refused(full);
        }
        var safeguards = sp.GetRequiredService<Safeguards.Safeguards>();
        if (job.Action == MediaJob.Cutout && await safeguards.TakeImageAsync(me.Id, ct) is { } limit)
        {
            throw new Refused(limit);
        }
        var prompt = job.Prompt ?? "";
        var lyrics = options?["lyrics"]?.GetValue<string>();
        foreach (var words in new[] { job.Prompt, lyrics }.OfType<string>().Where(w => w.Length > 0))
        {
            var verdict = await safeguards.CheckMessageAsync(me, words, 0, false, null, ct);
            if (!verdict.Allowed)
            {
                throw new Refused(verdict.Reason ?? "A rule here stopped these words.");
            }
            if (words == job.Prompt)
            {
                prompt = verdict.Text ?? words;
            }
            else
            {
                lyrics = verdict.Text ?? words;
            }
        }

        // A 3D model from words: its object drawn first, alone on white, as a picture (booked as one).
        byte[]? drawn = null;
        if (job.Action == MediaJob.Model3d && job.SourceId is null)
        {
            if (await safeguards.TakeImageAsync(me.Id, ct) is { } most)
            {
                throw new Refused(most);
            }
            var painter = await ModelAsync(sp, me, Llm.Core.Models.MediaModes.Image, null, ct);
            await PhaseAsync(db, job, "Waiting for its turn on the GPU");
            await using var turn = await sp.GetRequiredService<GpuShare>().HoldAsync(painter, ct);
            await PhaseAsync(db, job, $"Loading {painter.Name}");
            var media = sp.GetRequiredService<MediaControl>();
            if (await media.ReadyAsync(painter.Name, ct) is { } notReady)
            {
                throw new Refused(notReady);
            }
            await PhaseAsync(db, job, "Drawing it first");
            var at = DateTimeOffset.UtcNow;
            drawn = (await sp.GetRequiredService<SdServer>().PicturesAsync(painter, $"{prompt}, a single object, full view, centered, on a plain white background", 1024, 1024, 1, ct))[0];
            media.Touch(painter.Name);
            var each = painter.Row.UnitPrice ?? sp.GetRequiredService<Gateway.PriceBook>().Defaults.PerImage;
            // Its own line in the request log, which its ledger line shares; what it cost is kept with the job.
            var drawing = prompt;
            var logged = await sp.GetRequiredService<Gateway.RequestLogWriter>()
                .RecordMediaAsync(me.Email, me.Id, painter.Name, drawing, drawn, "image/png", job.Surface == MediaJob.Api ? job.KeyHash : null);
            await sp.GetRequiredService<Gateway.SpendLog>().BookPicturesAsync(me.Email ?? "", painter.Name, 1, each, at, DateTimeOffset.UtcNow, SourceOf(job), ct,
                job.Surface == MediaJob.Api ? new(MediaJob.Api, job.KeyHash, job.KeyAlias, logged.Line) : logged);
            var kept = JsonNode.Parse(job.Options)!.AsObject();
            kept["drawnCost"] = each;
            job.Options = kept.ToJsonString();
        }
        // Its turn on the GPU (with pictures and videos), and room made when the server has less free than its model needs.
        await PhaseAsync(db, job, "Waiting for its turn on the GPU");
        // A 3D model of the library: the one the job names, else the default; its files must be there.
        Llm.Core.Models.Model3d? shaper = null;
        if (job.Action is MediaJob.Model3d or MediaJob.Refine3d)
        {
            var called = job.Action == MediaJob.Refine3d ? "3D refiner" : "3D model";
            shaper = await Llm.Api.Models.Models3d.FindAsync(db, job.Model, ct, job.Action == MediaJob.Refine3d)
                ?? throw new Refused(job.Model is null ? $"There is no {called} in the library (Admin → Models)." : $"There is no {called} named {job.Model} in the library.");
            if (Llm.Api.Models.Models3d.Missing(shaper, sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Llm.Api.Models.EngineOptions>>().Value.LibraryDir) is { Count: > 0 } absent)
            {
                throw new Refused($"{shaper.Name}'s files are not in the library yet: {string.Join(", ", absent)}.");
            }
        }
        var kind = shaper is null ? StudioServer.KindOf(job.Action) : Llm.Api.Models.Models3d.KindOf(shaper);
        var health = await server.HealthAsync(ct);
        var need = health?.Loaded.Contains(kind) == true ? 0 : shaper is null ? StudioServer.NeedMb(kind) : Llm.Api.Models.Models3d.NeedMb(shaper);
        await using var hold = await sp.GetRequiredService<GpuShare>().HoldStudioAsync(job.Action switch
        {
            MediaJob.Cutout => StudioServer.CutoutModel, MediaJob.Speak => StudioServer.VoiceModel, MediaJob.Model3d or MediaJob.Refine3d => shaper!.Name, _ => StudioServer.MusicModel,
        }, need, async c => (await server.HealthAsync(c))?.FreeMb, server.UnloadAsync, ct);
        byte[] data;
        string type, model, call;
        double? seconds = null;
        int? width = null, height = null;
        var began = DateTimeOffset.UtcNow;
        try
        {
            switch (job.Action)
            {
                case MediaJob.Cutout:
                    await PhaseAsync(db, job, "Taking the background away");
                    // The person's picture, changed by a model: marked so (AI Act Art. 50(2)).
                    data = AiMark.Mark(await server.CutoutAsync(file!.Data!, file.ContentType, ct), "image/png", composite: true);
                    (type, model, call) = ("image/png", StudioServer.CutoutModel, Gateway.SpendLog.PictureCall);
                    (width, height) = Png.SizeOf(data) is { } wh ? (wh.Width, wh.Height) : (source!.Width, source.Height);
                    break;
                case MediaJob.Model3d:
                    await PhaseAsync(db, job, "Shaping it in 3D (a few minutes)");
                    (data, _) = await server.Model3dAsync(file?.Data ?? drawn!, shaper!, (int)Math.Clamp(Number(options, "faces") ?? 200_000, 1_000, 1_000_000), ct, Seed(options));
                    (type, model, call) = ("model/gltf-binary", shaper!.Name, Gateway.SpendLog.ModelCall);
                    data = AiMark.Mark(data, type);
                    break;
                case MediaJob.Refine3d:
                    await PhaseAsync(db, job, "Refining its shape (a few minutes)");
                    (data, _) = await server.Refine3dAsync(file!.Data!, shown!, shaper!, (int)Math.Clamp(Number(options, "faces") ?? 500_000, 1_000, 1_000_000), ct, Seed(options));
                    (type, model, call) = ("model/gltf-binary", shaper!.Name, Gateway.SpendLog.ModelCall);
                    data = AiMark.Mark(data, type);
                    break;
                case MediaJob.Speak:
                    await PhaseAsync(db, job, voice is null ? "Speaking" : "Speaking in the voice of the sample");
                    (data, var said) = await server.SpeakAsync(prompt, voice, Math.Clamp(Number(options, "exaggeration") ?? 0.5, 0.25, 1.5), ct, Number(options, "pace"), Number(options, "variation"));
                    (type, model, call, seconds) = ("audio/mpeg", StudioServer.VoiceModel, Gateway.SpendLog.SpeechCall, said);
                    // Marked as made by a model, in its own metadata (AI Act Art. 50(2)).
                    data = AiMark.Mark(data, type);
                    break;
                default:
                    var length = Math.Clamp(Number(options, "seconds") ?? 30, 5, 240);
                    await PhaseAsync(db, job, $"Making {length:0} seconds of music (about a minute)");
                    (data, var made) = await server.MusicAsync(prompt, lyrics, length, ct,
                        options?["detail"]?.GetValue<string>() switch { "draft" => 40, "fine" => 90, _ => null }, Seed(options));
                    (type, model, call, seconds) = ("audio/mpeg", StudioServer.MusicModel, Gateway.SpendLog.MusicCall, made);
                    data = AiMark.Mark(data, type);
                    break;
            }
        }
        catch (SdServer.SdException ex) when (ex.Message.Contains("GPU", StringComparison.Ordinal) && hold.Unloaded.Count == 0)
        {
            throw new Refused($"{ex.Message} No chat model could make room now (each is kept loaded or in use).");
        }
        await PhaseAsync(db, job, "Keeping it");
        if (await sp.GetRequiredService<Storage.StorageQuotas>().RefusalAsync(me.Id, data.Length, ct) is { } noRoom)
        {
            throw new Refused(noRoom);
        }
        var picture = type == "image/png";
        var shape = type == "model/gltf-binary";
        var stem = Path.GetFileNameWithoutExtension(Chat.Tools.ImageTool.FileName(prompt.Length > 0 ? prompt : source?.Prompt ?? job.Action));
        var attachment = new ChatAttachment
        {
            UserId = me.Id, FileName = stem + (picture ? "-cutout.png" : shape ? ".glb" : ".mp3"), ContentType = type, Size = data.Length, Kind = picture ? "image" : shape ? "file" : "audio",
            Data = data, Text = job.Action == MediaJob.Speak ? prompt : "", Seconds = seconds, Origin = api ? MediaJob.Api : picture ? "picture" : shape ? "model" : job.Action == MediaJob.Music ? "music" : "speech",
        };
        db.ChatAttachments.Add(attachment);
        var item = new MediaItem
        {
            OwnerId = me.Id, AttachmentId = attachment.Id, Kind = picture ? MediaItem.Picture : shape ? MediaItem.Shape : MediaItem.Sound, Action = job.Action,
            Prompt = prompt.Length > 0 ? prompt : source?.Prompt, ParentId = job.Plugin is null ? source?.Id : null, Width = width, Height = height, Seconds = seconds, Model = model,
            Thumb = picture ? Thumb(data) : job.Action == MediaJob.Refine3d ? source!.Thumb ?? Thumb(shown!) : shape && (file?.Data ?? drawn) is { } seen ? Thumb(seen) : null,
        };
        if (!api)
        {
            db.MediaItems.Add(item);
        }
        await db.SaveChangesAsync(ct);

        var prices = sp.GetRequiredService<Gateway.PriceBook>();
        var spendLog = sp.GetRequiredService<Gateway.SpendLog>();
        var now = DateTimeOffset.UtcNow;
        job.Model ??= model;
        switch (job.Action)
        {
            case MediaJob.Cutout:
                await spendLog.BookPicturesAsync(me.Email ?? "", model, 1, prices.Images(1), began, now, SourceOf(job), ct, BookerOf(job));
                break;
            case MediaJob.Model3d or MediaJob.Refine3d:
                await spendLog.Book3dAsync(me.Email ?? "", model, shaper is null ? prices.Defaults.Per3dModel : Llm.Api.Models.Models3d.PriceOf(shaper, prices.Defaults), began, now, SourceOf(job), ct, BookerOf(job));
                break;
            case MediaJob.Speak:
                await spendLog.BookSoundAsync(call, me.Email ?? "", model, prompt.Length, prices.Speech(prompt.Length), began, now, SourceOf(job), ct, BookerOf(job));
                break;
            default:
                await spendLog.BookSoundAsync(call, me.Email ?? "", model, seconds ?? 0, prices.Defaults.PerMusicMinute * (decimal)(seconds ?? 0) / 60m, began, now, SourceOf(job), ct, BookerOf(job));
                break;
        }
        return [item];
    }

    /// <summary>A picture of a 3D model to refine it from: the one the job names, else the nearest it was made from, else its small one; null when there is none.</summary>
    private static async Task<byte[]?> SeenAsync(AppDbContext db, Guid owner, MediaItem shape, JsonNode? options, CancellationToken ct)
    {
        async Task<byte[]?> OfAsync(Guid item) => await db.MediaItems.AsNoTracking().Where(i => i.Id == item && i.OwnerId == owner && i.Kind == MediaItem.Picture)
            .Join(db.ChatAttachments, i => i.AttachmentId, a => a.Id, (_, a) => a.Data).SingleOrDefaultAsync(ct);
        if (options?["more"] is JsonArray { Count: > 0 } chosen && Guid.TryParse(chosen[0]?.ToString(), out var named))
        {
            return await OfAsync(named) ?? throw new Refused("The picture chosen for it is gone.");
        }
        // One refined before was made of a model, which was made of the picture.
        var (at, thumb) = (shape, shape.Thumb);
        for (var steps = 0; steps < 20 && at.ParentId is { } parent; steps++)
        {
            if (await OfAsync(parent) is { } picture)
            {
                return picture;
            }
            if (await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == parent && i.OwnerId == owner && i.Kind == MediaItem.Shape, ct) is not { } above)
            {
                break;
            }
            (at, thumb) = (above, thumb ?? above.Thumb);
        }
        return thumb;
    }

    /// <summary>A size the picture model takes: within 64 to 1024 pixels a side (its shape kept), each a multiple of 16.</summary>
    public static (int Width, int Height) Fit(double width, double height)
    {
        var scale = Math.Min(1.0, 1024 / Math.Max(width, height));
        int Side(double v) => Math.Clamp((int)(v * scale) / 16 * 16, 64, 1024);
        return (Side(width), Side(height));
    }

    /// <summary>A PNG's thumbnail as a JPEG; null for a file that is no PNG this reads.</summary>
    public static byte[]? Thumb(byte[] picture)
    {
        try
        {
            return Jpeg.Encode(Jpeg.Smaller(Png.OverChecks(Png.Decode(picture)), ThumbSide), 82);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Media job {Job} failed")]
    private static partial void JobFailed(ILogger logger, Guid job, Exception ex);
}
