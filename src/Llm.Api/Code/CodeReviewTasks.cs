// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Code.ChangeReports;
using Llm.Api.Compliance;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Code;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

using Branding;
namespace Llm.Api.Code;

/// <summary>A code review task as it is written: the whole of it each time.</summary>
public sealed record CodeReviewTaskBody(string? Name = null, string? Preset = null, string? Prompt = null, string? SkillMode = null, Guid[]? SkillIds = null, string[]? PackIds = null, Guid? ScopeId = null,
    string? Model = null, ReviewRepo[]? Repos = null, string? DefaultRef = null, string? Mode = null, bool Shared = false,
    ReviewPeriod? Period = null, string? Engine = null, AgentLimits? Limits = null);

/// <summary>
/// Code review tasks and their runs (Code review). A task is its owner's; a shared one is seen, and run as themselves, by
/// everyone who may run reviews. A run and what it found are its person's. A reviews admin sees everything.
/// </summary>
public static partial class CodeReviewTasks
{
    public const int MostRepositories = SecurityBatches.MostRepositories;
    public const int MostPacks = 10;
    /// <summary>The runs of one person that may wait their turn.</summary>
    public const int MostWaiting = 5;

    public static void MapCodeReviewTasks(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/code/code-review").RequireFeature("code-studio").PersonOnly();
        g.MapGet("/tasks", ListAsync);
        g.MapPost("/tasks", CreateAsync).RequirePermission(Core.Access.Permissions.ReviewRun);
        g.MapGet("/tasks/{id:guid}", GetAsync);
        g.MapPut("/tasks/{id:guid}", UpdateAsync).RequirePermission(Core.Access.Permissions.ReviewRun);
        g.MapDelete("/tasks/{id:guid}", DeleteAsync);
        g.MapPost("/tasks/{id:guid}/run", RunAsync).RequirePermission(Core.Access.Permissions.ReviewRun);
        g.MapGet("/skills", SkillsAsync);
        g.MapGet("/agent", (AgentSandbox sandbox) => Results.Ok(new { problem = sandbox.Unavailable(), limits = new AgentLimits() }));
        MapSuggestions(g);
        g.MapGet("/runs", RunsAsync);
        g.MapGet("/runs/loose", LooseAsync);
        g.MapGet("/runs/{id:guid}", RunGetAsync);
        g.MapDelete("/runs/{id:guid}", RunDeleteAsync);
        g.MapGet("/runs/{id:guid}/report", ReportAsync);
        g.MapGet("/runs/{id:guid}/transcript", TranscriptAsync);
        g.MapGet("/runs/{id:guid}/export", ExportAsync);
    }

    private static async Task<AppUser> Me(ClaimsPrincipal p, UserManager<AppUser> users) => (await users.GetUserAsync(p))!;

    // --- what a task may be ------------------------------------------------------------------

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_./+\-]{0,249}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RefShape();

    [GeneratedRegex(@"\A[0-9a-fA-F]{7,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CommitShape();

    [GeneratedRegex(@"\A[A-Za-z0-9_.][A-Za-z0-9_.\-]*(/[A-Za-z0-9_.][A-Za-z0-9_.\-]*)+\z", RegexOptions.CultureInvariant)]
    private static partial Regex PathShape();

    /// <summary>Why a branch, tag or commit will not do, or null: what core-intel takes (never an option, a range or a reflog entry).</summary>
    public static string? RefProblem(string? kind, string name) =>
        kind == ReviewRepo.CommitId && !CommitShape().IsMatch(name) ? $"{Shown(name)} is not a commit id (7 to 64 hex digits)."
        : !RefShape().IsMatch(name) || name.Contains("..", StringComparison.Ordinal) || name.Contains("//", StringComparison.Ordinal) || name.EndsWith('/') || name.EndsWith(".lock", StringComparison.Ordinal)
            ? $"{Shown(name)} is not a branch, tag or commit."
            : null;

    /// <summary>Why an agentic review's limits will not do, or null. What the sandbox's container has holds them too, whatever they say.</summary>
    public static string? LimitsProblem(AgentLimits l)
    {
        static string? Out(string what, long value, long least, long most, string unit = "") =>
            value < least || value > most ? string.Create(CultureInfo.InvariantCulture, $"{what} {least:N0} to {most:N0}{unit}.") : null;
        return Out("An agentic review takes", l.MaxTurns, 1, 500, " turns") ?? Out("An agentic review takes", l.MaxSeconds, 30, 14_000, " seconds")
            ?? Out("An agentic review uses", l.MaxTokens, 10_000, 50_000_000, " tokens") ?? (l.MaxCost is <= 0 or > 100_000 ? "A review's cost is more than 0, and 100,000 at most; leave it empty for no limit of its own." : null)
            ?? Out("Its sandbox has", l.Cpus, 1, 16, " processors") ?? Out("Its sandbox has", l.MemoryMb, 256, 32_768, " MB of memory") ?? Out("Its sandbox writes", l.DiskMb, 64, 16_384, " MB")
            ?? (l.WallSeconds < l.MaxSeconds + 30 || l.WallSeconds > 14_400 ? "The sandbox's clock runs at least 30 seconds longer than the agent's own time, and 14,400 seconds at most." : null);
    }

    private static string Shown(string s) => "\"" + (s.Length > 80 ? s[..80] + "…" : s) + "\"";

    /// <summary>A ref or a boundary as it is kept, or why it will not do.</summary>
    private static (string? Kind, string? Name, string? Problem) At(string? kind, string? name, string[] kinds, string problem)
    {
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        kind = name is null ? null : string.IsNullOrWhiteSpace(kind) ? kinds[0] : kind.Trim().ToLowerInvariant();
        return name is null ? (null, null, null) : !kinds.Contains(kind) ? (null, null, problem) : (kind, name, RefProblem(kind, name));
    }

    /// <summary>The repositories as they are kept, or why one will not do. <paramref name="bounded"/>: each may have a boundary of its own (a change report).</summary>
    public static (List<ReviewRepo> Repos, string? Problem) Repositories(IReadOnlyList<ReviewRepo?>? asked, bool bounded)
    {
        var repos = new List<ReviewRepo>();
        foreach (var r in asked ?? [])
        {
            if (r is null || r.Host?.Trim().ToLowerInvariant() is not (null or "" or ReviewRepo.GitLab))
            {
                return (repos, "A code review reads the repositories of the connected GitLab, and no others.");
            }
            var project = (r.Project ?? "").Trim().Trim('/');
            if (project.Length is 0 or > 480)
            {
                return (repos, "Name each repository, in 480 characters at most.");
            }
            if (!PathShape().IsMatch(project))
            {
                return (repos, $"{Shown(project)} is not a repository's path, as group/project.");
            }
            var (kind, name, wrong) = At(r.RefKind, r.Ref, [ReviewRepo.Branch, ReviewRepo.Tag, ReviewRepo.CommitId], "A ref is a branch, a tag or a commit.");
            var (fromKind, from, wrongFrom) = At(r.FromKind, r.From, [ReviewRepo.Tag, ReviewRepo.CommitId], "What a repository's changes are counted from is a tag or a commit.");
            if ((wrong ?? wrongFrom) is { } refused)
            {
                return (repos, refused);
            }
            if (from is not null && !bounded)
            {
                return (repos, "Only a change report counts a repository's changes from a tag or a commit.");
            }
            // Which commits they are, a run finds out: never taken from whoever asks.
            var kept = new ReviewRepo(ReviewRepo.GitLab, project, kind, name, FromKind: fromKind, From: from);
            if (!repos.Any(x => x with { Project = kept.Project } == kept && string.Equals(x.Project, kept.Project, StringComparison.OrdinalIgnoreCase)))
            {
                repos.Add(kept);
            }
        }
        return repos.Count is 0 or > MostRepositories ? (repos, $"A review reads 1 to {MostRepositories} repositories.") : (repos, null);
    }

    /// <summary>Why a change report's period will not do, or null: one of the three ways.</summary>
    public static string? PeriodProblem(ReviewPeriod p) =>
        (p.Days is null ? 0 : 1) + (p.From is null && p.To is null ? 0 : 1) + (p.SinceRef is null ? 0 : 1) != 1 ? "Say what it covers in one way: the last days, from one date to another, or since a branch, tag or commit."
        : p.Days is { } days ? days is >= 1 and <= ReviewPeriod.MostDays ? null : $"It covers 1 to {ReviewPeriod.MostDays} days."
        : p.SinceRef is { } from ? RefProblem(null, from)
        : p.From is not { } first || p.To is not { } last ? "Give both dates, the first and the last."
        : last < first ? "Its last date is before its first."
        : last.DayNumber - first.DayNumber >= ReviewPeriod.MostDays ? $"It covers {ReviewPeriod.MostDays} days at most."
        : first.Year < 1971 || last.Year > 2098 ? "Those are not dates of commits." : null;

    /// <summary>The body written onto the task, or the problem with it.</summary>
    private static async Task<IResult?> ApplyAsync(CodeReviewTask t, CodeReviewTaskBody body, AppUser me, IServiceProvider services, CancellationToken ct)
    {
        static IResult Bad(string field, string why) => AuthEndpoints.Problem(400, field, why);
        var db = services.GetRequiredService<AppDbContext>();
        var access = services.GetRequiredService<AccessService>();
        var name = (body.Name ?? "").Trim();
        if (name.Length is 0 or > 200)
        {
            return Bad("name", "Name it, in 200 characters at most.");
        }
        var preset = body.Preset ?? CodeReviewTask.Security;
        if (preset is not (CodeReviewTask.Security or CodeReviewTask.ChangeReport or CodeReviewTask.Custom))
        {
            return Bad("preset", "The preset is security, change-report or custom.");
        }
        if (preset == CodeReviewTask.ChangeReport && await services.GetRequiredService<ChangeReportAccess>().RunRefusalAsync(me, ct) is { } notTheirs)
        {
            return AuthEndpoints.Problem(403, "preset", notTheirs);
        }
        var mode = body.Mode ?? CodeReviewTask.Together;
        if (mode is not (CodeReviewTask.Together or CodeReviewTask.Separate))
        {
            return Bad("mode", "The repositories are reviewed together or separate.");
        }
        var engine = body.Engine ?? CodeReviewTask.Quick;
        if (engine is not (CodeReviewTask.Quick or CodeReviewTask.Agentic))
        {
            return Bad("engine", "The engine is quick or agentic.");
        }
        var limits = body.Limits ?? new AgentLimits();
        if (engine == CodeReviewTask.Agentic && preset == CodeReviewTask.ChangeReport)
        {
            return Bad("engine", "A change report is made from the history in fixed steps: it has no agentic engine.");
        }
        if (engine == CodeReviewTask.Agentic && LimitsProblem(limits) is { } tooFar)
        {
            return Bad("limits", tooFar);
        }
        var prompt = (body.Prompt ?? "").Trim();
        var skills = (body.SkillIds ?? []).Distinct().ToList();
        var packs = (body.PackIds ?? []).Select(p => (p ?? "").Trim()).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (prompt.Length > 8_000 || (preset == CodeReviewTask.Custom && prompt.Length == 0))
        {
            return Bad("prompt", "Say what to look for, in 8000 characters at most.");
        }
        var skillMode = body.SkillMode ?? CodeReviewTask.AutoSkills;
        if (skillMode is not (CodeReviewTask.AutoSkills or CodeReviewTask.FixedSkills))
        {
            return Bad("skillMode", "The skills are auto (the model chooses, beside those named) or fixed (those named alone).");
        }
        if (skills.Count > 0 && ReviewSkills.Named(await SkillEndpoints.UsableAsync(me, access, db, ct), skills, prompt).Problem is { } problem)
        {
            return Bad("skillIds", problem);
        }
        if (preset == CodeReviewTask.Custom)
        {
            if (packs.Count > MostPacks)
            {
                return Bad("packIds", $"Use at most {MostPacks} packs.");
            }
            var there = await db.CoreIntelSources.AsNoTracking().Where(s => s.Kind == Core.CoreIntel.SourceKinds.Pack && s.Present && packs.Contains(s.Name)).Select(s => s.Name).ToListAsync(ct);
            if (packs.Except(there).FirstOrDefault() is { } missing)
            {
                return Bad("packIds", $"No pack named {Shown(missing)} is installed.");
            }
        }
        else if (packs.Count > 0)
        {
            // Said, not dropped: whoever set them would think the security review used them.
            return Bad("packIds", "Only the custom preset takes packs: the others bring their own.");
        }
        if (preset != CodeReviewTask.ChangeReport && body.Period is not null)
        {
            return Bad("period", "Only a change report has a period.");
        }
        var period = preset == CodeReviewTask.ChangeReport ? body.Period ?? new ReviewPeriod(Days: ReviewPeriod.DefaultDays) : null;
        if (period is not null)
        {
            period = period with { SinceRef = string.IsNullOrWhiteSpace(period.SinceRef) ? null : period.SinceRef.Trim() };
            if (PeriodProblem(period) is { } noPeriod)
            {
                return Bad("period", noPeriod);
            }
        }
        if (body.ScopeId is { } scope && await services.GetRequiredService<CoreIntel.ScopeService>().FindAsync(me, scope.ToString(), "a code review task", ct) is null)
        {
            return Bad("scopeId", CoreIntel.ScopeService.NoSuchScope);
        }
        var model = string.IsNullOrWhiteSpace(body.Model) ? null : body.Model.Trim();
        // The one it has may stay while it is away: saving a task's name never fails over it.
        if (model is not null && model != t.Model && model.Length <= 200)
        {
            try
            {
                await SecurityReview.ModelAsync(services, me, model, ct);
            }
            catch (ReviewException ex)
            {
                return Bad("model", ex.Message);
            }
        }
        if (model is { Length: > 200 })
        {
            return Bad("model", "A model's name has at most 200 characters.");
        }
        var (repos, wrong) = Repositories(body.Repos, preset == CodeReviewTask.ChangeReport);
        if (wrong is not null)
        {
            return Bad("repos", wrong);
        }
        var defaultRef = string.IsNullOrWhiteSpace(body.DefaultRef) ? null : body.DefaultRef.Trim();
        if (defaultRef is not null && RefProblem(null, defaultRef) is { } refused)
        {
            return Bad("defaultRef", refused);
        }
        (t.Name, t.Preset, t.Mode, t.Prompt, t.SkillMode, t.SkillIds, t.PackIds, t.ScopeId, t.Model) = (name, preset, mode, prompt, skillMode, skills, packs, body.ScopeId, model);
        t.Period = period?.Write();
        (t.Engine, t.Limits) = (engine, engine == CodeReviewTask.Agentic ? limits.Write() : "{}");
        (t.Repos, t.DefaultRef, t.Shared, t.UpdatedAt) = (ReviewRepo.Write(repos), defaultRef, body.Shared, services.GetRequiredService<TimeProvider>().GetUtcNow());
        return null;
    }

    // --- tasks -------------------------------------------------------------------------------

    /// <summary>The tasks the person sees: theirs; shared ones, when they may run reviews; every one, for a reviews admin.</summary>
    private static async Task<(IQueryable<CodeReviewTask> Tasks, bool All)> SeenAsync(AppUser me, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var all = await access.MayAsync(me, Core.Access.Permissions.ReviewsAdmin, ct);
        var runs = await access.MayAsync(me, Core.Access.Permissions.ReviewRun, ct);
        return (db.CodeReviewTasks.Where(t => all || t.OwnerId == me.Id || (runs && t.Shared)), all);
    }

    /// <summary>The open findings of these runs by severity (the security preset's; the others keep none).</summary>
    private static async Task<Dictionary<Guid, Dictionary<string, int>>> OpenAsync(AppDbContext db, IReadOnlyCollection<Guid> batches, CancellationToken ct) =>
        (await db.SecurityFindings.AsNoTracking().Where(f => f.Verified != false && f.State == SecurityFinding.Open)
            .Join(db.SecurityScans.Where(s => s.BatchId != null && batches.Contains(s.BatchId.Value)), f => f.ScanId, s => s.Id, (f, s) => new { s.BatchId, f.Severity })
            .GroupBy(x => new { x.BatchId, x.Severity }).Select(g => new { g.Key.BatchId, g.Key.Severity, N = g.Count() }).ToListAsync(ct))
        .GroupBy(x => x.BatchId!.Value).ToDictionary(g => g.Key, g => g.ToDictionary(x => x.Severity, x => x.N));

    private static object View(CodeReviewTask t, AppUser me, string? owner, CodeReviewRun? last, Dictionary<string, int>? open) => new
    {
        t.Id, t.Name, t.Preset, t.Prompt, t.SkillMode, t.SkillIds, t.PackIds, t.ScopeId, t.Model, repos = ReviewRepo.Read(t.Repos), t.DefaultRef, t.Mode, t.Engine, limits = AgentLimits.Read(t.Limits), period = ReviewPeriod.Read(t.Period), t.Shared,
        t.CreatedAt, t.UpdatedAt, mine = t.OwnerId == me.Id, owner,
        lastRun = last is null ? null : new { last.Id, last.Status, last.Step, last.Error, last.Trigger, last.CreatedAt, last.FinishedAt, open = open ?? [] },
    };

    private static async Task<List<object>> ViewsAsync(List<CodeReviewTask> tasks, AppUser me, bool all, AppDbContext db, CancellationToken ct)
    {
        var ids = tasks.Select(t => t.Id).ToList();
        // Of a shared task, the person's own last run: another's findings are not theirs to see.
        var newest = await db.CodeReviewRuns.AsNoTracking().Where(r => r.TaskId != null && ids.Contains(r.TaskId.Value) && (all || r.UserId == me.Id))
            .GroupBy(r => r.TaskId).Select(g => g.OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).First().Id).ToListAsync(ct);
        var last = await db.CodeReviewRuns.AsNoTracking().Where(r => newest.Contains(r.Id)).ToDictionaryAsync(r => r.TaskId!.Value, ct);
        var open = await OpenAsync(db, [.. last.Values.Select(r => r.BatchId).OfType<Guid>()], ct);
        var owners = tasks.Select(t => t.OwnerId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => owners.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName == "" ? u.UserName : u.DisplayName, ct);
        return [.. tasks.Select(t => View(t, me, names.GetValueOrDefault(t.OwnerId), last.GetValueOrDefault(t.Id), last.GetValueOrDefault(t.Id)?.BatchId is { } b ? open.GetValueOrDefault(b) : null))];
    }

    private static async Task<IResult> ListAsync(ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        var (seen, all) = await SeenAsync(me, db, access, ct);
        return Results.Ok(await ViewsAsync(await seen.AsNoTracking().OrderByDescending(t => t.UpdatedAt).Take(500).ToListAsync(ct), me, all, db, ct));
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        var (seen, all) = await SeenAsync(me, db, access, ct);
        return await seen.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) is { } t ? Results.Ok((await ViewsAsync([t], me, all, db, ct))[0]) : Results.NotFound();
    }

    private static async Task<IResult> CreateAsync(CodeReviewTaskBody body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, Audit audit, HttpContext http, CancellationToken ct)
    {
        var me = await Me(p, users);
        var t = new CodeReviewTask { OwnerId = me.Id, Name = "" };
        if (await ApplyAsync(t, body, me, http.RequestServices, ct) is { } problem)
        {
            return problem;
        }
        db.CodeReviewTasks.Add(t);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("code-review.task.create", t.Name, detail: Said(t));
        return Results.Created($"/api/code/code-review/tasks/{t.Id}", (await ViewsAsync([t], me, false, db, ct))[0]);
    }

    /// <summary>What an audit entry says of a task: its preset, repositories and whether it is shared.</summary>
    private static string Said(CodeReviewTask t) =>
        $"{t.Preset}, {(t.Engine == CodeReviewTask.Agentic ? "agentic, " : "")}{t.Mode}: {string.Join(", ", ReviewRepo.Read(t.Repos).Select(CodeReviewRuns.Name))}{(t.Shared ? "; shared" : "")}";

    /// <summary>Changed by its owner alone.</summary>
    private static async Task<IResult> UpdateAsync(Guid id, CodeReviewTaskBody body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, Audit audit, HttpContext http,
        CancellationToken ct)
    {
        var me = await Me(p, users);
        var (seen, all) = await SeenAsync(me, db, access, ct);
        if (await seen.SingleOrDefaultAsync(t => t.Id == id, ct) is not { } t)
        {
            return Results.NotFound();
        }
        if (t.OwnerId != me.Id)
        {
            return AuthEndpoints.Problem(403, "task", "Only its owner changes it.");
        }
        if (await ApplyAsync(t, body, me, http.RequestServices, ct) is { } problem)
        {
            return problem;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("code-review.task.update", t.Name, detail: Said(t));
        return Results.Ok((await ViewsAsync([t], me, all, db, ct))[0]);
    }

    private static async Task<IResult> DeleteAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        var (seen, all) = await SeenAsync(me, db, access, ct);
        if (await seen.SingleOrDefaultAsync(t => t.Id == id, ct) is not { } t)
        {
            return Results.NotFound();
        }
        if (t.OwnerId != me.Id && !all)
        {
            return AuthEndpoints.Problem(403, "task", "Only its owner or a reviews admin deletes it.");
        }
        if (await db.CodeReviewRuns.AnyAsync(r => r.TaskId == id && (r.Status == CodeReviewRun.Queued || r.Status == CodeReviewRun.Running), ct))
        {
            return AuthEndpoints.Problem(409, "running", "It is running: delete it once its run ends.");
        }
        // Its runs are kept, as runs of no task: what they found still stands.
        db.CodeReviewTasks.Remove(t);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("code-review.task.delete", t.Name);
        return Results.NoContent();
    }

    private static async Task<IResult> RunAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CoreIntelMcp coreIntel, CodeReviewRuns engine, TimeProvider clock,
        ChangeReportAccess reports, Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        var (seen, _) = await SeenAsync(me, db, access, ct);
        if (await seen.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) is not { } t)
        {
            return Results.NotFound();
        }
        if (t.Preset == CodeReviewTask.ChangeReport && await reports.RunRefusalAsync(me, ct) is { } refused)
        {
            await audit.WriteAsync("code-review.start", t.Name, success: false, detail: refused);
            return AuthEndpoints.Problem(403, "preset", refused);
        }
        if (ReviewRepo.Read(t.Repos).Count == 0)
        {
            return AuthEndpoints.Problem(409, "repos", "It has no repositories: choose them first.");
        }
        if (!coreIntel.Enabled)
        {
            return AuthEndpoints.Problem(503, "core-intel", $"{Brand.CoreIntel} is not set up here: it reads the code for reviews.");
        }
        var going = await db.CodeReviewRuns.AsNoTracking().Where(r => r.UserId == me.Id && (r.Status == CodeReviewRun.Queued || r.Status == CodeReviewRun.Running)).Select(r => r.TaskId).ToListAsync(ct);
        if (going.Contains(id))
        {
            return AuthEndpoints.Problem(409, "running", "It is running already: wait for that run to end.");
        }
        if (going.Count > MostWaiting)
        {
            return AuthEndpoints.Problem(429, "busy", $"{MostWaiting} of your code reviews wait their turn already: wait for one to end.");
        }
        var run = CodeReviewRuns.Of(t, me.Id, CodeReviewRun.Manual, clock.GetUtcNow());
        db.CodeReviewRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("code-review.start", t.Name, detail: string.Join(", ", ReviewRepo.Read(run.Repos).Select(CodeReviewRuns.Name)));
        await engine.StartWaitingAsync(ct);
        return Results.Accepted($"/api/code/code-review/runs/{run.Id}", new { run.Id });
    }

    /// <summary>The skills a task may name, for its page: each with whether the model may choose it by itself, and why it cannot be used when it cannot.</summary>
    private static async Task<IResult> SkillsAsync(ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        return Results.Ok((await SkillEndpoints.UsableAsync(me, access, db, ct)).Select(s => new
        {
            s.Id, s.Name, s.Title, s.Description, from = s.UserId == me.Id ? "yours" : s.BuiltIn ? "arena" : s.ServerId is not null ? "plugin" : s.Sharing == Core.Chat.SkillSharing.Groups ? "group" : "company",
            auto = ReviewSkills.MayChoose(s), problem = SkillLibrary.Use(s, null, "").Problem,
        }));
    }

    // --- runs --------------------------------------------------------------------------------

    private static object Brief(CodeReviewRun r, AppUser me, string? task, string? by, Dictionary<string, int>? open) => new
    {
        r.Id, r.TaskId, task = task ?? r.Title, r.Preset, r.Status, r.Step, r.Model, r.Mode, r.Engine, r.ExitReason, period = ReviewPeriod.Read(r.Period), repos = ReviewRepo.Read(r.Repos), r.BatchId, r.ReportId, r.PromptTokens, r.CompletionTokens, r.Error, r.Trigger,
        r.CreatedAt, r.StartedAt, r.FinishedAt, by, mine = r.UserId == me.Id, open = open ?? [],
    };

    public const int RunsAPage = 100;

    /// <summary>The runs of no task, by where they came from: earlier (the security reviews from before the tasks) and other (an automation's, a deleted task's).</summary>
    private static IQueryable<CodeReviewRun> Loose(IQueryable<CodeReviewRun> runs, bool earlier) =>
        runs.Where(r => r.TaskId == null && (r.Trigger == CodeReviewRun.Earlier) == earlier);

    private static async Task<IResult> LooseAsync(ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        var all = await access.MayAsync(me, Core.Access.Permissions.ReviewsAdmin, ct);
        var mine = db.CodeReviewRuns.AsNoTracking().Where(r => all || r.UserId == me.Id);
        return Results.Ok(new { earlier = await Loose(mine, true).CountAsync(ct), other = await Loose(mine, false).CountAsync(ct) });
    }

    /// <summary>
    /// The person's runs (a reviews admin: everyone's), newest first: one task's with ?task=, those of no task with ?from=earlier
    /// or ?from=other; <see cref="RunsAPage"/> at a time, the next with ?skip=.
    /// </summary>
    private static async Task<IResult> RunsAsync(Guid? task, string? from, int? skip, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        var all = await access.MayAsync(me, Core.Access.Permissions.ReviewsAdmin, ct);
        if (from is not (null or "earlier" or "other"))
        {
            return AuthEndpoints.Problem(400, "from", "The runs of no task are from earlier (before there were tasks) or other.");
        }
        var seen = db.CodeReviewRuns.AsNoTracking().Where(r => (all || r.UserId == me.Id) && (task == null || r.TaskId == task));
        var list = await (from is null ? seen : Loose(seen, from == "earlier")).OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id).Skip(Math.Max(0, skip ?? 0)).Take(RunsAPage).ToListAsync(ct);
        var (tasks, people) = (list.Select(r => r.TaskId).OfType<Guid>().Distinct().ToList(), list.Select(r => r.UserId).Distinct().ToList());
        var names = await db.CodeReviewTasks.AsNoTracking().Where(t => tasks.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var by = await db.Users.AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName == "" ? u.UserName : u.DisplayName, ct);
        var open = await OpenAsync(db, [.. list.Select(r => r.BatchId).OfType<Guid>()], ct);
        return Results.Ok(list.Select(r => Brief(r, me, r.TaskId is { } t ? names.GetValueOrDefault(t) : null, by.GetValueOrDefault(r.UserId), r.BatchId is { } b ? open.GetValueOrDefault(b) : null)));
    }

    private static async Task<(CodeReviewRun Run, AppUser Me)?> RunSeenAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        return await db.CodeReviewRuns.SingleOrDefaultAsync(r => r.Id == id, ct) is { } r && (r.UserId == me.Id || await access.MayAsync(me, Core.Access.Permissions.ReviewsAdmin, ct)) ? (r, me) : null;
    }

    private static Task<List<SecurityScan>> ScansAsync(AppDbContext db, CodeReviewRun r, CancellationToken ct) =>
        db.SecurityScans.AsNoTracking().Include(s => s.Findings).Where(s => s.BatchId != null && s.BatchId == r.BatchId).OrderBy(s => s.CreatedAt).ToListAsync(ct);

    private static Dictionary<string, int> Open(IEnumerable<SecurityFinding> findings) =>
        findings.Where(f => f.Verified != false && f.State == SecurityFinding.Open).GroupBy(f => f.Severity).ToDictionary(g => g.Key, g => g.Count());

    private static async Task<IResult> RunGetAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        if (await RunSeenAsync(id, p, users, db, access, ct) is not var (r, me))
        {
            return Results.NotFound();
        }
        var scans = await ScansAsync(db, r, ct);
        var task = await db.CodeReviewTasks.AsNoTracking().Where(t => t.Id == r.TaskId).Select(t => t.Name).SingleOrDefaultAsync(ct);
        var by = await db.Users.AsNoTracking().Where(u => u.Id == r.UserId).Select(u => u.DisplayName == "" ? u.UserName : u.DisplayName).SingleOrDefaultAsync(ct);
        return Results.Ok(new
        {
            run = Brief(r, me, task, by, Open(scans.SelectMany(s => s.Findings))), r.Summary, r.Prompt, skills = RunSkills.Read(r.Skills),
            limits = r.Engine == CodeReviewTask.Agentic ? AgentLimits.Read(r.Limits) : null, checklist = r.Checklist is { } steps ? JsonNode.Parse(steps) : null,
            transcript = await db.CodeReviewTranscripts.AnyAsync(t => t.RunId == id, ct),
            // What its repositories' security reviews share, and every finding, the worst first.
            across = scans.Count > 1 ? SecurityCross.Of(scans) : null,
            findings = Findings(scans).Take(2_000).Select(x => new
            {
                x.Finding.Id, scanId = x.Scan.Id, x.Scan.Project, x.Scan.Ref, x.Finding.Kind, x.Finding.Path, x.Finding.Line, x.Finding.Cwe, x.Finding.CweTitle, x.Finding.Severity, x.Finding.Title, x.Finding.Exploited, x.Finding.State, x.Finding.FoundBy,
            }),
            scans = scans.Select(s => new { s.Id, s.Project, s.Ref, s.Commit, s.Status, s.Step, s.Error, s.CreatedAt, s.FinishedAt, open = Open(s.Findings) }),
        });
    }

    /// <summary>What the agent of a run did, message by message: with the code it read in it, so for whom the run is and the reviews admins alone.</summary>
    private static async Task<IResult> TranscriptAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct) =>
        await RunSeenAsync(id, p, users, db, access, ct) is null || await db.CodeReviewTranscripts.AsNoTracking().SingleOrDefaultAsync(t => t.RunId == id, ct) is not { } t
            ? Results.NotFound() : Results.Ok(new { t.Cut, sessions = JsonNode.Parse(t.Messages) });

    /// <summary>A change report as it may be read now: whose data may no longer be processed is not in it, and the judgement of who turned that off is not, whenever it was written.</summary>
    public static async Task<ReadReport?> ReadReportAsync(AppDbContext db, Guid run, CancellationToken ct)
    {
        if (await db.ChangeReports.AsNoTracking().Include(r => r.People).SingleOrDefaultAsync(r => r.RunId == run, ct) is not { } report)
        {
            return null;
        }
        // One written before someone had an account here has them by their address alone: what they chose holds for it too.
        var (people, addresses) = (report.People.Select(p => p.UserId).OfType<Guid>().Distinct().ToList(), report.People.Where(p => p.UserId is null).Select(p => p.Email.ToUpperInvariant()).Distinct().ToList());
        var said = await db.Users.AsNoTracking().Where(u => people.Contains(u.Id) || (u.NormalizedEmail != null && addresses.Contains(u.NormalizedEmail)))
            .Where(u => u.ProcessingRestrictedAt != null || u.CodeMetricsOffAt != null).Select(u => new { u.Id, u.NormalizedEmail, Restricted = u.ProcessingRestrictedAt != null }).ToListAsync(ct);
        bool? Restricted(Guid? user, string email) => said.FirstOrDefault(u => user is { } id ? u.Id == id : string.Equals(u.NormalizedEmail, email, StringComparison.OrdinalIgnoreCase))?.Restricted;
        report.People.RemoveAll(p => Restricted(p.UserId, p.Email) == true);
        var read = ReadReport.Of(report);
        return read with { People = [.. read.People.Select(p => Restricted(p.UserId, p.Email) is null ? p : p with { Facts = p.Facts with { Assessment = new([], [], null, ChangeReporter.TurnedOff) } })] };
    }

    /// <summary>A run's change report: who changed what. Only for whom the setting lets read one, each read in the audit log.</summary>
    private static async Task<IResult> ReportAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, ChangeReportAccess reports, Audit audit, CancellationToken ct)
    {
        if (await RunSeenAsync(id, p, users, db, access, ct) is not var (r, me))
        {
            return Results.NotFound();
        }
        if (await reports.ReadRefusalAsync(me, r, ct) is { } refused)
        {
            await audit.WriteAsync("code-review.report.read", $"run {id}", success: false, detail: refused);
            return AuthEndpoints.Problem(403, "report", refused);
        }
        if (await ReadReportAsync(db, id, ct) is not { } report)
        {
            return Results.NotFound();
        }
        await audit.WriteAsync("code-review.report.read", $"run {id}", detail: $"{report.People.Count} entries about people");
        return Results.Ok(ChangeReportWriter.View(report, 100));
    }

    private static async Task<IResult> RunDeleteAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, Scorecard.PersonMetrics metrics, Audit audit, CancellationToken ct)
    {
        if (await RunSeenAsync(id, p, users, db, access, ct) is not var (r, me))
        {
            return Results.NotFound();
        }
        if (r.Status == CodeReviewRun.Running)
        {
            return AuthEndpoints.Problem(409, "running", "It is running: delete it once it ends.");
        }
        if (r.Trigger == CodeReviewRun.Earlier && !await access.MayAsync(me, Core.Access.Permissions.ReviewsAdmin, ct))
        {
            return AuthEndpoints.Problem(403, "earlier", "A review from before the tasks is kept as a record: who manages all reviews may delete it.");
        }
        var measured = await db.ChangeReports.Where(x => x.RunId == id && x.Counts).SelectMany(x => x.People).Where(x => x.UserId != null).Select(x => x.UserId!.Value).Distinct().ToListAsync(ct);
        // Its repositories' reviews go with it, as a batch's do.
        db.CodeReviewRuns.Remove(r);
        if (await db.SecurityBatches.SingleOrDefaultAsync(b => b.Id == r.BatchId, ct) is { } batch)
        {
            db.SecurityBatches.Remove(batch);
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("code-review.delete", $"run {id}");
        if (measured.Count > 0)
        {
            // No number stays whose evidence is gone.
            await metrics.MeasureAsync(measured, ct);
        }
        return Results.NoContent();
    }

    private static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A finished run as a file: md (the report, then the findings), csv (the findings) or json; labelled and marked as every export is.</summary>
    private static async Task<IResult> ExportAsync(Guid id, string? format, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, ExportMarks marks, ChangeReportAccess reports, Audit audit,
        CancellationToken ct)
    {
        if (await RunSeenAsync(id, p, users, db, access, ct) is not var (r, me))
        {
            return Results.NotFound();
        }
        var kind = (format ?? "md").ToLowerInvariant();
        if (kind is not ("md" or "csv" or "json"))
        {
            return AuthEndpoints.Problem(400, "format", "The format is md, csv or json.");
        }
        if (r.Status is not (CodeReviewRun.Done or CodeReviewRun.Stopped))
        {
            return AuthEndpoints.Problem(409, "run", "Only a run that has something to say is exported: this one failed, or goes on.");
        }
        ReadReport? report = null;
        if (r.Preset == CodeReviewTask.ChangeReport)
        {
            if (await reports.ReadRefusalAsync(me, r, ct) is { } refused)
            {
                await audit.WriteAsync("code-review.export", $"run {id}", success: false, detail: refused);
                return AuthEndpoints.Problem(403, "report", refused);
            }
            if ((report = await ReadReportAsync(db, id, ct)) is null)
            {
                return Results.NotFound();
            }
        }
        if (kind == "csv" && r.Preset == CodeReviewTask.Custom)
        {
            return AuthEndpoints.Problem(400, "format", "This review wrote a report, not a list of findings: export it as Markdown or JSON.");
        }
        var scans = await ScansAsync(db, r, ct);
        var name = await db.CodeReviewTasks.AsNoTracking().Where(t => t.Id == r.TaskId).Select(t => t.Name).SingleOrDefaultAsync(ct) ?? r.Title ?? "Code review";
        var label = marks.Label(me.DisplayName.Length > 0 ? me.DisplayName : me.UserName!);
        var (text, type) = kind switch
        {
            "csv" when report is not null => (ChangeReportWriter.Csv(report), "text/csv; charset=utf-8"),
            "json" when report is not null => (JsonSerializer.Serialize(new { label, task = name, run = r.Id, r.Model, r.Trigger, r.CreatedAt, r.FinishedAt, report = ChangeReportWriter.View(report, int.MaxValue) }, Indented),
                "application/json; charset=utf-8"),
            _ when report is not null => (ChangeReportWriter.Markdown(report, name, r.Model, label), "text/markdown; charset=utf-8"),
            "csv" => (SecurityBatches.Csv(scans), "text/csv; charset=utf-8"),
            "json" => (JsonSerializer.Serialize(new
            {
                label, task = name, r.Id, r.Preset, r.Mode, r.Engine, r.Status, r.ExitReason, r.Model, r.Trigger, r.CreatedAt, r.FinishedAt, repos = ReviewRepo.Read(r.Repos), r.Prompt, skills = RunSkills.Read(r.Skills), r.Summary, note = r.Error,
                findings = Findings(scans).Select(x => new
                {
                    x.Scan.Project, x.Scan.Ref, x.Scan.Commit, x.Finding.Severity, x.Finding.Kind, x.Finding.Cwe, x.Finding.CweTitle, x.Finding.Title, x.Finding.Path, x.Finding.Line, code = x.Finding.SinkCode,
                    x.Finding.Source, x.Finding.Flow, x.Finding.Exploit, x.Finding.Fix, x.Finding.State, x.Finding.Why, x.Finding.Until, x.Finding.Exploited, x.Finding.FoundBy,
                }),
            }, Indented), "application/json; charset=utf-8"),
            _ => (Markdown(r, name, scans, label), "text/markdown; charset=utf-8"),
        };
        var file = $"code-review-{id.ToString()[..8]}.{kind}";
        var (bytes, _) = await marks.MarkAsync(Encoding.UTF8.GetBytes(text), kind, file, me, label, ct);
        await audit.WriteAsync("code-review.export", name, detail: $"run {id} as {kind}");
        return Results.File(bytes, type, file);
    }

    private static IEnumerable<(SecurityScan Scan, SecurityFinding Finding)> Findings(IEnumerable<SecurityScan> scans) =>
        scans.SelectMany(s => s.Findings.Where(SecurityCross.Counts).Select(f => (s, f))).OrderBy(x => SecurityCross.Rank(x.f.Severity)).ThenBy(x => x.s.Project, StringComparer.Ordinal).ThenBy(x => x.f.Path, StringComparer.Ordinal);

    private static string Markdown(CodeReviewRun r, string name, IReadOnlyList<SecurityScan> scans, string? label)
    {
        static string Cell(string s) => s.ReplaceLineEndings(" ").Replace("\\", "\\\\", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# {name.ReplaceLineEndings(" ")}\n\n");
        if (label is not null)
        {
            sb.Append(CultureInfo.InvariantCulture, $"_{label}_\n\n");
        }
        sb.Append(CultureInfo.InvariantCulture, $"{r.Preset}, {(r.Engine == CodeReviewTask.Agentic ? "agentic, " : "")}{r.Mode}; {r.Model}; {r.FinishedAt?.UtcDateTime:yyyy-MM-dd HH:mm} UTC\n\n| Repository | Ref | Commit |\n| --- | --- | --- |\n");
        foreach (var repo in ReviewRepo.Read(r.Repos))
        {
            sb.Append(CultureInfo.InvariantCulture, $"| {Cell(CodeReviewRuns.ProjectOf(repo))} | {Cell(repo.Ref ?? "the default branch")} | {repo.Commit ?? "not read"} |\n");
        }
        if (r.Prompt.Length > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"\nAsked: {r.Prompt.ReplaceLineEndings(" ")}\n");
        }
        var skills = RunSkills.Read(r.Skills);
        if (skills.Used is { Count: > 0 } used)
        {
            sb.Append(CultureInfo.InvariantCulture, $"\nSkills: {string.Join("; ", used.GroupBy(s => s.Name).Select(g => g.Key + (g.First().Pinned ? "" : $" (chosen for {string.Join(", ", g.Select(s => s.Repo).Distinct())})")))}.\n");
        }
        if (r.Error is { } note)
        {
            sb.Append(CultureInfo.InvariantCulture, $"\n> {note.ReplaceLineEndings(" ")}\n");
        }
        sb.Append(CultureInfo.InvariantCulture, $"\n{r.Summary?.Trim()}\n");
        var findings = Findings(scans).ToList();
        if (findings.Count > 0)
        {
            sb.Append("\n## Findings\n\n| Severity | Repository | Weakness | Where | State |\n| --- | --- | --- | --- | --- |\n");
            foreach (var (s, f) in findings)
            {
                sb.Append(CultureInfo.InvariantCulture, $"| {f.Severity} | {Cell(s.Project)} | {Cell($"{f.Cwe} {f.Title}".Trim())} | {Cell(f.Kind == SecurityFinding.Dependency ? f.SinkCode : $"{f.Path}:{f.Line}")} | {f.State} |\n");
            }
        }
        return sb.ToString();
    }
}
