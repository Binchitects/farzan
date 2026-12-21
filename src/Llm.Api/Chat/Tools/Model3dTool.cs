// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Media;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Media;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Chat.Tools;

/// <summary>
/// A 3D model from the chat, from words or one of the person's pictures, by the studio server: the same job the Media
/// page starts (its drawing, turn on the GPU, safeguards, price, request log and gallery), waited for here.
/// </summary>
public sealed class Model3dTool(Operations.Modules modules, AppDbContext db, StudioServer studio, MediaJobs jobs, Gateway.PriceBook prices, TimeProvider clock,
    Microsoft.Extensions.Options.IOptions<Llm.Api.Models.EngineOptions> engine) : IChatTool
{
    public const string ToolId = "model3d";

    public string Id => ToolId;
    public string Title => "3D models";
    public string Description => "Makes a 3D model (GLB, printable) of one thing, from a description or a picture, with the studio's 3D models.";
    public string Icon => "box";

    public async Task<string?> UnavailableAsync(CancellationToken ct) =>
        !await modules.HasAsync("studio", ct) ? "The studio server does not run here (the studio module)."
        : await studio.HealthAsync(ct) is null ? "The studio server does not answer."
        : (await Llm.Api.Models.Models3d.ReadyAsync(db, engine.Value.LibraryDir, ct)).Count == 0 ? "The studio has no 3D model files yet." : null;

    public async Task<IToolRun> StartAsync(ToolContext context, CancellationToken ct)
    {
        var ready = await Llm.Api.Models.Models3d.ReadyAsync(db, engine.Value.LibraryDir, ct);
        var names = new JsonArray([.. ready.Select(m => (JsonNode)m.Name)]);
        var kinds = string.Join("; ", ready.Select(m => $"{m.Name}: {Llm.Api.Models.Models3d.Engine(m.Engine)?.Title}{(m.IsDefault ? " (default)" : "")}"));
        return new LocalRun(
        [Schema.Function("make_3d_model", "Makes a 3D model of one object and shows it to the person, turnable, to download or print. " +
            "Give 'prompt' (in English: the one object, its shape, parts and colours) or 'picture' (the file name of a picture of theirs).",
            new JsonObject
            {
                ["prompt"] = Schema.Text("The object to make, in detail; left out when a picture is given"),
                ["picture"] = Schema.Text("The file name of the person's picture to make the model from"),
                ["model"] = new JsonObject { ["type"] = "string", ["enum"] = names, ["description"] = $"The 3D model to make it with; left out: the default. {kinds}" },
            })],
        "When the person asks for a 3D model or something to 3D print from an idea or a picture, call make_3d_model. It takes a few " +
        "minutes; the model is shown to them under your answer: do not repeat it or link it; say in a sentence what you made.",
        async (_, args, token) =>
        {
            var prompt = (Schema.Str(args, "prompt") ?? "").Trim();
            var picture = (Schema.Str(args, "picture") ?? "").Trim();
            if (prompt.Length == 0 && picture.Length == 0)
            {
                return new ToolResult("Describe the object in 'prompt', or name a picture in 'picture'.", IsError: true);
            }
            var since = clock.GetUtcNow() - MediaJobs.Lost;
            if (await db.MediaJobs.CountAsync(j => j.OwnerId == context.User.Id && j.Status == MediaJob.Working && j.CreatedAt > since, token) >= MediaJobs.MostGoing)
            {
                return new ToolResult($"The person has {MediaJobs.MostGoing} pieces of work going in the studio: wait for one to finish.", IsError: true);
            }
            Guid? source = null;
            if (picture.Length > 0)
            {
                var file = await db.ChatAttachments.AsNoTracking().Where(a => a.UserId == context.User.Id && a.FileName == picture && a.Kind == "image")
                    .OrderByDescending(a => a.CreatedAt).Select(a => new { a.Id }).FirstOrDefaultAsync(token);
                if (file is null)
                {
                    return new ToolResult($"There is no picture of theirs named '{picture}'.", IsError: true);
                }
                var item = await db.MediaItems.FirstOrDefaultAsync(i => i.OwnerId == context.User.Id && i.AttachmentId == file.Id, token);
                if (item is null)
                {
                    db.MediaItems.Add(item = new MediaItem { OwnerId = context.User.Id, AttachmentId = file.Id, Kind = MediaItem.Picture, Action = "upload" });
                }
                source = item.Id;
            }
            var job = new MediaJob
            {
                OwnerId = context.User.Id, Action = MediaJob.Model3d, Prompt = prompt.Length > 0 && source is null ? prompt : null, SourceId = source, Phase = "Starting",
                Model = Schema.Str(args, "model") is { Length: > 0 } named && ready.Any(m => m.Name == named) ? named : null,
            };
            db.MediaJobs.Add(job);
            await db.SaveChangesAsync(token);
            jobs.Go(job.Id);
            // Followed until it is made; a person who stops the answer leaves it to finish in their gallery.
            var seen = job;
            while (seen.Status == MediaJob.Working && clock.GetUtcNow() - job.CreatedAt < MediaJobs.Lost)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);
                seen = await db.MediaJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id, token);
            }
            var made = JsonSerializer.Deserialize<List<Guid>>(seen.Items) ?? [];
            if (seen.Status != MediaJob.Done || made.Count == 0)
            {
                return new ToolResult($"No model was made: {seen.Error ?? "it took too long"}", IsError: true);
            }
            var attachment = await db.MediaItems.Where(i => i.Id == made[0]).Join(db.ChatAttachments, i => i.AttachmentId, a => a.Id, (_, a) => a).SingleAsync(token);
            return new ToolResult(new JsonObject
            {
                ["shown_to_the_person"] = true, ["file"] = attachment.FileName, ["model"] = seen.Model,
            }.ToJsonString(Mcp.Plain), Files: [attachment]) { Cost = (ready.FirstOrDefault(m => m.Name == seen.Model) is { } used ? Llm.Api.Models.Models3d.PriceOf(used, prices.Defaults) : prices.Defaults.Per3dModel) + (JsonNode.Parse(seen.Options)?["drawnCost"]?.GetValue<decimal>() ?? 0m) };
        });
    }
}
