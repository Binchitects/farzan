// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using System.Text.Json;
using Llm.Core.Code;

namespace Llm.Api.Code.ChangeReports;

/// <summary>One person of a report, read back.</summary>
public sealed record ReportPerson(Guid Id, Guid? UserId, string? Repo, string Name, string Email, PersonFacts Facts);

/// <summary>A change report read back, its people without those whose data may no longer be processed.</summary>
public sealed record ReadReport(ChangeReport Report, ReportContent Content, IReadOnlyList<ReportPerson> People)
{
    /// <summary>What every number in a report rests on, shown with it wherever it goes.</summary>
    public static readonly IReadOnlyList<(string About, string Text)> Rules =
        [("People", ChangeFacts.PeopleRule), ("Lines", ChangeFacts.LinesRule), ("Time", WorkTime.Rule), ("Code Arena", ChangeFacts.CodeArenaRule), ("Quality and skills", ChangeAssessor.QualityRule)];

    public static ReadReport Of(ChangeReport report) => new(report, JsonSerializer.Deserialize<ReportContent>(report.Content, ReportContent.Json) ?? new(),
        [.. report.People.Select(p => new ReportPerson(p.Id, p.UserId, p.Repo, p.Name, p.Email, JsonSerializer.Deserialize<PersonFacts>(p.Content, ReportContent.Json) ?? new()))
            .OrderBy(p => p.Repo, StringComparer.Ordinal).ThenBy(p => p.Facts.Bot).ThenByDescending(p => p.Facts.Commits).ThenBy(p => p.Email, StringComparer.Ordinal)]);
}

/// <summary>A change report as Markdown and as CSV: every score and estimate with its basis beside it, every claim with its commits.</summary>
public static class ChangeReportWriter
{
    private static string Cell(string s) => s.ReplaceLineEndings(" ").Replace("\\", "\\\\", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal);
    private static string Cited(IEnumerable<string> commits) => string.Join(", ", commits.Select(c => $"`{(c.Length > 12 ? c[..12] : c)}`"));
    private static string N(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    public static string Markdown(ReadReport report, string name, string? model, string? label)
    {
        var sb = new StringBuilder();
        sb.Append(N($"# {name.ReplaceLineEndings(" ")}\n\n"));
        if (label is not null)
        {
            sb.Append(N($"_{label}_\n\n"));
        }
        sb.Append(N($"Change report, {report.Content.Period}; {model}.\n"));
        foreach (var note in report.Content.Notes)
        {
            sb.Append(N($"\n> {note.ReplaceLineEndings(" ")}\n"));
        }
        sb.Append("\n## Repositories\n\n| Repository | Covers | Ref | Commit | Commits | Merges | People | Files | Lines added | Lines deleted | Generated lines | By Code Arena |\n| --- | --- | --- | --- | --: | --: | --: | --: | --: | --: | --: | --: |\n");
        foreach (var r in report.Content.Repos)
        {
            sb.Append(N($"| {Cell(r.Name)} | {Cell(r.Range)}{(r.FromCommit is { } own ? $" ({Cited([own])})" : "")} | {Cell(r.Ref ?? "the default branch")} | {r.Commit} | {r.Commits} | {r.Merges} | {r.Authors} | {r.Files} | {r.Added} | {r.Deleted} | {r.Generated} | {r.CodeArena} |\n"));
        }
        foreach (var r in report.Content.Repos)
        {
            sb.Append(N($"\n### What changed in {Cell(r.Name)}\n\n"));
            foreach (var p in r.Changes)
            {
                sb.Append(N($"- {Cell(p.Text)} ({Cited(p.Commits)})\n"));
            }
            if (r.Changes.Count == 0)
            {
                sb.Append(N($"{r.Problem ?? "No commits there."}\n"));
            }
        }
        sb.Append("\n## People\n\n| Name | Address | Repository | Commits | Days | Files | Lines added | Lines deleted | Estimated hours | By Code Arena |\n| --- | --- | --- | --: | --: | --: | --: | --: | --: | --: |\n");
        foreach (var p in report.People)
        {
            var f = p.Facts;
            sb.Append(N($"| {Cell(p.Name)} | {Cell(p.Email)} | {Cell(p.Repo ?? "all")} | {f.Commits} | {f.Days} | {f.Files} | {f.Added} | {f.Deleted} | {(f.Time is { } t ? N($"{t.Hours} (estimate)") : "-")} | {f.CodeArena.Commits} |\n"));
        }
        foreach (var p in report.People.Where(p => !p.Facts.Bot))
        {
            Person(sb, p);
        }
        sb.Append("\n## How to read this\n\n");
        foreach (var (about, text) in ReadReport.Rules)
        {
            sb.Append(N($"- **{about}.** {text}\n"));
        }
        return sb.ToString();
    }

    private static void Person(StringBuilder sb, ReportPerson p)
    {
        var f = p.Facts;
        sb.Append(N($"\n### {Cell(p.Name)}{(p.Repo is null ? "" : $" in {Cell(p.Repo)}")}\n\n"));
        if (f.Time is { } t)
        {
            sb.Append(N($"- Time, an estimate: {t.Hours} hours ({t.Basis}).\n"));
        }
        sb.Append(N($"- Code Arena: {CodeArenaWords(f.CodeArena)}{(f.CodeArena.Commits > 0 ? $" ({Cited(f.CodeArena.Evidence)})" : "")}\n"));
        if (f.CodeCommits > 0)
        {
            sb.Append(N($"- Tests changed in {f.WithTests} of the {f.CodeCommits} commits that change code.\n"));
        }
        if (f.Languages.Count > 0)
        {
            sb.Append(N($"- Languages: {string.Join("; ", f.Languages.Select(l => N($"{l.Name}, {l.Commits} commit{(l.Commits == 1 ? "" : "s")}, +{l.Added} -{l.Deleted} ({Cited(l.Evidence.Take(3))})")))}.\n"));
        }
        if (f.Areas.Count > 0)
        {
            sb.Append(N($"- Parts: {string.Join("; ", f.Areas.Select(a => N($"{Cell(a.Name)}, {a.Commits} commit{(a.Commits == 1 ? "" : "s")} ({Cited(a.Evidence.Take(3))})")))}.\n"));
        }
        if (f.Assessment is not { } a0)
        {
            return;
        }
        if (a0.Problem is { } why)
        {
            sb.Append(N($"- Quality and skills: not assessed. {why}\n"));
            return;
        }
        Table("Quality", "Aspect", a0.Quality);
        Table("Skills", "Area", a0.Skills);
        sb.Append(N($"\n_A model's judgement. Basis: {a0.Basis}._\n"));

        void Table(string title, string key, IReadOnlyList<Judgement> list)
        {
            if (list.Count > 0)
            {
                sb.Append(N($"\n{title}, 1 to 5:\n\n| {key} | Score | Why | Commits |\n| --- | --: | --- | --- |\n"));
                foreach (var j in list)
                {
                    sb.Append(N($"| {Label(j.Name)} | {j.Score} | {Cell(j.Why)} | {Cited(j.Commits)} |\n"));
                }
            }
        }
    }

    private static string Label(string name) => ChangeAssessor.Rubric.FirstOrDefault(r => r.Name == name).Label ?? char.ToUpperInvariant(name[0]) + name[1..];

    /// <summary>What shows of Code Arena, and that the rest shows nothing.</summary>
    public static string CodeArenaWords(CodeArenaUse u) =>
        u.Of == 0 ? "no commits to look at."
        : u.Commits == 0 ? "not detectable: none of the commits carries its trailers, which says nothing of how they were written."
        : N($"{u.Commits} of {u.Of} commits made by it, in {u.Sessions} session{(u.Sessions == 1 ? "" : "s")} ({u.Linked} found among their chats here); for the others its part is not detectable.");

    /// <summary>A row for each repository, then for each person: the same columns, so a sheet filters them.</summary>
    public static string Csv(ReadReport report)
    {
        static string T(string? s) => Operations.OperationsEndpoints.Csv(s);
        var csv = new StringBuilder("kind,repository,covers,ref,commit,name,email,commits,merges,days,files,lines_added,lines_deleted,lines_generated,code_commits,with_tests,code_arena_commits,estimated_hours,estimate_basis,");
        csv.AppendJoin(',', ChangeAssessor.Rubric.Select(r => $"{r.Name}_score,{r.Name}_commits")).Append(",skills,assessment_basis,languages,parts\n");
        foreach (var r in report.Content.Repos)
        {
            csv.Append(N($"repository,{T(r.Name)},{T(r.Range)},{T(r.Ref)},{r.Commit},,,{r.Commits},{r.Merges},,{r.Files},{r.Added},{r.Deleted},{r.Generated},,,{r.CodeArena},,,"))
                .AppendJoin(',', ChangeAssessor.Rubric.Select(_ => ",")).Append(N($",,,{T(string.Join("; ", r.Languages.Select(l => l.Name)))},\n"));
        }
        foreach (var p in report.People)
        {
            var (f, a) = (p.Facts, p.Facts.Assessment);
            csv.Append(N($"{(f.Bot ? "automation" : "person")},{T(p.Repo ?? string.Join("; ", f.Repos))},,,,{T(p.Name)},{T(p.Email)},{f.Commits},{f.Merges},{f.Days},{f.Files},{f.Added},{f.Deleted},{f.Generated},{f.CodeCommits},{f.WithTests},{f.CodeArena.Commits},{f.Time?.Hours},{T(f.Time is { } t ? "estimate: " + t.Basis : "")},"))
                .AppendJoin(',', ChangeAssessor.Rubric.Select(r => a?.Quality.FirstOrDefault(j => j.Name == r.Name) is { } j ? N($"{j.Score},{T(string.Join(" ", j.Commits))}") : ","))
                .Append(N($",{T(string.Join("; ", a?.Skills.Select(s => N($"{s.Name} {s.Score} ({string.Join(" ", s.Commits.Select(c => c[..Math.Min(12, c.Length)]))})")) ?? []))},{T(a?.Basis ?? a?.Problem)},{T(string.Join("; ", f.Languages.Select(l => l.Name)))},{T(string.Join("; ", f.Areas.Select(x => x.Name)))}\n"));
        }
        return csv.ToString();
    }

    /// <summary>A report for the page and for JSON: a person's commits at most this many.</summary>
    public static object View(ReadReport r, int mostCommits) => new
    {
        r.Report.Id, r.Report.Since, r.Report.Until, r.Content.Period, r.Content.Mode, r.Content.Repos, r.Content.Notes,
        people = r.People.Select(p => new
        {
            p.Id, p.UserId, p.Repo, p.Name, p.Email, p.Facts.Bot, p.Facts.Repos, p.Facts.Commits, p.Facts.Merges, p.Facts.Days, p.Facts.Files, p.Facts.Added, p.Facts.Deleted, p.Facts.Generated,
            p.Facts.CodeCommits, p.Facts.WithTests, p.Facts.Languages, p.Facts.Areas, p.Facts.CodeArena, codeArenaSaid = CodeArenaWords(p.Facts.CodeArena), p.Facts.Time, p.Facts.Assessment,
            log = p.Facts.Log.Take(mostCommits), logTotal = p.Facts.Log.Count,
        }),
        rules = ReadReport.Rules.Select(x => new { about = x.About, text = x.Text }),
        rubric = ChangeAssessor.Rubric.Select(x => new { name = x.Name, label = x.Label, means = x.Means }),
    };
}
