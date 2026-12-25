// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api.Load;

/// <summary>One question to a model.</summary>
public sealed record LoadCall(string Prompt, int MaxTokens, bool Stream);

/// <summary>An answer: its tokens, and what went wrong (a kind, never a message: nothing a server said is kept).</summary>
public sealed record LoadReply(int OutputTokens, string? ErrorKind = null);

/// <summary>Where a load test's questions go: the gateway, or an engine straight.</summary>
public interface ILoadTarget
{
    /// <summary>Asks, calling <paramref name="firstToken"/> when the first word arrives. A cancelled call throws; any other failure is a reply with its kind.</summary>
    Task<LoadReply> SendAsync(LoadCall request, Action firstToken, CancellationToken ct);
}

/// <summary>What the GPUs and the engine's queue say now.</summary>
public interface ILoadProbe
{
    Task<ProbeSample> SampleAsync(CancellationToken ct);
}

/// <summary>
/// The load generator: each step holds its users, every one asking, waiting its think time and asking again, async on a
/// shared pool of connections (a user is a task, not a thread). Time (a step's length, the think time, a request's limit,
/// every latency) is the clock's. A step ends when its time is up (the answers still on their way are waited for, each
/// within its own limit), or earlier when too many of its answers are errors: then the ramp ends too.
/// </summary>
public sealed class LoadGenerator(ILoadTarget target, ILoadProbe? probe, TimeProvider clock)
{
    /// <summary>The errors are weighed once a step has this many answers.</summary>
    public const int MinSample = 20;

    private static readonly TimeSpan Look = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Sample = TimeSpan.FromSeconds(2);

    /// <summary>Runs the ramp; each step is handed over as it ends. A cancelled run throws, the step it was in is not kept.</summary>
    public async Task<List<StepResult>> RunAsync(LoadParams p, Func<StepResult, Task> ended, CancellationToken ct)
    {
        var results = new List<StepResult>();
        foreach (var users in p.Steps())
        {
            ct.ThrowIfCancellationRequested();
            var step = await StepAsync(p, users, ct);
            results.Add(step);
            await ended(step);
            if (step.StoppedEarly)
            {
                break;
            }
        }
        return results;
    }

    private readonly record struct Done(double LatencyMs, double? FirstTokenMs, int Tokens, string? Error);

    private async Task<StepResult> StepAsync(LoadParams p, int users, CancellationToken ct)
    {
        var started = clock.GetTimestamp();
        // Closed when the step's time is up or too many answers failed: no new question is asked.
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Cancelled to cut the answers still on their way (the run stopped, or the step failed).
        using var cut = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var done = new List<Done>();
        var gate = new object();
        var inFlight = 0;
        var peak = 0;
        var number = 0;
        var early = false;
        var errors = 0;
        var readings = new List<ProbeSample>();

        async Task User()
        {
            while (!closed.IsCancellationRequested)
            {
                int mine;
                lock (gate)
                {
                    mine = number++;
                    inFlight++;
                    peak = Math.Max(peak, inFlight);
                }
                var call = new LoadCall(LoadPrompts.Make(p.PromptSet, mine, p.PromptTokens), p.MaxTokens, p.Stream);
                var t0 = clock.GetTimestamp();
                long? first = null;
                string? error = null;
                var tokens = 0;
                var counted = true;
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(p.RequestTimeoutSeconds), clock);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cut.Token, limit.Token);
                try
                {
                    var reply = await target.SendAsync(call, () => first ??= clock.GetTimestamp(), linked.Token);
                    (tokens, error) = (reply.OutputTokens, reply.ErrorKind);
                }
                catch (OperationCanceledException)
                {
                    // The request's own limit is an error; a cut one (the run stopped, the step failed) is not an answer.
                    counted = limit.IsCancellationRequested && !cut.IsCancellationRequested;
                    error = "timeout";
                }
                var took = clock.GetElapsedTime(t0);
                lock (gate)
                {
                    inFlight--;
                    if (counted)
                    {
                        done.Add(new Done(took.TotalMilliseconds, first is { } f ? clock.GetElapsedTime(t0, f).TotalMilliseconds : null, tokens, error));
                        if (error is not null)
                        {
                            errors++;
                        }
                    }
                }
                if (!counted)
                {
                    return;
                }
                if (p.ThinkSeconds > 0)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(p.ThinkSeconds), clock, closed.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }

        async Task Watch()
        {
            try
            {
                using var every = new PeriodicTimer(Look, clock);
                var lastSample = started;
                while (await every.WaitForNextTickAsync(closed.Token))
                {
                    bool over;
                    lock (gate)
                    {
                        over = done.Count >= MinSample && 100.0 * errors / done.Count > p.StopErrorPercent;
                    }
                    if (over)
                    {
                        early = true;
                        await closed.CancelAsync();
                        await cut.CancelAsync();
                        return;
                    }
                    if (probe is not null && clock.GetElapsedTime(lastSample) >= Sample)
                    {
                        lastSample = clock.GetTimestamp();
                        await ReadAsync();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The step's time is up.
            }
        }

        async Task ReadAsync()
        {
            try
            {
                var reading = await probe!.SampleAsync(ct);
                lock (gate)
                {
                    readings.Add(reading);
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException)
            {
                // The monitoring is not there: the step has no GPU numbers.
            }
        }

        var tasks = new List<Task>(users + 2);
        for (var i = 0; i < users; i++)
        {
            tasks.Add(Task.Run(User, CancellationToken.None));
        }
        var watching = Task.Run(Watch, CancellationToken.None);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(p.StepSeconds), clock, closed.Token);
        }
        catch (OperationCanceledException)
        {
            // The run stopped, or too many answers failed (the watch closed the step).
        }
        await closed.CancelAsync();
        await Task.WhenAll(tasks);
        await watching;
        ct.ThrowIfCancellationRequested();
        if (probe is not null)
        {
            await ReadAsync();
        }
        lock (gate)
        {
            return Summary(users, clock.GetElapsedTime(started).TotalSeconds, done, peak, readings, early);
        }
    }

    private static StepResult Summary(int users, double seconds, List<Done> done, int peak, List<ProbeSample> readings, bool early)
    {
        var ok = done.Where(d => d.Error is null).ToList();
        var kinds = done.Where(d => d.Error is not null).GroupBy(d => d.Error!).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        List<double> Sorted(IEnumerable<double> values) => [.. values.Order()];
        var latency = Sorted(ok.Select(d => d.LatencyMs));
        var first = Sorted(ok.Where(d => d.FirstTokenMs is not null).Select(d => d.FirstTokenMs!.Value));
        var tokens = ok.Sum(d => (long)d.Tokens);
        // One answer's speed: its tokens over the time after its first word (the whole time when it was not streamed).
        var speeds = ok.Where(d => d.Tokens > 1 && d.LatencyMs - (d.FirstTokenMs ?? 0) > 0).Select(d => (d.Tokens - (d.FirstTokenMs is null ? 0 : 1)) * 1000.0 / (d.LatencyMs - (d.FirstTokenMs ?? 0))).ToList();
        double? Of(Func<ProbeSample, double?> pick, Func<IEnumerable<double>, double> how) => readings.Select(pick).Where(v => v is not null).Select(v => v!.Value).ToList() is { Count: > 0 } v ? Math.Round(how(v), 1) : null;
        return new StepResult
        {
            Users = users, Seconds = Math.Round(seconds, 2), Requests = done.Count, Ok = ok.Count, Errors = done.Count - ok.Count, ErrorKinds = kinds,
            FirstTokenP50Ms = Round(Knee.Percentile(first, 0.5)), FirstTokenP95Ms = Round(Knee.Percentile(first, 0.95)), FirstTokenP99Ms = Round(Knee.Percentile(first, 0.99)),
            LatencyP50Ms = Round(Knee.Percentile(latency, 0.5)), LatencyP95Ms = Round(Knee.Percentile(latency, 0.95)), LatencyP99Ms = Round(Knee.Percentile(latency, 0.99)),
            OutputTokens = tokens, TokensPerSecond = seconds > 0 ? Math.Round(tokens / seconds, 1) : 0,
            TokensPerSecondPerUser = speeds.Count > 0 ? Math.Round(speeds.Average(), 1) : null, PeakInFlight = peak,
            GpuBusyPercent = Of(r => r.GpuBusyPercent, v => v.Average()), VramMiB = Of(r => r.VramMiB, v => v.Max()), PowerWatts = Of(r => r.PowerWatts, v => v.Average()),
            QueueDepth = readings.Where(r => r.QueueDepth is not null).Select(r => r.QueueDepth!.Value).DefaultIfEmpty(-1).Max() is var q && q >= 0 ? q : null,
            StoppedEarly = early,
        };
    }

    private static double? Round(double? v) => v is { } x ? Math.Round(x, 1) : null;
}
