// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Code.ChangeReports;
using Llm.Api.Operations;
using Llm.Core.Code;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using Branding;
namespace Llm.Api.Code;

/// <summary>
/// Runs code review tasks: a run waits its turn (one at a time for each person), reads each repository at the commit its
/// ref was when the run started, and is carried out by its preset: the security review as a batch of scans, the change
/// report (<see cref="ChangeReporter"/>), or the custom one (<see cref="CustomReview"/>); an agentic one by Code Arena in a
/// sandbox (CodeReviewRuns.Agentic.cs). Nothing runs by itself: someone runs a task, or an automation's flow asks.
/// </summary>
public sealed partial class CodeReviewRuns(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, SecurityReview security, AgentSandbox sandbox, AgentRelay relay,
    Gateway.ModelGateway gateway, IOptionsMonitor<AgentReviewOptions> agent, Replicas replicas, TimeProvider clock, ILogger<CodeReviewRuns> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    /// <summary>The name core-intel's tools take for a repository.</summary>
    public static string ProjectOf(ReviewRepo r) => r.Host == ReviewRepo.GitLab ? r.Project : $"{r.Host}:{r.Project}";

    /// <summary>A repository for people: its name and ref.</summary>
    public static string Name(ReviewRepo r) => ProjectOf(r) + (r.Ref is { Length: > 0 } f ? "@" + f : "");

    /// <summary>A new run of a task, its repositories as they are now, each without a ref of its own at the task's.</summary>
    public static CodeReviewRun Of(CodeReviewTask task, Guid person, string trigger, DateTimeOffset at) => new()
    {
        TaskId = task.Id, UserId = person, Title = task.Name, Preset = task.Preset, Prompt = task.Prompt, Model = task.Model, Mode = task.Mode, Engine = task.Engine, Limits = task.Limits, Period = task.Period, Trigger = trigger, CreatedAt = at,
        Repos = ReviewRepo.Write(ReviewRepo.Read(task.Repos).Select(r => r.Ref is null && task.DefaultRef is { } d ? r with { Ref = d } : r)),
    };

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // A run cut short by a restart says so; one still waiting its turn keeps it.
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().CodeReviewRuns.Where(r => r.Status == CodeReviewRun.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CodeReviewRun.Failed).SetProperty(x => x.Step, (string?)null).SetProperty(x => x.FinishedAt, clock.GetUtcNow())
                    .SetProperty(x => x.Error, "The app restarted while it ran: run it again."), cancellationToken);
            await RevokeLeftAsync(scope.ServiceProvider, cancellationToken);
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or Npgsql.NpgsqlException)
        {
            LogSweep(logger, ex);
        }
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                if (replicas.IsLeader)
                {
                    await StartWaitingAsync(stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                LogSweep(logger, ex);
            }
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Task> _going = new();

    /// <summary>A run's work here, to wait for (tests); done when it is not going on here.</summary>
    public Task Finished(Guid run) => _going.GetValueOrDefault(run) ?? Task.CompletedTask;

    /// <summary>The runs whose turn it is, started: the oldest waiting one of each person who has none running. Claimed in the database, so one replica runs it.</summary>
    public async Task StartWaitingAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var waiting = await db.CodeReviewRuns.AsNoTracking().Where(r => r.Status == CodeReviewRun.Queued).OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Select(r => new { r.Id, r.UserId }).Take(500).ToListAsync(ct);
        foreach (var r in waiting.DistinctBy(r => r.UserId))
        {
            var now = clock.GetUtcNow();
            if (await db.CodeReviewRuns.Where(x => x.Id == r.Id && x.Status == CodeReviewRun.Queued && !db.CodeReviewRuns.Any(o => o.UserId == r.UserId && o.Status == CodeReviewRun.Running))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CodeReviewRun.Running).SetProperty(x => x.StartedAt, now), ct) == 1)
            {
                // Entered before it starts, so its end never finds it missing.
                var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _going[r.Id] = Task.Run(async () =>
                {
                    await go.Task;
                    await CarryOutAsync(r.Id);
                }, CancellationToken.None);
                go.SetResult();
            }
        }
    }

    private async Task CarryOutAsync(Guid id)
    {
        var ct = lifetime.ApplicationStopping;
        try
        {
            await RunAsync(id, ct);
            await StartWaitingAsync(ct);
        }
        catch (Exception ex)
        {
            // The app is stopping, or the database is away: the next start says what became of it.
            if (!ct.IsCancellationRequested)
            {
                LogFailed(logger, id, ex);
            }
        }
        finally
        {
            _going.TryRemove(id, out _);
        }
    }

    private async Task RunAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();
        var run = await db.CodeReviewRuns.SingleAsync(r => r.Id == id, ct);
        var coreIntel = services.GetRequiredService<CoreIntelMcp>();
        try
        {
            var user = await services.GetRequiredService<UserManager<AppUser>>().FindByIdAsync(run.UserId.ToString());
            // Asked again as it starts: it may have waited its turn for long.
            if (user is null || user.IsDisabled || !await services.GetRequiredService<AccessService>().MayAsync(user, Core.Access.Permissions.ReviewRun, ct))
            {
                throw new ReviewException("Its person may no longer run reviews.");
            }
            if (run.Preset == CodeReviewTask.ChangeReport && await services.GetRequiredService<ChangeReportAccess>().RunRefusalAsync(user, ct) is { } refused)
            {
                throw new ReviewException(refused);
            }
            var task = await db.CodeReviewTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == run.TaskId, ct);
            if (task?.ScopeId is { } wanted && await services.GetRequiredService<CoreIntel.ScopeService>().FindAsync(user, wanted.ToString(), "a code review", ct) is null)
            {
                throw new ReviewException("Its scope is not there any more, or not one you may use.");
            }
            run.Model = await SecurityReview.ModelAsync(services, user, run.Model, ct);
            var session = await coreIntel.ConnectAsync(user.Id, user.Email!, ct, task?.ScopeId);
            var (repos, unread) = await ResolveAsync(db, run, session, task?.ScopeId is not null, ct);
            if (repos.Count == 0)
            {
                throw new ReviewException(unread.Count == 1 ? unread[0] : "None of its repositories could be read. " + string.Join(" ", unread));
            }
            if (run.Prompt.Length > 0 && (run.Engine == CodeReviewTask.Agentic || run.Preset == CodeReviewTask.Security))
            {
                // The others' questions go through the safeguards whole; here the person's words go beside the code, so they go through first.
                var verdict = await services.GetRequiredService<Safeguards.Safeguards>().CheckMessageAsync(user, run.Prompt, 0, false, run.Model, ct);
                if (!verdict.Allowed)
                {
                    throw new ReviewException(verdict.Reason ?? "A rule of the safeguards refused what it asks.");
                }
                (run.Prompt, run.Model) = (verdict.Text ?? run.Prompt, verdict.Model ?? run.Model);
            }
            var skills = await ReviewSkills.MakeAsync(services, db, run, task, run.Prompt, user, session, ct);
            // Why an agentic run ended before its work did; null: it did not.
            string? early = null;
            unread.AddRange(run.Preset switch
            {
                CodeReviewTask.Security or CodeReviewTask.Custom when run.Engine == CodeReviewTask.Agentic && task is not null =>
                    await AgenticAsync(services, db, run, task, user, repos, session, skills, why => early = why, ct),
                CodeReviewTask.Security => await SecurityAsync(db, run, task, repos, skills, ct),
                CodeReviewTask.ChangeReport => await services.GetRequiredService<ChangeReporter>().RunAsync(run, run.Title, user, repos, session, task?.ScopeId is not null, skills, step => StepAsync(db, run, step, ct), ct),
                CodeReviewTask.Custom when task is not null => await CustomAsync(services, db, run, task, user, repos, session, skills, ct),
                _ => throw new ReviewException($"The {run.Preset} preset cannot run."),
            });
            run.Status = early is null ? CodeReviewRun.Done : CodeReviewRun.Stopped;
            run.Error = string.Join(" ", new[] { early, unread.Count == 0 ? null : "Not reviewed: " + string.Join(" ", unread) }.OfType<string>()) is { Length: > 0 } said ? said : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LogFailed(logger, id, ex);
            run.Status = CodeReviewRun.Failed;
            run.Error = ex switch
            {
                ReviewException or ChatGatewayException => ex.Message,
                McpException or HttpRequestException or TaskCanceledException => $"{Brand.CoreIntel} could not be reached: {ex.Message}",
                _ => "The code review failed on the server. Try again, and tell an admin if it keeps failing.",
            };
        }
        run.Step = null;
        run.FinishedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        var name = run.Title ?? string.Join(", ", ReviewRepo.Read(run.Repos).Select(Name));
        await services.GetRequiredService<Notifications.Notifier>().SendAsync(run.UserId, new Notifications.News("review",
            run.Status switch { CodeReviewRun.Done => "Code review ready", CodeReviewRun.Stopped => "Code review stopped early", _ => "Code review failed" } + ": " + name, run.Error, $"/code-review/runs/{run.Id}"), ct);
    }

    private static async Task StepAsync(AppDbContext db, CodeReviewRun run, string step, CancellationToken ct)
    {
        run.Step = step.Length > 200 ? step[..200] : step;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Each repository at the commit its ref is now, kept on the run: everything after reads that commit, so a push meanwhile
    /// changes nothing. One that cannot be read is left out, with why; the others go on.
    /// </summary>
    private static async Task<(List<ReviewRepo> Repos, List<string> Unread)> ResolveAsync(AppDbContext db, CodeReviewRun run, McpSession session, bool scoped, CancellationToken ct)
    {
        await StepAsync(db, run, "Finding the commits to read", ct);
        var asked = ReviewRepo.Read(run.Repos);
        var (found, unread, kept) = (new List<ReviewRepo>(), new List<string>(), new List<ReviewRepo>());
        foreach (var r in asked)
        {
            try
            {
                var (sha, label) = await ListedAsync(r);
                var resolved = r with { Commit = sha };
                found.Add(resolved);
                // The default branch by its name, for whoever reads the run.
                kept.Add(r.Ref is null && label is { Length: > 0 } ? resolved with { RefKind = ReviewRepo.Branch, Ref = label } : resolved);
            }
            catch (ReviewException ex)
            {
                unread.Add($"{Name(r)} ({ex.Message.TrimEnd('.')}).");
                kept.Add(r);
            }
        }
        run.Repos = ReviewRepo.Write(kept);
        await db.SaveChangesAsync(ct);
        return (found, unread);

        async Task<(string Sha, string? Label)> ListedAsync(ReviewRepo r)
        {
            var args = new JsonObject { ["project"] = ProjectOf(r), ["limit"] = 1 };
            if (RefArgument(r, scoped) is { } at)
            {
                args["ref"] = at;
            }
            var listing = await SecurityReview.CallAsync(session, "files_at", args, ct);
            return listing["sha"]?.ToString() is { Length: > 0 and <= 64 } s ? (s, listing["ref"]?.ToString()) : throw new ReviewException($"{Brand.CoreIntel} did not say which commit it is at.");
        }
    }

    /// <summary>
    /// A ref as core-intel takes it: a branch and a tag of one name are told apart by their full names. In a scope the name
    /// itself goes (a scope's refs are names, and that is what it is checked against).
    /// </summary>
    public static string? RefArgument(ReviewRepo r, bool scoped) => RefArgument(r.RefKind, r.Ref, scoped);

    public static string? RefArgument(string? kind, string? name, bool scoped) => name is not { Length: > 0 } ? null
        : scoped ? name
        : kind switch { ReviewRepo.Branch => "refs/heads/" + name, ReviewRepo.Tag => "refs/tags/" + name, _ => name };

    /// <summary>What a security review is for, as the model that chooses its skills is told.</summary>
    private static string SecurityAsked(string prompt) => $"A security review: weaknesses an attacker could use, and how to fix them.{(prompt.Length > 0 ? " " + prompt : "")}";

    /// <summary>
    /// The security preset: a batch with a scan for each repository, run as the Code review page's own are. Together looks
    /// across them; separate writes one report of them all. One repository's report is its own summary either way.
    /// </summary>
    private async Task<List<string>> SecurityAsync(AppDbContext db, CodeReviewRun run, CodeReviewTask? task, List<ReviewRepo> repos, ReviewSkills skills, CancellationToken ct)
    {
        // Every repository's skills first, so that trouble there leaves no batch that looks as if it went on.
        var said = new List<string>();
        foreach (var r in repos)
        {
            said.Add(SecurityReview.Said(run.Prompt, skills.Within(await skills.ForAsync(r, SecurityAsked(run.Prompt), step => StepAsync(db, run, step, ct), ct), ReviewSkills.MostForPlace, Name(r))));
        }
        var batch = new SecurityBatch { UserId = run.UserId, Title = run.Title, Ref = null, Cross = run.Mode == CodeReviewTask.Together };
        db.SecurityBatches.Add(batch);
        var at = clock.GetUtcNow();
        var list = repos.Select((r, i) => new SecurityScan { UserId = run.UserId, Project = ProjectOf(r), Ref = r.Ref, Commit = r.Commit, BatchId = batch.Id, CreatedAt = at.AddMilliseconds(i) }).ToList();
        db.SecurityScans.AddRange(list);
        var asked = list.Select((s, i) => (s.Id, said[i])).ToDictionary();
        asked[batch.Id] = SecurityReview.Said(run.Prompt, repos.Count == 1 ? [] : skills.Within(skills.All, ReviewSkills.MostForPlace, "The combined report"));
        var (choosing, chose) = (run.PromptTokens, run.CompletionTokens);
        run.BatchId = batch.Id;
        await StepAsync(db, run, repos.Count == 1 ? $"Reviewing {Name(repos[0])}" : $"Reviewing {repos.Count} repositories", ct);
        await security.RunBatchAsync(batch.Id, new SecurityReview.Choices(run.Model, task?.ScopeId, Combine: true, asked), ct);
        // Its run was in a context of its own.
        var ended = await db.SecurityBatches.AsNoTracking().SingleAsync(b => b.Id == batch.Id, ct);
        var scans = await db.SecurityScans.AsNoTracking().Where(s => s.BatchId == batch.Id).OrderBy(s => s.CreatedAt)
            .Select(s => new { s.Project, s.Ref, s.Status, s.Error, s.Summary, s.PromptTokens, s.CompletionTokens }).ToListAsync(ct);
        run.PromptTokens = choosing + ended.PromptTokens + scans.Sum(s => s.PromptTokens);
        run.CompletionTokens = chose + ended.CompletionTokens + scans.Sum(s => s.CompletionTokens);
        var done = scans.Where(s => s.Status == SecurityScan.Done).ToList();
        if (done.Count == 0)
        {
            throw new ReviewException(scans.Count == 1 ? scans[0].Error ?? "Its review failed." : ended.Error ?? "No repository's review ended.");
        }
        run.Summary = ended.Report ?? (done.Count == 1 ? done[0].Summary : null);
        var failed = scans.Where(s => s.Status != SecurityScan.Done).Select(s => $"{s.Project}{(s.Ref is null ? "" : "@" + s.Ref)} ({(s.Error ?? "it failed").TrimEnd('.')}).").ToList();
        if (ended.Status == SecurityBatch.Failed)
        {
            failed.Add($"The combined report ({(ended.Error ?? "it failed").TrimEnd('.')}).");
        }
        return failed;
    }

    /// <summary>The custom preset: the question asked of each repository, then one report of them all with each one's under it.</summary>
    private static async Task<List<string>> CustomAsync(IServiceProvider services, AppDbContext db, CodeReviewRun run, CodeReviewTask task, AppUser user, List<ReviewRepo> repos,
        McpSession session, ReviewSkills skills, CancellationToken ct)
    {
        var review = new CustomReview(user, run.Prompt, skills, task.PackIds, run.Model!, session, services.GetRequiredService<OneQuestion>(),
            new ModelSource(SourceKind.Review, run.Id, run.Title ?? "Code review"),
            (p, c) => (run.PromptTokens, run.CompletionTokens) = (run.PromptTokens + p, run.CompletionTokens + c));
        var (reports, failed) = (new List<(ReviewRepo Repo, string Report)>(), new List<string>());
        foreach (var r in repos)
        {
            try
            {
                reports.Add((r, await review.RepositoryAsync(r, step => StepAsync(db, run, step, ct), ct)));
            }
            catch (ReviewException ex)
            {
                failed.Add($"{Name(r)} ({ex.Message.TrimEnd('.')}).");
            }
        }
        if (reports.Count == 0)
        {
            throw new ReviewException(failed.Count == 1 ? failed[0] : "None of its repositories could be reviewed. " + string.Join(" ", failed));
        }
        if (reports.Count == 1)
        {
            run.Summary = reports[0].Report;
            return failed;
        }
        await StepAsync(db, run, run.Mode == CodeReviewTask.Together ? "Looking across the repositories" : "Writing the combined report", ct);
        var sb = new StringBuilder(await review.CombinedAsync(reports, run.Mode == CodeReviewTask.Together, ct));
        foreach (var (r, report) in reports)
        {
            sb.Append(CultureInfo.InvariantCulture, $"\n\n---\n\n## {Name(r)}\n\n{report}");
        }
        run.Summary = sb.ToString();
        return failed;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Code review run {Run} failed")]
    private static partial void LogFailed(ILogger logger, Guid run, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "The look for code reviews to run failed")]
    private static partial void LogSweep(ILogger logger, Exception ex);
}
