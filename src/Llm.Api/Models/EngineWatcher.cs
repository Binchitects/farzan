// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Chat;
using Llm.Api.Gateway;
using Llm.Api.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Models;

/// <summary>
/// Keeps the engine as admins chose: the models kept loaded loaded (again after
/// the engine restarts, or after a model loaded on request pushed one out), and
/// with 2 or more at once the model new chats use too (after the engine unloaded it
/// by its own choice to load another), and the model for small steps (in its place,
/// or in the one it shares, once that is free or idle a while); the presets and the gateway in step with
/// the database, and Prometheus scraping whichever models are loaded. Checks every
/// 10 seconds, every 3 while a model loads. A model that fails to load is tried
/// again after a minute, then less and less often (not every few seconds); when
/// every kept model failed, the .env model takes their place.
/// With several replicas, only the one that leads changes anything; the others
/// only read what the engine has loaded (their lines, slot table and model list need it).
/// </summary>
public sealed partial class EngineWatcher : BackgroundService
{
    private const string WakeTopic = "engine:wake";
    private readonly SemaphoreSlim _wake = new(0);
    /// <summary>The loaded and held models <see cref="EngineState.Spare"/> was worked out for.</summary>
    private string? _spareFor;
    private readonly IServiceScopeFactory scopes;
    private readonly EngineClient engine;
    private readonly EngineState state;
    private readonly ChatModels chatModels;
    private readonly AnswerGate gate;
    private readonly SlotTable slotTable;
    private readonly EngineRoute route;
    private readonly Replicas replicas;
    private readonly WorkingHoursBook working;
    private readonly AppModels appModels;
    private readonly TimeProvider clock;
    private readonly IOptions<EngineOptions> options;
    private readonly ILogger<EngineWatcher> logger;

    public EngineWatcher(IServiceScopeFactory scopes, EngineClient engine, EngineState state, ChatModels chatModels, AnswerGate gate, SlotTable slotTable, EngineRoute route,
        Replicas replicas, WorkingHoursBook working, AppModels appModels, TimeProvider clock, IOptions<EngineOptions> options, ILogger<EngineWatcher> logger)
    {
        (this.scopes, this.engine, this.state, this.chatModels, this.gate, this.slotTable, this.route, this.replicas, this.working, this.appModels, this.clock, this.options, this.logger) =
            (scopes, engine, state, chatModels, gate, slotTable, route, replicas, working, appModels, clock, options, logger);
        replicas.On(WakeTopic, _ =>
        {
            WakeHere();
            return true;
        });
    }

    private int _rounds;

    /// <summary>The rounds it has gone through (each done or failed): what it has seen since a change.</summary>
    public int Rounds => Volatile.Read(ref _rounds);

    /// <summary>Check now (after an admin loads or unloads a model), on whichever replica leads.</summary>
    public void Wake()
    {
        WakeHere();
        replicas.Tell(WakeTopic);
    }

    private void WakeHere()
    {
        if (_wake.CurrentCount == 0)
        {
            _wake.Release();
        }
    }

    public override void Dispose()
    {
        _wake.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            await GatewayOnlyAsync(stoppingToken);
            return;
        }
        var nextSync = DateTimeOffset.MinValue;
        var loaded = "";
        string? reported = null;
        // The working hours in force last round, and what they kept: at a change, what is no longer kept unloads.
        (Guid? Window, IReadOnlyList<string> Kept)? before = null;
        var led = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            var loading = false;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var catalog = scope.ServiceProvider.GetRequiredService<ModelCatalog>();
                // Every replica: a change another made is heard of at once, and here should that message be lost.
                await working.RefreshAsync(stoppingToken);
                await AuditRefusalsAsync(scope.ServiceProvider);
                var hours = await scope.ServiceProvider.GetRequiredService<ModelHours>().RefreshAsync(stoppingToken);
                var lead = replicas.IsLeader;
                if (lead && !led)
                {
                    // Taking over: the files and the gateway are written again now, as at a start.
                    (nextSync, loaded) = (DateTimeOffset.MinValue, "");
                }
                led = lead;
                if (lead)
                {
                    await WriteClosedAsync(scope.ServiceProvider, catalog, stoppingToken);
                }
                // At start, then every minute: a gateway that was down, or restarted without the app's models, catches up.
                if (lead && DateTimeOffset.UtcNow >= nextSync)
                {
                    catalog.WriteMax();
                    await catalog.WritePresetsAsync(stoppingToken);
                    await catalog.WriteVllmPresetsAsync(stoppingToken);
                    await catalog.SyncGatewayAsync(stoppingToken);
                    nextSync = DateTimeOffset.UtcNow.AddMinutes(1);
                }
                // Which engine each model is on, and the moves underway, before the engines are asked: a model another engine
                // still lists (one it leaves) is its own engine's.
                await ModelMoves.PublishAsync(scope.ServiceProvider.GetRequiredService<Llm.Core.Data.AppDbContext>(), engine, state,
                    scope.ServiceProvider.GetRequiredService<VllmBackends>(), stoppingToken);
                var asked = state.Asking();
                state.Set(await engine.ModelsAsync(stoppingToken), asked);
                // As the engine said, with the models the app told to unload unloaded (the engine lists them loaded until they stop).
                var models = state.Now.Models;
                if (lead && await CloseAsync(scope.ServiceProvider, models, stoppingToken))
                {
                    // Told to unload: unloading from here on.
                    models = state.Now.Models;
                }
                loading = models.Any(m => m.Status == "loading");
                string? Status(string name) => models.FirstOrDefault(m => m.Name == name)?.Status;
                // Never more than the engine holds at once: past that, each load would unload another kept model.
                // vLLM's kept models take no place of llama.cpp's: their room is their GPUs' memory (EngineRoute).
                var kept = catalog.Kept().Where(k => Status(k) is not null && state.Counted(k)).Take(options.Value.ModelsMax)
                    .Concat(catalog.Kept().Where(k => Status(k) is not null && !state.Counted(k))).ToList();
                if (lead && before is { } was && (was.Window != hours.Window?.Id || (hours.Window is not null && !was.Kept.SequenceEqual(kept))))
                {
                    // Working hours began, ended or changed: the models only they kept make room (not on the app's
                    // first round, when nothing is known of what kept them).
                    foreach (var gone in was.Kept.Where(k => !kept.Contains(k) && Status(k) == "loaded" && working.MayLoad(k)))
                    {
                        LogHoursUnload(logger, gone, hours.Window?.Name ?? "the pinned models");
                        // Unloading for every request before the engine is told.
                        route.Unloaded(gone, hours.Window is { } w ? $"the hours \"{w.Name}\" do not keep it" : "the hours that kept it ended");
                        try
                        {
                            await engine.UnloadAsync(gone, stoppingToken);
                        }
                        catch (EngineException)
                        {
                            state.NotUnloading(gone);
                            throw;
                        }
                    }
                    chatModels.Forget();
                }
                before = (hours.Window?.Id, kept);
                // The model new chats use, and those that never make room for another (EngineRoute).
                var smallSet = scope.ServiceProvider.GetRequiredService<SmallModel>().Name;
                var usualSet = await UsualAsync(scope.ServiceProvider, hours.Window?.DefaultModel, smallSet, Status, stoppingToken);
                // One outside its working hours holds no place meanwhile, and is not loaded; it is the one again once it opens.
                string? InHours(string? name) => name is not null && working.MayLoad(name) ? name : null;
                var (small, usual) = (InHours(smallSet), InHours(usualSet));
                var instead = state.LoadedInstead.Where(working.MayLoad).ToList();
                // llama.cpp's places are held as before; a vLLM model kept, new chats' or the small steps' never makes room either,
                // but takes none of those places.
                var held = Held([.. kept.Where(state.Counted)], usual is { } u && state.Counted(u) ? usual : null, small is { } s && state.Counted(s) ? small : null,
                        options.Value.ModelsMax, Status, [.. instead.Where(state.Counted)])
                    .Concat(kept.Append(usual).Append(small).Concat(instead).OfType<string>().Where(n => !state.Counted(n) && Status(n) is not null))
                    .Distinct(StringComparer.Ordinal).ToList();
                state.Default = usualSet;
                state.Small = smallSet;
                var names = models.Where(m => m.Status == "loaded").Select(m => m.Name).ToList();
                // What each model serves at once: its line's places, and the slots conversations keep; and which may make room.
                await CapacityAsync(scope.ServiceProvider, true, names, held, stoppingToken);
                // While a GPU is lent to a picture or video job, no chat model on it loads: the job gives the room back when it ends.
                if (lead && !loading && !state.LentAll)
                {
                    // One at a time, each through the app's room-making (an idle model that may make room unloads first), never
                    // by the engine's own choice of the model used least recently, which may be another that never makes room.
                    // One that failed is tried again once its wait is over: the router also marks failed a model it had to
                    // kill while it was being stopped, which is not broken (EngineState.MayRetry). One the engine keeps
                    // unloading by its own choice to load another waits too (EngineState.MayReload): it holds fewer models
                    // than Models loaded at once says, and two would push each other out for ever.
                    // A model moving to another engine is loaded there by its move (ModelMoves), which this follows up once asked.
                    var keptNext = kept.FirstOrDefault(k => Status(k) == "unloaded" && !state.Blocks(k) && !state.Moves.ContainsKey(k) && Reload(k))
                        ?? kept.FirstOrDefault(k => !state.Blocks(k) && !state.Moves.ContainsKey(k) && state.MayRetry(k));
                    var openNext = await ReopensAsync(scope.ServiceProvider, Status, stoppingToken);
                    var askedNext = models.FirstOrDefault(m => m.Status == "unloaded" && working.MayLoad(m.Name) && !state.Blocks(m.Name) && !state.Draining(m.Name) && state.StillAsked(m.Name) && Reload(m.Name))?.Name;
                    if (keptNext is { } next)
                    {
                        if (await route.RoomForAsync(next, TimeSpan.Zero, stoppingToken))
                        {
                            LogLoading(logger, next);
                            loading = await LoadAsync(next, "kept loaded", stoppingToken);
                        }
                    }
                    else if (openNext is { } opened && await route.RoomForAsync(opened, TimeSpan.Zero, stoppingToken))
                    {
                        LogOpening(logger, opened);
                        loading = await LoadAsync(opened, "its working hours began", stoppingToken);
                    }
                    else if (askedNext is { } asked2 && await route.RoomForAsync(asked2, TimeSpan.Zero, stoppingToken))
                    {
                        // An admin's Load the engine lost (it restarted under it).
                        LogAsked(logger, asked2);
                        loading = await LoadAsync(asked2, "loaded by an admin, again after the engine restarted", stoppingToken);
                    }
                    else if (options.Value.ModelsMax >= 2 && usual is { } back && held.Contains(back) && !state.WasDropped(back) && !state.Blocks(back) && !state.Moves.ContainsKey(back)
                        && ((Status(back) == "unloaded" && Reload(back)) || state.MayRetry(back))
                        && await route.RoomForAsync(back, EngineRoute.Quiet, stoppingToken))
                    {
                        // The model new chats use, unloaded by the engine to load another (a request that did not ask the app
                        // first): back, in a place left free or made by a model that may make room, idle a minute.
                        LogBack(logger, back);
                        loading = await LoadAsync(back, "the model new chats use", stoppingToken);
                    }
                    else if (options.Value.ModelsMax >= 2 && small is { } helper && helper != usual && !state.WasDropped(helper) && !state.Blocks(helper) && !state.Moves.ContainsKey(helper)
                        && ((Status(helper) == "unloaded" && Reload(helper)) || state.MayRetry(helper))
                        && await route.RoomForAsync(helper, held.Contains(helper) ? EngineRoute.Quiet : SmallQuiet, stoppingToken))
                    {
                        // The model for small steps: in the place kept for it, or, when it shares the last place with the models
                        // loaded on request, in that place while it is free, or once the model there has been idle a while.
                        LogSmall(logger, helper);
                        loading = await LoadAsync(helper, "the model for small steps", stoppingToken);
                    }
                    else if (kept.Count > 0 && kept.All(k => Status(k) == "failed") && !models.Any(m => m.Status == "loaded"))
                    {
                        // Every kept model failed to load (each is tried again after a while, not every few seconds).
                        if (reported != string.Join(',', kept))
                        {
                            LogNothing(logger, string.Join(", ", kept));
                            reported = string.Join(',', kept);
                        }
                    }
                }
                if (lead)
                {
                    // Each model moving to another engine a step on (ModelMoves), after the loads above: one it asks to load
                    // now is seen loading by the next pass, not loaded twice by this one.
                    await scope.ServiceProvider.GetRequiredService<ModelMoves>().StepAsync(stoppingToken);
                }
                var now = string.Join(',', names.Order(StringComparer.Ordinal));
                if (now != loaded)
                {
                    if (lead)
                    {
                        await catalog.WriteTargetsAsync(names, stoppingToken);
                    }
                    chatModels.Forget();
                    loaded = now;
                }
            }
            catch (EngineException ex)
            {
                state.Fail(ex.Message);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogFiles(logger, options.Value.ConfigDir, ex.Message);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Whatever went wrong, the app keeps running: a background failure must never stop it.
                LogFailed(logger, ex);
            }
            Interlocked.Increment(ref _rounds);
            try
            {
                await _wake.WaitAsync(loading ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(10), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>The app's own model servers (the embedder's, the reranker's, Laya's) closed at the last round; null: the first round, which only looks.</summary>
    private HashSet<string>? _serversShut;

    /// <summary>
    /// The models nothing may load now, for the engines' scripts (ModelCatalog.WriteClosed): every engine's, and the app's own
    /// servers', whose closing and opening go to the audit log here, as no engine lists them.
    /// </summary>
    private async Task WriteClosedAsync(IServiceProvider services, ModelCatalog catalog, CancellationToken ct)
    {
        var servers = await appModels.ServersAsync(ct);
        var names = await services.GetRequiredService<Llm.Core.Data.AppDbContext>().LocalModels.AsNoTracking().Select(m => m.Name).ToListAsync(ct);
        catalog.WriteClosed(names.Concat(servers.Select(s => s.Name)).Where(n => !working.MayLoad(n)));
        var shut = servers.Where(s => !working.MayLoad(s.Name)).ToList();
        var audit = services.GetRequiredService<Identity.Audit>();
        if (_serversShut is { } was)
        {
            foreach (var s in shut.Where(s => !was.Contains(s.Name)))
            {
                await audit.WriteAsync("model.closed", s.Name, detail: working.ClosedNow(s.Name) is { } closed
                    ? AppModels.Blocked(closed, s.Job) + (s.Stops ? "" : " Its requests are refused; its server is not stopped.") : null);
            }
            foreach (var name in was.Where(n => servers.Any(s => s.Name == n) && working.MayLoad(n)))
            {
                await audit.WriteAsync("model.opened", name);
            }
        }
        _serversShut = [.. shut.Select(s => s.Name)];
    }

    /// <summary>
    /// Each model outside its working hours that an engine still has (loaded, loading, asleep, or failed but wanted) is unloaded,
    /// once its answers have ended when its schedule gives them time; what its opening owes it is written first, so that a restart
    /// does not lose it. One that cannot be unloaded does not keep the others: it is tried again the next round. True when one was told.
    /// </summary>
    private async Task<bool> CloseAsync(IServiceProvider services, IReadOnlyList<EngineModel> models, CancellationToken ct)
    {
        var told = false;
        foreach (var m in models)
        {
            // A model moving to another engine is let go by its move (ModelMoves).
            if (m.Status is "unloaded" or "unloading" || working.MayLoad(m.Name) || state.Moves.ContainsKey(m.Name)
                || (m.Status == "failed" && !(engine.BackendOf(m.Name) is VllmBackend v && v.Desired().Any(d => d.Model == m.Name))))
            {
                continue;
            }
            var was = m.Status;
            try
            {
                if (was != "failed" && working.LoadsAtOpen(m.Name))
                {
                    await OweAsync(services, m.Name, ct);
                }
                if (!await route.CloseAsync(m.Name, working.FinishBy(m.Name), ct))
                {
                    continue;
                }
                told = true;
                // Nor followed up as an admin's Load, nor held for one.
                state.Forget(m.Name);
                state.Release(m.Name);
                chatModels.Forget();
                LogClosed(logger, m.Name);
                if (_closedSaid.TryGetValue(m.Name, out var said) && clock.GetUtcNow() - said < TimeSpan.FromMinutes(1))
                {
                    // Told again while it stops: one entry.
                    continue;
                }
                _closedSaid[m.Name] = clock.GetUtcNow();
                await services.GetRequiredService<Identity.Audit>().WriteAsync("model.closed", m.Name, detail: working.ClosedNow(m.Name)?.Message);
            }
            catch (EngineException ex)
            {
                LogCloseFailed(logger, m.Name, ex.Message);
            }
        }
        return told;
    }

    /// <summary>When each model's closing last went to the audit log.</summary>
    private readonly Dictionary<string, DateTimeOffset> _closedSaid = new(StringComparer.Ordinal);

    /// <summary>A model its closing unloads is owed a load at its opening (model_closures).</summary>
    private async Task OweAsync(IServiceProvider services, string model, CancellationToken ct)
    {
        var db = services.GetRequiredService<Llm.Core.Data.AppDbContext>();
        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync($"insert into model_closures (\"Model\", \"ClosedAt\") values ({model}, {now}) on conflict (\"Model\") do nothing", ct);
    }

    /// <summary>How long an opened model that is owed a load is tried for, while there is no room for it; then it loads when asked for.</summary>
    private static readonly TimeSpan OpenFor = TimeSpan.FromHours(1);

    /// <summary>Since when each model owed a load has been open (by this replica's clock).</summary>
    private readonly Dictionary<string, DateTimeOffset> _opening = new(StringComparer.Ordinal);

    /// <summary>
    /// The next model whose working hours began that is owed a load; those loaded meanwhile, or tried for long enough, are owed nothing more.
    /// </summary>
    private async Task<string?> ReopensAsync(IServiceProvider services, Func<string, string?> status, CancellationToken ct)
    {
        var db = services.GetRequiredService<Llm.Core.Data.AppDbContext>();
        string? next = null;
        foreach (var owed in await db.ModelClosures.OrderBy(c => c.ClosedAt).ToListAsync(ct))
        {
            if (!working.MayLoad(owed.Model))
            {
                _opening.Remove(owed.Model);
                continue;
            }
            var now = clock.GetUtcNow();
            if (!_opening.TryGetValue(owed.Model, out var since))
            {
                _opening[owed.Model] = since = now;
            }
            var loaded = status(owed.Model) == "loaded";
            if (loaded || now - since >= OpenFor)
            {
                db.ModelClosures.Remove(owed);
                await db.SaveChangesAsync(ct);
                _opening.Remove(owed.Model);
                await services.GetRequiredService<Identity.Audit>().WriteAsync("model.opened", owed.Model, success: loaded,
                    detail: loaded ? null : "its working hours began, and it could not be loaded within the hour: it loads when asked for");
                continue;
            }
            if (status(owed.Model) is "unloaded" && !state.Blocks(owed.Model) && !state.Moves.ContainsKey(owed.Model))
            {
                next ??= owed.Model;
            }
        }
        return next;
    }

    /// <summary>What was refused outside working hours, for the audit log: a model's first refusal, then at most one entry in ten minutes.</summary>
    private async Task AuditRefusalsAsync(IServiceProvider services)
    {
        foreach (var (model, detail) in working.TakeRefusals())
        {
            await services.GetRequiredService<Identity.Audit>().WriteAsync("model.refused_closed", model, success: false, detail: detail);
        }
    }

    /// <summary>Whether the watcher may load <paramref name="model"/> again now (EngineState.MayReload), said once when it may not.</summary>
    private bool Reload(string model)
    {
        if (state.MayReload(model))
        {
            _flapping.Remove(model);
            return true;
        }
        if (_flapping.Add(model))
        {
            LogFlapping(logger, model, state.Evicted(model), options.Value.ModelsMax);
        }
        return false;
    }

    /// <summary>The models <see cref="Reload"/> said wait.</summary>
    private readonly HashSet<string> _flapping = new(StringComparer.Ordinal);

    /// <summary>
    /// Has the engine load <paramref name="model"/> (why: for Admin → Models): true when it does. The router answering that it
    /// runs it already is no failure; any other refusal is logged and tried again later, without marking the engine down.
    /// </summary>
    private async Task<bool> LoadAsync(string model, string why, CancellationToken ct)
    {
        if (state.StatusOf(model) == "failed")
        {
            state.Tried(model);
        }
        state.Loading(model, why);
        try
        {
            await engine.LoadAsync(model, ct);
        }
        catch (EngineException ex) when (ex.Message.Contains("already", StringComparison.OrdinalIgnoreCase))
        {
            // Loaded or loading already: what it was asked for.
        }
        catch (EngineException ex) when (!ex.Message.StartsWith("The engine is not reachable", StringComparison.Ordinal))
        {
            LogLoadRefused(logger, model, ex.Message);
            return false;
        }
        return true;
    }

    /// <summary>
    /// What each chat model serves at once, for the answers' lines (AnswerGate) and the engine's slots
    /// (SlotTable): a model of this engine alone, its parallel slots; a model with copies on other GPU
    /// servers, the slots of all its copies (the gateway spreads the requests among them), unless a copy
    /// does not say how many it serves; any other, no limit.
    /// </summary>
    public static (Dictionary<string, int> Places, Dictionary<string, int> Slots) Capacity(IEnumerable<(string Name, int Parallel)> local, IEnumerable<(string Name, int? Parallel)> remote)
    {
        var (places, slots) = (new Dictionary<string, int>(StringComparer.Ordinal), new Dictionary<string, int>(StringComparer.Ordinal));
        var copies = remote.GroupBy(r => r.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(r => r.Parallel).ToList(), StringComparer.Ordinal);
        foreach (var (name, parallel) in local)
        {
            var here = Math.Max(1, parallel);
            if (!copies.Remove(name, out var elsewhere))
            {
                slots[name] = here;
                places[name] = here;
            }
            else if (elsewhere.All(p => p > 0))
            {
                places[name] = here + elsewhere.Sum(p => p!.Value);
            }
        }
        foreach (var (name, elsewhere) in copies.Where(c => c.Value.All(p => p > 0)))
        {
            places[name] = elsewhere.Sum(p => p!.Value);
        }
        return (places, slots);
    }

    /// <summary>
    /// The loaded models that may make room for another (EngineRoute), the quickest to load again first: not
    /// <paramref name="held"/>, smallest file first whatever the size of the one asked for (a model the app did
    /// not add, the .env one, last).
    /// </summary>
    public static IReadOnlyList<string> SpareOf(IEnumerable<string> loaded, IReadOnlyCollection<string> held, IReadOnlyDictionary<string, long> sizes) =>
        [.. loaded.Where(n => !held.Contains(n)).OrderBy(n => sizes.TryGetValue(n, out var size) ? size : long.MaxValue).ThenBy(n => n, StringComparer.Ordinal)];

    /// <summary>
    /// The models that never make room for another (EngineState.Held), at most as many as the engine holds: those
    /// <paramref name="kept"/> loaded, those an admin loaded <paramref name="instead"/> of one of these, then the one new
    /// chats use (<paramref name="usual"/>), each the engine's own
    /// (<paramref name="status"/> knows it); then the model for small steps (<paramref name="small"/>), only while a
    /// place is left beside it for the others: else it shares that place with them, making room once idle, and comes
    /// back to it once free (or once the model there has been idle a while). With one model at a time, only the kept.
    /// </summary>
    public static IReadOnlyList<string> Held(IReadOnlyList<string> kept, string? usual, string? small, int max, Func<string, string?> status,
        IReadOnlyList<string>? instead = null)
    {
        // An admin's Load in place of one of them comes before the model new chats use and the one for small steps.
        var first = kept.Concat((instead ?? []).Where(n => status(n) is not null)).Distinct(StringComparer.Ordinal).ToList();
        if (max < 2)
        {
            return [.. first.Take(max)];
        }
        var held = first.Concat(new[] { usual }.OfType<string>().Where(n => status(n) is not null)).Distinct(StringComparer.Ordinal).Take(max).ToList();
        if (small is not null && status(small) is not null && !held.Contains(small) && held.Count + 1 < max)
        {
            held.Add(small);
        }
        return held;
    }

    /// <summary>
    /// How long the model loaded in the place the model for small steps shares with the others must have been idle before
    /// it makes room for it: longer than for the model new chats use, as small steps meanwhile use the answer's own model.
    /// </summary>
    public static readonly TimeSpan SmallQuiet = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The engine model new chats use (EngineState.Default): the working hours' default, the admin's (Settings), the
    /// first kept; with none of them (or Auto with nothing kept), the one new chats have been getting while it stays on
    /// the engine (an admin's Unload ends that), else the one they get now while it is loaded. Never the model for
    /// small steps: with nothing else loaded new chats get it, but only until another loads. Null: none of the engine's.
    /// </summary>
    private async Task<string?> UsualAsync(IServiceProvider services, string? hoursDefault, string? small, Func<string, string?> status, CancellationToken ct)
    {
        if ((hoursDefault ?? chatModels.DefaultName) is { } named)
        {
            return status(named) is not null ? named : null;
        }
        if (state.Default is { } was && was != small && status(was) is not null && !state.WasDropped(was))
        {
            return was;
        }
        var policy = services.GetRequiredService<ModelPolicy>();
        var onEngine = await policy.OnEngineAsync(ct);
        return policy.DefaultOf(await chatModels.ListAsync(ct), onEngine)?.Name is { } now && now != small && onEngine.Contains(now) && status(now) == "loaded" ? now : null;
    }

    /// <summary>
    /// Each model's places and slots from the database, on every replica (each keeps its own lines and table),
    /// and the loaded models that may make room for another (<paramref name="held"/>: those that never do).
    /// </summary>
    private async Task CapacityAsync(IServiceProvider services, bool onEngine, IReadOnlyList<string> loaded, IReadOnlyCollection<string> held, CancellationToken ct)
    {
        var db = services.GetRequiredService<Llm.Core.Data.AppDbContext>();
        var models = onEngine ? await db.LocalModels.AsNoTracking().ToListAsync(ct) : [];
        var remote = (await db.RemoteServers.AsNoTracking().ToListAsync(ct)).SelectMany(s => s.Models).Select(m => (m.Name, m.Parallel));
        // A vLLM or SGLang model serves its answers at once in each copy; it has no slots a conversation keeps (any request reuses any cached prefix).
        var (places, slots) = Capacity(models.Select(m => (m.Name, Llm.Core.Models.EngineKinds.ServerPerModel(m.EngineKind) ? m.Parallel * Math.Max(1, m.Replicas) : m.Parallel)), remote);
        foreach (var m in models.Where(m => Llm.Core.Models.EngineKinds.ServerPerModel(m.EngineKind)))
        {
            slots.Remove(m.Name);
        }
        gate.SetPlaces(places);
        slotTable.SetModels(slots, loaded.ToHashSet(StringComparer.Ordinal));
        // Read again only when the models, what is loaded or what is held changed: the library's files are listed for their sizes.
        var hw = onEngine ? await services.GetRequiredService<HardwareProbe>().GetAsync(ct) : null;
        var spareFor = string.Join(',', loaded.Order(StringComparer.Ordinal)) + "|" + string.Join(',', held.Order(StringComparer.Ordinal)) + "|"
            + string.Join(',', models.Select(m => m.Name + "=" + m.File + "@" + m.UpdatedAt.ToUnixTimeMilliseconds()).Order(StringComparer.Ordinal)) + "|" + hw;
        if (onEngine && spareFor != _spareFor)
        {
            state.Places = PlacesOf(models, hw, services.GetRequiredService<ModelLibrary>());
            state.Hardware = hw;
            var library = services.GetRequiredService<ModelLibrary>();
            var files = library.List().ToDictionary(e => e.File.Path, e => e.File.Size, StringComparer.Ordinal);
            var sizes = models.Where(m => files.ContainsKey(m.File)).ToDictionary(m => m.Name, m => files[m.File], StringComparer.Ordinal);
            // A vLLM or SGLang model's size is its snapshot's weights (a GGUF file's is its size): the quickest to load again goes first, whatever its engine.
            foreach (var m in models.Where(m => Llm.Core.Models.EngineKinds.ServerPerModel(m.EngineKind) && library.Snapshot(m.File) is { Complete: true }))
            {
                sizes[m.Name] = VllmAdvisor.WeightBytes(library.FullPath(m.File));
            }
            state.Held = held;
            state.Spare = SpareOf(loaded, held, sizes);
            _spareFor = spareFor;
        }
    }

    /// <summary>
    /// Where each model sits on the GPUs, for room-making per GPU set (EngineRoute): a vLLM model its share of each of its
    /// GPUs (all of its copies'), a llama.cpp model its estimate (advisor) spread over its GPUs (all of them when it names
    /// none), nothing for a model whose figures are not known.
    /// </summary>
    public static IReadOnlyDictionary<string, EngineState.ModelPlace> PlacesOf(IReadOnlyList<Llm.Core.Models.LocalModel> models, Hardware? hw, ModelLibrary library)
    {
        var places = new Dictionary<string, EngineState.ModelPlace>(StringComparer.Ordinal);
        var entries = hw is null ? [] : library.List();
        foreach (var m in models)
        {
            IReadOnlyDictionary<int, long> perGpu = new Dictionary<int, long>();
            long ram = 0;
            if (hw is not null && Llm.Core.Models.EngineKinds.ServerPerModel(m.EngineKind) && Hardware.ParseDevices(m.Devices) is { Count: > 0 } gpus)
            {
                perGpu = GpuPlan.Share(m.Name, hw, gpus, m.GpuMemoryUtilization ?? VllmAdvisor.DefaultUtilization).PerGpu;
            }
            else if (hw is not null && m.EngineKind == Llm.Core.Models.EngineKinds.LlamaCpp && entries.FirstOrDefault(e => e.File.Path == m.File) is { } file
                && ModelAdvisor.Advise(m, file, entries, hw).Estimate is { Fit: not "unknown" } e)
            {
                perGpu = GpuPlan.Spread(m.Name, "llamacpp", hw, Hardware.ParseDevices(m.Devices), e.GpuTotal).PerGpu;
                ram = e.RamTotal;
            }
            else if (Hardware.ParseDevices(m.Devices) is { Count: > 0 } named)
            {
                // Its size not known: at least where it sits.
                perGpu = named.ToDictionary(g => g, _ => 0L);
            }
            places[m.Name] = new EngineState.ModelPlace(m.EngineKind, perGpu, m.Fallback, Math.Max(1, m.Replicas), ram, Math.Max(1, m.Parallel));
        }
        return places;
    }

    /// <summary>Without the llama.cpp engine, the other GPU servers' models still reach the gateway: every minute.</summary>
    private async Task GatewayOnlyAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await working.RefreshAsync(stoppingToken);
                await AuditRefusalsAsync(scope.ServiceProvider);
                if (replicas.IsLeader)
                {
                    var catalog = scope.ServiceProvider.GetRequiredService<ModelCatalog>();
                    await catalog.SyncGatewayAsync(stoppingToken);
                    // The embedder and the reranker run without an engine too, and stop outside their working hours.
                    await WriteClosedAsync(scope.ServiceProvider, catalog, stoppingToken);
                }
                await CapacityAsync(scope.ServiceProvider, false, [], [], stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogFiles(logger, options.Value.ConfigDir, ex.Message);
            }
            catch (Exception ex)
            {
                LogFailed(logger, ex);
            }
            try
            {
                await _wake.WaitAsync(TimeSpan.FromMinutes(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Kept loaded by the hour: {Model} unloads, {Now} take over")]
    private static partial void LogHoursUnload(ILogger logger, string model, string now);

    [LoggerMessage(Level = LogLevel.Information, Message = "Working hours: unloading {Model}, closed now")]
    private static partial void LogClosed(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Working hours: {Model} is closed but could not be unloaded ({Why}); tried again in a moment")]
    private static partial void LogCloseFailed(ILogger logger, string model, string why);

    [LoggerMessage(Level = LogLevel.Information, Message = "Working hours: loading {Model}, open again")]
    private static partial void LogOpening(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Information, Message = "Engine: loading {Model}, a model kept loaded")]
    private static partial void LogLoading(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Information, Message = "Engine: loading {Model} again, the model new chats use")]
    private static partial void LogBack(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Information, Message = "Engine: loading {Model} again, the model for small steps")]
    private static partial void LogSmall(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Information, Message = "Engine: loading {Model} again, an admin's Load the engine lost")]
    private static partial void LogAsked(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Engine: the engine refused to load {Model}: {Reason}")]
    private static partial void LogLoadRefused(ILogger logger, string model, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Engine: the engine unloaded {Model} by its own choice {Count} times lately, to load another: it holds fewer than the {Max} models at once the app was told (check --models-max and the GPU memory); it waits before it is loaded again")]
    private static partial void LogFlapping(ILogger logger, string model, int count, int max);

    [LoggerMessage(Level = LogLevel.Error, Message = "Engine: {Model} failed to load (the engine's log says why); load another from Admin -> Models")]
    private static partial void LogNothing(ILogger logger, string model);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Engine: the gateway's model list could not be brought in step: {Reason}")]
    private static partial void LogGateway(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Engine: the check failed; trying again")]
    private static partial void LogFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Engine: cannot write to {Dir}: {Reason}")]
    private static partial void LogFiles(ILogger logger, string dir, string reason);
}
