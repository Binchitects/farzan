// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Compliance;

/// <summary>
/// One file that left Arena (a report, a canvas, a written report, a chat saved): its code (written into the file, signed),
/// who took it and when, what it was, its label, and its bytes' SHA-256, so a leaked copy names its export (Admin →
/// Security → Exports).
/// </summary>
public sealed class ExportMark
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The code in the file: 12 letters and digits, unique.</summary>
    public required string Code { get; set; }
    public Guid? UserId { get; set; }
    /// <summary>Who, as they were then (their user name), kept when the person is removed.</summary>
    public required string Person { get; set; }
    /// <summary>The file's name as it was given.</summary>
    public required string What { get; set; }
    public required string Format { get; set; }
    public string? Label { get; set; }
    /// <summary>The marked file's SHA-256 (lower-case hex): an exact copy is found by it alone.</summary>
    public required string Sha256 { get; set; }
    public long Size { get; set; }
    public DateTimeOffset At { get; set; }
}
