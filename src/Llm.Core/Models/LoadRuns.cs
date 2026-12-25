// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Microsoft.EntityFrameworkCore;

namespace Llm.Core.Models;

/// <summary>
/// A load test (Admin → Benchmarks → Load test): a model asked by more and more people at once, step by step. It never starts
/// again by itself: what an admin confirmed was one run. Its parameters and the numbers of each step are kept as JSON.
/// </summary>
public sealed class LoadRun
{
    public const string Running = "running", Done = "done", Failed = "failed", Stopped = "stopped", Interrupted = "interrupted";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The model, by its name at the gateway (NAME@i: one copy of it).</summary>
    public required string Model { get; set; }
    /// <summary>gateway (as people ask) or engine (straight to the engine, past the gateway).</summary>
    public required string Target { get; set; }
    public string Status { get; set; } = Running;
    public string? Error { get; set; }
    /// <summary>What was asked, as JSON.</summary>
    public string Parameters { get; set; } = "{}";
    /// <summary>The limits the file descriptors, the pool and the estimate said before it started, as JSON.</summary>
    public string Preflight { get; set; } = "{}";
    /// <summary>Each step's numbers, as JSON, kept as the step ends.</summary>
    public string Steps { get; set; } = "[]";
    public int StepsDone { get; set; }
    /// <summary>The most tokens a second all together at any step, and with how many users.</summary>
    public double? PeakTokensPerSecond { get; set; }
    public int? PeakUsers { get; set; }
    /// <summary>The most users that stayed within the limits the run was started with; null: none did.</summary>
    public int? KneeUsers { get; set; }
    public Guid? ById { get; set; }
    public required string ByEmail { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>While it runs: a run whose beat is old belongs to no live process, and is ended as interrupted.</summary>
    public DateTimeOffset? BeatAt { get; set; }
}

public static class LoadModel
{
    public static void Configure(ModelBuilder builder) =>
        builder.Entity<LoadRun>(e =>
        {
            e.ToTable("load_runs");
            e.Property(r => r.Model).HasMaxLength(200);
            e.Property(r => r.Target).HasMaxLength(20);
            e.Property(r => r.Status).HasMaxLength(20);
            e.Property(r => r.Error).HasMaxLength(2000);
            e.Property(r => r.ByEmail).HasMaxLength(256);
            e.HasIndex(r => new { r.Model, r.StartedAt });
            e.HasIndex(r => r.Status);
        });
}
