// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using System.Text.Json;
using Llm.Core.Data;
using Llm.Core.Pipelines;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Pipelines;

/// <summary>Puts a feed's events in the queue of each pipeline it feeds.</summary>
public sealed class FeedFanout(AppDbContext db, PipelineIntake intake, PipelineGate gate, Studio.StudioRuns runs, Access.AccessService access, TimeProvider clock)
{
    public static List<Guid> TargetsOf(Feed feed)
    {
        try
        {
            return JsonSerializer.Deserialize<List<Guid>>(feed.Targets) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// Starts a run of each enabled workflow whose trigger is this feed (its owner must manage tools, as for feeds), giving it
    /// the events, at most its per-run number a run and its runs an hour; events beyond that are not run, and it is said.
    /// </summary>
    private async Task<string?> RunWorkflowsAsync(Feed feed, IReadOnlyList<string> lines, CancellationToken ct)
    {
        var needle = feed.Id.ToString();
        var candidates = await db.Workflows.AsNoTracking().Where(w => w.Enabled && w.Flow.Contains(needle)).ToListAsync(ct);
        string? held = null;
        foreach (var w in candidates)
        {
            var trigger = Studio.FlowModel.Read(w.Flow).Trigger;
            if (trigger.Kind != "feed" || trigger.FeedId != feed.Id)
            {
                continue;
            }
            if (await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == w.OwnerId, ct) is not { } owner
                || !await access.MayAsync(owner, Core.Access.Permissions.ToolsManage, ct))
            {
                held = $"{w.Name} is not run: its owner may not manage tools";
                continue;
            }
            var per = trigger.PerRun ?? FeedRuns.DefaultPerRun;
            var allowed = (trigger.MostRunsPerHour ?? FeedRuns.DefaultPerHour)
                - await db.WorkflowRuns.CountAsync(r => r.WorkflowId == w.Id && r.Trigger == "feed" && r.StartedAt > clock.GetUtcNow() - TimeSpan.FromHours(1), ct);
            var chunks = lines.Chunk(per).ToList();
            foreach (var chunk in chunks.Take(Math.Max(0, allowed)))
            {
                var input = new System.Text.Json.Nodes.JsonObject
                {
                    ["text"] = string.Join('\n', chunk),
                    ["feed"] = feed.Name,
                    ["count"] = chunk.Length,
                    ["events"] = new System.Text.Json.Nodes.JsonArray([.. chunk.Select(l => (System.Text.Json.Nodes.JsonNode?)l)]),
                };
                await runs.StartAsync(w, "feed", input, null, null, ct);
            }
            if (chunks.Count > Math.Max(0, allowed))
            {
                held = $"{w.Name} ran as often as it may an hour; {lines.Count - Math.Max(0, allowed) * per} events were not run";
            }
        }
        return held;
    }

    /// <summary>The lines queued for each pipeline the feed feeds (one that is off or full is skipped, and said); returns the lines and a note, or null.</summary>
    public async Task<(long Lines, string? Note)> SendAsync(Feed feed, IReadOnlyList<string> lines, CancellationToken ct)
    {
        if (lines.Count == 0)
        {
            return (0, null);
        }
        var bytes = Encoding.UTF8.GetBytes(string.Join('\n', lines.Select(l => l.Replace('\n', ' '))) + "\n");
        var skipped = new List<string>();
        if (await RunWorkflowsAsync(feed, lines, ct) is { } held)
        {
            skipped.Add(held);
        }
        foreach (var id in TargetsOf(feed))
        {
            if (await db.Pipelines.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct) is not { } pipeline)
            {
                continue;
            }
            if (!pipeline.Enabled)
            {
                skipped.Add($"{pipeline.Name} is off");
                continue;
            }
            if (await gate.FullAsync(db, id, PipelineSpec.Read(pipeline.Spec).MostQueued, ct))
            {
                skipped.Add($"{pipeline.Name}'s queue is full");
                continue;
            }
            await using var body = new MemoryStream(bytes);
            await intake.AddAsync(id, body, csv: false, ct);
        }
        return (lines.Count, skipped.Count == 0 ? null : string.Join("; ", skipped));
    }
}

/// <summary>The workflows that run on a feed, always: every batch of new events starts a run of each.</summary>
public static class FeedRuns
{
    public const int DefaultPerRun = 100;
    public const int DefaultPerHour = 60;
}

/// <summary>Reads the feeds that are due: each address and query on its own interval, the new events handed on, the cursor kept.</summary>
public sealed partial class FeedWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<FeedWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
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
            await Task.Delay(Tick, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The feeds' round failed.")]
    private static partial void RoundFailed(ILogger logger, Exception ex);

    /// <summary>Reads each feed that is due (claimed first, so replicas do not read one twice); returns how many were read.</summary>
    public async Task<int> OnceAsync(CancellationToken ct)
    {
        List<(Guid Id, DateTimeOffset? Was)> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = clock.GetUtcNow();
            due = (await db.Feeds.AsNoTracking().Where(f => f.Enabled && (f.Kind == Feed.Http || f.Kind == Feed.Database) && (f.NextRunAt == null || f.NextRunAt <= now))
                .OrderBy(f => f.NextRunAt).Take(10).Select(f => new { f.Id, f.NextRunAt }).ToListAsync(ct)).Select(f => (f.Id, f.NextRunAt)).ToList();
        }
        var done = 0;
        foreach (var (id, was) in due)
        {
            if (await ReadAsync(id, was, ct))
            {
                done++;
            }
        }
        return done;
    }

    /// <summary>Reads one feed now (a person asked): its cursor and counts move as on any read.</summary>
    public async Task<(long Lines, string? Error)> ReadNowAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await RunAsync(scope.ServiceProvider, db, await db.Feeds.SingleAsync(f => f.Id == id, ct), ct);
    }

    private async Task<bool> ReadAsync(Guid id, DateTimeOffset? was, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var feed = await db.Feeds.SingleOrDefaultAsync(f => f.Id == id, ct);
        if (feed is null)
        {
            return false;
        }
        var every = TimeSpan.FromSeconds(Math.Clamp(FeedSpec.Read(feed.Spec).EverySeconds, FeedSpec.LeastSeconds, FeedSpec.MostSeconds));
        var next = clock.GetUtcNow() + every;
        var claimed = await db.Feeds.Where(f => f.Id == id && f.NextRunAt == was).ExecuteUpdateAsync(s => s.SetProperty(f => f.NextRunAt, next), ct);
        if (claimed == 0)
        {
            return false;
        }
        feed.NextRunAt = next;
        await RunAsync(scope.ServiceProvider, db, feed, ct);
        return true;
    }

    private async Task<(long Lines, string? Error)> RunAsync(IServiceProvider services, AppDbContext db, Feed feed, CancellationToken ct)
    {
        string? error = null;
        long lines = 0;
        try
        {
            var batch = await services.GetRequiredService<FeedPuller>().PullAsync(feed, ct);
            var (sent, note) = await services.GetRequiredService<FeedFanout>().SendAsync(feed, batch.Lines, ct);
            lines = sent;
            error = note;
            // The cursor moves only once the events are queued (a failed read is read again).
            feed.Cursor = batch.Cursor;
            feed.TotalLines += sent;
        }
        catch (FeedException ex)
        {
            error = ex.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            error = "The read failed: " + ex.Message;
            RoundFailed(logger, ex);
        }
        feed.LastRunAt = clock.GetUtcNow();
        feed.LastLines = lines;
        feed.LastError = error is { Length: > 500 } e ? e[..500] : error;
        await db.Feeds.Where(f => f.Id == feed.Id).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.Cursor, feed.Cursor).SetProperty(f => f.LastRunAt, feed.LastRunAt).SetProperty(f => f.LastLines, feed.LastLines)
            .SetProperty(f => f.LastError, feed.LastError).SetProperty(f => f.TotalLines, feed.TotalLines), ct);
        return (lines, feed.LastError);
    }
}
