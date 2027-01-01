// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Core.Code;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Code.ChangeReports;

/// <summary>
/// Writes a run's change report: each repository's history over the period, grouped into who changed what, the Code Arena
/// sessions their commits name found among their own chats here, then the model's part. Kept as rows, one for each person.
/// </summary>
public sealed partial class ChangeReporter(AppDbContext db, AccessService access, OneQuestion ask, Identity.Audit audit, Scorecard.PersonMetrics metrics, ILogger<ChangeReporter> logger)
{
    /// <summary>The commits of one repository a report reads: core-intel's most in one answer.</summary>
    public const int MostCommits = 2_000;
    /// <summary>The people a report assesses, those with the most commits.</summary>
    public const int MostAssessed = 25;
    /// <summary>In the place of the judgement of someone who turned it off.</summary>
    public const string TurnedOff = "They turned off being assessed (Your account).";

    public async Task<List<string>> RunAsync(CodeReviewRun run, string? taskName, AppUser user, IReadOnlyList<ReviewRepo> repos, McpSession session, bool scoped, ReviewSkills skills, Func<string, Task> step, CancellationToken ct)
    {
        var period = ReviewPeriod.Read(run.Period) ?? new ReviewPeriod();
        var (since, until) = period.At(run.CreatedAt);
        var (logs, failed) = (new List<ChangeLog>(), new List<string>());
        foreach (var r in repos)
        {
            await step($"Reading the history of {CodeReviewRuns.Name(r)}");
            try
            {
                logs.Add(await LogAsync(r, period, since, until, session, scoped, ct));
            }
            catch (ReviewException ex)
            {
                failed.Add($"{CodeReviewRuns.Name(r)} ({ex.Message.TrimEnd('.')}).");
            }
        }
        if (logs.Count == 0)
        {
            throw new ReviewException(failed.Count == 1 ? failed[0] : "No repository's history could be read. " + string.Join(" ", failed));
        }
        // The commits the boundaries were, beside them: a tag may move.
        var from = logs.Where(l => l.FromCommit is not null).GroupBy(l => (l.Repo, l.Commit, l.Range)).ToDictionary(g => g.Key, g => g.First().FromCommit);
        run.Repos = ReviewRepo.Write(ReviewRepo.Read(run.Repos).Select(r => r.From is not null && from.TryGetValue((CodeReviewRuns.ProjectOf(r), r.Commit, Since(r.From)), out var at) ? r with { FromCommit = at } : r));

        var together = run.Mode == CodeReviewTask.Together;
        var authors = ChangeFacts.Authors(logs, together);
        var people = await PeopleAsync(authors, ct);
        // Whose data may not be processed is in the repositories' totals and nowhere else.
        var left = authors.Where(a => people.GetValueOrDefault(a.Email)?.ProcessingRestrictedAt is not null).Select(a => a.Email).Distinct().Count();
        authors = [.. authors.Where(a => people.GetValueOrDefault(a.Email)?.ProcessingRestrictedAt is null)];

        var model = new ChangeAssessor(user, run.Model!, ask, new ModelSource(SourceKind.ChangeReport, run.Id, string.IsNullOrWhiteSpace(taskName) ? "Change report" : taskName),
            (p, c) => (run.PromptTokens, run.CompletionTokens) = (run.PromptTokens + p, run.CompletionTokens + c));
        var repositories = new List<RepoFacts>();
        foreach (var log in logs)
        {
            await step($"Writing what changed in {log.Repo}");
            var own = skills.Within(await skills.ForAsync(repos.First(r => CodeReviewRuns.ProjectOf(r) == log.Repo && r.Ref == log.Ref), Asked(run.Prompt), step, ct), ReviewSkills.MostText, log.Repo);
            var (points, problem) = await model.ChangesAsync(log, run.Prompt.Length == 0 && own.Count == 0 ? "" : "\n\nWrite it as the person asks; every point still cites its commits:\n" + SecurityReview.Said(run.Prompt, own), ct);
            repositories.Add(ChangeFacts.Repository(log) with { Changes = points, Problem = problem });
        }

        bool Off(Author a) => people.GetValueOrDefault(a.Email)?.CodeMetricsOffAt is not null;
        var assessed = authors.Where(a => !a.Bot && !Off(a) && a.Commits.Any(c => !c.Merge)).OrderByDescending(a => a.Commits.Count(c => !c.Merge)).ThenBy(a => a.Email, StringComparer.Ordinal).Take(MostAssessed).ToList();
        var covered = Covered(logs, Words(period, since, until));
        var report = new ChangeReport { RunId = run.Id, UserId = user.Id, Since = since, Until = until, Counts = await access.MayAsync(user, Core.Access.Permissions.ReviewsAdmin, ct) };
        foreach (var author in authors)
        {
            var who = people.GetValueOrDefault(author.Email);
            // Someone's sessions are counted over the period; where one of their repositories has a boundary of its own, by what its commits name.
            var (first, last) = logs.Any(l => l.Bounded && author.Commits.Any(c => c.Repo == l.Repo)) ? (null, null) : (since, until);
            var facts = ChangeFacts.Person(author, await SessionsAsync(who, author, first, last, ct), first, last);
            if (assessed.IndexOf(author) is >= 0 and var i)
            {
                // Counted, not named: a step is shown wherever the run is.
                await step($"Assessing the changes of {i + 1} of {assessed.Count} people");
                facts = facts with { Assessment = await model.AssessAsync(author, c => DiffAsync(session, c, ct), ct) };
            }
            else if (!author.Bot)
            {
                facts = facts with { Assessment = new([], [], null, Off(author) ? TurnedOff : facts.Commits == 0 ? "They have only merges here." : $"A report assesses the {MostAssessed} people with the most commits.") };
            }
            report.People.Add(new ChangeReportPerson
            {
                ReportId = report.Id, UserId = who?.Id, Repo = author.Repo, Name = Cut(author.Name, 200), Email = Cut(author.Email, 320), Content = JsonSerializer.Serialize(facts, ReportContent.Json),
            });
        }
        report.Content = JsonSerializer.Serialize(new ReportContent { Period = covered, Mode = run.Mode, Repos = repositories, Notes = Notes(logs, left, failed) }, ReportContent.Json);
        db.ChangeReports.Add(report);
        run.ReportId = report.Id;
        var (commits, by) = (repositories.Sum(r => r.Commits), authors.Where(a => !a.Bot).Select(a => a.Email).Distinct().Count());
        // No one by name: the run is shown where its report is not.
        run.Summary = string.Create(CultureInfo.InvariantCulture, $"{covered}: {commits} commit{(commits == 1 ? "" : "s")} by {by} {(by == 1 ? "person" : "people")} in {logs.Count} {(logs.Count == 1 ? "repository" : "repositories")}.");
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("code-review.report.write", taskName ?? "Change report", detail: $"run {run.Id}: {report.People.Count} entries about people in {string.Join(", ", logs.Select(l => l.Repo))}", actor: user);
        if (report.Counts)
        {
            try
            {
                await metrics.MeasureAsync([.. report.People.Select(x => x.UserId).OfType<Guid>().Distinct()], ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The report stands without them: they are worked out again within a day.
                NotMeasured(logger, run.Id, ex);
            }
        }
        return failed;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The code metrics could not be worked out after change report run {Run}")]
    private static partial void NotMeasured(ILogger logger, Guid run, Exception e);

    private static async Task<ChangeLog> LogAsync(ReviewRepo r, ReviewPeriod period, DateTimeOffset? since, DateTimeOffset? until, McpSession session, bool scoped, CancellationToken ct)
    {
        var args = new JsonObject { ["project"] = CodeReviewRuns.ProjectOf(r), ["ref"] = r.Commit, ["limit"] = MostCommits };
        // A repository's own boundary is all there is to it: the period's dates are for those without one.
        if (r.From is not null)
        {
            (args["from"], since, until) = (CodeReviewRuns.RefArgument(r.FromKind, r.From, scoped), null, null);
        }
        else if (period.SinceRef is { } from)
        {
            args["from"] = from;
        }
        if (since is { } s)
        {
            args["since"] = Stamp(s);
        }
        if (until is { } u)
        {
            args["until"] = Stamp(u);
        }
        var log = await SecurityReview.CallAsync(session, "commit_log", args, ct);
        if (log["shallow"] is JsonValue v && v.TryGetValue<bool>(out var cut) && cut)
        {
            throw new ReviewException("Its host gave only part of its history.");
        }
        return ChangeHistory.Read(CodeReviewRuns.ProjectOf(r), log) with
        {
            Ref = r.Ref, Commit = r.Commit, Bounded = r.From is not null, FromCommit = r.From is null ? null : log["from_sha"]?.ToString(), Range = r.From is { } own ? Since(own) : Words(period, since, until),
        };
    }

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>The people here with the authors' addresses.</summary>
    private async Task<Dictionary<string, AppUser>> PeopleAsync(IReadOnlyList<Author> authors, CancellationToken ct)
    {
        var emails = authors.Where(a => !a.Bot && a.Email.Length > 0).Select(a => a.Email.ToUpperInvariant()).Distinct().ToList();
        return (await db.Users.AsNoTracking().Where(u => u.NormalizedEmail != null && emails.Contains(u.NormalizedEmail)).ToListAsync(ct))
            .GroupBy(u => u.NormalizedEmail!.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
    }

    /// <summary>
    /// When the Code Arena sessions their commits name were in use, for those whose chat is the author's own here: when its
    /// messages were sent, never what they say. Another person's chat is not looked at, whatever a commit names.
    /// </summary>
    private async Task<Dictionary<string, IReadOnlyList<DateTimeOffset>>> SessionsAsync(AppUser? who, Author author, DateTimeOffset? since, DateTimeOffset? until, CancellationToken ct)
    {
        var named = author.Commits.Select(c => c.Session).OfType<string>().Distinct(StringComparer.Ordinal).Take(500).ToList();
        if (who is null || named.Count == 0)
        {
            return [];
        }
        var chats = await db.Conversations.AsNoTracking().Where(c => c.UserId == who.Id && c.Origin == CodeArenaSync.Origin && c.DeletedAt == null && c.OriginRef != null && named.Contains(c.OriginRef))
            .Select(c => new { c.Id, c.OriginRef }).ToListAsync(ct);
        var found = new Dictionary<string, IReadOnlyList<DateTimeOffset>>(StringComparer.Ordinal);
        foreach (var chat in chats)
        {
            var moments = await db.ChatMessages.AsNoTracking().Where(m => m.ConversationId == chat.Id && (since == null || m.CreatedAt >= since) && (until == null || m.CreatedAt <= until))
                .OrderBy(m => m.CreatedAt).Select(m => m.CreatedAt).ToListAsync(ct);
            found[chat.OriginRef!] = moments;
        }
        return found;
    }

    /// <summary>A commit's diff as text, its generated files left out; null when it cannot be read.</summary>
    private static async Task<string?> DiffAsync(McpSession session, ChangeCommit c, CancellationToken ct)
    {
        JsonObject answer;
        try
        {
            answer = await SecurityReview.CallAsync(session, "commit_diff", new JsonObject { ["project"] = c.Repo, ["sha"] = c.Sha }, ct);
        }
        catch (ReviewException)
        {
            return null;
        }
        var sb = new StringBuilder();
        foreach (var f in (answer["files"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var path = f["new_path"]?.ToString() ?? "";
            if (!ChangeHistory.IsGenerated(path) && f["diff"]?.ToString() is { Length: > 0 } diff)
            {
                sb.Append(CultureInfo.InvariantCulture, $"--- {path}\n{diff}");
            }
        }
        return sb.ToString();
    }

    /// <summary>What this kind of task is for, as the model that chooses its skills is told.</summary>
    private static string Asked(string prompt) => $"A report of what changed in the repository over a period, from its commits, for people who did not follow it.{(prompt.Length > 0 ? " " + prompt : "")}";

    private static string Since(string from) => $"Since {from}";

    /// <summary>What a report covers, in a line: its period, and that some repositories, or all, are counted from their own tag or commit.</summary>
    private static string Covered(List<ChangeLog> logs, string period)
    {
        var own = logs.Count(l => l.Bounded);
        return own == 0 ? period : logs.Count == 1 ? logs[0].Range
            : own == logs.Count ? "Each repository since its own tag or commit"
            : string.Create(CultureInfo.InvariantCulture, $"{period}; {own} of {logs.Count} repositories since a tag or commit of their own");
    }

    public static string Words(ReviewPeriod period, DateTimeOffset? since, DateTimeOffset? until) =>
        period.SinceRef is { } from ? Since(from)
        : string.Create(CultureInfo.InvariantCulture, $"{since!.Value.UtcDateTime:yyyy-MM-dd HH:mm} to {until!.Value.UtcDateTime:yyyy-MM-dd HH:mm} UTC");

    private static List<string> Notes(IReadOnlyList<ChangeLog> logs, int restricted, IReadOnlyList<string> failed)
    {
        var notes = new List<string>();
        notes.AddRange(logs.Where(l => l.More > 0).Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Repo} has {l.Total} commits there ({l.Range}): the newest {l.Commits.Count} are read, the other {l.More} are in no number here.")));
        notes.AddRange(logs.Where(l => l.Total == 0).Select(l => $"{l.Repo} has no commits there ({l.Range})."));
        if (restricted > 0)
        {
            notes.Add(restricted == 1 ? "One author is left out: the processing of their data is restricted. Their commits are in the repositories' totals alone."
                : string.Create(CultureInfo.InvariantCulture, $"{restricted} authors are left out: the processing of their data is restricted. Their commits are in the repositories' totals alone."));
        }
        notes.AddRange(failed.Select(f => "Not read: " + f));
        return notes;
    }

    private static string Cut(string s, int most) => s.Length <= most ? s : s[..most];
}
