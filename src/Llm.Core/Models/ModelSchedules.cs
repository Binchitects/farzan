// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Models;

/// <summary>
/// The working hours of a model, of a group of models, or of all (docs/design/working-hours.md): outside them the model is
/// unloaded, nothing loads it, and requests for it are refused. Not <see cref="ModelWindow"/>, which only chooses what is kept loaded.
/// </summary>
public sealed class ModelSchedule
{
    public const string OneModel = "model";
    public const string Group = "group";
    public const string All = "all";
    public static readonly IReadOnlyList<string> Scopes = [OneModel, Group, All];

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    /// <summary>Off: as if it were not there.</summary>
    public bool Enabled { get; set; } = true;
    public string Scope { get; set; } = OneModel;
    /// <summary>The models it is for: one for <see cref="OneModel"/>, one or more for <see cref="Group"/>, none for <see cref="All"/>.</summary>
    public List<string> Models { get; set; } = [];
    /// <summary>An IANA name; null: the setting's (ModelHours:TimeZone).</summary>
    public string? TimeZone { get; set; }
    /// <summary>When it is open; none: never.</summary>
    public List<OpenWindow> Windows { get; set; } = [];
    /// <summary>The dates no window starts on.</summary>
    public List<DateOnly> Holidays { get; set; } = [];
    /// <summary>Loaded this long before opening (its requests still refused); 0: nothing is loaded outside the hours.</summary>
    public int PrewarmMinutes { get; set; }
    /// <summary>How long answers under way at closing may take to end, the model loaded meanwhile; 0: it is unloaded at closing.</summary>
    public int FinishMinutes { get; set; }
    /// <summary>What closing unloaded is loaded again at opening; false: when it is asked for.</summary>
    public bool LoadAtOpen { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A window of a <see cref="ModelSchedule"/>, in its zone's wall-clock time.</summary>
public sealed class OpenWindow
{
    /// <summary>The days it starts on, ISO: Monday 1 to Sunday 7.</summary>
    public List<int> Days { get; set; } = [];
    public TimeOnly Start { get; set; }
    /// <summary>Until (not including). Before the start: the next day; equal: a whole day.</summary>
    public TimeOnly End { get; set; }
}

/// <summary>A model its closing unloaded and that is owed a load at its opening: in the database, so that a restart in between does not lose it.</summary>
public sealed class ModelClosure
{
    public required string Model { get; set; }
    public DateTimeOffset ClosedAt { get; set; }
}
