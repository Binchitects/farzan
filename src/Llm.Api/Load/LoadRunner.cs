// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Text.Json;
using Llm.Api.Chat;
using Llm.Api.Gateway;
using Llm.Api.Models;
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Load;

/// <summary>Reads the GPUs, their power and the engine's queue while a step runs. Each is null where the stack does not say.</summary>
public sealed class StackProbe(HardwareProbe hardware, EngineClient engine, string model) : ILoadProbe
{
    public async Task<ProbeSample> SampleAsync(CancellationToken ct)
    {
        double? busy = null, vram = null;
        var load = await hardware.LoadAsync(ct);
        var gpus = load.Values.ToList();
        if (gpus.Any(g => g.Busy is not null))
        {
            busy = Math.Round(gpus.Where(g => g.Busy is not null).Average(g => g.Busy!.Value) * 100, 1);
        }
        if (gpus.Any(g => g.Used is not null))
        {
            vram = gpus.Sum(g => g.Used ?? 0) / 1048576.0;
        }
        var power = await hardware.PowerAsync(ct);
        int? queue = null;
        try
        {
            queue = (await engine.CapacityAsync(model, TimeSpan.FromSeconds(2), ct))?.Waiting;
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            // The engine does not say.
        }
        return new ProbeSample(busy, vram, power, queue);
    }
}

/// <summary>
/// Runs load tests (Admin → Benchmarks → Load test), one at a time, in this service (its own pool of connections and its
/// own limits, never the browser). A run is kept as each step ends; it never goes on after the app stopped (what an admin
/// confirmed was one run), and Stop cancels it at once, this copy of the app or another.
/// </summary>
public sealed partial class LoadRunner(IServiceScopeFactory scopes, WorkingHoursBook hours, TimeProvider clock, ILogger<LoadRunner> logger) : IHostedService, IDisposable
{
    /// <summary>A run whose beat is older than this belongs to no live process.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(5);
    private readonly ConcurrentDictionary<Guid, (CancellationTokenSource Cancel, Task Work)> _live = new();
    private bool _stopping;

    public void Dispose() => _starting.Dispose();

    public Task Finished(Guid id) => _live.TryGetValue(id, out var l) ? l.Work : Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping = true;
        foreach (var l in _live.Values)
        {
            await l.Cancel.CancelAsync();
        }
        try
        {
            await Task.WhenAll(_live.Values.Select(l => l.Work)).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        }
        catch (TimeoutException)
        {
            // A run that does not end in time is ended as interrupted by the next start's reap.
        }
    }

    /// <summary>Stops a run now; false when this copy of the app does not run it (its status is set and its own copy sees that within seconds).</summary>
    public bool Stop(Guid id)
    {
        if (!_live.TryGetValue(id, out var l))
        {
            return false;
        }
        l.Cancel.Cancel();
        return true;
    }

    /// <summary>Ends the runs no live process holds (the app stopped or was killed): they do not start again.</summary>
    public async Task ReapAsync(AppDbContext db, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var stale = now - Stale;
        var mine = _live.Keys.ToList();
        await db.LoadRuns.Where(r => r.Status == LoadRun.Running && !mine.Contains(r.Id) && (r.BeatAt == null || r.BeatAt < stale))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, LoadRun.Interrupted).SetProperty(r => r.FinishedAt, now)
                .SetProperty(r => r.Error, "The app stopped while it ran. A load test never starts again by itself: run it again."), ct);
    }

    /// <summary>Where a model's questions go, or why they cannot (a sentence for the admin).</summary>
    public static async Task<(Deployment? Route, string? Problem)> ResolveAsync(ModelGateway gateway, string model, string target, CancellationToken ct)
    {
        var routes = await gateway.RoutesForAsync(model, ct);
        if (routes.Count == 0 || routes.All(r => r.Mode != "chat"))
        {
            return (null, $"There is no chat model {model}.");
        }
        if (target == LoadTargets.Gateway)
        {
            return (routes[0], null);
        }
        return routes.Count > 1
            ? (null, $"{model} is a pool of {routes.Count} copies: choose one copy ({model}@1 …) to ask an engine straight.")
            : (routes[0], null);
    }

    private readonly SemaphoreSlim _starting = new(1, 1);

    /// <summary>Starts a run in the background; its id, or null when one is running already (checked and started together, so two requests do not both start).</summary>
    public async Task<Guid?> StartAsync(string model, string target, LoadParams p, LoadEstimate estimate, Deployment route, Guid? byId, string byEmail, CancellationToken ct)
    {
        await _starting.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await ReapAsync(db, ct);
            if (await db.LoadRuns.AnyAsync(r => r.Status == LoadRun.Running, ct))
            {
                return null;
            }
            return await StartRunAsync(db, model, target, p, estimate, route, byId, byEmail, ct);
        }
        finally
        {
            _starting.Release();
        }
    }

    private async Task<Guid> StartRunAsync(AppDbContext db, string model, string target, LoadParams p, LoadEstimate estimate, Deployment route, Guid? byId, string byEmail, CancellationToken ct)
    {
        var run = new LoadRun
        {
            Model = model, Target = target, Parameters = JsonSerializer.Serialize(p, Json), Preflight = JsonSerializer.Serialize(estimate, Json), ById = byId, ByEmail = byEmail,
            StartedAt = clock.GetUtcNow(), BeatAt = clock.GetUtcNow(),
        };
        db.LoadRuns.Add(run);
        await db.SaveChangesAsync(ct);
        var cancel = new CancellationTokenSource();
        var id = run.Id;
        var work = Task.Run(() => RunAsync(id, model, target, p, route, byEmail, cancel), CancellationToken.None);
        _live[id] = (cancel, work);
        _ = work.ContinueWith(_ =>
        {
            if (_live.TryRemove(id, out var l))
            {
                l.Cancel.Dispose();
            }
        }, TaskScheduler.Default);
        return id;
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private async Task RunAsync(Guid id, string model, string target, LoadParams p, Deployment route, string email, CancellationTokenSource cancel)
    {
        var steps = new List<StepResult>();
        string status;
        string? error = null;
        HttpLoadTarget? owned = null;
        using var beating = new CancellationTokenSource();
        var beat = BeatAsync(id, cancel, beating.Token);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var source = new ModelSource(SourceKind.LoadTest, id);
            ILoadTarget load;
            if (target == LoadTargets.Gateway)
            {
                load = new GatewayLoadTarget(scope.ServiceProvider.GetRequiredService<GatewayChat>(), model, email, source);
            }
            else
            {
                var key = route.EngineKey ? scope.ServiceProvider.GetRequiredService<IOptions<EngineOptions>>().Value.ApiKey : route.Key;
                var ca = scope.ServiceProvider.GetRequiredService<Llm.Api.Operations.CompanyCa>();
                var http = new HttpLoadTarget(route.BaseUrl, route.Model, key, route.VerifyTls != false, p.MaxUsers, model,
                    scope.ServiceProvider.GetRequiredService<IDirectLedger>(), new GatewayCaller(email, source, "app", "benchmark"), clock, ca.Trusts);
                owned = http;
                load = http;
            }
            var probe = new StackProbe(scope.ServiceProvider.GetRequiredService<HardwareProbe>(), scope.ServiceProvider.GetRequiredService<EngineClient>(), model);
            var generator = new LoadGenerator(new OpenHoursTarget(load, model, hours), probe, clock);
            await generator.RunAsync(p, async step =>
            {
                steps.Add(step);
                await SaveAsync(id, steps, p);
            }, cancel.Token);
            status = LoadRun.Done;
        }
        catch (OperationCanceledException)
        {
            status = _stopping ? LoadRun.Interrupted : LoadRun.Stopped;
            error = _stopping ? "The app stopped while it ran. A load test never starts again by itself: run it again." : null;
        }
        catch (ModelClosedException e)
        {
            (status, error) = (LoadRun.Stopped, e.Message);
        }
        catch (Exception e) when (e is HttpRequestException or InvalidOperationException or DbUpdateException or IOException or JsonException)
        {
            LogFailed(logger, id, e.GetType().Name);
            (status, error) = (LoadRun.Failed, $"The load test failed: {e.GetType().Name}.");
        }
        finally
        {
            owned?.Dispose();
            await beating.CancelAsync();
            await beat;
        }
        await EndAsync(id, status, error);
    }

    private async Task SaveAsync(Guid id, List<StepResult> steps, LoadParams p)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db.LoadRuns.SingleAsync(r => r.Id == id, CancellationToken.None);
        var peak = steps.MaxBy(s => s.TokensPerSecond);
        run.Steps = JsonSerializer.Serialize(steps, Json);
        run.StepsDone = steps.Count;
        run.PeakTokensPerSecond = peak?.TokensPerSecond;
        run.PeakUsers = peak?.Users;
        run.KneeUsers = Knee.Of(steps, p.KneeLatencyMs, p.KneeErrorPercent, p.KneePercentile);
        run.BeatAt = clock.GetUtcNow();
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private async Task BeatAsync(Guid id, CancellationTokenSource cancel, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Beat, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = clock.GetUtcNow();
                // A stop another copy of the app (or an admin's request) wrote is seen here.
                if (await db.LoadRuns.Where(r => r.Id == id && r.Status == LoadRun.Running).ExecuteUpdateAsync(s => s.SetProperty(r => r.BeatAt, now), ct) == 0)
                {
                    await cancel.CancelAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The run ended.
        }
    }

    private async Task EndAsync(Guid id, string status, string? error)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        // A run an admin stopped stays stopped.
        await db.LoadRuns.Where(r => r.Id == id && (r.Status == LoadRun.Running || r.Status == LoadRun.Stopped))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, r => r.Status == LoadRun.Stopped ? LoadRun.Stopped : status)
                .SetProperty(r => r.Error, error).SetProperty(r => r.FinishedAt, now).SetProperty(r => r.BeatAt, (DateTimeOffset?)null), CancellationToken.None);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Load test {Run} failed: {Kind}")]
    private static partial void LogFailed(ILogger logger, Guid run, string kind);
}

public static class LoadTargets
{
    public const string Gateway = "gateway", Engine = "engine";
}
