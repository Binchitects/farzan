// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using System.Text.Json;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Gateway;
using Llm.Api.Identity;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Load;

public sealed record LoadRequest(string? Model, string? Target, LoadParams? Parameters, bool Confirm = false);

/// <summary>Admin → Benchmarks → Load test: what a test would take, a test started (with the confirm a big one needs), stopped, and what it found.</summary>
public static class LoadEndpoints
{
    public static void MapLoad(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/benchmarks/load").RequirePermission(Llm.Core.Access.Permissions.ModelsManage);
        g.MapPost("/estimate", EstimateAsync);
        g.MapGet("/runs", RunsAsync);
        g.MapPost("/runs", StartAsync);
        g.MapGet("/runs/{id:guid}", RunAsync);
        g.MapPost("/runs/{id:guid}/stop", StopAsync);
        g.MapDelete("/runs/{id:guid}", RemoveAsync);
    }

    private static object Shape(LoadRun r, bool steps) => new
    {
        r.Id, r.Model, r.Target, r.Status, r.Error, r.StepsDone, r.PeakTokensPerSecond, r.PeakUsers, r.KneeUsers, by = r.ByEmail, r.StartedAt, r.FinishedAt,
        parameters = JsonSerializer.Deserialize<JsonElement>(r.Parameters), preflight = JsonSerializer.Deserialize<JsonElement>(r.Preflight),
        steps = steps ? JsonSerializer.Deserialize<JsonElement>(r.Steps) : (JsonElement?)null,
    };

    private static async Task<(LoadParams? P, string Target, Deployment? Route, IResult? Refused)> ReadAsync(LoadRequest body, ModelGateway gateway, CancellationToken ct)
    {
        var p = body.Parameters ?? new LoadParams();
        var target = body.Target ?? LoadTargets.Gateway;
        if (body.Model?.Trim() is not { Length: > 0 and <= 200 } model)
        {
            return (null, target, null, AuthEndpoints.Problem(400, "model", "Choose the model to test."));
        }
        if (target is not (LoadTargets.Gateway or LoadTargets.Engine))
        {
            return (null, target, null, AuthEndpoints.Problem(400, "target", "Ask through the gateway, or an engine straight."));
        }
        if (p.Problem() is { } problem)
        {
            return (null, target, null, AuthEndpoints.Problem(400, "parameters", problem));
        }
        if (target == LoadTargets.Gateway && !p.Stream)
        {
            return (null, target, null, AuthEndpoints.Problem(400, "stream", "The gateway always streams an answer: to ask without streaming, ask an engine straight."));
        }
        if (target == LoadTargets.Gateway && p.MaxUsers > LoadParams.MostUsersThroughGateway)
        {
            return (null, target, null, AuthEndpoints.Problem(400, "users",
                $"Through the gateway each answer is booked in the ledger, and that shares the app's database with everyone: at most {LoadParams.MostUsersThroughGateway} users. To ask more, ask an engine straight."));
        }
        var (route, why) = await LoadRunner.ResolveAsync(gateway, model, target, ct);
        return route is null ? (null, target, null, AuthEndpoints.Problem(400, "model", why!)) : (p, target, route, null);
    }

    private static async Task<IResult> EstimateAsync(LoadRequest body, ModelGateway gateway, CancellationToken ct)
    {
        var (p, _, _, refused) = await ReadAsync(body, gateway, ct);
        return refused ?? Results.Ok(LoadEstimate.Of(p!, FileLimits.Read()));
    }

    private static async Task<IResult> StartAsync(LoadRequest body, ModelGateway gateway, Models.WorkingHoursBook hours, LoadRunner runner, AppDbContext db, ClaimsPrincipal principal, UserManager<AppUser> users,
        Audit audit, CancellationToken ct)
    {
        var (p, target, route, refused) = await ReadAsync(body, gateway, ct);
        if (refused is not null)
        {
            return refused;
        }
        if (hours.Refuse(body.Model!.Trim(), "load test") is { } closed)
        {
            return AuthEndpoints.Problem(409, "closed", closed.Message);
        }
        var estimate = LoadEstimate.Of(p!, FileLimits.Read());
        if (estimate.Problems.Count > 0)
        {
            return AuthEndpoints.Problem(409, "limits", estimate.Problems[0]);
        }
        if (estimate.NeedsConfirm && !body.Confirm)
        {
            return AuthEndpoints.Problem(409, "confirm", $"This test is big: {string.Join(" ", estimate.Reasons)} Confirm that it may run against {body.Model}.");
        }
        // A benchmark run holds the GPUs as people do: a load test does not go beside it.
        if (await db.BenchmarkRuns.AnyAsync(r => r.Status == BenchmarkRun.Running, ct))
        {
            return AuthEndpoints.Problem(409, "benchmark", "A benchmark run is running: wait for it to end, or stop it.");
        }
        var me = (await users.GetUserAsync(principal))!;
        var id = await runner.StartAsync(body.Model!.Trim(), target, p!, estimate, route!, me.Id, me.Email!, ct);
        if (id is null)
        {
            return AuthEndpoints.Problem(409, "running", "A load test is running: stop it, or wait for it to end.");
        }
        await audit.WriteAsync("loadtest.started", body.Model, detail: $"{estimate.PeakUsers} users, {estimate.Steps.Count} steps, {target}");
        return Results.Accepted($"/api/admin/benchmarks/load/runs/{id}", new { id });
    }

    private static async Task<IResult> RunsAsync(AppDbContext db, LoadRunner runner, string? model, int? take, CancellationToken ct)
    {
        await runner.ReapAsync(db, ct);
        var q = db.LoadRuns.AsNoTracking();
        if (model is { Length: > 0 })
        {
            q = q.Where(r => r.Model == model);
        }
        var runs = await q.OrderByDescending(r => r.StartedAt).Take(Math.Clamp(take ?? 100, 1, 500)).ToListAsync(ct);
        // The list leaves out the steps: they are read with the run.
        return Results.Ok(runs.Select(r => Shape(r, false)));
    }

    private static async Task<IResult> RunAsync(Guid id, AppDbContext db, LoadRunner runner, CancellationToken ct)
    {
        await runner.ReapAsync(db, ct);
        return await db.LoadRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) is { } run ? Results.Ok(Shape(run, true)) : Results.NotFound();
    }

    private static async Task<IResult> StopAsync(Guid id, AppDbContext db, LoadRunner runner, Audit audit, TimeProvider clock, CancellationToken ct)
    {
        // The status first (another copy of the app sees it within seconds), then this copy's own run at once.
        var now = clock.GetUtcNow();
        var stopped = await db.LoadRuns.Where(r => r.Id == id && r.Status == LoadRun.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, LoadRun.Stopped).SetProperty(r => r.FinishedAt, now), ct);
        var here = runner.Stop(id);
        if (stopped == 0 && !here)
        {
            return AuthEndpoints.Problem(409, "over", "It is not running.");
        }
        await audit.WriteAsync("loadtest.stopped", id.ToString());
        return Results.NoContent();
    }

    private static async Task<IResult> RemoveAsync(Guid id, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (await db.LoadRuns.SingleOrDefaultAsync(r => r.Id == id, ct) is not { } run)
        {
            return Results.NotFound();
        }
        if (run.Status == LoadRun.Running)
        {
            return AuthEndpoints.Problem(409, "running", "Stop it first.");
        }
        db.LoadRuns.Remove(run);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("loadtest.removed", run.Model);
        return Results.NoContent();
    }
}
