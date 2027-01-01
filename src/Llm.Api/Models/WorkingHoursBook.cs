// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using Llm.Api.Operations;
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Models;

/// <summary>A model outside its working hours: why in words (its hours, and when it opens), and when to ask again (null: no opening is set).</summary>
public sealed record ClosedModel(string Model, string Schedule, string Message, DateTimeOffset? OpensAt, TimeSpan? RetryAfter)
{
    /// <summary>The refusal's type in every API (docs/design/working-hours.md).</summary>
    public const string Type = "model_out_of_hours";

    /// <summary>When it opens, ISO 8601 in UTC.</summary>
    public const string OpensHeader = "x-arena-opens-at";

    /// <summary>OpenAI's and Anthropic's clients read it: false, they do not ask again at once.</summary>
    public const string RetryHeader = "x-should-retry";

    public int? RetrySeconds => RetryAfter is { } wait ? Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)) : null;

    public IReadOnlyDictionary<string, string> Headers
    {
        get
        {
            var headers = new Dictionary<string, string>(StringComparer.Ordinal) { [RetryHeader] = "false" };
            if (OpensAt is { } at)
            {
                headers[OpensHeader] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            }
            return headers;
        }
    }
}

/// <summary>An engine was asked to load or wake a model outside its working hours.</summary>
public sealed class ModelClosedException(ClosedModel closed) : EngineException(closed.Message)
{
    public ClosedModel Closed => closed;
}

/// <summary>A schedule that is in force for a model, at a moment.</summary>
public sealed record ModelOpening(ModelSchedule Schedule, TimeZoneInfo Zone, OpenState Now);

/// <summary>
/// Whether each model is inside its working hours now (<see cref="ModelSchedule"/>): what every request and every load asks
/// first. Worked out from the clock at each ask, so nothing slips through between two rounds of the watcher. The schedules are
/// read from the database at the first ask, at every change (on every replica) and at each round of the watcher.
/// </summary>
public sealed partial class WorkingHoursBook : IDisposable
{
    private const string ChangedTopic = "working-hours:changed";

    private sealed class Entry(ModelSchedule schedule, TimeZoneInfo zone)
    {
        private volatile Seen? _seen;

        private sealed record Seen(OpenState State, DateTimeOffset From, DateTimeOffset Until);

        public ModelSchedule Schedule => schedule;
        public TimeZoneInfo Zone => zone;

        public OpenState At(DateTimeOffset now)
        {
            if (_seen is { } seen && now >= seen.From && now < seen.Until)
            {
                return seen.State;
            }
            var state = WorkingHours.At(schedule, zone, now);
            var next = state.State switch
            {
                OpenState.OpenNow => state.ClosesAt,
                OpenState.Closed => state.OpensAt?.AddMinutes(-schedule.PrewarmMinutes),
                _ => state.OpensAt,
            };
            _seen = new Seen(state, now, next is { } n && n < now.AddDays(1) ? n : now.AddDays(1));
            return state;
        }
    }

    private sealed record Rules(IReadOnlyList<ModelSchedule> Schedules, IReadOnlyDictionary<string, Entry> Own, IReadOnlyDictionary<string, Entry> Group, Entry? All);

    private readonly IServiceScopeFactory scopes;
    private readonly TimeProvider clock;
    private readonly IOptionsMonitor<ModelHoursOptions> options;
    private readonly Replicas replicas;
    private readonly ILogger<WorkingHoursBook> logger;
    private readonly IDisposable? _zoneChanges;
    private readonly Lock _first = new();
    private volatile Rules? _rules;

    public WorkingHoursBook(IServiceScopeFactory scopes, TimeProvider clock, IOptionsMonitor<ModelHoursOptions> options, Replicas replicas, ILogger<WorkingHoursBook> logger)
    {
        (this.scopes, this.clock, this.options, this.replicas, this.logger) = (scopes, clock, options, replicas, logger);
        // The setting's zone changed: the schedules that follow it, by the new one from now on.
        _zoneChanges = options.OnChange(_ =>
        {
            if (_rules is { } rules)
            {
                _rules = Compile(rules.Schedules);
            }
        });
        replicas.On(ChangedTopic, _ =>
        {
            Task.Run(async () =>
            {
                try
                {
                    await RefreshAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    // The watcher's next round reads them again.
                    LogNotRead(logger, ex.Message);
                }
            });
            return true;
        });
    }

    public void Dispose() => _zoneChanges?.Dispose();

    /// <summary>Reads the schedules again.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _rules = Compile(await db.ModelSchedules.AsNoTracking().ToListAsync(ct));
    }

    /// <summary>A schedule was added, changed or removed: in force here now, and on the other replicas as they hear of it.</summary>
    public async Task ChangedAsync(CancellationToken ct)
    {
        await RefreshAsync(ct);
        replicas.Tell(ChangedTopic);
    }

    private Rules Current
    {
        get
        {
            if (_rules is { } rules)
            {
                return rules;
            }
            // Once, before anything is answered or loaded: not reading them must never mean "open".
            lock (_first)
            {
                if (_rules is null)
                {
                    using var scope = scopes.CreateScope();
                    _rules = Compile(scope.ServiceProvider.GetRequiredService<AppDbContext>().ModelSchedules.AsNoTracking().ToList());
                }
                return _rules;
            }
        }
    }

    private Rules Compile(IReadOnlyList<ModelSchedule> schedules)
    {
        var usual = Hours.Zone(options.CurrentValue.TimeZone).Zone;
        var (own, group) = (new Dictionary<string, Entry>(StringComparer.Ordinal), new Dictionary<string, Entry>(StringComparer.Ordinal));
        Entry? all = null;
        foreach (var s in schedules.Where(s => s.Enabled).OrderBy(s => s.CreatedAt))
        {
            var entry = new Entry(s, s.TimeZone is { } zone ? Hours.Zone(zone).Zone : usual);
            if (s.Scope == ModelSchedule.All)
            {
                all ??= entry;
                continue;
            }
            foreach (var model in s.Models)
            {
                (s.Scope == ModelSchedule.OneModel ? own : group).TryAdd(model, entry);
            }
        }
        return new Rules(schedules, own, group, all);
    }

    /// <summary>Every schedule, on or off.</summary>
    public IReadOnlyList<ModelSchedule> Schedules => Current.Schedules;

    /// <summary>
    /// The schedule in force for a model now: its own, else its group's, else the one for all; null: none, it is always open.
    /// A copy of it (NAME@1) goes by its model's.
    /// </summary>
    public ModelOpening? Of(string model)
    {
        var rules = Current;
        if (rules.Own.Count == 0 && rules.Group.Count == 0 && rules.All is null)
        {
            return null;
        }
        var entry = Find(rules, model);
        if (model.LastIndexOf('@') is > 0 and var at && at < model.Length - 1 && model.AsSpan(at + 1).IndexOfAnyExceptInRange('0', '9') < 0
            && (entry is null || ReferenceEquals(entry, rules.All)))
        {
            entry = Find(rules, model[..at]);
        }
        return entry is null ? null : new ModelOpening(entry.Schedule, entry.Zone, entry.At(clock.GetUtcNow()));
    }

    private static Entry? Find(Rules rules, string model) => rules.Own.GetValueOrDefault(model) ?? rules.Group.GetValueOrDefault(model) ?? rules.All;

    /// <summary>Whether its requests are answered now.</summary>
    public bool IsOpen(string model) => Of(model) is not { Now.IsOpen: false };

    /// <summary>Whether it may be loaded now: open, or within its schedule's minutes before opening.</summary>
    public bool MayLoad(string model) => Of(model) is not { Now.State: OpenState.Closed };

    /// <summary>Why a request for <paramref name="model"/> is refused now, counted for the audit log; null: it is open.</summary>
    public ClosedModel? Refuse(string model, string what)
    {
        if (Of(model) is not { Now.IsOpen: false } opening)
        {
            return null;
        }
        Count(model, what);
        return Closed(model, opening);
    }

    /// <summary>Throws <see cref="ModelClosedException"/> when the model may not be loaded now.</summary>
    public void CheckLoad(string model)
    {
        if (Of(model) is { Now.State: OpenState.Closed } opening)
        {
            Count(model, "load");
            throw new ModelClosedException(Closed(model, opening));
        }
    }

    /// <summary>As <see cref="Refuse"/>, without counting it: for a page or a list.</summary>
    public ClosedModel? ClosedNow(string model) => Of(model) is { Now.IsOpen: false } opening ? Closed(model, opening) : null;

    private ClosedModel Closed(string model, ModelOpening o)
    {
        var opens = o.Now.OpensAt is { } at ? $"It opens {WorkingHours.Wall(at, o.Zone)}." : "No opening is set.";
        return new ClosedModel(model, o.Schedule.Name,
            $"{model} is outside its working hours ({o.Schedule.Name}: {WorkingHours.Describe(o.Schedule)}, {o.Zone.Id}). {opens}",
            o.Now.OpensAt, o.Now.OpensAt - clock.GetUtcNow());
    }

    /// <summary>
    /// Until when a closed model's answers under way may go on, it loaded meanwhile: its closing and its schedule's minutes
    /// (<see cref="ModelSchedule.FinishMinutes"/>); null: they may not.
    /// </summary>
    public DateTimeOffset? FinishBy(string model) =>
        Of(model) is { Schedule.FinishMinutes: > 0 and var minutes, Now: { State: OpenState.Closed, ClosedAt: { } at } } ? at.AddMinutes(minutes) : null;

    /// <summary>Whether what closing unloaded is loaded again as it opens.</summary>
    public bool LoadsAtOpen(string model) => Of(model)?.Schedule.LoadAtOpen ?? true;

    /// <summary>A model's hours as every API gives them; null: it has none.</summary>
    /// <param name="blockedOnly">Every copy of it is on a server the app does not run: closing it frees none of its GPUs.</param>
    public JsonObject? View(string model, bool blockedOnly) => Of(model) is not { } o ? null : new JsonObject
    {
        ["state"] = o.Now.State,
        ["schedule"] = o.Schedule.Name,
        ["time_zone"] = o.Zone.Id,
        ["windows"] = WorkingHours.Describe(o.Schedule),
        ["opens_at"] = o.Now.OpensAt?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        ["closes_at"] = o.Now.ClosesAt?.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        ["blocked_only"] = blockedOnly,
    };

    /// <summary>What was refused since it was last written to the audit log, by model, and when that was.</summary>
    private readonly ConcurrentDictionary<string, Refused> _refused = new(StringComparer.Ordinal);

    private sealed class Refused
    {
        public Dictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);
        public DateTimeOffset? Written { get; set; }
    }

    /// <summary>How often the refusals of one model are written to the audit log at most: each entry takes the chain's lock.</summary>
    public static readonly TimeSpan AuditEvery = TimeSpan.FromMinutes(10);

    private void Count(string model, string what)
    {
        var r = _refused.GetOrAdd(model, _ => new Refused());
        lock (r)
        {
            r.Counts[what] = r.Counts.GetValueOrDefault(what) + 1;
        }
    }

    /// <summary>The refusals to write to the audit log now: the first of a model at once, then at most one entry each <see cref="AuditEvery"/>.</summary>
    public IReadOnlyList<(string Model, string Detail)> TakeRefusals()
    {
        var now = clock.GetUtcNow();
        var due = new List<(string, string)>();
        foreach (var (model, r) in _refused)
        {
            lock (r)
            {
                if (r.Counts.Count == 0 || (r.Written is { } at && now - at < AuditEvery && now >= at))
                {
                    continue;
                }
                due.Add((model, string.Join(", ", r.Counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key} {c.Value.ToString(CultureInfo.InvariantCulture)}"))));
                r.Counts.Clear();
                r.Written = now;
            }
        }
        return due;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Working hours: the schedules could not be read again after a change ({Why})")]
    private static partial void LogNotRead(ILogger logger, string why);
}
