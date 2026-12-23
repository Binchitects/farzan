// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Experts;

/// <summary>Why someone is thought to know a subject, from the strongest sign to the weakest.</summary>
public static class ExpertKinds
{
    /// <summary>A code owner: named in CODEOWNERS for the files the subject lives in.</summary>
    public const string Owner = "owner";
    /// <summary>Assigned an issue about the subject.</summary>
    public const string Assignee = "assignee";
    /// <summary>Wrote a document about the subject (a wiki page, an issue, a Confluence page).</summary>
    public const string Author = "author";
    /// <summary>Wrote an issue or a merge request about the subject.</summary>
    public const string Contributor = "contributor";
}

/// <summary>
/// Someone who asked not to be found (Wiki → People → You in the finder). They are never listed or ranked, nothing about them is
/// kept for the finder, and they are not asked about. Gone with the person when their data is erased.
/// </summary>
public sealed class ExpertOptOut
{
    public Guid UserId { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// The author a document's source named (a GitLab issue's, a Confluence page's), kept as the source wrote it (a login or a
/// display name, in lower case). Whether it is a person here, and whether they may be listed, is decided when someone asks.
/// Gone with its document, and when the person opts out or their data is erased.
/// </summary>
public sealed class ExpertSignal
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid DocumentId { get; set; }
    public required string Person { get; set; }
    /// <summary>"author" (wrote it) or "assignee" (was given it).</summary>
    public string Kind { get; set; } = ExpertKinds.Author;
    /// <summary>When the document was written or last changed, as its source says; null when it does not.</summary>
    public DateTimeOffset? At { get; set; }
}
