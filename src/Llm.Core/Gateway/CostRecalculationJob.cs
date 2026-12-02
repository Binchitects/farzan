// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Gateway;

/// <summary>
/// Past costs worked out again at today's prices over a time (the whole history by default), a day at a time: the ledger's
/// requests and the chats' answers. A dry run counts what would change; a run changes it. Its cursor is where it got to,
/// so a restart or a stop goes on from there; its totals before and after, and by month, model and person, are its report.
/// </summary>
public sealed class CostRecalculationJob
{
    public const string Queued = "queued", Running = "running", Stopped = "stopped", Done = "done", Failed = "failed";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? ById { get; set; }
    public DateTimeOffset From { get; set; }
    public DateTimeOffset To { get; set; }
    /// <summary>Only costs booked as free (else every cost in the time).</summary>
    public bool OnlyFree { get; set; }
    /// <summary>False: a dry run, which only counts.</summary>
    public bool Apply { get; set; }
    public string State { get; set; } = Queued;
    /// <summary>Everything before this is done.</summary>
    public DateTimeOffset Cursor { get; set; }
    public int RequestRows { get; set; }
    public decimal RequestsBefore { get; set; }
    public decimal RequestsAfter { get; set; }
    public int AnswerRows { get; set; }
    public decimal AnswersBefore { get; set; }
    public decimal AnswersAfter { get; set; }
    /// <summary>What could not be priced again (speech and transcriptions in the log, media whose files were deleted).</summary>
    public int Unpriced { get; set; }
    /// <summary>The changes by month, model and person, before and after (JSON).</summary>
    public string Breakdown { get; set; } = "{}";
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
}
