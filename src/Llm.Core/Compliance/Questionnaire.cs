// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Compliance;

/// <summary>
/// A security questionnaire a customer sent (CAIQ, SIG, or the customer's own spreadsheet), uploaded to be answered from the
/// company's controls and approved policies. Its questions are <see cref="QuestionnaireItem"/>s; an answer leaves only when a person approved it.
/// </summary>
public sealed class Questionnaire
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Title { get; set; }
    public required string FileName { get; set; }
    /// <summary>"caiq", "sig" or "custom", from the file's name and title.</summary>
    public string Kind { get; set; } = "custom";
    /// <summary>The sheets read and the columns found (JSON: name, header, question column, reference column, answer column).</summary>
    public string Sheets { get; set; } = "[]";
    public required string CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>One question of a questionnaire, with the answer drafted for it, the evidence the draft stands on, and whether a person approved it.</summary>
public sealed class QuestionnaireItem
{
    /// <summary>Not drafted yet; drafted and waiting for a person; no control or policy covers it; approved by a person.</summary>
    public const string Pending = "pending", Suggested = "suggested", Uncovered = "uncovered", Approved = "approved";

    /// <summary>Who wrote the answer: a model from the passages, the passage's own words (no model answered), a person.</summary>
    public const string ByModel = "model", ByPassage = "passage", ByPerson = "person";

    public const int MostAnswer = 4_000;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid QuestionnaireId { get; set; }
    public required string Sheet { get; set; }
    /// <summary>The row in its sheet (1 is the first below the header).</summary>
    public int Row { get; set; }
    public string Ref { get; set; } = "";
    public required string Question { get; set; }
    /// <summary>The row's cells as uploaded (JSON list of text).</summary>
    public string Cells { get; set; } = "[]";
    public string State { get; set; } = Pending;
    public string Answer { get; set; } = "";
    /// <summary>"yes", "partial" or "no": how much of the question the passages answer ("" before it is drafted).</summary>
    public string Covered { get; set; } = "";
    public string AnsweredBy { get; set; } = "";
    /// <summary>The controls and policy sections the draft stands on (JSON: id, title, kind, link, docs).</summary>
    public string Evidence { get; set; } = "[]";
    public string? ApprovedBy { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
