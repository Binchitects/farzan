// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Api.Media;
using Llm.Core.Access;
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Models;

/// <param name="Start">"HH:mm", in the schedule's time zone.</param>
/// <param name="End">"HH:mm"; before the start, the next day; equal, a whole day.</param>
public sealed record OpenWindowBody(List<int>? Days, string? Start, string? End);

/// <param name="TimeZone">An IANA name; "": the setting's.</param>
/// <param name="Holidays">Dates (yyyy-MM-dd) no window starts on.</param>
/// <param name="PrewarmMinutes">Loaded this long before opening, its requests still refused.</param>
/// <param name="FinishMinutes">How long answers under way at closing may go on, the model loaded meanwhile.</param>
public sealed record WorkingHoursRequest(string? Name = null, bool? Enabled = null, string? Scope = null, List<string>? Models = null, string? TimeZone = null,
    List<OpenWindowBody>? Windows = null, List<string>? Holidays = null, int? PrewarmMinutes = null, int? FinishMinutes = null, bool? LoadAtOpen = null);

/// <summary>
/// Admin → Models → Working hours: when each model, each group of models, or every model, is open. Outside them a model is
/// unloaded, and neither loads nor answers (docs/design/working-hours.md).
/// </summary>
public static class WorkingHoursEndpoints
{
    public const int MostWindows = 50;
    public const int MostHolidays = 400;
    public const int MostPrewarm = 240;
    public const int MostFinish = 60;

    public static void MapWorkingHours(this IEndpointRouteBuilder app)
    {
        const string root = "/api/admin/working-hours";
        var g = app.MapGroup(root).RequirePermissions(Permissions.ModelsRead, Permissions.ModelsManage, new Dictionary<string, string>
        {
            [$"POST {root}"] = Permissions.ModelsHours,
            [$"PATCH {root}/{{id:guid}}"] = Permissions.ModelsHours,
            [$"DELETE {root}/{{id:guid}}"] = Permissions.ModelsHours,
        });
        g.MapGet("", ListAsync);
        g.MapPost("", AddAsync);
        g.MapPatch("/{id:guid}", UpdateAsync);
        g.MapDelete("/{id:guid}", RemoveAsync);
    }

    /// <summary>A model that can have hours: where it is ("engine", "remote", "media", "studio", "app"), and whether closing it only blocks its requests.</summary>
    private sealed record Known(string Name, string Source, bool BlockedOnly);

    private static async Task<List<Known>> KnownAsync(AppDbContext db, AppModels appModels, IOptions<EngineOptions> engine, Operations.Modules modules, CancellationToken ct)
    {
        var known = new List<Known>();
        void Add(string name, string source, bool blockedOnly)
        {
            if (known.All(k => k.Name != name))
            {
                known.Add(new Known(name, source, blockedOnly));
            }
        }
        foreach (var m in await db.LocalModels.AsNoTracking().OrderBy(m => m.Name).Select(m => m.Name).ToListAsync(ct))
        {
            Add(m, "engine", !engine.Value.Enabled);
        }
        foreach (var m in (await db.RemoteServers.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct)).SelectMany(s => s.Models))
        {
            Add(m.Name, "remote", true);
        }
        foreach (var m in await db.MediaModels.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct))
        {
            // A server that is not this stack's answers from wherever it is.
            Add(m.Name, "media", !await modules.HasAsync(m.Server, ct));
        }
        if (await modules.HasAsync("studio", ct))
        {
            foreach (var m in new[] { StudioServer.CutoutModel, StudioServer.VoiceModel, StudioServer.MusicModel }
                .Concat(await db.Models3d.AsNoTracking().OrderBy(m => m.Name).Select(m => m.Name).ToListAsync(ct)))
            {
                Add(m, "studio", false);
            }
        }
        foreach (var s in await appModels.ServersAsync(ct))
        {
            Add(s.Name, "app", !s.Stops);
        }
        return known;
    }

    private static async Task<IResult> ListAsync(AppDbContext db, WorkingHoursBook book, AppModels appModels, IOptions<EngineOptions> engine, Operations.Modules modules, TimeProvider clock,
        IOptionsMonitor<ModelHoursOptions> options, CancellationToken ct)
    {
        await book.RefreshAsync(ct);
        var (zone, problem) = Hours.Zone(options.CurrentValue.TimeZone);
        var jobs = await appModels.JobsAsync(ct);
        return Results.Ok(new
        {
            timeZone = zone.Id,
            problem = problem ?? book.Schedules.Where(s => s.TimeZone is not null).Select(s => Hours.Zone(s.TimeZone).Problem).FirstOrDefault(p => p is not null),
            now = clock.GetUtcNow(),
            schedules = book.Schedules.OrderBy(s => s.Scope switch { ModelSchedule.All => 0, ModelSchedule.Group => 1, _ => 2 }).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .Select(s => View(s, clock.GetUtcNow(), zone)),
            models = (await KnownAsync(db, appModels, engine, modules, ct)).Select(m => new
            {
                m.Name, m.Source, m.BlockedOnly, schedule = book.Of(m.Name)?.Schedule.Id, scope = book.Of(m.Name)?.Schedule.Scope,
                hours = book.View(m.Name, m.BlockedOnly),
                // The app's own work that waits while it is closed: the page warns of it.
                neededFor = jobs.GetValueOrDefault(m.Name),
            }),
        });
    }

    private static object View(ModelSchedule s, DateTimeOffset now, TimeZoneInfo usual)
    {
        var state = WorkingHours.At(s, s.TimeZone is null ? usual : Hours.Zone(s.TimeZone).Zone, now);
        return new
        {
            s.Id, s.Name, s.Enabled, s.Scope, models = s.Models, s.TimeZone,
            windows = s.Windows.Select(w => new { days = w.Days.Order(), start = Time(w.Start), end = Time(w.End) }),
            holidays = s.Holidays.Order().Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            s.PrewarmMinutes, s.FinishMinutes, s.LoadAtOpen, state = state.State, opensAt = state.OpensAt, closesAt = state.ClosesAt,
        };
    }

    private static string Time(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static async Task<IResult> AddAsync(WorkingHoursRequest body, AppDbContext db, Change change, CancellationToken ct)
    {
        var s = new ModelSchedule { Name = "" };
        if (await change.ApplyAsync(s, body, creating: true, ct) is { } problem)
        {
            return problem;
        }
        db.ModelSchedules.Add(s);
        await db.SaveChangesAsync(ct);
        await change.DoneAsync("model.schedule_add", s, ct);
        return Results.Created($"/api/admin/working-hours/{s.Id}", change.Shown(s));
    }

    private static async Task<IResult> UpdateAsync(Guid id, WorkingHoursRequest body, AppDbContext db, Change change, CancellationToken ct)
    {
        if (await db.ModelSchedules.SingleOrDefaultAsync(s => s.Id == id, ct) is not { } s)
        {
            return Results.NotFound();
        }
        if (await change.ApplyAsync(s, body, creating: false, ct) is { } problem)
        {
            return problem;
        }
        await db.SaveChangesAsync(ct);
        await change.DoneAsync("model.schedule_update", s, ct);
        return Results.Ok(change.Shown(s));
    }

    private static async Task<IResult> RemoveAsync(Guid id, AppDbContext db, Change change, CancellationToken ct)
    {
        if (await db.ModelSchedules.SingleOrDefaultAsync(s => s.Id == id, ct) is not { } s)
        {
            return Results.NotFound();
        }
        db.ModelSchedules.Remove(s);
        await db.SaveChangesAsync(ct);
        await change.DoneAsync("model.schedule_remove", s, ct);
        return Results.NoContent();
    }

    /// <summary>A model that is removed is taken out of the schedules, unless a server still has one of its name; one left with no model goes.</summary>
    public static async Task ForgetAsync(AppDbContext db, WorkingHoursBook book, string model, CancellationToken ct)
    {
        await db.ModelClosures.Where(c => c.Model == model).ExecuteDeleteAsync(ct);
        if ((await db.RemoteServers.AsNoTracking().ToListAsync(ct)).SelectMany(s => s.Models).Any(m => m.Name == model))
        {
            return;
        }
        foreach (var s in await db.ModelSchedules.Where(s => s.Models.Contains(model)).ToListAsync(ct))
        {
            s.Models = [.. s.Models.Where(m => m != model)];
            if (s.Models.Count == 0)
            {
                db.ModelSchedules.Remove(s);
            }
        }
        await db.SaveChangesAsync(ct);
        await book.ChangedAsync(ct);
    }

    /// <summary>What adding, changing and removing a schedule share: the checks, and putting it in force at once.</summary>
    public sealed class Change(AppDbContext db, WorkingHoursBook book, AppModels appModels, IOptions<EngineOptions> engine, Operations.Modules modules, EngineWatcher watcher,
        MediaControl media, ChatModels chatModels, Audit audit, TimeProvider clock, IOptionsMonitor<ModelHoursOptions> options)
    {
        public object Shown(ModelSchedule s) => View(s, clock.GetUtcNow(), Hours.Zone(options.CurrentValue.TimeZone).Zone);

        /// <summary>In force at once, on every replica: what is closed now unloads, what is open again loads.</summary>
        public async Task DoneAsync(string action, ModelSchedule s, CancellationToken ct)
        {
            await book.ChangedAsync(ct);
            chatModels.Forget();
            watcher.Wake();
            media.Wake();
            await audit.WriteAsync(action, s.Name, detail: action == "model.schedule_remove" ? null : Describe(s));
        }

        private static string Describe(ModelSchedule s) =>
            $"{(s.Enabled ? "" : "off, ")}{(s.Scope == ModelSchedule.All ? "every model" : string.Join(", ", s.Models))}: {WorkingHours.Describe(s)}{(s.TimeZone is { } z ? $" {z}" : "")}"
            + (s.Holidays.Count > 0 ? $", {s.Holidays.Count} holidays" : "") + (s.PrewarmMinutes > 0 ? $", loaded {s.PrewarmMinutes} min before opening" : "")
            + (s.FinishMinutes > 0 ? $", answers may take {s.FinishMinutes} min to end after closing" : "") + (s.LoadAtOpen ? "" : ", not loaded at opening");

        public async Task<IResult?> ApplyAsync(ModelSchedule s, WorkingHoursRequest body, bool creating, CancellationToken ct)
        {
            static IResult Bad(string code, string message, int status = 400) => AuthEndpoints.Problem(status, code, message);
            var others = await db.ModelSchedules.AsNoTracking().Where(x => x.Id != s.Id).ToListAsync(ct);
            var name = body.Name?.Trim() ?? s.Name;
            if (name.Length is 0 or > 100)
            {
                return Bad("name", "Working hours need a name of up to 100 characters, e.g. Office hours.");
            }
            if (others.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                return Bad("exists", $"There are already working hours named {name}.", 409);
            }
            var scope = body.Scope ?? s.Scope;
            if (!ModelSchedule.Scopes.Contains(scope))
            {
                return Bad("scope", "Working hours are for one model (model), some models (group) or every model (all).");
            }
            var models = scope == ModelSchedule.All ? [] : (body.Models ?? s.Models).Select(m => m.Trim()).Where(m => m.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (scope == ModelSchedule.OneModel && models.Count != 1)
            {
                return Bad("models", "Choose the one model these working hours are for.");
            }
            if (scope == ModelSchedule.Group && models.Count == 0)
            {
                return Bad("models", "Choose at least one model for the group.");
            }
            if (body.Models is not null || creating)
            {
                var known = (await KnownAsync(db, appModels, engine, modules, ct)).Select(k => k.Name).ToHashSet(StringComparer.Ordinal);
                if (models.FirstOrDefault(m => !known.Contains(m) && !s.Models.Contains(m)) is { } unknown)
                {
                    return Bad("models", $"There is no model named {unknown}.");
                }
            }
            // One of each kind for a model, so it is always clear which applies.
            if (others.FirstOrDefault(x => x.Scope == scope && (scope == ModelSchedule.All || x.Models.Any(models.Contains))) is { } taken)
            {
                return Bad("taken", scope switch
                {
                    ModelSchedule.All => $"\"{taken.Name}\" is for every model already: change it instead.",
                    ModelSchedule.Group => $"{taken.Models.First(models.Contains)} is in the group \"{taken.Name}\" already: a model is in one group.",
                    _ => $"{models[0]} has working hours of its own already (\"{taken.Name}\"): change them instead.",
                }, 409);
            }
            var zone = body.TimeZone is null ? s.TimeZone : body.TimeZone.Trim() is { Length: > 0 } z ? z : null;
            if (zone is { Length: > 100 } || (zone is not null && Hours.Zone(zone).Problem is not null))
            {
                return Bad("timeZone", $"The time zone \"{zone}\" is unknown: give an IANA name, e.g. Europe/Berlin.");
            }
            var windows = s.Windows;
            if (body.Windows is { } asked)
            {
                if (asked.Count > MostWindows)
                {
                    return Bad("windows", $"Working hours have at most {MostWindows} windows.");
                }
                windows = [];
                foreach (var w in asked)
                {
                    if (w.Days is not { Count: > 0 } days || days.Any(d => d is < 1 or > 7))
                    {
                        return Bad("days", "Choose at least one day for each window (Monday 1 to Sunday 7).");
                    }
                    if (!TimeOnly.TryParseExact(w.Start?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                        || !TimeOnly.TryParseExact(w.End?.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
                    {
                        return Bad("time", "From and until are times of day, e.g. 08:00 and 18:00.");
                    }
                    windows.Add(new OpenWindow { Days = [.. days.Distinct().Order()], Start = start, End = end });
                }
            }
            var holidays = s.Holidays;
            if (body.Holidays is { } dates)
            {
                holidays = [];
                foreach (var d in dates)
                {
                    if (!DateOnly.TryParseExact(d?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                    {
                        return Bad("holidays", $"\"{d}\" is not a date: write holidays as 2027-12-25.");
                    }
                    holidays.Add(day);
                }
                holidays = [.. holidays.Distinct().Order()];
                if (holidays.Count > MostHolidays)
                {
                    return Bad("holidays", $"Working hours have at most {MostHolidays} holidays.");
                }
            }
            var prewarm = body.PrewarmMinutes ?? s.PrewarmMinutes;
            if (prewarm is < 0 or > MostPrewarm)
            {
                return Bad("prewarmMinutes", $"A model is loaded at most {MostPrewarm} minutes before it opens.");
            }
            var finish = body.FinishMinutes ?? s.FinishMinutes;
            if (finish is < 0 or > MostFinish)
            {
                return Bad("finishMinutes", $"Answers may take at most {MostFinish} minutes to end after closing.");
            }
            (s.Name, s.Enabled, s.Scope, s.Models, s.TimeZone, s.Windows, s.Holidays, s.PrewarmMinutes, s.FinishMinutes, s.LoadAtOpen, s.UpdatedAt) =
                (name, body.Enabled ?? s.Enabled, scope, models, zone, windows, holidays, prewarm, finish, body.LoadAtOpen ?? s.LoadAtOpen, clock.GetUtcNow());
            return null;
        }
    }
}
