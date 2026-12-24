// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Models;

/// <summary>
/// A 3D model of the studio's library (Admin → Models → 3D models): its name at the gateway and in the chat, the engine that
/// runs it, its folder of files in the model library, what it needs of the GPU, and its price. One of them is the default:
/// the one the chat tool, the studio and /v1/3d/generations use when no other is named. A refiner (its engine says so) works on a
/// model already made, and is never the default.
/// </summary>
public sealed class Model3d
{
    public required string Name { get; set; }
    /// <summary>The studio server's engine for it: triposr, triposg, detailgen3d.</summary>
    public required string Engine { get; set; }
    /// <summary>Its files' folder in the model library, under studio/.</summary>
    public required string Folder { get; set; }
    /// <summary>The GPU memory it takes as it works, in MB; null: what its engine usually takes.</summary>
    public int? GpuMb { get; set; }
    /// <summary>How long a model takes, in seconds, as measured or told; null: its engine's usual.</summary>
    public int? Seconds { get; set; }
    /// <summary>Its price for one model made; null: Settings → Prices.</summary>
    public decimal? UnitPrice { get; set; }
    public bool IsDefault { get; set; }
    public string? Note { get; set; }
    /// <summary>What its last test found: when, how long it took and how many faces came out; null: never tested.</summary>
    public DateTimeOffset? TestedAt { get; set; }
    public int? TestSeconds { get; set; }
    public int? TestFaces { get; set; }
    public string? TestError { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
