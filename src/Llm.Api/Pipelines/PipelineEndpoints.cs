// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Chat.Tools;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Api.Schedules;
using Llm.Api.Studio;
using Llm.Core.Access;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Pipelines;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Pipelines;

/// <summary>Whether a pipeline's queue is full, looked up at most every few seconds.</summary>
public sealed class PipelineGate(TimeProvider clock)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(3);
    private readonly ConcurrentDictionary<Guid, (bool Full, DateTimeOffset At)> _seen = new();

    public async Task<bool> FullAsync(AppDbContext db, Guid pipeline, int most, CancellationToken ct)
    {
        if (_seen.TryGetValue(pipeline, out var seen) && clock.GetUtcNow() - seen.At < Fresh)
        {
            return seen.Full;
        }
        var full = await db.PipelineEvents.Where(e => e.PipelineId == pipeline && e.Status == PipelineEvent.Queued).OrderBy(e => e.Id).Skip(most).AnyAsync(ct);
        _seen[pipeline] = (full, clock.GetUtcNow());
        return full;
    }
}

/// <summary>Admin → Pipelines, and where events are pushed (with the pipeline's own token).</summary>
public static class PipelineEndpoints
{
    public const long MostPushed = 16 * 1024 * 1024;
    public const long MostUploaded = 2L * 1024 * 1024 * 1024;

    public sealed record SaveRequest(string? Name, JsonObject? Spec, bool? Enabled);

    public sealed record ReviewRequest(Dictionary<string, JsonElement>? Answers, bool Flag, string? Note = null);

    public sealed record NoteRequest(string? Text);

    public sealed record ReportRequest(int Hours);

    public static void MapPipelines(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/pipelines").PersonOnly().RequirePermission(Permissions.ToolsManage);
        g.MapGet("", ListAsync);
        g.MapPost("", CreateAsync);
        g.MapGet("/{id:guid}", GetAsync);
        g.MapPut("/{id:guid}", UpdateAsync);
        g.MapDelete("/{id:guid}", DeleteAsync);
        g.MapPost("/{id:guid}/token", TokenAsync);
        g.MapPost("/{id:guid}/upload", UploadAsync).DisableAntiforgery();
        g.MapGet("/{id:guid}/events", EventsAsync);
        g.MapPost("/{id:guid}/events/{eventId:long}/review", ReviewAsync);
        g.MapPost("/{id:guid}/examples", TeachAsync);
        g.MapGet("/{id:guid}/notes", NotesAsync);
        g.MapPost("/{id:guid}/notes", AddNoteAsync);
        g.MapDelete("/{id:guid}/notes/{noteId:guid}", DeleteNoteAsync);
        g.MapGet("/{id:guid}/figures", FiguresAsync);
        g.MapGet("/{id:guid}/reports", ReportsAsync);
        g.MapPost("/{id:guid}/report", ReportAsync);
        app.MapPost("/api/pipelines/{id:guid}/events", PushAsync)
            .AllowAnonymous("Events pushed to a pipeline: its token is checked.").DisableAntiforgery();
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static IResult Missing() => Results.NotFound(new { error = "no such pipeline" });

    private static object View(Pipeline p, long queued) => new
    {
        id = p.Id, name = p.Name, enabled = p.Enabled, problem = p.Problem, createdAt = p.CreatedAt, nextReportAt = p.NextReportAt,
        hasToken = p.TokenHash is not null, queued, spec = JsonNode.Parse(p.Spec),
    };

    private static async Task<IResult> ListAsync(AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var pipelines = await db.Pipelines.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var queued = await db.PipelineEvents.Where(e => e.Status == PipelineEvent.Queued).GroupBy(e => e.PipelineId)
            .Select(x => new { x.Key, N = x.LongCount() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var day = clock.GetUtcNow() - TimeSpan.FromDays(1);
        var recent = await db.PipelineCounts.Where(c => c.Hour >= day && (c.Dim == "total" || c.Dim == "status" && c.Value == PipelineEvent.Flagged))
            .GroupBy(c => new { c.PipelineId, c.Dim }).Select(x => new { x.Key.PipelineId, x.Key.Dim, N = x.Sum(c => c.N) }).ToListAsync(ct);
        return Results.Ok(pipelines.Select(p => new
        {
            pipeline = View(p, queued.GetValueOrDefault(p.Id)),
            events = recent.Where(r => r.PipelineId == p.Id && r.Dim == "total").Sum(r => r.N),
            flagged = recent.Where(r => r.PipelineId == p.Id && r.Dim == "status").Sum(r => r.N),
        }));
    }

    private static async Task<IResult> GetAsync(Guid id, AppDbContext db, CancellationToken ct) =>
        await db.Pipelines.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct) is { } p
            ? Results.Ok(View(p, await db.PipelineEvents.LongCountAsync(e => e.PipelineId == id && e.Status == PipelineEvent.Queued, ct)))
            : Missing();

    /// <summary>The settings asked for, checked: its workflow must be the person's own, with the trigger "pipeline".</summary>
    private static async Task<(PipelineSpec? Spec, IResult? Problem)> SpecAsync(JsonObject? json, AppUser me, AppDbContext db, Webhooks webhooks, CancellationToken ct)
    {
        PipelineSpec spec;
        try
        {
            spec = PipelineSpec.Read(json?.ToJsonString() ?? "{}");
        }
        catch (JsonException)
        {
            return (null, AuthEndpoints.Problem(400, "spec", "The settings are not ones a pipeline has."));
        }
        if (spec.Problem() is { } problem)
        {
            return (null, AuthEndpoints.Problem(400, "spec", problem));
        }
        if (spec.ReportWebhook is { Length: > 0 } url && webhooks.Refusal(url) is { } refused)
        {
            return (null, AuthEndpoints.Problem(400, "webhook", refused));
        }
        if (spec.WorkflowId is { } flow && (await db.Workflows.AsNoTracking().SingleOrDefaultAsync(w => w.Id == flow && w.OwnerId == me.Id, ct) is not { } w
            || FlowModel.Read(w.Flow).Trigger.Kind != "pipeline"))
        {
            return (null, AuthEndpoints.Problem(400, "workflow", "Choose a workflow of yours that starts from a pipeline."));
        }
        return (spec, null);
    }

    private static async Task<IResult> CreateAsync(SaveRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, Webhooks webhooks, TimeProvider clock, Audit audit, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        var name = body.Name?.Trim();
        if (name is not { Length: > 0 and <= 100 })
        {
            return AuthEndpoints.Problem(400, "name", "A pipeline needs a name (at most 100 characters).");
        }
        if (await db.Pipelines.AnyAsync(x => x.Name == name, ct))
        {
            return AuthEndpoints.Problem(409, "name", "A pipeline has that name.");
        }
        var (spec, problem) = await SpecAsync(body.Spec, me, db, webhooks, ct);
        if (problem is not null)
        {
            return problem;
        }
        var pipeline = new Pipeline
        {
            Name = name, OwnerId = me.Id, Spec = spec!.Write(), Enabled = body.Enabled ?? true, CreatedAt = clock.GetUtcNow(),
            NextReportAt = spec.ReportEveryHours > 0 ? clock.GetUtcNow() + TimeSpan.FromHours(spec.ReportEveryHours) : null,
        };
        db.Pipelines.Add(pipeline);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("pipeline.create", name);
        return Results.Ok(View(pipeline, 0));
    }

    private static async Task<IResult> UpdateAsync(Guid id, SaveRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, Webhooks webhooks, TimeProvider clock, Audit audit, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        if (await db.Pipelines.SingleOrDefaultAsync(x => x.Id == id, ct) is not { } pipeline)
        {
            return Missing();
        }
        var (spec, problem) = await SpecAsync(body.Spec ?? JsonNode.Parse(pipeline.Spec)!.AsObject(), me, db, webhooks, ct);
        if (problem is not null)
        {
            return problem;
        }
        var name = body.Name?.Trim() ?? pipeline.Name;
        if (name is not { Length: > 0 and <= 100 } || await db.Pipelines.AnyAsync(x => x.Name == name && x.Id != id, ct))
        {
            return AuthEndpoints.Problem(400, "name", "A pipeline needs a name of its own (at most 100 characters).");
        }
        var every = PipelineSpec.Read(pipeline.Spec).ReportEveryHours;
        // Saved by someone else, it becomes theirs: its report and workflow run as who last set them.
        (pipeline.Name, pipeline.Spec, pipeline.Enabled, pipeline.OwnerId) = (name, spec!.Write(), body.Enabled ?? pipeline.Enabled, me.Id);
        if (every != spec.ReportEveryHours || pipeline.NextReportAt is null)
        {
            pipeline.NextReportAt = spec.ReportEveryHours > 0 ? clock.GetUtcNow() + TimeSpan.FromHours(spec.ReportEveryHours) : null;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("pipeline.update", name);
        return Results.Ok(View(pipeline, await db.PipelineEvents.LongCountAsync(e => e.PipelineId == id && e.Status == PipelineEvent.Queued, ct)));
    }

    private static async Task<IResult> DeleteAsync(Guid id, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (await db.Pipelines.SingleOrDefaultAsync(x => x.Id == id, ct) is not { } pipeline)
        {
            return Missing();
        }
        db.Pipelines.Remove(pipeline);
        await db.SaveChangesAsync(ct);
        await db.Memories.Where(m => m.ProjectKey == AutomationMemory.Pipeline(id)).ExecuteDeleteAsync(ct);
        await audit.WriteAsync("pipeline.delete", pipeline.Name);
        return Results.NoContent();
    }

    private static async Task<IResult> TokenAsync(Guid id, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (await db.Pipelines.SingleOrDefaultAsync(x => x.Id == id, ct) is not { } pipeline)
        {
            return Missing();
        }
        var token = "plt-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        pipeline.TokenHash = Hash(token);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("pipeline.token", pipeline.Name);
        return Results.Ok(new { token });
    }

    private static void Allow(HttpRequest request, long bytes)
    {
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = bytes;
        }
    }

    private static async Task<IResult> UploadAsync(Guid id, string? format, HttpRequest request, AppDbContext db, PipelineIntake intake, Audit audit, CancellationToken ct)
    {
        if (await db.Pipelines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) is not { } pipeline)
        {
            return Missing();
        }
        if (request.ContentLength > MostUploaded)
        {
            return AuthEndpoints.Problem(413, "size", "A file of at most 2 GiB: split it.");
        }
        Allow(request, MostUploaded);
        var added = await intake.AddAsync(id, request.Body, format == "csv", ct);
        await audit.WriteAsync("pipeline.upload", pipeline.Name, detail: $"{added} events");
        return Results.Ok(new { queued = added });
    }

    /// <summary>Teaches the decision model this pipeline's answers from a file of lines people have labelled.</summary>
    private static async Task<IResult> TeachAsync(Guid id, string? format, string? answers, HttpRequest request, AppDbContext db, LayaClient laya, Audit audit, CancellationToken ct)
    {
        if (await db.Pipelines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) is not { } pipeline)
        {
            return Missing();
        }
        var questions = PipelineSpec.Read(pipeline.Spec).Questions;
        if (questions.Count == 0)
        {
            return AuthEndpoints.Problem(400, "questions", "This pipeline asks the decision model nothing: give it a question first.");
        }
        if (request.ContentLength is null or > MostPushed)
        {
            return AuthEndpoints.Problem(413, "size", "A file of at most 16 MiB: split it.");
        }
        JsonObject? forAll = null;
        if (!string.IsNullOrEmpty(answers))
        {
            try
            {
                forAll = JsonNode.Parse(answers) as JsonObject;
            }
            catch (JsonException)
            {
                forAll = null;
            }
            if (forAll is null)
            {
                return AuthEndpoints.Problem(400, "answers", "The answers are a JSON object.");
            }
        }
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var (examples, problem) = PipelineExamples.Read(await reader.ReadToEndAsync(ct), format == "csv", forAll, questions);
        if (problem is not null)
        {
            return AuthEndpoints.Problem(400, "examples", problem);
        }
        var workflow = PipelineWorker.WorkflowName(id);
        try
        {
            // The decision model learns for a workflow it knows: one that has read no event yet is made known first.
            var (status, _) = await laya.ForwardAsync(HttpMethod.Put, $"/v1/triage/workflows/{workflow}",
                JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["questions"] = questions.DeepClone() }), ct);
            var taught = 0;
            foreach (var part in examples.Chunk(1000))
            {
                if (status != 200)
                {
                    break;
                }
                var body = new JsonObject
                {
                    ["workflow"] = workflow,
                    ["items"] = new JsonArray([.. part.Select(e => (JsonNode)new JsonObject { ["state"] = e.State, ["answers"] = e.Answers.DeepClone() })]),
                };
                (status, _) = await laya.ForwardAsync(HttpMethod.Post, "/v1/triage/feedback", JsonSerializer.SerializeToUtf8Bytes(body), ct);
                taught += status == 200 ? part.Length : 0;
            }
            await audit.WriteAsync("pipeline.teach", pipeline.Name, detail: $"{taught} examples");
            return status == 200 ? Results.Ok(new { taught })
                : AuthEndpoints.Problem(502, "laya", $"The decision model did not take the examples ({taught} of {examples.Count} taught).");
        }
        catch (LayaException ex)
        {
            return AuthEndpoints.Problem(503, "laya", ex.Message);
        }
    }

    private static async Task<IResult> PushAsync(Guid id, HttpRequest request, AppDbContext db, PipelineIntake intake, PipelineGate gate, CancellationToken ct)
    {
        var supplied = request.Headers["X-Pipeline-Token"].FirstOrDefault() ?? "";
        var pipeline = await db.Pipelines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (pipeline?.TokenHash is not { } expected || supplied.Length == 0
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(supplied)), Encoding.ASCII.GetBytes(expected)))
        {
            return Results.Json(new { error = "unknown pipeline or wrong token" }, statusCode: 401);
        }
        if (!pipeline.Enabled)
        {
            return Results.Json(new { error = "the pipeline is off" }, statusCode: 409);
        }
        if (request.ContentLength is null or > MostPushed)
        {
            return Results.Json(new { error = "send at most 16 MiB a call, with its length" }, statusCode: 413);
        }
        if (await gate.FullAsync(db, id, PipelineSpec.Read(pipeline.Spec).MostQueued, ct))
        {
            request.HttpContext.Response.Headers.RetryAfter = "10";
            return Results.Json(new { error = "the pipeline's queue is full: send again later" }, statusCode: 429);
        }
        Allow(request, MostPushed);
        return Results.Accepted(value: new { queued = await intake.AddAsync(id, request.Body, request.ContentType?.StartsWith("text/csv", StringComparison.OrdinalIgnoreCase) == true, ct) });
    }

    private static object EventView(PipelineEvent e) => new
    {
        id = e.Id, status = e.Status, at = e.At, host = e.Host, user = e.User, text = e.Text, decision = e.Decision is null ? null : JsonNode.Parse(e.Decision),
    };

    private static async Task<IResult> EventsAsync(Guid id, string? status, long? before, AppDbContext db, CancellationToken ct)
    {
        var events = db.PipelineEvents.AsNoTracking().Where(e => e.PipelineId == id && e.Id < (before ?? long.MaxValue));
        events = status is { Length: > 0 } ? events.Where(e => e.Status == status) : events.Where(e => e.Status != PipelineEvent.Queued);
        return Results.Ok((await events.OrderByDescending(e => e.Id).Take(100).ToListAsync(ct)).Select(EventView));
    }

    /// <summary>A person's answer to a kept event: it teaches the cascade, and the event is flagged or done with.</summary>
    private static async Task<IResult> ReviewAsync(Guid id, long eventId, ReviewRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, LayaClient laya,
        Memories memories, Audit audit, CancellationToken ct)
    {
        if (await db.PipelineEvents.SingleOrDefaultAsync(e => e.Id == eventId && e.PipelineId == id && e.Status != PipelineEvent.Queued, ct) is not { } row
            || await db.Pipelines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) is not { } pipeline)
        {
            return Results.NotFound(new { error = "no such event" });
        }
        string? warning = null;
        var decision = row.Decision is null ? new EventDecision() : JsonSerializer.Deserialize<EventDecision>(row.Decision, PipelineSpec.Json)!;
        if (body.Answers is { Count: > 0 } answers)
        {
            var questions = PipelineSpec.Read(pipeline.Spec).Questions;
            if (answers.Keys.Any(k => !questions.ContainsKey(k)))
            {
                return AuthEndpoints.Problem(400, "answers", "An answer is to one of the pipeline's questions.");
            }
            foreach (var (question, answer) in answers)
            {
                decision.Tags[question] = PipelineWorker.Tag(JsonNode.Parse(answer.GetRawText()));
                decision.Sure[question] = 1;
            }
            decision.Source = "person";
            var message = LogReader.Read(row.Text, now: row.ReceivedAt)!.Message;
            var feedback = new JsonObject
            {
                ["workflow"] = PipelineWorker.WorkflowName(id),
                ["items"] = new JsonArray(new JsonObject { ["state"] = message, ["answers"] = JsonNode.Parse(JsonSerializer.Serialize(answers)) }),
            };
            try
            {
                var (status, _) = await laya.ForwardAsync(HttpMethod.Post, "/v1/triage/feedback", JsonSerializer.SerializeToUtf8Bytes(feedback), ct);
                warning = status == 200 ? null : "The decision model did not take the answer: it is kept on the event only.";
            }
            catch (LayaException ex)
            {
                warning = ex.Message;
            }
            row.Decision = decision.Write();
        }
        if (!string.IsNullOrWhiteSpace(body.Note))
        {
            var (text, refused) = Memories.Check(body.Note);
            if (refused is not null)
            {
                return AuthEndpoints.Problem(400, "note", refused);
            }
            await RememberAsync(memories, (await users.GetUserAsync(p))!, id, text, ct);
        }
        row.Status = body.Flag ? PipelineEvent.Flagged : PipelineEvent.Sampled;
        row.Waiting = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("pipeline.review", pipeline.Name, detail: $"e{eventId}");
        return Results.Ok(new { @event = EventView(row), warning });
    }

    private static Task<Core.Chat.Memory?> RememberAsync(Memories memories, AppUser me, Guid pipeline, string text, CancellationToken ct) =>
        memories.KeepAsync(me.Id, text, new MemoryFacts(Core.Chat.Memory.Project, Core.Chat.Memory.Fact, AutomationMemory.Pipeline(pipeline), Core.Chat.Memory.Typed), ct);

    /// <summary>What people wrote about a pipeline: its reports are written knowing it. Shared by those who manage pipelines.</summary>
    private static async Task<IResult> NotesAsync(Guid id, AppDbContext db, CancellationToken ct) =>
        Results.Ok(await db.Memories.AsNoTracking().Where(m => m.ProjectKey == AutomationMemory.Pipeline(id) && !m.Proposed && m.ReplacedBy == null)
            .OrderByDescending(m => m.UpdatedAt).Select(m => new { m.Id, m.Text, m.CreatedAt }).ToListAsync(ct));

    private static async Task<IResult> AddNoteAsync(Guid id, NoteRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, Memories memories, Audit audit, CancellationToken ct)
    {
        if (await db.Pipelines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) is not { } pipeline)
        {
            return Missing();
        }
        var (text, refused) = Memories.Check(body.Text);
        if (refused is not null)
        {
            return AuthEndpoints.Problem(400, "note", refused);
        }
        if (await RememberAsync(memories, (await users.GetUserAsync(p))!, id, text, ct) is not { } kept)
        {
            return AuthEndpoints.Problem(409, "note", "Your memory is full: remove some on the Memory page.");
        }
        await audit.WriteAsync("pipeline.note", pipeline.Name);
        return Results.Ok(new { kept.Id, kept.Text, kept.CreatedAt });
    }

    private static async Task<IResult> DeleteNoteAsync(Guid id, Guid noteId, AppDbContext db, Audit audit, CancellationToken ct)
    {
        var gone = await db.Memories.Where(m => m.Id == noteId && m.ProjectKey == AutomationMemory.Pipeline(id)).ExecuteDeleteAsync(ct);
        if (gone == 0)
        {
            return Results.NotFound(new { error = "no such note" });
        }
        await audit.WriteAsync("pipeline.note.delete", id.ToString());
        return Results.NoContent();
    }

    private static async Task<IResult> FiguresAsync(Guid id, int? hours, PipelineReports reports, TimeProvider clock, CancellationToken ct)
    {
        var (from, to) = Window(hours ?? 24, clock);
        return Results.Ok(await reports.FiguresAsync(id, from, to, ct));
    }

    /// <summary>The last so many hours; 0: everything, for an uploaded file's old events.</summary>
    private static (DateTimeOffset, DateTimeOffset) Window(int hours, TimeProvider clock) =>
        hours <= 0 ? (DateTimeOffset.UnixEpoch, clock.GetUtcNow() + TimeSpan.FromDays(1)) : (clock.GetUtcNow() - TimeSpan.FromHours(hours), clock.GetUtcNow());

    private static object ReportView(PipelineReport r) => new
    {
        id = r.Id, from = r.From, to = r.To, createdAt = r.CreatedAt, figures = JsonNode.Parse(r.Figures), text = r.Text, note = r.Note,
    };

    private static async Task<IResult> ReportsAsync(Guid id, AppDbContext db, CancellationToken ct) =>
        Results.Ok((await db.PipelineReports.AsNoTracking().Where(r => r.PipelineId == id).OrderByDescending(r => r.CreatedAt).Take(30).ToListAsync(ct)).Select(ReportView));

    private static async Task<IResult> ReportAsync(Guid id, ReportRequest body, AppDbContext db, PipelineReports reports, TimeProvider clock, CancellationToken ct)
    {
        if (await db.Pipelines.SingleOrDefaultAsync(x => x.Id == id, ct) is not { } pipeline)
        {
            return Missing();
        }
        var (from, to) = Window(body.Hours, clock);
        return Results.Ok(ReportView(await reports.WriteAsync(pipeline, from, to, ct)));
    }
}
