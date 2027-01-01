// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Llm.Core.Code;

/// <summary>A skill a code review's run used.</summary>
/// <param name="Repo">The repository it was for; null: all of them (a fixed or pinned one).</param>
/// <param name="Pinned">The task names it; otherwise the model chose it.</param>
/// <param name="Why">In the model's words, why it chose it.</param>
public sealed record RunSkill(string Name, string Title, string? Repo = null, bool Pinned = false, string? Why = null);

/// <summary>The skills of one run: how they came to it, and what came of it.</summary>
/// <param name="Offered">How many the model chose from; 0: it was not asked.</param>
/// <param name="Notes">What did not go as asked: an answer that could not be read, skills there was no room for.</param>
public sealed record RunSkills(int Offered = 0, IReadOnlyList<RunSkill>? Used = null, IReadOnlyList<string>? Notes = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>As the table keeps it (jsonb).</summary>
    public string Write() => JsonSerializer.Serialize(this, Json);

    public static RunSkills Read(string json) => JsonSerializer.Deserialize<RunSkills>(json, Json) ?? new();
}
