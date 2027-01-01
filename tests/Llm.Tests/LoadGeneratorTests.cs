// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Gateway;
using Llm.Api.Load;

namespace Llm.Tests;

/// <summary>A wait that fails rather than hangs.</summary>
internal static class Soon
{
    public static Task S(this Task task) => task.WaitAsync(TimeSpan.FromSeconds(60));
}

/// <summary>The load generator against an OpenAI-style server on a real socket, its time a clock the test moves.</summary>
public sealed class LoadGeneratorTests
{
    private static readonly TimeSpan Thinking = TimeSpan.FromSeconds(1000);
    private static readonly TimeSpan StepTime = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Watching = TimeSpan.FromSeconds(1);

    private static LoadParams Ramp(int start, int step, int max) => new()
    {
        StartUsers = start, StepUsers = step, MaxUsers = max, StepSeconds = 10, ThinkSeconds = Thinking.TotalSeconds, RequestTimeoutSeconds = 60, PromptTokens = 8, MaxTokens = 16,
    };

    private KeptLines Lines { get; } = new();

    private (LoadGenerator Generator, StepClock Clock) Make(FakeOpenAi server, int users)
    {
        var clock = new StepClock();
        return (new LoadGenerator(new HttpLoadTarget(server.Url, "m", "sk-test", verifyTls: true, users, "m",
            Lines, new GatewayCaller("admin@example.test", new ModelSource(SourceKind.LoadTest, "run-1"), "app", "benchmark"), clock), null, clock), clock);
    }

    [Fact]
    public async Task Each_step_holds_its_users_at_once_and_its_numbers_follow_the_clock()
    {
        await using var server = await FakeOpenAi.StartAsync();
        var (generator, clock) = Make(server, 8);
        var steps = new List<StepResult>();
        var ended = new[] { new TaskCompletionSource(), new TaskCompletionSource() };
        var run = generator.RunAsync(Ramp(4, 4, 8), s => { steps.Add(s); ended[steps.Count - 1].SetResult(); return Task.CompletedTask; }, CancellationToken.None);

        // Step one: four users ask at once, the answers come after half a second.
        await server.HeldAsync(4).S();
        Assert.Equal(4, server.InFlight);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        server.Release();
        await clock.TimersAsync(Thinking, 4).S();
        // The step's own time (10 s) is a timer too: made before time moves past it.
        await clock.TimersAsync(StepTime, 1).S();
        clock.Advance(TimeSpan.FromSeconds(10));
        await ended[0].Task.S();

        // Step two: eight, held at once, answered after 700 ms.
        await server.HeldAsync(8).S();
        clock.Advance(TimeSpan.FromMilliseconds(700));
        server.Release();
        await clock.TimersAsync(Thinking, 12).S();
        await clock.TimersAsync(StepTime, 2).S();
        clock.Advance(TimeSpan.FromSeconds(10));
        await run.S();

        Assert.Equal([4, 8], steps.Select(s => s.Users));
        Assert.Equal(8, server.Peak);
        Assert.Equal([4, 8], steps.Select(s => s.Requests));
        Assert.All(steps, s => Assert.Equal(0, s.Errors));
        Assert.Equal([4, 8], steps.Select(s => s.PeakInFlight));
        Assert.Equal(500, steps[0].LatencyP50Ms);
        Assert.Equal(500, steps[0].FirstTokenP99Ms);
        Assert.Equal(700, steps[1].LatencyP95Ms);
        Assert.Equal([20L, 40L], steps.Select(s => s.OutputTokens));
        Assert.InRange(steps[0].TokensPerSecond, 20 / steps[0].Seconds - 0.1, 20 / steps[0].Seconds + 0.1);
        // Every word came with the first here (the server held the whole answer): there is no writing time to take a speed from.
        Assert.Null(steps[0].TokensPerSecondPerUser);
        Assert.Null(steps[0].GpuBusyPercent);
        // Each question past the gateway has its line in the ledger, the run's, with the engine's count of its tokens.
        Assert.Equal(12, Lines.All.Count);
        Assert.All(Lines.All, l => Assert.Equal((SourceKind.LoadTest, "run-1", "chat", "done"), (l.Caller.Source.Kind, l.Caller.Source.Ref, l.Use.Call, l.Use.Status)));
        Assert.Equal(60, Lines.All.Sum(l => l.Use.CompletionTokens));
    }

    [Fact]
    public async Task A_step_ends_early_and_the_ramp_with_it_when_too_many_answers_fail_and_the_error_kinds_are_kept_without_what_the_server_said()
    {
        await using var server = await FakeOpenAi.StartAsync();
        server.Status = 429;
        server.Holding = false;
        var (generator, clock) = Make(server, 60);
        var steps = new List<StepResult>();
        var run = generator.RunAsync(Ramp(25, 5, 60), s => { steps.Add(s); return Task.CompletedTask; }, CancellationToken.None);
        // Every user asks once, is refused, and thinks.
        await clock.TimersAsync(Thinking, 25).S();
        // The watch looks each second: its timer exists before time moves.
        await clock.TimersAsync(Watching, 1).S();
        clock.Advance(TimeSpan.FromSeconds(2));
        await run.S();

        var step = Assert.Single(steps);
        Assert.True(step.StoppedEarly);
        Assert.Equal(25, step.Errors);
        Assert.Equal(25, step.Requests);
        Assert.Equal(new Dictionary<string, int> { ["http_429"] = 25 }, step.ErrorKinds);
        Assert.Null(step.LatencyP50Ms);
        Assert.DoesNotContain("secret", System.Text.Json.JsonSerializer.Serialize(step), StringComparison.Ordinal);
        // The ledger says it failed and how, never what the server said.
        Assert.Equal(25, Lines.All.Count);
        Assert.All(Lines.All, l => Assert.Equal(("failed", 429, "http_429"), (l.Use.Status, l.Use.HttpStatus, l.Use.Failure)));
        // The ramp stopped there: no second step asked anything.
        Assert.Equal(25, server.Started);
    }

    [Fact]
    public async Task A_request_past_its_time_limit_is_a_timeout_error_and_a_stopped_run_cuts_what_is_on_its_way()
    {
        await using var server = await FakeOpenAi.StartAsync();
        var (generator, clock) = Make(server, 3);
        var steps = new List<StepResult>();
        var run = generator.RunAsync(Ramp(3, 1, 3), s => { steps.Add(s); return Task.CompletedTask; }, CancellationToken.None);
        await server.HeldAsync(3).S();
        await clock.TimersAsync(StepTime, 1).S();
        // The step ends at 10 s; the answers on their way have 60 s each, and the server holds them.
        clock.Advance(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromSeconds(60));
        await run.S();
        var step = Assert.Single(steps);
        Assert.Equal(3, step.Errors);
        Assert.Equal(3, step.ErrorKinds["timeout"]);

        using var stop = new CancellationTokenSource();
        var (generator2, _) = Make(server, 3);
        var stopped = generator2.RunAsync(Ramp(3, 1, 3), _ => Task.CompletedTask, stop.Token);
        await server.HeldAsync(3).S();
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stopped.S());
        // What was on its way is hung up on at once: the server holds none.
        await server.DrainedAsync().S();
        server.Holding = false;
        server.Release();
    }

    [Fact]
    public async Task An_answer_that_is_not_streamed_has_its_tokens_from_its_usage_and_no_first_token()
    {
        await using var server = await FakeOpenAi.StartAsync();
        var (generator, clock) = Make(server, 2);
        var steps = new List<StepResult>();
        var p = Ramp(2, 1, 2) with { Stream = false };
        var run = generator.RunAsync(p, s => { steps.Add(s); return Task.CompletedTask; }, CancellationToken.None);
        await server.HeldAsync(2).S();
        server.Release();
        await clock.TimersAsync(Thinking, 2).S();
        await clock.TimersAsync(StepTime, 1).S();
        clock.Advance(TimeSpan.FromSeconds(10));
        await run.S();
        Assert.Equal(10, steps[0].OutputTokens);
        Assert.Equal(2, steps[0].Ok);
    }

    [Fact]
    public async Task One_thousand_and_twenty_four_users_are_held_at_once_over_real_connections()
    {
        // The test process holds both ends: about two thousand descriptors, past a small default limit.
        var limits = FileLimits.Read();
        var needed = (2 * 1024) + 512;
        Assert.True(limits.Soft is null || limits.Soft >= needed, $"This test needs {needed} open files; the limit is {limits.Soft}.");
        await using var server = await FakeOpenAi.StartAsync();
        var (generator, clock) = Make(server, 1024);
        var steps = new List<StepResult>();
        var ended = new TaskCompletionSource();
        var p = Ramp(1024, 1, 1024) with { StepSeconds = 10 };
        var run = generator.RunAsync(p, s => { steps.Add(s); ended.SetResult(); return Task.CompletedTask; }, CancellationToken.None);
        await server.HeldAsync(1024).S();
        clock.Advance(TimeSpan.FromSeconds(1));
        server.Release();
        await clock.TimersAsync(Thinking, 1024).S();
        await clock.TimersAsync(StepTime, 1).S();
        clock.Advance(TimeSpan.FromSeconds(10));
        await run.S();
        var step = Assert.Single(steps);
        Assert.Equal(1024, server.Peak);
        Assert.Equal(1024, step.PeakInFlight);
        Assert.Equal(1024, step.Ok);
        Assert.Equal(0, step.Errors);
        Assert.Equal(1000, step.LatencyP99Ms);
    }
}

/// <summary>What the limits, the estimate and the knee say, with no server.</summary>
public sealed class LoadArithmeticTests
{
    private static StepResult Step(int users, double p95, int ok = 100, int errors = 0) => new() { Users = users, LatencyP95Ms = p95, LatencyP50Ms = p95 / 2, Requests = ok + errors, Ok = ok, Errors = errors };

    [Fact]
    public void The_knee_is_the_most_users_whose_steps_all_stay_within_the_limits()
    {
        StepResult[] steps = [Step(4, 800), Step(8, 1500), Step(16, 4000), Step(32, 12_000), Step(64, 900)];
        Assert.Equal(16, Knee.Of(steps, 5000, 1, 95));
        // A later step that is fine again does not count past one that was not; a limit that holds them all moves the knee to the last.
        Assert.Equal(16, Knee.Of(steps, 10_000, 1, 95));
        Assert.Equal(64, Knee.Of(steps, 15_000, 1, 95));
        Assert.Equal(8, Knee.Of(steps, 2000, 1, 95));
        Assert.Null(Knee.Of(steps, 100, 1, 95));
        // Errors count as much as latency; a step with no good answer is past the limits.
        Assert.Equal(8, Knee.Of([Step(4, 100), Step(8, 100), Step(16, 100, ok: 90, errors: 10)], 5000, 5, 95));
        Assert.Null(Knee.Of([Step(4, 100, ok: 0, errors: 5)], 5000, 100, 95));
        Assert.Equal(8, Knee.Of(steps, 1000, 1, 50));
    }

    [Fact]
    public void Percentiles_are_the_nearest_rank()
    {
        double[] v = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100];
        Assert.Equal(50, Knee.Percentile(v, 0.5));
        Assert.Equal(100, Knee.Percentile(v, 0.95));
        Assert.Equal(10, Knee.Percentile(v, 0.01));
        Assert.Null(Knee.Percentile([], 0.5));
    }

    [Fact]
    public void The_ramp_is_start_then_step_more_up_to_the_most_and_what_cannot_run_is_said()
    {
        Assert.Equal([1, 5, 9, 10], new LoadParams { StartUsers = 1, StepUsers = 4, MaxUsers = 10 }.Steps());
        Assert.Equal([1, 5, 9], new LoadParams { StartUsers = 1, StepUsers = 4, MaxUsers = 9 }.Steps());
        // The default ramp, and one up to 1024 by 16s from 1009 on, reach the most.
        Assert.Equal(32, new LoadParams().Steps()[^1]);
        Assert.Equal(1024, new LoadParams { StartUsers = 1, StepUsers = 16, MaxUsers = 1024 }.Steps()[^1]);
        Assert.Null(new LoadParams { StartUsers = 16, StepUsers = 16, MaxUsers = 1024 }.Problem());
        Assert.Contains("1024", new LoadParams { MaxUsers = 2000 }.Problem(), StringComparison.Ordinal);
        Assert.Contains("steps", new LoadParams { StartUsers = 1, StepUsers = 1, MaxUsers = 200 }.Problem(), StringComparison.Ordinal);
        Assert.NotNull(new LoadParams { StepSeconds = 0 }.Problem());
        Assert.NotNull(new LoadParams { PromptSet = "poems" }.Problem());
        Assert.NotNull(new LoadParams { KneePercentile = 90 }.Problem());
        Assert.NotNull(new LoadParams { StopErrorPercent = 0 }.Problem());
    }

    [Fact]
    public void A_big_test_needs_a_confirm_and_a_small_one_does_not()
    {
        var plenty = new FileLimits(1_000_000, 1_000_000, 100);
        var small = LoadEstimate.Of(new LoadParams { StartUsers = 1, StepUsers = 1, MaxUsers = 4, StepSeconds = 10 }, plenty);
        Assert.False(small.NeedsConfirm);
        Assert.Equal(40, small.Seconds);
        var big = LoadEstimate.Of(new LoadParams { StartUsers = 64, StepUsers = 64, MaxUsers = 1024 }, plenty);
        Assert.True(big.NeedsConfirm);
        Assert.Equal(1024, big.PeakUsers);
        Assert.Contains(big.Reasons, r => r.Contains("1024 users", StringComparison.Ordinal));
        Assert.Contains(LoadEstimate.Of(new LoadParams { StartUsers = 1, StepUsers = 1, MaxUsers = 8, StepSeconds = 200 }, plenty).Reasons, r => r.Contains("minutes", StringComparison.Ordinal));
    }

    [Fact]
    public void The_open_files_limit_is_checked_up_front_and_said_in_words()
    {
        var tight = LoadEstimate.Of(new LoadParams { StartUsers = 512, StepUsers = 512, MaxUsers = 1024 }, new FileLimits(1024, 1024, 60));
        Assert.Single(tight.Problems);
        Assert.Contains("nofile", tight.Problems[0], StringComparison.Ordinal);
        Assert.Equal(1024 + 60 + FileLimits.Headroom, tight.FilesNeeded);
        Assert.Empty(LoadEstimate.Of(new LoadParams { StartUsers = 16, StepUsers = 16, MaxUsers = 64 }, new FileLimits(1024, 1024, 60)).Problems);
        // Not known (not Linux): not refused.
        Assert.Empty(LoadEstimate.Of(new LoadParams { StartUsers = 512, StepUsers = 512, MaxUsers = 1024 }, new FileLimits(null, null, null)).Problems);
    }

    [Fact]
    public void The_limits_are_read_from_the_process_files()
    {
        var dir = Directory.CreateTempSubdirectory("limits");
        try
        {
            var limits = Path.Combine(dir.FullName, "limits");
            File.WriteAllText(limits, "Limit                     Soft Limit           Hard Limit           Units     \nMax open files            1024                 524288               files     \n");
            Directory.CreateDirectory(Path.Combine(dir.FullName, "fd"));
            File.WriteAllText(Path.Combine(dir.FullName, "fd", "0"), "");
            File.WriteAllText(Path.Combine(dir.FullName, "fd", "1"), "");
            var read = FileLimits.Read(limits, Path.Combine(dir.FullName, "fd"));
            Assert.Equal(new FileLimits(1024, 524288, 2), read);
            File.WriteAllText(limits, "Max open files            unlimited            unlimited            files     \n");
            Assert.Equal(long.MaxValue, FileLimits.Read(limits, Path.Combine(dir.FullName, "fd")).Soft);
        }
        finally
        {
            dir.Delete(true);
        }
        Assert.Null(FileLimits.Read("/nonexistent/limits", "/nonexistent/fd").Soft);
    }

    [Fact]
    public void Every_prompt_is_its_own_and_about_as_long_as_asked()
    {
        var prompts = Enumerable.Range(0, 50).Select(i => LoadPrompts.Make("questions", i, 64)).ToList();
        Assert.Equal(50, prompts.Distinct().Count());
        Assert.All(prompts, p => Assert.InRange(p.Length, 200, 400));
        Assert.InRange(LoadPrompts.Make("stories", 1, 4000).Length, 15_000, 16_500);
        Assert.Contains("Python", LoadPrompts.Make("code", 0, 8), StringComparison.Ordinal);
    }
}
