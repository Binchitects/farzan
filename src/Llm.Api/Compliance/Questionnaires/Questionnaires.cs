// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Llm.Api.Chat;
using Llm.Api.Insights;
using Llm.Api.Reports;
using Llm.Core.Compliance;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Compliance.Questionnaires;

/// <summary>A sheet of an uploaded questionnaire and the columns found in it (the indexes count from 0; -1 for none).</summary>
public sealed record SheetPlan(string Name, List<string> Header, int Question, int Ref, int Answer);

/// <summary>What the page shows of a questionnaire: its counts, and whether answers are being drafted now.</summary>
public sealed record QuestionnaireView(Guid Id, string Title, string FileName, string Kind, string CreatedBy, DateTimeOffset CreatedAt, int Questions, int Approved, int Suggested,
    int Uncovered, int Pending, bool Drafting, List<SheetPlan> Sheets);

public sealed record EvidenceRef(string Id, string Title, string Kind, string? Link, List<string> Docs);

public sealed record ItemView(Guid Id, string Sheet, int Row, string Ref, string Question, string State, string Answer, string Covered, string AnsweredBy, List<EvidenceRef> Evidence,
    string? ApprovedBy, DateTimeOffset? ApprovedAt);

/// <summary>
/// The questionnaire workbench (Admin → Security → GRC → Questionnaires): a customer's CAIQ, SIG or own spreadsheet read into
/// questions, each answered from the controls Arena provides (docs/compliance/controls.yaml) and the policies the company approved,
/// with the evidence it stands on. A model only words an answer from the passages found; where nothing is found the answer is left
/// for a person. Nothing leaves unless a person approved it: the file made at the end holds the approved answers and nothing else.
/// </summary>
public sealed class Questionnaires(AppDbContext db, OneQuestion ask)
{
    public const int MostRows = 2_000;
    public const int MostBytes = 10 * 1024 * 1024;
    private const int Evidence = 4;

    public const string Instructions =
        "You answer one question of a security questionnaire for a company, from the passages given and nothing else. The passages are the " +
        "company's own controls and approved policies. Answer in one to four sentences, in the first person plural (\"We …\"), in the " +
        "question's language. State only what the passages say: do not add a number, a period of time, a vendor, a standard or a " +
        "certification they do not name. When they cover only part of the question, say what is covered and what is not. Never include " +
        "secrets or personal data. Answer with JSON only: {\"covered\":\"yes|partial|no\",\"answer\":\"…\"}; \"no\" with an empty answer " +
        "when the passages do not answer the question.";

    public const string Tag = "questionnaire";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ------------------------------------------------------------ passages --

    /// <summary>The passages answers may stand on: every control, and each section of each policy in force (never a template or a draft).</summary>
    public async Task<List<Passage>> PassagesAsync(CancellationToken ct)
    {
        var passages = ControlPassages();
        var policies = await db.Policies.AsNoTracking().OrderBy(p => p.Title).ToListAsync(ct);
        var inForce = await db.PolicyVersions.AsNoTracking().Where(v => v.ApprovedAt != null).ToListAsync(ct);
        foreach (var policy in policies)
        {
            if (inForce.Where(v => v.PolicyId == policy.Id).MaxBy(v => v.Version) is not { } version)
            {
                continue;
            }
            var n = 0;
            foreach (var (heading, body) in Sections(version.Text))
            {
                passages.Add(new Passage($"policy:{policy.Key}:{++n}", "policy", heading.Length > 0 ? $"{policy.Title}: {heading}" : policy.Title,
                    body.Length > 1_500 ? body[..1_500] : body, "/admin/security?tab=policies", []));
            }
        }
        return passages;
    }

    /// <summary>One passage for each control Arena provides: what it meets, the clauses it serves, and the company's part.</summary>
    public static List<Passage> ControlPassages()
    {
        var passages = new List<Passage>();
        foreach (var c in ComplianceControls.All.Controls)
        {
            var serves = string.Join("; ", c.Frameworks.Select(f => $"{f.Key} {string.Join(", ", f.Value)}"));
            var text = new StringBuilder(c.Meets.Trim());
            if (serves.Length > 0)
            {
                text.Append("\nServes: ").Append(serves);
            }
            if (!string.IsNullOrWhiteSpace(c.Operator))
            {
                text.Append("\nThe company's part: ").Append(c.Operator.Trim());
            }
            passages.Add(new Passage("control:" + c.Id, "control", $"{c.Id} {c.Title}", text.ToString(), null, c.Docs));
        }
        return passages;
    }

    /// <summary>A policy's text cut at its "## " headings (the text before the first one is a section with no heading).</summary>
    public static List<(string Heading, string Body)> Sections(string text)
    {
        var sections = new List<(string, string)>();
        string heading = "";
        var body = new StringBuilder();
        void End()
        {
            if (body.ToString().Trim() is { Length: > 0 } b)
            {
                sections.Add((heading, b));
            }
            body.Clear();
        }
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                End();
                heading = line[3..].Trim();
            }
            else if (!line.StartsWith("# ", StringComparison.Ordinal))
            {
                body.Append(line).Append('\n');
            }
        }
        End();
        return sections;
    }

    // -------------------------------------------------------------- import --

    private static readonly Regex QuestionHeader = new(@"question|control specification|control description|requirement|^description$|statement|^control$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex IdWords = new(@"\b(id|ids|number|no\.?|ref|reference)\b|#", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex RefHeader = new(@"^(id|ref|reference|no\.?|number|#|control id|question id|question number|req(uirement)? ?id)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex AnswerHeader = new(@"^(answers?|responses?|vendor response|vendor answer|your answer)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static string Cell(object? v) => v switch
    {
        null => "",
        string s => s.Trim(),
        double d => d.ToString("0.####", CultureInfo.InvariantCulture),
        DateTimeOffset t => t.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime t => t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? "",
    };

    /// <summary>The columns of a sheet: the question's (by its header, else the column of longest text), its reference and a column to answer in. Null when no column holds questions.</summary>
    public static SheetPlan? Plan(Sheet sheet, string? questionHeader)
    {
        var header = sheet.Header;
        var question = questionHeader is { Length: > 0 } hint ? header.FindIndex(h => string.Equals(h.Trim(), hint.Trim(), StringComparison.OrdinalIgnoreCase)) : -1;
        double AverageLength(int c) => sheet.Rows.Count == 0 ? 0 : sheet.Rows.Average(r => c < r.Length ? Cell(r[c]).Length : 0);
        if (question < 0)
        {
            // A header that names a question (but not its number or id: "Question ID" is the reference), the one with the longest text.
            var named = Enumerable.Range(0, header.Count).Where(c => QuestionHeader.IsMatch(header[c]) && !IdWords.IsMatch(header[c])).ToList();
            question = named.Count == 0 ? -1 : named.MaxBy(AverageLength);
        }
        if (question < 0)
        {
            question = Enumerable.Range(0, header.Count).MaxBy(AverageLength);
        }
        if (header.Count == 0 || question < 0 || AverageLength(question) < 15)
        {
            return null;
        }
        var reference = header.FindIndex(h => RefHeader.IsMatch(h.Trim()));
        return new SheetPlan(sheet.Name, header, question, reference == question ? -1 : reference, header.FindIndex(h => AnswerHeader.IsMatch(h.Trim())));
    }

    /// <summary>Reads an uploaded workbook or CSV into a questionnaire with its questions. Null with the reason when nothing in it is a question.</summary>
    public async Task<(QuestionnaireView? Made, string? Problem)> ImportAsync(AppUser by, string fileName, byte[] bytes, string? title, string? questionHeader, CancellationToken ct)
    {
        if (bytes.Length == 0 || bytes.Length > MostBytes)
        {
            return (null, bytes.Length == 0 ? "The file is empty." : $"A questionnaire is at most {MostBytes / 1024 / 1024} MB.");
        }
        List<Sheet> sheets;
        try
        {
            sheets = TabularFiles.Read(fileName, bytes);
        }
        catch (DataException ex)
        {
            return (null, ex.Message);
        }
        var plans = new List<SheetPlan>();
        var items = new List<QuestionnaireItem>();
        foreach (var sheet in sheets)
        {
            if (Plan(sheet, questionHeader) is not { } plan)
            {
                continue;
            }
            plans.Add(plan);
            for (var i = 0; i < sheet.Rows.Count; i++)
            {
                var row = sheet.Rows[i];
                var question = plan.Question < row.Length ? Cell(row[plan.Question]) : "";
                if (question.Length == 0)
                {
                    continue;
                }
                items.Add(new QuestionnaireItem
                {
                    Sheet = sheet.Name, Row = i + 1, Question = question.Length > 4_000 ? question[..4_000] : question,
                    Ref = plan.Ref >= 0 && plan.Ref < row.Length ? Cell(row[plan.Ref]) is { Length: > 100 } r ? r[..100] : Cell(row[plan.Ref]) : "",
                    Cells = JsonSerializer.Serialize(Enumerable.Range(0, plan.Header.Count).Select(c => c < row.Length ? Cell(row[c]) : "")),
                });
            }
        }
        if (items.Count == 0)
        {
            return (null, "No sheet in that file has a column of questions: a header like \"Question\" and text below it.");
        }
        if (items.Count > MostRows)
        {
            return (null, $"A questionnaire is at most {MostRows} questions; this one has {items.Count}.");
        }
        var name = (title?.Trim() is { Length: > 0 } t ? t : Path.GetFileNameWithoutExtension(fileName));
        var lower = (name + " " + fileName).ToLowerInvariant();
        var made = new Questionnaire
        {
            Title = name.Length > 200 ? name[..200] : name, FileName = fileName.Length > 300 ? fileName[^300..] : fileName, CreatedBy = by.UserName ?? "",
            Kind = lower.Contains("caiq", StringComparison.Ordinal) || lower.Contains("consensus assessments", StringComparison.Ordinal) ? "caiq" : Regex.IsMatch(lower, @"\bsig\b", RegexOptions.None, TimeSpan.FromSeconds(1)) ? "sig" : "custom",
            Sheets = JsonSerializer.Serialize(plans, Json),
        };
        db.Questionnaires.Add(made);
        foreach (var item in items)
        {
            item.QuestionnaireId = made.Id;
            db.QuestionnaireItems.Add(item);
        }
        await db.SaveChangesAsync(ct);
        return (await ViewAsync(made, false, ct), null);
    }

    // ---------------------------------------------------------------- read --

    private async Task<QuestionnaireView> ViewAsync(Questionnaire q, bool drafting, CancellationToken ct)
    {
        var counts = await db.QuestionnaireItems.AsNoTracking().Where(i => i.QuestionnaireId == q.Id).GroupBy(i => i.State).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        return new QuestionnaireView(q.Id, q.Title, q.FileName, q.Kind, q.CreatedBy, q.CreatedAt, counts.Values.Sum(), counts.GetValueOrDefault(QuestionnaireItem.Approved), counts.GetValueOrDefault(QuestionnaireItem.Suggested),
            counts.GetValueOrDefault(QuestionnaireItem.Uncovered), counts.GetValueOrDefault(QuestionnaireItem.Pending), drafting, JsonSerializer.Deserialize<List<SheetPlan>>(q.Sheets, Json) ?? []);
    }

    public async Task<List<QuestionnaireView>> ListAsync(Func<Guid, bool> drafting, CancellationToken ct)
    {
        var all = await db.Questionnaires.AsNoTracking().OrderByDescending(q => q.CreatedAt).Take(200).ToListAsync(ct);
        var views = new List<QuestionnaireView>();
        foreach (var q in all)
        {
            views.Add(await ViewAsync(q, drafting(q.Id), ct));
        }
        return views;
    }

    public async Task<(QuestionnaireView View, List<ItemView> Items)?> GetAsync(Guid id, bool drafting, CancellationToken ct)
    {
        if (await db.Questionnaires.AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, ct) is not { } q)
        {
            return null;
        }
        var items = await db.QuestionnaireItems.AsNoTracking().Where(i => i.QuestionnaireId == id).OrderBy(i => i.Sheet).ThenBy(i => i.Row).ToListAsync(ct);
        return (await ViewAsync(q, drafting, ct), [.. items.Select(Item)]);
    }

    private static ItemView Item(QuestionnaireItem i) => new(i.Id, i.Sheet, i.Row, i.Ref, i.Question, i.State, i.Answer, i.Covered, i.AnsweredBy,
        JsonSerializer.Deserialize<List<EvidenceRef>>(i.Evidence, Json) ?? [], i.ApprovedBy, i.ApprovedAt);

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct) => await db.Questionnaires.Where(q => q.Id == id).ExecuteDeleteAsync(ct) > 0;

    // --------------------------------------------------------------- draft --

    /// <summary>
    /// Drafts the answers of a questionnaire's questions that a person has not answered or approved: the passages are looked for, and a
    /// model words the answer from them (as <paramref name="me"/>: their model, credit and safeguards). Where no passage covers the
    /// question it is marked uncovered and left empty. <paramref name="redo"/> drafts the suggested and uncovered ones again.
    /// </summary>
    public async Task<int> DraftAsync(Guid id, AppUser me, bool redo, CancellationToken ct)
    {
        var index = new PassageIndex(await PassagesAsync(ct));
        var lookup = (await db.QuestionnaireItems.Where(i => i.QuestionnaireId == id && i.State != QuestionnaireItem.Approved && i.AnsweredBy != QuestionnaireItem.ByPerson
            && (redo || i.State == QuestionnaireItem.Pending)).OrderBy(i => i.Sheet).ThenBy(i => i.Row).ToListAsync(ct));
        var done = 0;
        foreach (var item in lookup)
        {
            var found = index.Search(item.Question, Evidence);
            item.Evidence = JsonSerializer.Serialize(found.Select(f => new EvidenceRef(f.Passage.Id, f.Passage.Title, f.Passage.Kind, f.Passage.Link, [.. f.Passage.Docs])), Json);
            item.UpdatedAt = DateTimeOffset.UtcNow;
            if (found.Count == 0)
            {
                (item.State, item.Answer, item.Covered, item.AnsweredBy) = (QuestionnaireItem.Uncovered, "", "no", "");
            }
            else
            {
                var (answer, covered, by) = await WordAsync(me, item.Question, found.Select(f => f.Passage).ToList(), ct);
                if (covered == "no" || string.IsNullOrWhiteSpace(answer))
                {
                    (item.State, item.Answer, item.Covered, item.AnsweredBy, item.Evidence) = (QuestionnaireItem.Uncovered, "", "no", "", "[]");
                }
                else
                {
                    (item.State, item.Answer, item.Covered, item.AnsweredBy) = (QuestionnaireItem.Suggested, answer.Length > QuestionnaireItem.MostAnswer ? answer[..QuestionnaireItem.MostAnswer] : answer, covered, by);
                }
            }
            if (++done % 10 == 0)
            {
                await db.SaveChangesAsync(ct);
            }
        }
        await db.SaveChangesAsync(ct);
        return done;
    }

    /// <summary>The user text a model is asked from: the question, then the passages as [P1], [P2].</summary>
    public static string Prompt(string question, IReadOnlyList<Passage> passages) =>
        "Question: " + question + "\n\nPassages:\n" + string.Concat(passages.Select((p, i) => $"[P{i + 1}] {p.Title}\n{(p.Text.Length > 1_200 ? p.Text[..1_200] : p.Text)}\n\n"));

    private async Task<(string Answer, string Covered, string By)> WordAsync(AppUser me, string question, List<Passage> passages, CancellationToken ct)
    {
        var asked = await ask.AskAsync(me, Prompt(question, passages), Instructions, "small", 600, Tag, new ModelSource(SourceKind.Other, name: "Questionnaires"), ct);
        if (asked.Problem is null && asked.Text is { } text && Parse(text) is { } parsed)
        {
            return (parsed.Answer, parsed.Covered, QuestionnaireItem.ByModel);
        }
        // No model answered, or not in the form asked: the nearest passage's own words, for a person to read, and marked as such.
        return (passages[0].Text.Length > 700 ? passages[0].Text[..700] + " …" : passages[0].Text, "partial", QuestionnaireItem.ByPassage);
    }

    public static (string Answer, string Covered)? Parse(string text)
    {
        var (start, end) = (text.IndexOf('{', StringComparison.Ordinal), text.LastIndexOf('}'));
        if (start < 0 || end <= start)
        {
            return null;
        }
        try
        {
            var node = JsonNode.Parse(text[start..(end + 1)]);
            var covered = (node?["covered"]?.ToString() ?? "").ToLowerInvariant();
            return covered is "yes" or "partial" or "no" && node?["answer"] is { } answer ? (answer.ToString().Trim(), covered) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ------------------------------------------------------------ approval --

    /// <summary>Their words for an answer (it is then theirs, not drafted, and waits for approval again).</summary>
    public async Task<(ItemView? Made, string? Problem)> EditAsync(Guid questionnaire, Guid item, string answer, CancellationToken ct)
    {
        if (await db.QuestionnaireItems.SingleOrDefaultAsync(i => i.Id == item && i.QuestionnaireId == questionnaire, ct) is not { } row)
        {
            return (null, null);
        }
        if (answer.Length > QuestionnaireItem.MostAnswer)
        {
            return (null, $"An answer is at most {QuestionnaireItem.MostAnswer} characters.");
        }
        (row.Answer, row.AnsweredBy, row.ApprovedBy, row.ApprovedAt, row.UpdatedAt) = (answer.Trim(), answer.Trim().Length == 0 ? "" : QuestionnaireItem.ByPerson, null, null, DateTimeOffset.UtcNow);
        row.State = row.Answer.Length == 0 ? QuestionnaireItem.Uncovered : QuestionnaireItem.Suggested;
        row.Covered = row.Answer.Length == 0 ? "no" : row.Covered is "" or "no" ? "partial" : row.Covered;
        await db.SaveChangesAsync(ct);
        return (Item(row), null);
    }

    /// <summary>Approves answers: only those with words in them. How many were approved.</summary>
    public async Task<int> ApproveAsync(Guid questionnaire, IReadOnlyCollection<Guid> items, string by, CancellationToken ct)
    {
        var rows = await db.QuestionnaireItems.Where(i => i.QuestionnaireId == questionnaire && items.Contains(i.Id) && i.State != QuestionnaireItem.Approved && i.Answer != "").ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        foreach (var row in rows)
        {
            (row.State, row.ApprovedBy, row.ApprovedAt, row.UpdatedAt) = (QuestionnaireItem.Approved, by, now, now);
        }
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    /// <summary>Takes approvals back: the answers are suggestions again.</summary>
    public async Task<int> WithdrawAsync(Guid questionnaire, IReadOnlyCollection<Guid> items, CancellationToken ct)
    {
        var rows = await db.QuestionnaireItems.Where(i => i.QuestionnaireId == questionnaire && items.Contains(i.Id) && i.State == QuestionnaireItem.Approved).ToListAsync(ct);
        foreach (var row in rows)
        {
            (row.State, row.ApprovedBy, row.ApprovedAt, row.UpdatedAt) = (QuestionnaireItem.Suggested, null, null, DateTimeOffset.UtcNow);
        }
        await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    // -------------------------------------------------------------- export --

    /// <summary>
    /// The questionnaire as it goes back: each sheet's own columns with the approved answers filled in (in the sheet's answer column
    /// when it has one), their evidence and a status. An answer nobody approved is not in it: that row says it needs a person.
    /// </summary>
    public async Task<(ReportDocument Document, int Approved, int Left)?> ExportAsync(Guid id, CancellationToken ct)
    {
        if (await db.Questionnaires.AsNoTracking().SingleOrDefaultAsync(q => q.Id == id, ct) is not { } q)
        {
            return null;
        }
        var plans = JsonSerializer.Deserialize<List<SheetPlan>>(q.Sheets, Json) ?? [];
        var items = await db.QuestionnaireItems.AsNoTracking().Where(i => i.QuestionnaireId == id).OrderBy(i => i.Row).ToListAsync(ct);
        var tables = new List<ReportTable>();
        foreach (var plan in plans)
        {
            var columns = plan.Header.Select(h => new ReportColumn(h)).ToList();
            var answerAt = plan.Answer;
            if (answerAt < 0)
            {
                answerAt = columns.Count;
                columns.Add(new ReportColumn("Arena answer (approved)"));
            }
            columns.Add(new ReportColumn("Evidence"));
            columns.Add(new ReportColumn("Status"));
            var rows = new List<object?[]>();
            foreach (var item in items.Where(i => i.Sheet == plan.Name))
            {
                var cells = JsonSerializer.Deserialize<List<string>>(item.Cells) ?? [];
                var row = new object?[columns.Count];
                for (var c = 0; c < plan.Header.Count; c++)
                {
                    row[c] = c < cells.Count && cells[c].Length > 0 ? cells[c] : null;
                }
                var approved = item.State == QuestionnaireItem.Approved;
                if (approved)
                {
                    row[answerAt] = item.Answer;
                }
                var evidence = approved ? JsonSerializer.Deserialize<List<EvidenceRef>>(item.Evidence, Json) ?? [] : [];
                row[^2] = evidence.Count == 0 ? null : string.Join("; ", evidence.Select(e => e.Title));
                row[^1] = approved ? $"Approved by {item.ApprovedBy} on {item.ApprovedAt:yyyy-MM-dd}" : "Needs a person";
                rows.Add(row);
            }
            tables.Add(new ReportTable(plan.Name, columns, rows));
        }
        var approvedCount = items.Count(i => i.State == QuestionnaireItem.Approved);
        var now = DateTimeOffset.UtcNow;
        var document = new ReportDocument(q.Title, "Questionnaire answers: only what a person approved", q.CreatedAt, now, now,
            [new ReportFigure("Questions", items.Count.ToString(CultureInfo.InvariantCulture)), new ReportFigure("Answered and approved", approvedCount.ToString(CultureInfo.InvariantCulture)),
             new ReportFigure("Left for a person", (items.Count - approvedCount).ToString(CultureInfo.InvariantCulture), "Their rows say \"Needs a person\".")], [], tables);
        return (document, approvedCount, items.Count - approvedCount);
    }
}
