// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Api.Chat.Tools;
using Llm.Api.Gateway;
using Llm.Api.Models;
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Benchmarks;

/// <summary>
/// Runs the queued benchmark runs, one at a time (they share the GPUs with everyone's answers), each task kept as it ends.
/// A run the app stopped in the middle of is taken up again where it was: its beat goes stale and it is queued again.
/// Requests go through the app's own gateway as the admin who started the run, tagged "benchmark", so they are booked and
/// priced like any other.
/// </summary>
public sealed partial class BenchmarkRunner(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BenchmarkRunner> logger) : BackgroundService
{
    /// <summary>A run whose beat is older than this belongs to no live process.</summary>
    public static readonly TimeSpan Stale = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _wake = new(0);
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _ends = new();

    /// <summary>A run was queued.</summary>
    public void Wake() => _wake.Release();

    /// <summary>Completes when this process next leaves the run (done, failed, stopped or at its limit).</summary>
    public Task Finished(Guid run) => _ends.GetOrAdd(run, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await ClaimAsync(stoppingToken) is { } id)
                {
                    await RunAsync(id, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is DbUpdateException or Npgsql.NpgsqlException or InvalidOperationException)
            {
                LogLoopFailed(logger, e);
            }
            try
            {
                await _wake.WaitAsync(Look, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task<Guid?> ClaimAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var stale = now - Stale;
        await db.BenchmarkRuns.Where(r => r.Status == BenchmarkRun.Running && (r.BeatAt == null || r.BeatAt < stale))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, BenchmarkRun.Queued), ct);
        // One run at a time over every copy of the app.
        if (await db.BenchmarkRuns.AnyAsync(r => r.Status == BenchmarkRun.Running, ct))
        {
            return null;
        }
        var next = await db.BenchmarkRuns.Where(r => r.Status == BenchmarkRun.Queued).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        if (next is not { } id)
        {
            return null;
        }
        var claimed = await db.BenchmarkRuns.Where(r => r.Id == id && r.Status == BenchmarkRun.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, BenchmarkRun.Running).SetProperty(r => r.BeatAt, now).SetProperty(r => r.StartedAt, r => r.StartedAt ?? now), ct);
        return claimed == 1 ? id : null;
    }

    private async Task RunAsync(Guid id, CancellationToken stopping)
    {
        using var beating = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        // Cancelled when an admin stops the run, so a long answer does not go on.
        using var halted = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var beat = BeatAsync(id, halted, beating.Token);
        try
        {
            var (status, error) = await TasksAsync(id, halted.Token);
            await EndAsync(id, status, error);
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested && halted.IsCancellationRequested)
        {
            await EndAsync(id, BenchmarkRun.Stopped, null);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // The app is stopping: queued again, to go on from the last task kept.
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().BenchmarkRuns.Where(r => r.Id == id && r.Status == BenchmarkRun.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, BenchmarkRun.Queued), CancellationToken.None);
            throw;
        }
        catch (Exception e) when (e is ChatGatewayException or HttpRequestException or InvalidOperationException or DbUpdateException or JsonException or IOException)
        {
            LogFailed(logger, id, e);
            await EndAsync(id, BenchmarkRun.Failed, e.Message);
        }
        finally
        {
            await beating.CancelAsync();
            await beat;
            if (_ends.TryRemove(id, out var end))
            {
                end.TrySetResult();
            }
        }
    }

    private async Task BeatAsync(Guid id, CancellationTokenSource halted, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(Beat, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = clock.GetUtcNow();
                if (await db.BenchmarkRuns.Where(r => r.Id == id && r.Status == BenchmarkRun.Running).ExecuteUpdateAsync(s => s.SetProperty(r => r.BeatAt, now), ct) == 0)
                {
                    await halted.CancelAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The run ended.
        }
    }

    /// <summary>Asks every task that has no verdict yet; how the run ended.</summary>
    private async Task<(string Status, string? Error)> TasksAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = await db.BenchmarkRuns.AsNoTracking().SingleAsync(r => r.Id == id, ct);
        if (await db.Benchmarks.AsNoTracking().SingleOrDefaultAsync(b => b.Id == run.BenchmarkId, ct) is not { } benchmark)
        {
            return (BenchmarkRun.Failed, "The benchmark was removed.");
        }
        var content = JsonSerializer.Deserialize<BenchmarkContent>(benchmark.Content, BenchmarkBundle.Json)!;
        var local = await db.LocalModels.AsNoTracking().SingleOrDefaultAsync(m => m.Name == run.Model, ct);
        // A task that could not be asked or graded is asked again.
        await db.BenchmarkResults.Where(r => r.RunId == id && r.Passed == null).ExecuteDeleteAsync(ct);
        var done = (await db.BenchmarkResults.Where(r => r.RunId == id).Select(r => r.TaskId).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var left = content.Tasks.Select((t, i) => (Task: t, Position: i)).Where(t => !done.Contains(t.Task.Id)).ToList();
        foreach (var batch in left.Chunk(Math.Clamp(run.Concurrency, 1, 32)))
        {
            ct.ThrowIfCancellationRequested();
            var spent = await db.BenchmarkResults.Where(r => r.RunId == id)
                .GroupBy(_ => 1).Select(g => new { Tokens = g.Sum(r => (long)r.PromptTokens + r.CompletionTokens), Cost = g.Sum(r => r.Cost) }).FirstOrDefaultAsync(ct);
            if (spent is not null && spent.Tokens >= run.MaxTokens)
            {
                return (BenchmarkRun.Limit, $"Stopped at its limit of {run.MaxTokens:N0} tokens.");
            }
            if (spent is not null && run.MaxCost is { } most && spent.Cost >= most)
            {
                return (BenchmarkRun.Limit, $"Stopped at its cost limit of {most}.");
            }
            var results = await Task.WhenAll(batch.Select(t => TaskAsync(run, content, t.Task, t.Position, local, ct)));
            db.BenchmarkResults.AddRange(results);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            await TotalAsync(db, id, content.Tasks.Count, ct);
            if (await db.BenchmarkRuns.Where(r => r.Id == id).Select(r => r.Status).SingleAsync(ct) != BenchmarkRun.Running)
            {
                return (BenchmarkRun.Stopped, null);
            }
        }
        await TotalAsync(db, id, content.Tasks.Count, ct);
        var scored = await db.BenchmarkResults.CountAsync(r => r.RunId == id && r.Passed != null, ct);
        if (scored == 0)
        {
            var why = await db.BenchmarkResults.Where(r => r.RunId == id).OrderBy(r => r.Position).Select(r => r.Why).FirstOrDefaultAsync(ct);
            return (BenchmarkRun.Failed, $"No task could be graded: {why}");
        }
        return (BenchmarkRun.Done, null);
    }

    private sealed record Said(string Text, int Prompt, int Cached, int Completion, int? FirstTokenMs, int TookMs, string? Error);

    private async Task<Said> AskAsync(string model, LocalModel? local, JsonArray messages, int maxTokens, double temperature, bool noThinking, string email, ModelSource source, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var gateway = scope.ServiceProvider.GetRequiredService<GatewayChat>();
        var request = new JsonObject
        {
            ["model"] = model, ["messages"] = messages, ["stream"] = true, ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["max_tokens"] = maxTokens, ["temperature"] = temperature, ["metadata"] = new JsonObject { ["tags"] = new JsonArray("benchmark") },
        };
        if (noThinking && local?.Thinking == true && ThinkingPresets.TemplateKwargs("off") is { } off)
        {
            request["chat_template_kwargs"] = off;
        }
        else if (!noThinking)
        {
            // The model's own level (set by an admin, else its record's, else the global default); nothing for a model that does not think.
            var known = (await scope.ServiceProvider.GetRequiredService<ChatModels>().ListAsync(ct)).FirstOrDefault(m => m.Name == model);
            if (ThinkingPresets.TemplateKwargs(ThinkingPresets.For(known, scope.ServiceProvider.GetRequiredService<IOptionsMonitor<ChatOptions>>().CurrentValue).Level) is { } own && known is not null)
            {
                request["chat_template_kwargs"] = own;
            }
        }
        var watch = Stopwatch.StartNew();
        int? first = null;
        var text = new StringBuilder();
        var (prompt, cached, completion) = (0, 0, 0);
        string? error = null;
        try
        {
            await foreach (var e in gateway.StreamAsync(request, email, source, ct))
            {
                switch (e)
                {
                    case ContentDelta c:
                        first ??= (int)watch.ElapsedMilliseconds;
                        text.Append(c.Text);
                        break;
                    case ReasoningDelta or ToolCallDelta:
                        first ??= (int)watch.ElapsedMilliseconds;
                        break;
                    case UsageReport u:
                        (prompt, cached, completion) = (u.Prompt, u.Cached, u.Completion);
                        break;
                }
            }
        }
        catch (Exception e) when (e is ChatGatewayException or HttpRequestException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            error = e.Message;
        }
        return new Said(text.ToString(), prompt, cached, completion, first, (int)watch.ElapsedMilliseconds, error);
    }

    private async Task<BenchmarkResult> TaskAsync(BenchmarkRun run, BenchmarkContent content, BenchmarkTask task, int position, LocalModel? local, CancellationToken ct)
    {
        var messages = new JsonArray();
        if ((task.System ?? content.Defaults.System) is { Length: > 0 } system)
        {
            messages.Add(new JsonObject { ["role"] = "system", ["content"] = system });
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = task.Prompt });
        var said = await AskAsync(run.Model, local, messages, task.MaxTokens ?? content.Defaults.MaxTokens, content.Defaults.Temperature,
            content.Defaults.Thinking == "off", run.ByEmail, new ModelSource(SourceKind.Benchmark, run.Id, run.BenchmarkKey), ct);
        await using var scope = scopes.CreateAsyncScope();
        var prices = scope.ServiceProvider.GetRequiredService<PriceBook>();
        var cost = await prices.CostAsync(run.Model, said.Prompt, said.Cached, said.Completion, ct);
        var (prompt, completion) = (said.Prompt, said.Completion);
        Verdict verdict;
        if (said.Error is { } error)
        {
            verdict = Verdict.None($"The model could not be asked: {error}");
        }
        else
        {
            var s = task.Scorer;
            switch (s.Type)
            {
                case "exact":
                    verdict = BenchmarkScorers.Exact(said.Text, s);
                    break;
                case "regex":
                    verdict = BenchmarkScorers.Pattern(said.Text, s);
                    break;
                case "code":
                    verdict = await CodeAsync(scope.ServiceProvider, said.Text, s, ct);
                    break;
                default:
                    var judge = run.JudgeModel!;
                    var judgeLocal = await scope.ServiceProvider.GetRequiredService<AppDbContext>().LocalModels.AsNoTracking().SingleOrDefaultAsync(m => m.Name == judge, ct);
                    var mark = "=== ANSWER " + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) + " ===";
                    var graded = await AskAsync(judge, judgeLocal,
                        [new JsonObject { ["role"] = "user", ["content"] = BenchmarkScorers.JudgePrompt(task.Prompt, said.Text, s, mark) }], 512, 0, true, run.ByEmail, new ModelSource(SourceKind.Benchmark, run.Id, run.BenchmarkKey), ct);
                    // The judge's tokens are the run's too.
                    prompt += graded.Prompt;
                    completion += graded.Completion;
                    cost += await prices.CostAsync(judge, graded.Prompt, graded.Cached, graded.Completion, ct);
                    verdict = graded.Error is { } why ? Verdict.None($"The judge could not be asked: {why}") : BenchmarkScorers.Judged(graded.Text, s);
                    break;
            }
        }
        return new BenchmarkResult
        {
            RunId = run.Id, TaskId = task.Id, Position = position, Category = task.Category ?? "", Critical = task.Critical,
            Passed = verdict.Passed, Score = verdict.Score, Answer = Cut(said.Text, BenchmarkResult.MaxText), Why = verdict.Why is { } w ? Cut(w, 2000) : null,
            FirstTokenMs = said.FirstTokenMs, TookMs = said.TookMs, PromptTokens = prompt, CompletionTokens = completion, Cost = cost, At = clock.GetUtcNow(),
        };
    }

    private static async Task<Verdict> CodeAsync(IServiceProvider services, string answer, ScorerSpec s, CancellationToken ct)
    {
        var sandbox = services.GetRequiredService<SandboxClient>();
        if (sandbox.Unavailable() is { } why)
        {
            return Verdict.None(why);
        }
        try
        {
            var timeout = services.GetRequiredService<IOptionsMonitor<SandboxOptions>>().CurrentValue.TimeoutSeconds;
            var result = await sandbox.RunAsync(BenchmarkScorers.Program(answer, s), [], timeout, ct);
            if (result.Error is { Length: > 0 } || result.Cancelled)
            {
                return Verdict.None($"The sandbox could not run it: {result.Error ?? "cancelled"}");
            }
            if (result.TimedOut)
            {
                return Verdict.Fail("the program ran past its time");
            }
            if (result.ExitCode == 0 && result.Killed is null)
            {
                return Verdict.Pass();
            }
            var last = result.Stderr.TrimEnd().Split('\n').LastOrDefault();
            return Verdict.Fail(result.Killed ?? (string.IsNullOrWhiteSpace(last) ? $"exit {result.ExitCode}" : last));
        }
        catch (SandboxException e)
        {
            return Verdict.None(e.Message);
        }
    }

    private static string Cut(string text, int most) => text.Length <= most ? text : text[..most] + "…";

    /// <summary>The run's numbers, from the tasks kept so far.</summary>
    private static async Task TotalAsync(AppDbContext db, Guid id, int total, CancellationToken ct)
    {
        var results = await db.BenchmarkResults.AsNoTracking().Where(r => r.RunId == id)
            .Select(r => new { r.Passed, r.Score, r.Critical, r.TookMs, r.FirstTokenMs, r.PromptTokens, r.CompletionTokens, r.Cost }).ToListAsync(ct);
        var run = await db.BenchmarkRuns.SingleAsync(r => r.Id == id, ct);
        var asked = results.Where(r => r.FirstTokenMs != null).ToList();
        var writing = asked.Sum(r => Math.Max(0, r.TookMs - r.FirstTokenMs!.Value)) / 1000.0;
        run.Total = total;
        run.Scored = results.Count(r => r.Passed != null);
        run.Passed = results.Count(r => r.Passed == true);
        run.Score = run.Scored == 0 ? null : Math.Round(results.Where(r => r.Score != null).Average(r => r.Score!.Value) * 100, 2);
        run.CriticalFailed = results.Count(r => r.Critical && r.Passed == false);
        run.PromptTokens = results.Sum(r => (long)r.PromptTokens);
        run.CompletionTokens = results.Sum(r => (long)r.CompletionTokens);
        run.Cost = results.Sum(r => r.Cost);
        run.LatencyP50Ms = Percentile(asked.Select(r => r.TookMs), 0.5);
        run.LatencyP95Ms = Percentile(asked.Select(r => r.TookMs), 0.95);
        run.FirstTokenP95Ms = Percentile(asked.Select(r => r.FirstTokenMs!.Value), 0.95);
        run.TokensPerSecond = writing > 0 ? Math.Round(asked.Sum(r => r.CompletionTokens) / writing, 1) : null;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>The value that this share of the values are at or below (nearest rank); null with none.</summary>
    public static int? Percentile(IEnumerable<int> values, double share)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(share * sorted.Count) - 1, 0, sorted.Count - 1)];
    }

    private async Task EndAsync(Guid id, string status, string? error)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var cut = error is { Length: > 2000 } ? error[..2000] : error;
        // A run an admin stopped stays stopped.
        await db.BenchmarkRuns.Where(r => r.Id == id && (r.Status == BenchmarkRun.Running || r.Status == BenchmarkRun.Stopped))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, r => r.Status == BenchmarkRun.Stopped ? BenchmarkRun.Stopped : status)
                .SetProperty(r => r.Error, cut).SetProperty(r => r.FinishedAt, now).SetProperty(r => r.BeatAt, (DateTimeOffset?)null));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Benchmark run {Run} failed")]
    private static partial void LogFailed(ILogger logger, Guid run, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The benchmark queue could not be read")]
    private static partial void LogLoopFailed(ILogger logger, Exception ex);
}
