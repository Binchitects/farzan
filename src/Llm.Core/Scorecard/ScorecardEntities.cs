// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Core.Scorecard;

/// <summary>
/// An admin's say about a KPI: for one that comes with Arena, what differs from its defaults; for one of the company's own,
/// the whole of it (its number is typed or imported).
/// </summary>
public sealed class ScorecardKpi
{
    public required string Key { get; set; }
    public bool Custom { get; set; }
    public string? Name { get; set; }
    public string? Domain { get; set; }
    public string? Unit { get; set; }
    public string? Description { get; set; }
    /// <summary>The value that scores 0; above the target when less is better.</summary>
    public double? Floor { get; set; }
    /// <summary>The value that scores 100.</summary>
    public double? Target { get; set; }
    public double? Weight { get; set; }
    /// <summary>Left out of the scorecard.</summary>
    public bool Off { get; set; }
}

/// <summary>The scorecard's own settings: one row.</summary>
public sealed class ScorecardSettings
{
    public const int OnlyId = 1;

    public int Id { get; set; } = OnlyId;
    /// <summary>At or above this a score is on track.</summary>
    public double OnTrack { get; set; } = 75;
    /// <summary>At or above this (and below on track) it is at risk; below, off track.</summary>
    public double AtRisk { get; set; } = 50;
    /// <summary>Each domain's weight, as JSON: {"people": 20, ...}; a domain not named has the default.</summary>
    public string DomainWeights { get; set; } = "{}";
    /// <summary>The groups scored on their own besides the whole company.</summary>
    public List<Guid> Groups { get; set; } = [];
}

/// <summary>A week of a scope as measured: kept as it was, with the thresholds and weights of the day.</summary>
public sealed class ScorecardWeek
{
    /// <summary>The Monday it starts on (UTC).</summary>
    public DateOnly Week { get; set; }
    /// <summary>"" for the whole company, else a group's id.</summary>
    public string Scope { get; set; } = "";
    public DateTimeOffset MeasuredAt { get; set; }
    public double OnTrack { get; set; }
    public double AtRisk { get; set; }
    public string DomainWeights { get; set; } = "{}";
    /// <summary>What marks a domain off track whatever its score, as JSON: [{"domain": "safety", "why": "..."}].</summary>
    public string Gates { get; set; } = "[]";
}

/// <summary>One KPI's number in a week, with the floor, target and weight it was scored with.</summary>
public sealed class ScorecardValue
{
    public DateOnly Week { get; set; }
    public string Scope { get; set; } = "";
    public required string Kpi { get; set; }
    public required string Domain { get; set; }
    /// <summary>null: not measured (left out of the score, never counted as zero).</summary>
    public double? Value { get; set; }
    /// <summary>How many things the number is from (requests, tasks, answers); null for a typed one.</summary>
    public int? Sample { get; set; }
    public double Floor { get; set; }
    public double Target { get; set; }
    public double Weight { get; set; }
    /// <summary>measured, pulse or entered.</summary>
    public required string Source { get; set; }
    /// <summary>Who typed or imported it.</summary>
    public string? EnteredBy { get; set; }
}

/// <summary>A person's answer to a week's pulse: two questions, 1 (no) to 5 (yes). Only totals are ever shown.</summary>
public sealed class PulseAnswer
{
    public DateOnly Week { get; set; }
    public Guid UserId { get; set; }
    public int Satisfaction { get; set; }
    public int Helped { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>A person's skills as they stood at the end of a week.</summary>
public sealed class PersonSkillWeek
{
    public DateOnly Week { get; set; }
    public Guid UserId { get; set; }
    public double Score { get; set; }
    public required string Level { get; set; }
    /// <summary>Each skill's score, days and points, as JSON.</summary>
    public required string Skills { get; set; }
}

/// <summary>The rules for people's skills as an admin set them: one row, as JSON.</summary>
public sealed class SkillSettingsRow
{
    public const int OnlyId = 1;
    public int Id { get; set; } = OnlyId;
    public string Content { get; set; } = "{}";
}

/// <summary>A person's number over a window of days up to when it was worked out, with what it rests on.</summary>
public sealed class PersonMetric
{
    public const int LongestName = 300;

    public Guid UserId { get; set; }
    /// <summary>programming, tests, reviews, fixes, code-arena, or a kind and a name: knowledge:security, language:C#, area:api: src/Cart.</summary>
    public required string Metric { get; set; }
    /// <summary>In days.</summary>
    public int Window { get; set; }
    public double Value { get; set; }
    /// <summary>What the value rests on, as JSON: in words, how many things, the commits and the judgements.</summary>
    public string Basis { get; set; } = "{}";
    public DateTimeOffset At { get; set; }
}

public static class ScorecardModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<ScorecardKpi>(e =>
        {
            e.ToTable("scorecard_kpis");
            e.HasKey(k => k.Key);
            e.Property(k => k.Key).HasMaxLength(60);
            e.Property(k => k.Name).HasMaxLength(120);
            e.Property(k => k.Domain).HasMaxLength(20);
            e.Property(k => k.Unit).HasMaxLength(20);
            e.Property(k => k.Description).HasMaxLength(500);
        });
        builder.Entity<ScorecardSettings>(e =>
        {
            e.ToTable("scorecard_settings");
            e.Property(s => s.Id).ValueGeneratedNever();
        });
        builder.Entity<ScorecardWeek>(e =>
        {
            e.ToTable("scorecard_weeks");
            e.HasKey(w => new { w.Week, w.Scope });
            e.Property(w => w.Scope).HasMaxLength(40);
        });
        builder.Entity<ScorecardValue>(e =>
        {
            e.ToTable("scorecard_values");
            e.HasKey(v => new { v.Week, v.Scope, v.Kpi });
            e.Property(v => v.Scope).HasMaxLength(40);
            e.Property(v => v.Kpi).HasMaxLength(60);
            e.Property(v => v.Domain).HasMaxLength(20);
            e.Property(v => v.Source).HasMaxLength(20);
            e.Property(v => v.EnteredBy).HasMaxLength(256);
        });
        builder.Entity<PulseAnswer>(e =>
        {
            e.ToTable("pulse_answers");
            e.HasKey(a => new { a.Week, a.UserId });
            e.HasIndex(a => a.UserId);
            e.HasOne<AppUser>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<PersonSkillWeek>(e =>
        {
            e.ToTable("person_skill_weeks");
            e.HasKey(w => new { w.Week, w.UserId });
            e.HasIndex(w => w.UserId);
            e.Property(w => w.Level).HasMaxLength(40);
            e.HasOne<AppUser>().WithMany().HasForeignKey(w => w.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<PersonMetric>(e =>
        {
            e.ToTable("person_metrics");
            e.HasKey(m => new { m.UserId, m.Metric, m.Window });
            e.HasIndex(m => m.Window);
            e.Property(m => m.Metric).HasMaxLength(PersonMetric.LongestName);
            e.Property(m => m.Basis).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            e.HasOne<AppUser>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<SkillSettingsRow>(e =>
        {
            e.ToTable("skill_settings");
            e.Property(s => s.Id).ValueGeneratedNever();
        });
    }
}
