// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Llm.Core.Code;

/// <summary>
/// What a change report covers: the last days before the run, days from one date to another (UTC), or the commits a
/// repository's ref has that an earlier ref has not. One of the three.
/// </summary>
public sealed record ReviewPeriod(int? Days = null, DateOnly? From = null, DateOnly? To = null, string? SinceRef = null)
{
    public const int DefaultDays = 14;
    public const int MostDays = 366;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>As the tables keep it (jsonb).</summary>
    public string Write() => JsonSerializer.Serialize(this, Json);

    public static ReviewPeriod? Read(string? json) => json is null ? null : JsonSerializer.Deserialize<ReviewPeriod>(json, Json);

    /// <summary>Its first and last moment for a run started then; neither for one from a ref.</summary>
    public (DateTimeOffset? Since, DateTimeOffset? Until) At(DateTimeOffset run) =>
        SinceRef is not null ? (null, null)
        : From is { } f ? (Midnight(f), To is { } t ? Midnight(t.AddDays(1)).AddSeconds(-1) : run)
        : (run.AddDays(-(Days ?? DefaultDays)), run);

    private static DateTimeOffset Midnight(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}

/// <summary>
/// A change report: who changed what in a run's repositories over its period. What is said of a person is in
/// <see cref="People"/>, a row each, so it is theirs to have and goes when they do; here only what is said of the repositories.
/// </summary>
public sealed class ChangeReport
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid RunId { get; set; }
    /// <summary>Who ran it.</summary>
    public Guid UserId { get; set; }
    public DateTimeOffset? Since { get; set; }
    public DateTimeOffset? Until { get; set; }
    /// <summary>The repositories' part and the rules everything in it follows (JSON).</summary>
    public string Content { get; set; } = "{}";
    /// <summary>Whether people's metrics read it: only one a reviews admin ran, so nobody writes their own.</summary>
    public bool Counts { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ChangeReportPerson> People { get; set; } = [];
}

/// <summary>One author in a change report, as the repositories' history names them.</summary>
public sealed class ChangeReportPerson
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ReportId { get; set; }
    /// <summary>The person here with that address; null: nobody here has it.</summary>
    public Guid? UserId { get; set; }
    /// <summary>The one repository this is about, where each is reported by itself; null: all of the run's.</summary>
    public string? Repo { get; set; }
    public required string Name { get; set; }
    public required string Email { get; set; }
    /// <summary>What they changed, the estimate of their time and the assessment, each with its basis (JSON).</summary>
    public string Content { get; set; } = "{}";
}
