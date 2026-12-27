// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Media;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Media;
using Llm.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Chat.Tools;

/// <summary>
/// The media studio as a tool: what its page does with a picture, a drawing, a sound or a shape. A person's gallery is the studio's
/// (their pictures and clips), the job is the studio's own (<see cref="MediaEndpoints.BeginAsync"/>: what they may do, what runs here
/// and how much they have going are checked there, as for the page), and what it makes is their files. Served at Arena MCP like every tool, so
/// an agent paints over a picture, cuts a subject out, makes music, enlarges, traces, animates and refines a 3D model as the person.
/// </summary>
public sealed class StudioTool(AppDbContext db, MediaJobs jobs, Operations.Modules modules, AccessService access, TimeProvider clock) : IChatTool
{
    public const string ToolId = "studio";

    /// <summary>The longest a call waits for a job to end.</summary>
    public const int MostWaitSeconds = 60;

    public string Id => ToolId;
    public string Title => "Media studio";
    public string Description => "The studio's work as tools: change or paint over a picture, make it different, enlarge it, cut a subject out, trace or animate a drawing, make music or 3D models. Jobs run in the background.";
    public string Icon => "image";

    /// <summary>Not in new chats (the chat has its picture, video and speech tools): an agent at Arena MCP is given it, and a person turns it on in a chat's tools.</summary>
    public ToolSetting Defaults() => new() { ToolId = Id, OnByDefault = false };

    public async Task<string?> UnavailableAsync(CancellationToken ct) =>
        await modules.HasAsync("studio", ct) || await modules.HasAsync("imagegen", ct) ? null : "The studio and the picture server do not run here (the studio and imagegen modules).";

    public Task<IToolRun> StartAsync(ToolContext context, CancellationToken ct) => Task.FromResult<IToolRun>(Run(context));

    private LocalRun Run(ToolContext context) => new(
        [
            Schema.Function("studio_start",
                "Starts one piece of the media studio's work on the person's gallery, in the background, and gives its job id: then call studio_job with it (waiting up to a minute at a time) until it is done. " +
                "Actions: " + string.Join(", ", MediaJob.Actions) + ". make: a picture from words; edit: change a picture (source_id) as the prompt says, or only the part painted over " +
                "(picture and mask, PNG data URLs the same size); vary: another like it; enlarge: a bigger one; cutout: the subject without its background; move: a video from a picture; music: music from words (and lyrics); " +
                "draw: a vector drawing from words; trace: a picture as vectors; reshape and animate: change and set a drawing moving; export: a drawing as a file (format); model3d: a 3D model from a picture or words; refine3d: a finer 3D model.",
                new JsonObject
                {
                    ["action"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. MediaJob.Actions.Select(a => (JsonNode)a)]), ["description"] = "What to do" },
                    ["prompt"] = Schema.Text("Words for it (in English for pictures and video); what to change, how it moves, the music"),
                    ["source_id"] = Schema.Text("The gallery item to work on (studio_gallery); not for make, music or draw"),
                    ["negative"] = Schema.Text("What to leave out of a picture"),
                    ["seconds"] = new JsonObject { ["type"] = "integer", ["description"] = "Length of a clip or music, in seconds" },
                    ["lyrics"] = Schema.Text("Lyrics for music"),
                    ["style"] = Schema.Text("A drawing's style (draw)"),
                    ["trace"] = Schema.Text("How to trace (trace)"),
                    ["format"] = Schema.Text("The file an export makes (export)"),
                    ["model"] = Schema.Text("A 3D model or refiner by its name (Admin → Models → 3D models); else the default"),
                    ["strength"] = new JsonObject { ["type"] = "number", ["description"] = "How much a change departs from the picture, 0.2 to 0.9" },
                    ["width"] = new JsonObject { ["type"] = "integer" },
                    ["height"] = new JsonObject { ["type"] = "integer" },
                    ["picture"] = Schema.Text("edit, painting over: the picture as a PNG data URL"),
                    ["mask"] = Schema.Text("edit, painting over: where it was painted, as a PNG data URL of the same size"),
                    ["extend"] = new JsonObject { ["type"] = "boolean", ["description"] = "edit, painting over: the painted part adds to the picture" },
                }, "action"),
            Schema.Function("studio_job", "A studio job's state, its files when it is done: waits up to wait_seconds (at most 60) for it to end.",
                new JsonObject
                {
                    ["job_id"] = Schema.Text("The id studio_start gave"),
                    ["wait_seconds"] = new JsonObject { ["type"] = "integer", ["description"] = "How long to wait for it to end, 0 to 60; default 30" },
                }, "job_id"),
            Schema.Function("studio_gallery", "The person's gallery in the studio, newest first: what they made, with the id to work on.",
                new JsonObject
                {
                    ["kind"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("picture", "video", "sound", "vector", "model"), ["description"] = "Only this kind" },
                    ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = "At most this many; default 20, at most 100" },
                }),
        ],
        "The media studio: studio_start begins a job (a picture changed or painted over, enlarged, cut out; music; a drawing traced or animated; a 3D model) and studio_job follows it. " +
        "A job takes seconds to minutes; tell the person what you started, and bring the files when it is done.",
        (function, args, token) => function switch
        {
            "studio_start" => StartAsync(context, args, token),
            "studio_job" => JobAsync(context, args, token),
            "studio_gallery" => GalleryAsync(context, args, token),
            _ => Task.FromResult(new ToolResult($"There is no function {function}.", IsError: true)),
        });

    private static string? Text(JsonObject a, string k) => Schema.Str(a, k) is { Length: > 0 } s ? s : null;

    private static int? Number(JsonObject a, string k) => a[k] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    private async Task<ToolResult> StartAsync(ToolContext context, JsonObject args, CancellationToken ct)
    {
        Guid? source = null;
        if (Text(args, "source_id") is { } given)
        {
            if (!Guid.TryParse(given, out var id))
            {
                return new ToolResult("source_id is an id from studio_gallery.", IsError: true);
            }
            source = id;
        }
        var request = new MediaJobRequest(Text(args, "action"), Text(args, "prompt"), source, 1, Number(args, "width"), Number(args, "height"),
            args["strength"] is JsonValue sv && sv.TryGetValue<double>(out var strength) ? strength : null, Number(args, "seconds"), Text(args, "picture"), Text(args, "mask"),
            Lyrics: Text(args, "lyrics"), Style: Text(args, "style"), Trace: Text(args, "trace"), Format: Text(args, "format"), Model: Text(args, "model"), Negative: Text(args, "negative"),
            Extend: args["extend"] is JsonValue ev && ev.TryGetValue<bool>(out var extend) && extend);
        var (job, problem) = await MediaEndpoints.BeginAsync(context.User, request, null, db, jobs, modules, access, clock, ct);
        if (problem is not null)
        {
            return new ToolResult(Why(problem), IsError: true);
        }
        return new ToolResult(new JsonObject { ["job_id"] = job!.Id.ToString(), ["status"] = job.Status, ["kind"] = MediaJobs.KindOf(job.Action) }.ToJsonString(Mcp.Plain));
    }

    /// <summary>The reason a refused job gives, in the words the page shows (the studio answers {status, error}).</summary>
    private static string Why(Microsoft.AspNetCore.Http.IResult problem) =>
        (problem as Microsoft.AspNetCore.Http.IValueHttpResult)?.Value is { } value && JsonSerializer.SerializeToNode(value) is JsonObject body && body["error"]?.GetValue<string>() is { Length: > 0 } why
            ? why : "That cannot be made now.";

    private async Task<ToolResult> JobAsync(ToolContext context, JsonObject args, CancellationToken ct)
    {
        if (!Guid.TryParse(Text(args, "job_id"), out var id))
        {
            return new ToolResult("job_id is the id studio_start gave.", IsError: true);
        }
        var wait = Math.Clamp(Number(args, "wait_seconds") ?? 30, 0, MostWaitSeconds);
        var until = clock.GetUtcNow().AddSeconds(wait);
        MediaJob? job;
        while (true)
        {
            // Read afresh each time: the job is the studio's, written by its own scope.
            job = await db.MediaJobs.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id && j.OwnerId == context.User.Id, ct);
            if (job is null)
            {
                return new ToolResult("There is no such job of yours.", IsError: true);
            }
            if (job.Status != MediaJob.Working || clock.GetUtcNow() >= until)
            {
                break;
            }
            await Task.Delay(TimeSpan.FromSeconds(2), clock, ct);
        }
        var lost = job.Status == MediaJob.Working && clock.GetUtcNow() - job.CreatedAt > MediaJobs.Lost;
        var files = await MediaJobs.FilesOfAsync(db, job, ct);
        var text = new JsonObject
        {
            ["job_id"] = job.Id.ToString(), ["status"] = lost ? MediaJob.Failed : job.Status, ["phase"] = job.Phase, ["error"] = lost ? "It stopped: the app was restarted meanwhile." : job.Error,
            ["files"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["file"] = f.FileName, ["type"] = f.ContentType, ["size"] = f.Size })]),
        };
        return new ToolResult(text.ToJsonString(Mcp.Plain), Files: files.Count > 0 ? files : null);
    }

    private async Task<ToolResult> GalleryAsync(ToolContext context, JsonObject args, CancellationToken ct)
    {
        var q = db.MediaItems.AsNoTracking().Where(i => i.OwnerId == context.User.Id);
        if (Text(args, "kind") is { } kind)
        {
            q = q.Where(i => i.Kind == kind);
        }
        var rows = await q.OrderByDescending(i => i.CreatedAt).Take(Math.Clamp(Number(args, "limit") ?? 20, 1, 100)).Select(i => new { i.Id, i.Kind, i.Action, i.Prompt, i.CreatedAt }).ToListAsync(ct);
        return new ToolResult(new JsonArray([.. rows.Select(i => (JsonNode)new JsonObject
        {
            ["id"] = i.Id.ToString(), ["kind"] = i.Kind, ["action"] = i.Action, ["prompt"] = i.Prompt, ["made"] = i.CreatedAt.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        })]).ToJsonString(Mcp.Plain));
    }
}

/// <summary>
/// What Arena's benchmarks measured, read by those who manage models (the same permission as Admin → Benchmarks): the benchmarks that are loaded and the
/// scores of the runs that ended, by model. Reads only; a run is started on the page.
/// </summary>
public sealed class BenchmarksTool(AppDbContext db) : IChatTool
{
    public const string ToolId = "benchmarks";
    public string Id => ToolId;
    public string Title => "Benchmarks";
    public string Description => "The benchmarks loaded here and the scores their runs gave each model (for those who manage models).";
    public string Icon => "chart";

    public ToolSetting Defaults() => new() { ToolId = Id, OnByDefault = false };

    public Task<string?> UnavailableAsync(CancellationToken ct) => Task.FromResult<string?>(null);

    public Task<IToolRun> StartAsync(ToolContext context, CancellationToken ct) => Task.FromResult<IToolRun>(new LocalRun(
        [
            Schema.Function("benchmark_list", "The benchmarks loaded here: key, version, name, kind, licence and how many tasks.", []),
            Schema.Function("benchmark_scores", "The runs that ended, newest first, with score, tasks passed, cost and speed: of one model or benchmark, or all.",
                new JsonObject
                {
                    ["model"] = Schema.Text("Only this model"),
                    ["benchmark"] = Schema.Text("Only this benchmark's key"),
                    ["limit"] = new JsonObject { ["type"] = "integer", ["description"] = "At most this many; default 20, at most 100" },
                }),
        ],
        "Benchmarks: benchmark_list says what is loaded; benchmark_scores says how each model did.",
        async (function, args, token) =>
        {
            if (function == "benchmark_list")
            {
                var all = await db.Benchmarks.AsNoTracking().OrderBy(b => b.Name).Select(b => new { b.Key, b.Version, b.Name, b.Kind, b.License, b.Tasks }).ToListAsync(token);
                return new ToolResult(JsonSerializer.Serialize(all, Mcp.Plain));
            }
            if (function != "benchmark_scores")
            {
                return new ToolResult($"There is no function {function}.", IsError: true);
            }
            var runs = db.BenchmarkRuns.AsNoTracking().Where(r => r.Status == BenchmarkRun.Done || r.Status == BenchmarkRun.Limit);
            if (Schema.Str(args, "model") is { Length: > 0 } model)
            {
                runs = runs.Where(r => r.Model == model);
            }
            if (Schema.Str(args, "benchmark") is { Length: > 0 } key)
            {
                runs = runs.Where(r => r.BenchmarkKey == key);
            }
            var limit = Math.Clamp(args["limit"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 20, 1, 100);
            var rows = await runs.OrderByDescending(r => r.FinishedAt).Take(limit)
                .Select(r => new { r.Model, benchmark = r.BenchmarkKey, version = r.BenchmarkVersion, r.Score, r.Passed, r.Scored, r.Total, r.Cost, r.TokensPerSecond, r.LatencyP95Ms, finished = r.FinishedAt }).ToListAsync(token);
            return new ToolResult(JsonSerializer.Serialize(rows, Mcp.Plain));
        }));
}
