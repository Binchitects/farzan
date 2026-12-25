// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Llm.Tests;

/// <summary>
/// An OpenAI-style server on a real socket (Kestrel, a free loopback port), for the load generator's pool and file descriptors to
/// be proved against. It holds each answer at a gate until a test lets them go, and counts the answers it holds at once.
/// </summary>
public sealed class FakeOpenAi : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly object _lock = new();
    private TaskCompletionSource _gate = New();
    private readonly List<(int Count, TaskCompletionSource Reached)> _waiters = [];
    private readonly List<TaskCompletionSource> _drained = [];
    private int _inFlight;

    private FakeOpenAi(WebApplication app, string url)
    {
        (_app, Url) = (app, url);
    }

    /// <summary>The server's address, ending in /v1.</summary>
    public string Url { get; }

    /// <summary>The most answers held at once so far.</summary>
    public int Peak { get; private set; }

    /// <summary>Questions that arrived.</summary>
    public int Started { get; private set; }

    /// <summary>The status every answer gets (200: an answer).</summary>
    public int Status { get; set; } = 200;

    /// <summary>When false the answers are not held: they come at once.</summary>
    public bool Holding { get; set; } = true;

    /// <summary>The tokens each answer says it has.</summary>
    public int Tokens { get; set; } = 5;

    private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task<FakeOpenAi> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, 0, o => o.Protocols = HttpProtocols.Http1); k.Limits.MaxConcurrentConnections = null; k.Limits.MaxConcurrentUpgradedConnections = null; });
        builder.Logging.ClearProviders();
        var app = builder.Build();
        FakeOpenAi? self = null;
        app.MapPost("/v1/chat/completions", (HttpContext c) => self!.AnswerAsync(c));
        await app.StartAsync();
        var address = app.Urls.First(u => u.StartsWith("http://", StringComparison.Ordinal));
        self = new FakeOpenAi(app, address.TrimEnd('/') + "/v1");
        return self;
    }

    /// <summary>Completes when this many answers are held at once (or have been, now).</summary>
    public Task HeldAsync(int count)
    {
        lock (_lock)
        {
            if (_inFlight >= count)
            {
                return Task.CompletedTask;
            }
            var w = (Count: count, Reached: New());
            _waiters.Add(w);
            return w.Reached.Task;
        }
    }

    /// <summary>Completes when no answer is held (all that were on their way ended or were hung up on).</summary>
    public Task DrainedAsync()
    {
        lock (_lock)
        {
            if (_inFlight == 0)
            {
                return Task.CompletedTask;
            }
            var drained = New();
            _drained.Add(drained);
            return drained.Task;
        }
    }

    /// <summary>Lets the answers held go; the next ones are held again.</summary>
    public void Release()
    {
        TaskCompletionSource old;
        lock (_lock)
        {
            old = _gate;
            _gate = New();
        }
        old.SetResult();
    }

    /// <summary>Answers held now.</summary>
    public int InFlight
    {
        get
        {
            lock (_lock)
            {
                return _inFlight;
            }
        }
    }

    private async Task AnswerAsync(HttpContext c)
    {
        Task gate;
        lock (_lock)
        {
            Started++;
            _inFlight++;
            Peak = Math.Max(Peak, _inFlight);
            foreach (var w in _waiters.Where(w => _inFlight >= w.Count).ToList())
            {
                w.Reached.TrySetResult();
                _waiters.Remove(w);
            }
            gate = Holding ? _gate.Task : Task.CompletedTask;
        }
        try
        {
            using var body = new StreamReader(c.Request.Body);
            var asked = await body.ReadToEndAsync(c.RequestAborted);
            var stream = asked.Contains("\"stream\":true", StringComparison.Ordinal);
            await gate.WaitAsync(c.RequestAborted);
            if (Status != 200)
            {
                c.Response.StatusCode = Status;
                await c.Response.WriteAsync("""{"error":"secret-key-sk-123 must never be kept"}""", c.RequestAborted);
                return;
            }
            if (!stream)
            {
                c.Response.ContentType = "application/json";
                await c.Response.WriteAsync("{\"choices\":[{\"message\":{\"content\":\"ok\"}}],\"usage\":{\"completion_tokens\":" + Tokens + "}}", c.RequestAborted);
                return;
            }
            c.Response.ContentType = "text/event-stream";
            var sse = new StringBuilder();
            for (var i = 0; i < 3; i++)
            {
                sse.Append("data: {\"choices\":[{\"delta\":{\"content\":\"word \"}}]}\n\n");
            }
            sse.Append("data: {\"choices\":[],\"usage\":{\"completion_tokens\":").Append(Tokens).Append("}}\n\ndata: [DONE]\n\n");
            await c.Response.WriteAsync(sse.ToString(), c.RequestAborted);
        }
        finally
        {
            lock (_lock)
            {
                _inFlight--;
                if (_inFlight == 0)
                {
                    foreach (var w in _drained)
                    {
                        w.TrySetResult();
                    }
                    _drained.Clear();
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Holding = false;
        Release();
        await _app.StopAsync(TimeSpan.FromSeconds(5));
        await _app.DisposeAsync();
    }
}

/// <summary>
/// A clock a test moves: its timers fire as time is advanced, in order, and a test can wait until timers of a length exist (users
/// that are thinking), so nothing waits on real time.
/// </summary>
public sealed class StepClock : TimeProvider
{
    private readonly object _lock = new();
    private long _now;
    private readonly List<Timer> _timers = [];
    private readonly List<(TimeSpan Due, int Count, TaskCompletionSource Reached)> _waiters = [];
    private readonly Dictionary<TimeSpan, int> _made = [];

    public override long GetTimestamp()
    {
        lock (_lock)
        {
            return _now;
        }
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero) + TimeSpan.FromTicks(GetTimestamp());

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var t = new Timer(this, callback, state);
        lock (_lock)
        {
            t.Set(dueTime, period, _now);
            _timers.Add(t);
            _made[dueTime] = _made.GetValueOrDefault(dueTime) + 1;
            foreach (var w in _waiters.Where(w => _made.GetValueOrDefault(w.Due) >= w.Count).ToList())
            {
                w.Reached.TrySetResult();
                _waiters.Remove(w);
            }
        }
        return t;
    }

    /// <summary>Completes when this many timers of this length have been made (in all, since the clock began).</summary>
    public Task TimersAsync(TimeSpan due, int count)
    {
        lock (_lock)
        {
            if (_made.GetValueOrDefault(due) >= count)
            {
                return Task.CompletedTask;
            }
            var w = (Due: due, Count: count, Reached: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            _waiters.Add(w);
            return w.Reached.Task;
        }
    }

    /// <summary>Moves time on; every timer that falls due fires, in order of when.</summary>
    public void Advance(TimeSpan by)
    {
        var target = GetTimestamp() + by.Ticks;
        while (true)
        {
            Timer? next;
            lock (_lock)
            {
                next = _timers.Where(t => t.Due is { } d && d <= target).MinBy(t => t.Due);
                if (next is null)
                {
                    _now = target;
                    return;
                }
                _now = Math.Max(_now, next.Due!.Value);
            }
            next.Fire(_now);
        }
    }

    private sealed class Timer(StepClock clock, TimerCallback callback, object? state) : ITimer
    {
        private long _period;

        public long? Due { get; private set; }

        public void Set(TimeSpan due, TimeSpan period, long now)
        {
            Due = due == Timeout.InfiniteTimeSpan ? null : now + due.Ticks;
            _period = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
        }

        public void Fire(long now)
        {
            lock (clock._lock)
            {
                Due = _period > 0 ? now + _period : null;
                if (Due is null)
                {
                    clock._timers.Remove(this);
                }
            }
            callback(state);
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._lock)
            {
                Set(dueTime, period, clock._now);
                if (!clock._timers.Contains(this))
                {
                    clock._timers.Add(this);
                }
            }
            return true;
        }

        public void Dispose()
        {
            lock (clock._lock)
            {
                clock._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
