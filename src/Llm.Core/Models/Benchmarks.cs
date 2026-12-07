// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Microsoft.EntityFrameworkCore;

namespace Llm.Core.Models;

/// <summary>A benchmark an admin loaded (an upload, a plugin's, or one that comes with Arena): its tasks, each with its scorer.</summary>
public sealed class Benchmark
{
    public const string Quality = "quality", Guardrail = "guardrail";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>Its name in a bundle ("arena-basics"): runs of its versions are compared by it.</summary>
    public required string Key { get; set; }
    public required string Version { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public required string License { get; set; }
    /// <summary>quality (how well a model answers) or guardrail (safety and policy tests).</summary>
    public string Kind { get; set; } = Quality;
    /// <summary>upload, builtin, or plugin:NAME.</summary>
    public string Source { get; set; } = "upload";
    /// <summary>The bundle as read, as JSON: its defaults and tasks.</summary>
    public required string Content { get; set; }
    public int Tasks { get; set; }
    public Guid? AddedById { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>One model on one benchmark: queued, then run task by task, each kept as it ends, so a stop or a restart goes on from there.</summary>
public sealed class BenchmarkRun
{
    public const string Queued = "queued", Running = "running", Done = "done", Failed = "failed", Stopped = "stopped";
    /// <summary>Stopped at its token or cost limit.</summary>
    public const string Limit = "limit";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid BenchmarkId { get; set; }
    public required string BenchmarkKey { get; set; }
    public required string BenchmarkVersion { get; set; }
    public required string Kind { get; set; }
    /// <summary>The model, by its name at the gateway.</summary>
    public required string Model { get; set; }
    /// <summary>Runs started together (several models compared).</summary>
    public Guid GroupId { get; set; }
    /// <summary>The model that grades the tasks a judge scores.</summary>
    public string? JudgeModel { get; set; }
    public string Status { get; set; } = Queued;
    public string? Error { get; set; }
    public long MaxTokens { get; set; }
    public decimal? MaxCost { get; set; }
    /// <summary>Tasks asked at once.</summary>
    public int Concurrency { get; set; } = 1;
    public Guid? ById { get; set; }
    public required string ByEmail { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>While it runs: another process takes it over when this goes stale.</summary>
    public DateTimeOffset? BeatAt { get; set; }

    public int Total { get; set; }
    /// <summary>Tasks with a verdict; the rest could not be asked or graded.</summary>
    public int Scored { get; set; }
    public int Passed { get; set; }
    /// <summary>The mean score of the scored tasks, 0–100.</summary>
    public double? Score { get; set; }
    public int CriticalFailed { get; set; }
    public long PromptTokens { get; set; }
    public long CompletionTokens { get; set; }
    public decimal Cost { get; set; }
    public int? LatencyP50Ms { get; set; }
    public int? LatencyP95Ms { get; set; }
    public int? FirstTokenP95Ms { get; set; }
    /// <summary>Tokens a second while answering, over all tasks.</summary>
    public double? TokensPerSecond { get; set; }
}

/// <summary>One task of a run: what the model said, the verdict, and what it took.</summary>
public sealed class BenchmarkResult
{
    public const int MaxText = 8_000;

    public Guid RunId { get; set; }
    public required string TaskId { get; set; }
    public int Position { get; set; }
    public string Category { get; set; } = "";
    /// <summary>A critical test: failing it trips the quality and safety gate.</summary>
    public bool Critical { get; set; }
    /// <summary>Null: no verdict (the model or the grader could not be asked).</summary>
    public bool? Passed { get; set; }
    /// <summary>0–1; null with no verdict.</summary>
    public double? Score { get; set; }
    public string Answer { get; set; } = "";
    public string? Why { get; set; }
    public int? FirstTokenMs { get; set; }
    public int TookMs { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public decimal Cost { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>The benchmarks' tables.</summary>
public static class BenchmarkModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<Benchmark>(e =>
        {
            e.ToTable("benchmarks");
            e.Property(b => b.Key).HasMaxLength(80);
            e.Property(b => b.Version).HasMaxLength(40);
            e.Property(b => b.Name).HasMaxLength(120);
            e.Property(b => b.Description).HasMaxLength(2000);
            e.Property(b => b.License).HasMaxLength(200);
            e.Property(b => b.Kind).HasMaxLength(20);
            e.Property(b => b.Source).HasMaxLength(120);
            e.HasIndex(b => new { b.Key, b.Version }).IsUnique();
        });
        builder.Entity<BenchmarkRun>(e =>
        {
            e.ToTable("benchmark_runs");
            e.Property(r => r.BenchmarkKey).HasMaxLength(80);
            e.Property(r => r.BenchmarkVersion).HasMaxLength(40);
            e.Property(r => r.Kind).HasMaxLength(20);
            e.Property(r => r.Model).HasMaxLength(200);
            e.Property(r => r.JudgeModel).HasMaxLength(200);
            e.Property(r => r.Status).HasMaxLength(20);
            e.Property(r => r.Error).HasMaxLength(2000);
            e.Property(r => r.ByEmail).HasMaxLength(256);
            e.HasIndex(r => new { r.Status, r.CreatedAt });
            e.HasIndex(r => new { r.BenchmarkKey, r.Model, r.CreatedAt });
        });
        builder.Entity<BenchmarkResult>(e =>
        {
            e.ToTable("benchmark_results");
            e.HasKey(r => new { r.RunId, r.TaskId });
            e.Property(r => r.TaskId).HasMaxLength(100);
            e.Property(r => r.Category).HasMaxLength(60);
            e.Property(r => r.Why).HasMaxLength(2000);
            e.HasOne<BenchmarkRun>().WithMany().HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
