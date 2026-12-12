// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using Llm.Api.Compliance;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Api.Reports;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Quality;

/// <summary>What the numbers of a filtered log are on: the person, the model, the project, the chat, where, the time, and the verdict.</summary>
public sealed record LogNumbersFilter(string? Person = null, string? Model = null, Guid? Project = null, Guid? Run = null, string? Source = null,
    DateTimeOffset? From = null, DateTimeOffset? To = null, string? Verdict = null, string? Fit = null);

/// <summary>How requests got their project, or why they have none: a chat's, a key's, a header's…, or the judge's reading.</summary>
public sealed record LogFit(string Project, string How, int Requests, decimal Cost);

public sealed record LogCount(string Name, int Requests, long Input, long Cached, long Output, decimal Cost);

public sealed record LogDay(DateOnly Day, int Requests, long Tokens, decimal Cost);

public sealed record LogVerdict(string Detector, string Outcome, int Count);

/// <summary>
/// The numbers of a filtered log, counted over every request it matches (never only the lines a model reads): requests,
/// tokens in (cached apart) and out, cost, by model, by person and by day, from the ledger (what usage and accounting
/// count); and what the safeguards did, by detector and outcome, from their records. <paramref name="NotNarrowed"/> names
/// the log's filters these numbers cannot follow (words, tags, tools: the ledger does not hold the words).
/// </summary>
public sealed record LogNumbers(DateTimeOffset From, DateTimeOffset To, int Requests, int People, long Input, long Cached, long Output, decimal Cost,
    IReadOnlyList<LogCount> Models, IReadOnlyList<LogCount> Persons, IReadOnlyList<LogDay> Days, IReadOnlyList<LogVerdict> Safeguards, int Blocked, int InjectionAttempts,
    IReadOnlyList<string> NotNarrowed, IReadOnlyList<LogFit>? Fits = null);

/// <summary>
/// Admin → Request log → Analyse (requests.review): the filtered log's exact numbers, as JSON and as a report file, and the
/// written report as a file. Each read is audited, as the log's searches are.
/// </summary>
public static class RequestLogAnalysis
{
    public static void MapRequestLogAnalysis(this RouteGroupBuilder g)
    {
        g.MapGet("/numbers", NumbersAsync);
        g.MapGet("/numbers/file", NumbersFileAsync);
        g.MapPost("/report/file", ReportFileAsync);
    }

    private sealed record Ledger(Guid? UserId, string Model, DateTimeOffset StartedAt, int PromptTokens, int CachedTokens, int CompletionTokens, decimal Cost);

    /// <summary>The numbers for a filter, or a problem (a person not found).</summary>
    public static async Task<(LogNumbers? Numbers, IResult? Problem)> CountAsync(LogNumbersFilter f, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        Guid? who = null;
        if (f.Person?.Trim() is { Length: > 0 } named)
        {
            var lower = named.ToLowerInvariant();
            who = await db.Users.AsNoTracking().Where(u => u.UserName == lower || u.Email == named).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
            if (who is null)
            {
                return (null, AuthEndpoints.Problem(404, "person", $"There is no one named {named}."));
            }
        }
        var to = f.To ?? clock.GetUtcNow();
        var from = f.From ?? to.AddDays(-30);
        var model = f.Model?.Trim() is { Length: > 0 } m ? m : null;
        var requests = db.GatewayRequests.AsNoTracking().Where(r => r.StartedAt >= from && r.StartedAt < to);
        if (who is { } w)
        {
            requests = requests.Where(r => r.UserId == w);
        }
        if (model is not null)
        {
            requests = requests.Where(r => r.Model == model);
        }
        if (f.Run is { } run)
        {
            requests = requests.Where(r => r.ConversationId == run);
        }
        if (f.Project is { } project)
        {
            // A project's use: its chats' requests whenever they were asked, and those booked to it with no chat (a project's key).
            requests = requests.Where(r => r.ConversationId != null
                ? db.Conversations.Any(c => c.Id == r.ConversationId && c.WorkProjectId == project)
                : r.ProjectId == project);
        }
        // The plan: in a project (how it got there), or not, by the project judge's reading (Projects.ProjectJudge).
        requests = f.Fit switch
        {
            "in-project" => requests.Where(r => r.ProjectId != null),
            "inferred" => requests.Where(r => r.ProjectSource == "inferred"),
            "unrelated" or "unjudged" or "no-project" => requests.Where(r => r.ProjectId == null && r.ProjectFit == f.Fit),
            "unread" => requests.Where(r => r.ProjectId == null && r.ProjectFit == null),
            _ => requests,
        };
        requests = f.Source switch
        {
            "chat" => requests.Where(r => r.Surface == "chat"),
            "api" => requests.Where(r => r.Surface == "api" || r.Surface == "studio"),
            _ => requests,
        };
        var fits = (await requests.GroupBy(r => new { InProject = r.ProjectId != null, r.ProjectSource, r.ProjectFit })
            .Select(g => new { g.Key.InProject, g.Key.ProjectSource, g.Key.ProjectFit, Count = g.Count(), Cost = g.Sum(x => x.Cost) }).ToListAsync(ct))
            .Select(g => new LogFit(g.InProject ? "in a project" : "in no project", g.InProject ? g.ProjectSource ?? "booked" : g.ProjectFit ?? "not read yet", g.Count, g.Cost))
            .OrderByDescending(x => x.Requests).ToList();
        var rows = await requests.Select(r => new Ledger(r.UserId, r.Model, r.StartedAt, r.PromptTokens, r.CachedTokens, r.CompletionTokens, r.Cost)).ToListAsync(ct);
        var ids = rows.Where(r => r.UserId != null).Select(r => r.UserId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.UserName ?? "someone", ct);
        static LogCount Of(string name, IEnumerable<Ledger> g)
        {
            var list = g.ToList();
            return new LogCount(name, list.Count, list.Sum(x => (long)x.PromptTokens), list.Sum(x => (long)x.CachedTokens), list.Sum(x => (long)x.CompletionTokens), list.Sum(x => x.Cost));
        }
        var models = rows.GroupBy(r => r.Model).Select(g => Of(g.Key, g)).OrderByDescending(c => c.Requests).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        var persons = rows.GroupBy(r => r.UserId).Select(g => Of(g.Key is { } id ? names.GetValueOrDefault(id, "someone removed") : "(the master key)", g))
            .OrderByDescending(c => c.Requests).ThenBy(c => c.Name, StringComparer.Ordinal).ToList();
        var days = rows.GroupBy(r => DateOnly.FromDateTime(r.StartedAt.UtcDateTime))
            .Select(g => new LogDay(g.Key, g.Count(), g.Sum(x => (long)x.PromptTokens + x.CompletionTokens), g.Sum(x => x.Cost))).OrderBy(d => d.Day).ToList();

        var events = db.SafeguardEvents.AsNoTracking().Where(e => e.At >= from && e.At < to && !e.Monitor);
        if (who is { } w2)
        {
            events = events.Where(e => e.UserId == w2);
        }
        if (model is not null)
        {
            events = events.Where(e => e.Model == model);
        }
        if (f.Run is { } run2)
        {
            events = events.Where(e => e.ConversationId == run2);
        }
        if (f.Project is { } project2)
        {
            events = events.Where(e => e.ConversationId != null && db.Conversations.Any(c => c.Id == e.ConversationId && c.WorkProjectId == project2));
        }
        var verdicts = await events.GroupBy(e => new { e.Detector, e.Outcome }).Select(g => new LogVerdict(g.Key.Detector, g.Key.Outcome, g.Count())).ToListAsync(ct);
        verdicts = [.. verdicts.OrderByDescending(v => v.Count).ThenBy(v => v.Detector, StringComparer.Ordinal).ThenBy(v => v.Outcome, StringComparer.Ordinal)];
        return (new LogNumbers(from, to, rows.Count, rows.Where(r => r.UserId != null).Select(r => r.UserId).Distinct().Count(),
            rows.Sum(r => (long)r.PromptTokens), rows.Sum(r => (long)r.CachedTokens), rows.Sum(r => (long)r.CompletionTokens), rows.Sum(r => r.Cost),
            models, persons, days, verdicts, verdicts.Where(v => v.Outcome == "blocked").Sum(v => v.Count), verdicts.Where(v => v.Detector == "injection").Sum(v => v.Count), [], fits), null);
    }

    /// <summary>The numbers in Markdown, as the written report carries them: exact, never the model's own.</summary>
    public static string Markdown(LogNumbers n)
    {
        var inv = CultureInfo.InvariantCulture;
        var b = new StringBuilder();
        b.Append(inv, $"## The numbers\n\n{n.Requests:N0} requests by {n.People} {(n.People == 1 ? "person" : "people")}, {ReportDocument.Day(n.From)} to {ReportDocument.Day(n.To)}: ");
        b.Append(inv, $"{n.Input:N0} tokens in ({n.Cached:N0} of them read from the cache), {n.Output:N0} out, {ReportFiles.Money(n.Cost)}. ");
        b.Append(inv, $"The safeguards blocked {n.Blocked:N0} and found signs of prompt injection {n.InjectionAttempts:N0} times.\n\n");
        b.Append("| Model | Requests | Tokens in | Cached | Tokens out | Cost |\n|---|--:|--:|--:|--:|--:|\n");
        foreach (var m in n.Models)
        {
            b.Append(inv, $"| {m.Name} | {m.Requests:N0} | {m.Input:N0} | {m.Cached:N0} | {m.Output:N0} | {ReportFiles.Money(m.Cost)} |\n");
        }
        if (n.Safeguards.Count > 0)
        {
            b.Append("\n| Safeguard | Outcome | Times |\n|---|---|--:|\n");
            foreach (var v in n.Safeguards)
            {
                b.Append(inv, $"| {v.Detector} | {v.Outcome} | {v.Count:N0} |\n");
            }
        }
        if (n.Fits is { Count: > 0 } fits)
        {
            b.Append("\n| Project | How | Requests | Cost |\n|---|---|--:|--:|\n");
            foreach (var x in fits)
            {
                b.Append(inv, $"| {x.Project} | {x.How} | {x.Requests:N0} | {ReportFiles.Money(x.Cost)} |\n");
            }
        }
        if (n.NotNarrowed.Count > 0)
        {
            b.Append(inv, $"\nThese numbers are of every request in the time and for the person, model and project chosen; they do not follow the {string.Join(", ", n.NotNarrowed)} filter.\n");
        }
        return b.ToString();
    }

    /// <summary>The numbers as a report: its figures, a chart of the days, and the tables by model, person and safeguard.</summary>
    public static ReportDocument Document(LogNumbers n, string subtitle, DateTimeOffset made, string? by) => new(
        "Request log: the numbers", subtitle, n.From, n.To, made,
        [
            new("Requests", n.Requests.ToString("N0", CultureInfo.InvariantCulture), $"{n.People} people"),
            new("Tokens in", n.Input.ToString("N0", CultureInfo.InvariantCulture), $"{n.Cached.ToString("N0", CultureInfo.InvariantCulture)} cached"),
            new("Tokens out", n.Output.ToString("N0", CultureInfo.InvariantCulture)),
            new("Cost", ReportFiles.Money(n.Cost)),
            new("Blocked", n.Blocked.ToString("N0", CultureInfo.InvariantCulture), $"{n.InjectionAttempts.ToString("N0", CultureInfo.InvariantCulture)} injection signs"),
        ],
        [new ReportChart("Requests a day", ["Requests"], [.. n.Days.Select(d => (new DateTimeOffset(d.Day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), new double[] { d.Requests }))])],
        [
            Table("By model", n.Models), Table("By person", n.Persons),
            new ReportTable("Projects: how each request got its own, or why it has none", [new("Project"), new("How"), new("Requests", ReportKind.Number), new("Cost", ReportKind.Money)],
                [.. (n.Fits ?? []).Select(x => new object?[] { x.Project, x.How, x.Requests, x.Cost })]),
            new ReportTable("What the safeguards did", [new("Detector"), new("Outcome"), new("Times", ReportKind.Number)], [.. n.Safeguards.Select(v => new object?[] { v.Detector, v.Outcome, v.Count })]),
        ],
        by) { ChartsAsTables = true };

    private static ReportTable Table(string title, IReadOnlyList<LogCount> rows) => new(title,
        [new(title == "By model" ? "Model" : "Person", ReportKind.Text, 2), new("Requests", ReportKind.Number), new("Tokens in", ReportKind.Number), new("Cached", ReportKind.Number),
            new("Tokens out", ReportKind.Number), new("Cost", ReportKind.Money)],
        [.. rows.Select(c => new object?[] { c.Name, c.Requests, c.Input, c.Cached, c.Output, c.Cost })]);

    private static string Said(LogNumbersFilter f) => string.Join("; ", new[]
    {
        f.Person is { Length: > 0 } p ? $"person {p}" : null, f.Model is { Length: > 0 } m ? $"model {m}" : null, f.Project is { } pr ? $"project {pr}" : null,
        f.Run is { } r ? $"run {r}" : null, f.Fit is { Length: > 0 } fit ? $"plan {fit}" : null, f.Source is "chat" or "api" ? $"source {f.Source}" : null, f.Verdict is { Length: > 0 } v ? $"verdict {v}" : null,
        f.From is { } from ? $"from {from:O}" : null, f.To is { } to ? $"to {to:O}" : null,
    }.OfType<string>());

    private static async Task<IResult> NumbersAsync([AsParameters] LogNumbersFilter f, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct)
    {
        var (numbers, problem) = await CountAsync(f, db, clock, ct);
        if (problem is not null)
        {
            return problem;
        }
        await audit.WriteAsync("requests.numbers", f.Person, detail: $"{Said(f)}; {numbers!.Requests} requests");
        return Results.Ok(numbers);
    }

    private static async Task<IResult> NumbersFileAsync([AsParameters] LogNumbersFilter f, string? format, AppDbContext db, Audit audit, TimeProvider clock,
        System.Security.Claims.ClaimsPrincipal p, CancellationToken ct)
    {
        var (numbers, problem) = await CountAsync(f, db, clock, ct);
        if (problem is not null)
        {
            return problem;
        }
        var said = Said(f);
        var doc = Document(numbers!, said.Length > 0 ? said : "Everyone, every model", clock.GetUtcNow(), p.Identity?.Name);
        if (ReportFiles.Result(doc, format, "request-log-numbers") is not { } file)
        {
            return AuthEndpoints.Problem(400, "format", "Save as pdf, xlsx or csv.");
        }
        await audit.WriteAsync("requests.numbers.file", f.Person, detail: $"{said}; {format ?? "pdf"}; {numbers!.Requests} requests");
        return file;
    }

    /// <summary>Markdown with the export's label (when shown) as its first line.</summary>
    public static string Labelled(string markdown, string? label) => label is null ? markdown : $"*{label}*\n\n{markdown}";

    /// <summary>A written report, as the person saves it: Markdown, Word or PDF (PDF made from the Word file in the sandbox).</summary>
    public sealed record ReportFile(string? Title, string? Markdown, string? Format);

    private static async Task<IResult> ReportFileAsync(ReportFile body, Chat.Tools.SandboxClient sandbox, Audit audit, TimeProvider clock,
        Microsoft.Extensions.Options.IOptionsMonitor<Settings.BrandingOptions> branding, CancellationToken ct)
    {
        var markdown = body.Markdown ?? "";
        if (markdown.Length is 0 or > 400_000)
        {
            return AuthEndpoints.Problem(400, "markdown", "A report is between 1 and 400,000 characters.");
        }
        var title = string.IsNullOrWhiteSpace(body.Title) ? "Request log report" : body.Title.Trim();
        var name = ReportFiles.Safe(title) + "-" + clock.GetUtcNow().UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        await audit.WriteAsync("requests.report.file", title, detail: $"{body.Format ?? "md"}; {markdown.Length} characters");
        // A model wrote it: whoever reads the file later is told so.
        markdown = branding.CurrentValue.WithNotice(markdown);
        switch ((body.Format ?? "md").ToLowerInvariant())
        {
            case "md":
                return new MarkedFile(l => Encoding.UTF8.GetBytes(Labelled(markdown, l)), "text/markdown; charset=utf-8", name + ".md", "md");
            case "docx":
                return new MarkedFile(l => Chat.CanvasDocx.Build(title, Labelled(markdown, l), clock.GetUtcNow()), "application/vnd.openxmlformats-officedocument.wordprocessingml.document", name + ".docx", "docx");
            case "pdf":
                if (sandbox.Unavailable() is { } why)
                {
                    return AuthEndpoints.Problem(503, "no_sandbox", why.Replace("run code", "make PDFs", StringComparison.Ordinal));
                }
                try
                {
                    return new MarkedFile(l => Chat.CanvasEndpoints.PdfAsync(sandbox, Chat.CanvasDocx.Build(title, Labelled(markdown, l), clock.GetUtcNow()), ct),
                        "application/pdf", name + ".pdf", "pdf");
                }
                catch (Chat.Tools.SandboxException ex)
                {
                    return AuthEndpoints.Problem(502, "pdf", ex.Message);
                }
            default:
                return AuthEndpoints.Problem(400, "format", "Save as md, docx or pdf.");
        }
    }
}
