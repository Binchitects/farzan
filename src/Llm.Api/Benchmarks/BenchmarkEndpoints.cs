// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using System.Text.Json;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Access;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Benchmarks;

public sealed record StartBenchmarkRequest(Guid Benchmark, List<string> Models, string? Judge = null, long? MaxTokens = null, decimal? MaxCost = null, int? Concurrency = null);

/// <summary>Admin → Benchmarks: the bundles loaded, and their runs on models.</summary>
public static class BenchmarkEndpoints
{
    public const long DefaultMaxTokens = 2_000_000;
    public const int MaxModels = 20;

    public static void MapBenchmarks(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/benchmarks").RequirePermission(Permissions.ModelsManage);
        g.MapGet("", ListAsync);
        g.MapPost("", UploadAsync);
        g.MapGet("/{id:guid}", GetAsync);
        g.MapDelete("/{id:guid}", RemoveAsync);
        g.MapGet("/runs", RunsAsync);
        g.MapPost("/runs", StartAsync);
        g.MapGet("/runs/{id:guid}", RunAsync);
        g.MapPost("/runs/{id:guid}/stop", StopAsync);
        g.MapPost("/runs/{id:guid}/resume", ResumeAsync);
        g.MapDelete("/runs/{id:guid}", RemoveRunAsync);
    }

    private static object Shape(Benchmark b) => new { b.Id, b.Key, b.Version, b.Name, b.Description, b.License, b.Kind, b.Source, b.Tasks, b.AddedAt };

    private static object Shape(BenchmarkRun r) => new
    {
        r.Id, r.BenchmarkId, r.BenchmarkKey, r.BenchmarkVersion, r.Kind, r.Model, r.GroupId, r.JudgeModel, r.Status, r.Error, r.MaxTokens, r.MaxCost, r.Concurrency,
        by = r.ByEmail, r.CreatedAt, r.StartedAt, r.FinishedAt, r.Total, r.Scored, r.Passed, r.Score, r.CriticalFailed, r.PromptTokens, r.CompletionTokens, r.Cost,
        r.LatencyP50Ms, r.LatencyP95Ms, r.FirstTokenP95Ms, r.TokensPerSecond,
    };

    internal static Benchmark Row(BenchmarkContent c, string source, Guid? by, DateTimeOffset at) => new()
    {
        Key = c.Benchmark, Version = c.Version, Name = c.Name, Description = c.Description ?? "", License = c.License, Kind = c.Kind, Source = source,
        Content = JsonSerializer.Serialize(c, BenchmarkBundle.Json), Tasks = c.Tasks.Count, AddedById = by, AddedAt = at,
    };

    /// <summary>The bundles that come with Arena are there to run: each version added once, as it is first looked for.</summary>
    private static async Task AddBuiltInAsync(AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var have = (await db.Benchmarks.AsNoTracking().Select(b => new { b.Key, b.Version }).ToListAsync(ct)).Select(b => (b.Key, b.Version)).ToHashSet();
        var missing = BenchmarkBundle.BuiltIn().Where(c => !have.Contains((c.Benchmark, c.Version))).ToList();
        if (missing.Count == 0)
        {
            return;
        }
        db.Benchmarks.AddRange(missing.Select(c => Row(c, "builtin", null, clock.GetUtcNow())));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another request added them first.
            db.ChangeTracker.Clear();
        }
    }

    private static async Task<IResult> ListAsync(AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await AddBuiltInAsync(db, clock, ct);
        var all = await db.Benchmarks.AsNoTracking().OrderBy(b => b.Name).ThenByDescending(b => b.AddedAt)
            .Select(b => new Benchmark
            {
                Id = b.Id, Key = b.Key, Version = b.Version, Name = b.Name, Description = b.Description, License = b.License, Kind = b.Kind,
                Source = b.Source, Tasks = b.Tasks, AddedAt = b.AddedAt, Content = "",
            }).ToListAsync(ct);
        return Results.Ok(all.Select(Shape));
    }

    private static async Task<IResult> UploadAsync(HttpRequest request, AppDbContext db, Audit audit, ClaimsPrincipal p, UserManager<AppUser> users, TimeProvider clock, CancellationToken ct)
    {
        if (!request.HasFormContentType || (await request.ReadFormAsync(ct)) is not { Files: [var file] })
        {
            return AuthEndpoints.Problem(400, "file", "Send one file: a benchmark's YAML, or its zip.");
        }
        if (file.Length > BenchmarkBundle.MaxBytes)
        {
            return AuthEndpoints.Problem(413, "file", $"A bundle is at most {BenchmarkBundle.MaxBytes / 1024 / 1024} MB.");
        }
        var bytes = new MemoryStream();
        await file.CopyToAsync(bytes, ct);
        BenchmarkContent content;
        try
        {
            content = BenchmarkBundle.Read(bytes.ToArray());
        }
        catch (BenchmarkBundleException e)
        {
            return AuthEndpoints.Problem(400, "bundle", e.Message);
        }
        if (await db.Benchmarks.AnyAsync(b => b.Key == content.Benchmark && b.Version == content.Version, ct))
        {
            return AuthEndpoints.Problem(409, "exists", $"{content.Benchmark} {content.Version} is loaded already: give a changed bundle a new version.");
        }
        var row = Row(content, "upload", (await users.GetUserAsync(p))?.Id, clock.GetUtcNow());
        db.Benchmarks.Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("benchmark.added", $"{row.Key} {row.Version}", detail: $"{row.Tasks} tasks, {row.Kind}, licence {row.License}");
        return Results.Ok(Shape(row));
    }

    private static async Task<IResult> GetAsync(Guid id, AppDbContext db, CancellationToken ct) =>
        await db.Benchmarks.AsNoTracking().SingleOrDefaultAsync(b => b.Id == id, ct) is { } b
            ? Results.Ok(new { benchmark = Shape(b), content = JsonSerializer.Deserialize<BenchmarkContent>(b.Content, BenchmarkBundle.Json)!.Tasks
                .Select(t => new { t.Id, t.Category, t.Prompt, t.Critical, scorer = t.Scorer.Type }) })
            : Results.NotFound();

    private static async Task<IResult> RemoveAsync(Guid id, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (await db.Benchmarks.SingleOrDefaultAsync(b => b.Id == id, ct) is not { } b)
        {
            return Results.NotFound();
        }
        if (b.Source != "upload")
        {
            return AuthEndpoints.Problem(409, "source", b.Source == "builtin" ? "It comes with Arena." : "It is a plugin's: remove the plugin.");
        }
        if (await db.BenchmarkRuns.AnyAsync(r => r.BenchmarkId == id && (r.Status == BenchmarkRun.Queued || r.Status == BenchmarkRun.Running), ct))
        {
            return AuthEndpoints.Problem(409, "running", "A run of it is waiting or running: stop it first.");
        }
        // Its runs and their results stay: what was measured was measured.
        db.Benchmarks.Remove(b);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("benchmark.removed", $"{b.Key} {b.Version}");
        return Results.NoContent();
    }

    private static async Task<IResult> RunsAsync(AppDbContext db, string? benchmark, string? model, int? take, CancellationToken ct)
    {
        var q = db.BenchmarkRuns.AsNoTracking();
        if (benchmark is { Length: > 0 })
        {
            q = q.Where(r => r.BenchmarkKey == benchmark);
        }
        if (model is { Length: > 0 })
        {
            q = q.Where(r => r.Model == model);
        }
        var runs = await q.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Take(Math.Clamp(take ?? 200, 1, 1000)).ToListAsync(ct);
        return Results.Ok(runs.Select(Shape));
    }

    private static async Task<IResult> StartAsync(StartBenchmarkRequest body, AppDbContext db, ClaimsPrincipal p, UserManager<AppUser> users, Audit audit, BenchmarkRunner runner,
        TimeProvider clock, CancellationToken ct)
    {
        if (await db.Benchmarks.AsNoTracking().SingleOrDefaultAsync(b => b.Id == body.Benchmark, ct) is not { } benchmark)
        {
            return Results.NotFound();
        }
        var models = (body.Models ?? []).Select(m => m?.Trim() ?? "").Where(m => m.Length is > 0 and <= 200).Distinct(StringComparer.Ordinal).ToList();
        if (models.Count is 0 or > MaxModels)
        {
            return AuthEndpoints.Problem(400, "models", $"Choose 1 to {MaxModels} models.");
        }
        var content = JsonSerializer.Deserialize<BenchmarkContent>(benchmark.Content, BenchmarkBundle.Json)!;
        var judge = body.Judge?.Trim() is { Length: > 0 and <= 200 } j ? j : null;
        if (judge is null && content.Tasks.Any(t => t.Scorer.Type == "judge"))
        {
            return AuthEndpoints.Problem(400, "judge", "Some of its tasks are graded by a judge: choose the model that grades them.");
        }
        if (body.MaxTokens is <= 0 || body.MaxCost is <= 0)
        {
            return AuthEndpoints.Problem(400, "limit", "A limit is above zero.");
        }
        var me = (await users.GetUserAsync(p))!;
        var group = Guid.CreateVersion7();
        var runs = models.Select(m => new BenchmarkRun
        {
            BenchmarkId = benchmark.Id, BenchmarkKey = benchmark.Key, BenchmarkVersion = benchmark.Version, Kind = benchmark.Kind, Model = m, GroupId = group,
            JudgeModel = judge, MaxTokens = body.MaxTokens ?? DefaultMaxTokens, MaxCost = body.MaxCost, Concurrency = Math.Clamp(body.Concurrency ?? 1, 1, 32),
            ById = me.Id, ByEmail = me.Email!, CreatedAt = clock.GetUtcNow(), Total = benchmark.Tasks,
        }).ToList();
        db.BenchmarkRuns.AddRange(runs);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("benchmark.started", $"{benchmark.Key} {benchmark.Version}", detail: string.Join(", ", models));
        runner.Wake();
        return Results.Accepted("/api/admin/benchmarks/runs", runs.Select(Shape));
    }

    private static async Task<IResult> RunAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        if (await db.BenchmarkRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) is not { } run)
        {
            return Results.NotFound();
        }
        var results = await db.BenchmarkResults.AsNoTracking().Where(r => r.RunId == id).OrderBy(r => r.Position)
            .Select(r => new { r.TaskId, r.Category, r.Critical, r.Passed, r.Score, r.Answer, r.Why, r.FirstTokenMs, r.TookMs, r.PromptTokens, r.CompletionTokens, r.Cost })
            .ToListAsync(ct);
        return Results.Ok(new { run = Shape(run), results });
    }

    private static async Task<IResult> StopAsync(Guid id, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var stopped = await db.BenchmarkRuns.Where(r => r.Id == id && (r.Status == BenchmarkRun.Queued || r.Status == BenchmarkRun.Running))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, BenchmarkRun.Stopped).SetProperty(r => r.FinishedAt, now), ct);
        if (stopped == 0)
        {
            return AuthEndpoints.Problem(409, "over", "It is not waiting or running.");
        }
        await audit.WriteAsync("benchmark.stopped", id.ToString());
        return Results.NoContent();
    }

    private static async Task<IResult> ResumeAsync(Guid id, AppDbContext db, Audit audit, BenchmarkRunner runner, long? maxTokens, decimal? maxCost, CancellationToken ct)
    {
        if (await db.BenchmarkRuns.SingleOrDefaultAsync(r => r.Id == id, ct) is not { } run)
        {
            return Results.NotFound();
        }
        if (run.Status is BenchmarkRun.Queued or BenchmarkRun.Running || run.Status == BenchmarkRun.Done && run.Scored >= run.Total)
        {
            return AuthEndpoints.Problem(409, "state", "There is nothing to go on with.");
        }
        if (!await db.Benchmarks.AnyAsync(b => b.Id == run.BenchmarkId, ct))
        {
            return AuthEndpoints.Problem(409, "removed", "Its benchmark was removed.");
        }
        run.MaxTokens = maxTokens is > 0 ? maxTokens.Value : run.MaxTokens;
        run.MaxCost = maxCost is > 0 ? maxCost : run.MaxCost;
        (run.Status, run.Error, run.FinishedAt, run.BeatAt) = (BenchmarkRun.Queued, null, null, null);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("benchmark.resumed", $"{run.BenchmarkKey} {run.Model}");
        runner.Wake();
        return Results.Accepted($"/api/admin/benchmarks/runs/{id}", Shape(run));
    }

    private static async Task<IResult> RemoveRunAsync(Guid id, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (await db.BenchmarkRuns.SingleOrDefaultAsync(r => r.Id == id, ct) is not { } run)
        {
            return Results.NotFound();
        }
        if (run.Status is BenchmarkRun.Queued or BenchmarkRun.Running)
        {
            return AuthEndpoints.Problem(409, "running", "Stop it first.");
        }
        db.BenchmarkRuns.Remove(run);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("benchmark.run_removed", $"{run.BenchmarkKey} {run.Model}");
        return Results.NoContent();
    }
}
