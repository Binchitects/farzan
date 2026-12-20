// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Llm.Api.Studio;
using Llm.Core.Data;
using Llm.Core.Pipelines;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Pipelines;

/// <summary>
/// Every half minute: the flagged events given to each pipeline's workflow, the reports due (claimed, so one replica writes
/// each), and kept events past their time removed.
/// </summary>
public sealed partial class PipelineChores(IServiceScopeFactory scopes, StudioRuns runs, TimeProvider clock, ILogger<PipelineChores> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    public const int MostGiven = 50;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await OnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                RoundFailed(logger, ex);
            }
        }
    }

    public async Task OnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var reports = scope.ServiceProvider.GetRequiredService<PipelineReports>();
        var now = clock.GetUtcNow();
        foreach (var pipeline in await db.Pipelines.ToListAsync(ct))
        {
            var spec = PipelineSpec.Read(pipeline.Spec);
            var old = now - TimeSpan.FromDays(spec.RetainDays);
            await db.PipelineEvents.Where(e => e.PipelineId == pipeline.Id && e.Status != PipelineEvent.Queued && e.ReceivedAt < old).ExecuteDeleteAsync(ct);
            if (!pipeline.Enabled)
            {
                continue;
            }
            await GiveAsync(db, pipeline, spec, ct);
            if (spec.ReportEveryHours > 0 && pipeline.NextReportAt is { } due && due <= now)
            {
                var next = now + TimeSpan.FromHours(spec.ReportEveryHours);
                if (await db.Pipelines.Where(p => p.Id == pipeline.Id && p.NextReportAt == due).ExecuteUpdateAsync(s => s.SetProperty(p => p.NextReportAt, next), ct) == 1)
                {
                    var report = await reports.WriteAsync(pipeline, now - TimeSpan.FromHours(spec.ReportEveryHours), now, ct);
                    await reports.DeliverAsync(pipeline, report, ct);
                }
            }
        }
    }

    /// <summary>One run of the pipeline's workflow with the flagged events waiting, at most so many an hour.</summary>
    private async Task GiveAsync(AppDbContext db, Pipeline pipeline, PipelineSpec spec, CancellationToken ct)
    {
        if (spec.WorkflowId is not { } id || spec.MostRunsPerHour == 0
            || await db.Workflows.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, ct) is not { Enabled: true } workflow
            || workflow.OwnerId != pipeline.OwnerId || FlowModel.Read(workflow.Flow).Trigger.Kind != "pipeline")
        {
            return;
        }
        var hour = clock.GetUtcNow() - TimeSpan.FromHours(1);
        if (await db.WorkflowRuns.CountAsync(r => r.WorkflowId == id && r.Trigger == "pipeline" && r.StartedAt > hour, ct) >= spec.MostRunsPerHour)
        {
            return;
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var waiting = await db.PipelineEvents.FromSql(
            $"""SELECT * FROM pipeline_events WHERE "PipelineId" = {pipeline.Id} AND "Waiting" ORDER BY "Id" LIMIT {MostGiven} FOR UPDATE SKIP LOCKED""").ToListAsync(ct);
        if (waiting.Count == 0)
        {
            return;
        }
        foreach (var e in waiting)
        {
            e.Waiting = false;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // What people wrote about the pipeline goes with its events: the workflow judges them knowing it.
        var known = await db.Memories.AsNoTracking().Where(m => m.ProjectKey == AutomationMemory.Pipeline(pipeline.Id) && !m.Proposed && m.ReplacedBy == null)
            .OrderByDescending(m => m.UpdatedAt).Take(20).Select(m => m.Text).ToListAsync(ct);
        var input = new JsonObject
        {
            ["text"] = $"{waiting.Count} flagged events of the pipeline {pipeline.Name}:\n" + string.Join('\n', waiting.Select(e => $"e{e.Id} {e.At:u} {e.Text}"))
                + (known.Count == 0 ? "" : "\n\nWhat people wrote about this pipeline:\n- " + string.Join("\n- ", known)),
            ["pipeline"] = pipeline.Name,
            ["events"] = new JsonArray([.. waiting.Select(e => (JsonNode)new JsonObject
            {
                ["id"] = e.Id, ["at"] = e.At.ToString("O"), ["host"] = e.Host, ["user"] = e.User, ["text"] = e.Text,
                ["decision"] = e.Decision is null ? null : JsonNode.Parse(e.Decision),
            })]),
        };
        await runs.StartAsync(workflow, "pipeline", input, null, null, ct);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The pipelines' chores failed")]
    private static partial void RoundFailed(ILogger logger, Exception ex);
}
