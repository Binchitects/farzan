// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Reports;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Gateway;

/// <summary>
/// Runs the cost recalculations (<see cref="CostRecalculation"/>) on the replica that leads, a day at a time: a job queued
/// or left running (by a restart) goes on from its cursor; one stopped waits to be resumed. A failure ends the job with why
/// and is audited; what it did before stays done.
/// </summary>
public sealed partial class CostRecalculationRunner(IServiceScopeFactory scopes, Operations.Replicas replicas, TimeProvider clock, ILogger<CostRecalculationRunner> logger)
    : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(3);

    /// <summary>One run at a time in this process: the loop's and one asked for by hand never step the same job together.</summary>
    private readonly SemaphoreSlim _one = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        do
        {
            if (!replicas.IsLeader)
            {
                continue;
            }
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>The job waiting or running, to its end (or until it is stopped): a day a step, each committed. Returns whether one ran.</summary>
    public async Task<bool> RunAsync(CancellationToken ct)
    {
        if (!await _one.WaitAsync(0, ct))
        {
            return false;
        }
        try
        {
            return await RunOneAsync(ct);
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>The database's lock a run holds while it steps a job: one at a time, whichever process or replica asks.</summary>
    public const long LockKey = 0x5245_4341_4C43; // "RECALC"

    private async Task<bool> RunOneAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Held on this context's connection until the run ends (closing the connection lets it go too).
        await db.Database.OpenConnectionAsync(ct);
        if (!await db.Database.SqlQuery<bool>($"select pg_try_advisory_lock({LockKey}) as \"Value\"").SingleAsync(ct))
        {
            return false;
        }
        try
        {
            return await StepJobAsync(scope.ServiceProvider, db, ct);
        }
        finally
        {
            await db.Database.SqlQuery<bool>($"select pg_advisory_unlock({LockKey}) as \"Value\"").SingleAsync(CancellationToken.None);
        }
    }

    private async Task<bool> StepJobAsync(IServiceProvider services, AppDbContext db, CancellationToken ct)
    {
        var job = await db.CostRecalculations.Where(j => j.State == CostRecalculationJob.Queued || j.State == CostRecalculationJob.Running)
            .OrderBy(j => j.CreatedAt).FirstOrDefaultAsync(ct);
        if (job is null)
        {
            return false;
        }
        var recalculation = services.GetRequiredService<CostRecalculation>();
        job.State = CostRecalculationJob.Running;
        await db.SaveChangesAsync(ct);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // Stopped meanwhile (another request): the step under way was the last.
                var state = await db.CostRecalculations.AsNoTracking().Where(j => j.Id == job.Id).Select(j => j.State).SingleAsync(ct);
                if (state != CostRecalculationJob.Running || await recalculation.StepAsync(job, ct))
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or DbUpdateException or InvalidOperationException && !ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            await db.CostRecalculations.Where(j => j.Id == job.Id).ExecuteUpdateAsync(u => u
                .SetProperty(j => j.State, CostRecalculationJob.Failed).SetProperty(j => j.Error, ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message)
                .SetProperty(j => j.FinishedAt, clock.GetUtcNow()), ct);
            await services.GetRequiredService<Identity.Audit>().WriteAsync("usage.recalculate.failed", CostRecalculation.Range(job), success: false, detail: ex.Message);
        }
        return true;
    }

    public override void Dispose()
    {
        _one.Dispose();
        base.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A cost recalculation failed")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}

/// <summary>What a recalculation is asked for: its time (none: the whole history), only costs booked as free or every one, and a run or a dry run.</summary>
public sealed record RecalculationRequest(DateTimeOffset? From = null, DateTimeOffset? To = null, bool OnlyFree = false, bool Apply = false);

/// <summary>Settings → Prices → Recalculate costs: the jobs (usage.read), started, stopped and resumed (settings.manage), and each one's report.</summary>
public static class CostRecalculationEndpoints
{
    public static void MapCostRecalculations(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/costs/recalculations").RequirePermissions(Core.Access.Permissions.UsageRead, Core.Access.Permissions.SettingsManage);
        g.MapGet("", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok((await db.CostRecalculations.AsNoTracking().OrderByDescending(j => j.CreatedAt).Take(20).ToListAsync(ct)).Select(View)));
        g.MapPost("", StartAsync);
        g.MapPost("/{id:guid}/stop", (Guid id, AppDbContext db, Identity.Audit audit, CancellationToken ct) => MoveAsync(id, CostRecalculationJob.Running, CostRecalculationJob.Stopped, db, audit, ct));
        g.MapPost("/{id:guid}/resume", (Guid id, AppDbContext db, Identity.Audit audit, CancellationToken ct) => MoveAsync(id, CostRecalculationJob.Stopped, CostRecalculationJob.Queued, db, audit, ct));
        g.MapGet("/{id:guid}/file", FileAsync);
    }

    private static object View(CostRecalculationJob j)
    {
        var span = (j.To - j.From).TotalSeconds;
        return new
        {
            j.Id, j.From, j.To, j.OnlyFree, j.Apply, j.State, j.Cursor, j.CreatedAt, j.FinishedAt, j.Error,
            done = span <= 0 ? 1 : Math.Clamp((j.Cursor - j.From).TotalSeconds / span, 0, 1),
            j.RequestRows, j.RequestsBefore, j.RequestsAfter, j.AnswerRows, j.AnswersBefore, j.AnswersAfter, j.Unpriced,
            breakdown = CostRecalculation.Read(j.Breakdown),
        };
    }

    private static async Task<IResult> StartAsync(RecalculationRequest body, ClaimsPrincipal p, UserManager<AppUser> users, CostRecalculation recalculation, CancellationToken ct)
    {
        if (body.From is { } f && body.To is { } t && t <= f)
        {
            return AuthEndpoints.Problem(400, "range", "The end comes after the start.");
        }
        try
        {
            return Results.Ok(View(await recalculation.StartAsync((await users.GetUserAsync(p))!.Id, body.From, body.To, body.OnlyFree, body.Apply, ct)));
        }
        catch (InvalidOperationException ex)
        {
            return AuthEndpoints.Problem(409, "running", ex.Message);
        }
    }

    private static async Task<IResult> MoveAsync(Guid id, string from, string to, AppDbContext db, Identity.Audit audit, CancellationToken ct)
    {
        var job = await db.CostRecalculations.SingleOrDefaultAsync(j => j.Id == id, ct);
        if (job is null)
        {
            return Results.NotFound();
        }
        // Stopping a queued job is stopping it too; resuming one other runs wait behind is refused.
        if (job.State != from && !(to == CostRecalculationJob.Stopped && job.State == CostRecalculationJob.Queued))
        {
            return AuthEndpoints.Problem(409, "state", $"It is {job.State}.");
        }
        if (to == CostRecalculationJob.Queued && await db.CostRecalculations.AnyAsync(j => j.Id != id && (j.State == CostRecalculationJob.Running || j.State == CostRecalculationJob.Queued), ct))
        {
            return AuthEndpoints.Problem(409, "running", "Another recalculation is under way.");
        }
        job.State = to;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(to == CostRecalculationJob.Stopped ? "usage.recalculate.stopped" : "usage.recalculate.resumed", CostRecalculation.Range(job),
            detail: $"at {job.Cursor.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}: {CostRecalculation.Said(job)}");
        return Results.Ok(View(job));
    }

    /// <summary>A job's report: the totals before and after, and by month, model and person (PDF, Excel or CSV).</summary>
    private static async Task<IResult> FileAsync(Guid id, string? format, AppDbContext db, Identity.Audit audit, TimeProvider clock, ClaimsPrincipal p, CancellationToken ct)
    {
        if (await db.CostRecalculations.AsNoTracking().SingleOrDefaultAsync(j => j.Id == id, ct) is not { } j)
        {
            return Results.NotFound();
        }
        var b = CostRecalculation.Read(j.Breakdown);
        static ReportTable Table(string title, string first, Dictionary<string, CostRecalculation.Totals> rows) => new(title,
            [new(first, ReportKind.Text, 2), new("Changed", ReportKind.Number), new("Before", ReportKind.Money), new("After", ReportKind.Money), new("Difference", ReportKind.Money)],
            [.. rows.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new object?[] { x.Key, x.Value.Rows, x.Value.Before, x.Value.After, x.Value.After - x.Value.Before })]);
        var before = j.RequestsBefore + j.AnswersBefore;
        var after = j.RequestsAfter + j.AnswersAfter;
        var doc = new ReportDocument(j.Apply ? "Costs recalculated" : "Costs recalculated: a dry run",
            $"{(j.OnlyFree ? "Costs booked as free" : "Every cost")} at today's prices; {j.State}{(j.State == CostRecalculationJob.Done ? "" : $", up to {ReportDocument.Day(j.Cursor)}")}",
            j.From, j.To, clock.GetUtcNow(),
            [
                new("Requests changed", j.RequestRows.ToString("N0", CultureInfo.InvariantCulture), $"{ReportFiles.Money(j.RequestsBefore)} → {ReportFiles.Money(j.RequestsAfter)}"),
                new("Parts of chat answers", j.AnswerRows.ToString("N0", CultureInfo.InvariantCulture), $"{ReportFiles.Money(j.AnswersBefore)} → {ReportFiles.Money(j.AnswersAfter)}"),
                new("Before", ReportFiles.Money(before)), new("After", ReportFiles.Money(after)), new("Difference", ReportFiles.Money(after - before)),
                new("Not priced again", j.Unpriced.ToString("N0", CultureInfo.InvariantCulture), "speech in the log, media whose files were deleted"),
            ],
            [],
            [Table("By month", "Month", b.Months), Table("By model", "Model", b.Models), Table("By person", "Person", b.People)],
            p.Identity?.Name);
        if (ReportFiles.Result(doc, format, "costs-recalculated") is not { } file)
        {
            return AuthEndpoints.Problem(400, "format", "Save as pdf, xlsx or csv.");
        }
        await audit.WriteAsync("usage.recalculate.report", CostRecalculation.Range(j), detail: format ?? "pdf");
        return file;
    }
}
