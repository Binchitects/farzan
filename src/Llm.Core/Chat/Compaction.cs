// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Chat;

/// <summary>
/// One compaction of a person's memories or skills (or of the company's, by an admin): first a preview that changes nothing,
/// then, once applied, its backup: what each item was, whole, so Undo puts it back. It holds the person's words, so it goes
/// with "Forget all", with an erasure and with the person.
/// </summary>
public sealed class Compaction
{
    public const string Memories = "memories";
    public const string Skills = "skills";

    /// <summary>Those that say the same, into one.</summary>
    public const string Merge = "merge";
    /// <summary>A long one in fewer words, and what is not read any more dropped.</summary>
    public const string Shrink = "shrink";
    public const string Both = "both";
    public static readonly string[] Modes = [Merge, Shrink, Both];

    /// <summary>The preview's id.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>Whose items they are; for the company's, the admin who asked.</summary>
    public Guid UserId { get; set; }
    /// <summary>memories or skills.</summary>
    public required string Store { get; set; }
    /// <summary>The company's items, not a person's.</summary>
    public bool Company { get; set; }
    public required string Mode { get; set; }
    /// <summary>What was looked at: all, tag:…, project:… or ids.</summary>
    public required string Scope { get; set; }
    /// <summary>The changes a preview plans (JSON); once applied, which items became which, without their words.</summary>
    public string Changes { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>The backup's id, once applied.</summary>
    public Guid? BackupId { get; set; }
    public DateTimeOffset? AppliedAt { get; set; }
    /// <summary>How many changes were made, and the tokens they save each time the items are read.</summary>
    public int Applied { get; set; }
    public int SavedTokens { get; set; }
    /// <summary>What each change found, whole (JSON): its items as they were, and the print of what it left.</summary>
    public string? Backup { get; set; }
    /// <summary>Until when it can be undone: the backup goes then.</summary>
    public DateTimeOffset? BackupUntil { get; set; }
    public DateTimeOffset? UndoneAt { get; set; }
}
