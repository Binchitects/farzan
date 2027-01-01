// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Frozen;

namespace Llm.Core.Gateway;

/// <summary>
/// Who or what used a model: a closed list, kept in the ledger as text (<see cref="SourceKinds.Text"/>). A feature with no
/// kind of its own is <see cref="Other"/> with its name, and says why in the guard test's list
/// (tests/Llm.Tests/Resources/model-source-allow.txt).
/// </summary>
public enum SourceKind
{
    /// <summary>Booked before 8.14, or brought over from LiteLLM: nobody said. Never given by the app's own code.</summary>
    Unknown = 0,
    /// <summary>A person's chat: its answers, its title, a translation in a room, an answer read aloud.</summary>
    Chat,
    /// <summary>An assistant's chat, and the agents the app has of its own (the admin assistant, Fix it).</summary>
    Agent,
    /// <summary>A part of a task an answer gave to a sub-agent.</summary>
    SubAgent,
    /// <summary>An automation's run started by its schedule or an event.</summary>
    Automation,
    /// <summary>An automation's run a person started, by hand or by its form.</summary>
    Workflow,
    Panel,
    /// <summary>A code review or a security review, and the checks of a fix.</summary>
    Review,
    ChangeReport,
    Benchmark,
    LoadTest,
    DataQuestion,
    App,
    Deck,
    Meeting,
    /// <summary>Talking: a voice chat, a room's call.</summary>
    Call,
    /// <summary>Pictures, video, sound, music, 3D, drawings and stories made in the studio.</summary>
    Media,
    /// <summary>Vectors: of company knowledge, files, memories and the questions searched with.</summary>
    EmbeddingBuild,
    Rerank,
    /// <summary>A model that judges: the safeguards' checks, a claim's check, which project a request belongs to.</summary>
    Judge,
    Memory,
    Compaction,
    /// <summary>Code Arena, as it says in its requests' headers.</summary>
    CodeArena,
    /// <summary>A tool or a plugin that asks a model itself.</summary>
    Tool,
    /// <summary>An API key's request that says no other kind.</summary>
    ApiKey,
    Other,
}

/// <summary>A <see cref="SourceKind"/> as the ledger keeps it and the API says it: lower case, words joined by hyphens.</summary>
public static class SourceKinds
{
    private static readonly FrozenDictionary<SourceKind, string> Texts = Enum.GetValues<SourceKind>().ToFrozenDictionary(k => k, Hyphened);
    private static readonly FrozenDictionary<string, SourceKind> Kinds = Texts.ToFrozenDictionary(t => t.Value, t => t.Key, StringComparer.Ordinal);

    /// <summary>Every kind's text, in the list's order.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Enum.GetValues<SourceKind>().Select(k => Texts[k])];

    public static string Text(this SourceKind kind) => Texts[kind];

    /// <summary>The kind a text names; null for none.</summary>
    public static SourceKind? Find(string? text) => text is not null && Kinds.TryGetValue(text, out var kind) ? kind : null;

    /// <summary>The kind as it is read back: a text this version does not know is <see cref="SourceKind.Unknown"/>.</summary>
    public static SourceKind Read(string text) => Find(text) ?? SourceKind.Unknown;

    private static string Hyphened(SourceKind kind) =>
        string.Concat(kind.ToString().Select((c, i) => char.IsUpper(c) ? (i > 0 ? "-" : "") + char.ToLowerInvariant(c) : c.ToString()));
}

/// <summary>
/// What a model is asked for: its kind, the run, job, review or chat it is part of, and the agent's, automation's or feature's
/// name. Never a person's words: a chat's title is not a name (it is made from what was asked).
/// </summary>
public sealed record ModelSource
{
    /// <summary>A session's and a job's id of 128 characters each, and the stroke between them.</summary>
    public const int MostRef = 257;
    public const int MostName = 200;

    public ModelSource(SourceKind kind, string? reference = null, string? name = null) =>
        (Kind, Ref, Name) = (kind, Clean(reference, MostRef), Clean(name, MostName));

    public ModelSource(SourceKind kind, Guid? reference, string? name = null) : this(kind, reference?.ToString(), name)
    {
    }

    public SourceKind Kind { get; }
    /// <summary>The id of the run, job or chat; empty: none.</summary>
    public string Ref { get; }
    /// <summary>The agent's, automation's or feature's name; empty: none.</summary>
    public string Name { get; }

    /// <summary>One line of at most <paramref name="most"/> characters: control characters (and the marks that turn text around) removed, spaces at its ends too.</summary>
    public static string Clean(string? text, int most)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }
        // The marks that turn text around go (a name could read as another); a joiner stays: Persian is written with it.
        var kept = string.Concat(text.Where(c => !char.IsControl(c) && c is not ('\u2028' or '\u2029' or (>= '\u202a' and <= '\u202e') or (>= '\u2066' and <= '\u2069')))).Trim();
        if (kept.Length <= most)
        {
            return kept;
        }
        // Never half of a pair.
        return kept[..(char.IsHighSurrogate(kept[most - 1]) ? most - 1 : most)];
    }
}
