// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;

using Llm.Core.Data;
using Llm.Core.Models;

using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Models;

/// <summary>
/// The thinking levels a model has of its own: the list of levels its family or chat template takes (gpt-oss: low, medium,
/// high; Qwen3: off, on), each with a label, and the one it ships with. A model that does not think has none. A model nothing
/// is known about has no list: it follows the company's levels (Settings → Chat). An admin edits the list per model.
/// </summary>
public static partial class ThinkingFamilies
{
    /// <summary>The words people read for the levels the families use; the company's own labels (Settings → Chat) win for the same level.</summary>
    public const string Effort = "low:Low,medium:Medium,high:High";
    public const string Toggle = "off:Off,on:On";

    /// <summary>The families that think, by their name (matched in the model's name and its file's name): the levels each takes and the one it ships with.</summary>
    public static readonly IReadOnlyList<(string Family, Regex Name, string Levels, string Default)> Known =
    [
        // reasoning_effort: low, medium, high (it cannot be turned off).
        ("gpt-oss", Pattern(@"gpt[-_ ]?oss"), Effort, "medium"),
        // enable_thinking on or off.
        ("Qwen3 and later", Pattern(@"qwen[-_ ]?(?:3|4)|qwq"), Toggle, "on"),
        ("DeepSeek R1 and V3.x", Pattern(@"deepseek[-_ ]?(?:r1|v3|v4)"), Toggle, "on"),
        ("GLM 4.5 and later", Pattern(@"glm[-_ ]?(?:4\.[5-9]|[5-9])"), Toggle, "on"),
        // These think always: the one level they have.
        ("Kimi K2", Pattern(@"kimi[-_ ]?k2"), "on:On", "on"),
        ("MiniMax M2", Pattern(@"minimax[-_ ]?m2"), "on:On", "on"),
        ("Nemotron", Pattern(@"nemotron"), Toggle, "on"),
        ("Magistral", Pattern(@"magistral"), "on:On", "on"),
        ("Phi-4 reasoning", Pattern(@"phi[-_ ]?4[-_ ]?(?:mini[-_ ])?reasoning"), "on:On", "on"),
        ("SmolLM3", Pattern(@"smollm3"), Toggle, "on"),
        ("Seed-OSS", Pattern(@"seed[-_ ]?oss"), Toggle, "on"),
        ("Hunyuan", Pattern(@"hunyuan|(?:^|[^a-z])hy[-_ ]?[0-9]"), Toggle, "on"),
    ];

    private static Regex Pattern(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>A list and its default: what a model's record starts with.</summary>
    public sealed record Own(string Levels, string Default);

    /// <summary>
    /// The levels the model's own record starts with: null for a model that does not think (<paramref name="thinks"/> false, or its
    /// file's template has no thinking) and for one nothing is known about; else the family's, else the template's
    /// (reasoning_effort: low, medium, high; enable_thinking: off, on).
    /// </summary>
    public static Own? Infer(bool thinks, string? name, string? file, ModelProfile? profile)
    {
        if (!thinks || profile?.Thinking == false)
        {
            return null;
        }
        var text = $"{name} {Path.GetFileName(file)}";
        foreach (var (_, pattern, levels, level) in Known)
        {
            if (pattern.IsMatch(text))
            {
                return new Own(levels, level);
            }
        }
        return profile?.ThinkingStyle switch { "effort" => new Own(Effort, "medium"), "toggle" => new Own(Toggle, "on"), _ => null };
    }

    /// <summary>
    /// Checks the list an admin writes ("level:Label" pairs, comma-separated): each level is a lower-case word (letters, digits, - and _),
    /// once, and the default is one of them. Returns the list as stored, or the problem.
    /// </summary>
    public static (string? Levels, string? Problem) Check(string? raw, string? defaultLevel)
    {
        var items = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split(':', 2, StringSplitOptions.TrimEntries);
            var level = pair[0].ToLowerInvariant();
            if (!LevelName().IsMatch(level))
            {
                return (null, $"“{pair[0]}” is no level: use lower-case letters, digits, - or _ (low, medium, high, off, on, xhigh).");
            }
            if (!seen.Add(level))
            {
                return (null, $"The level {level} is there twice.");
            }
            var label = pair.Length > 1 && pair[1].Length > 0 ? pair[1] : level;
            if (label.Contains(',') || label.Length > 40)
            {
                return (null, $"The label of {level} is at most 40 characters, with no comma.");
            }
            items.Add(pair.Length > 1 && pair[1].Length > 0 ? $"{level}:{label}" : level);
        }
        if (items.Count == 0)
        {
            return (null, null);
        }
        if (items.Count > 12)
        {
            return (null, "A model has at most 12 levels.");
        }
        if (defaultLevel is { Length: > 0 } d && !seen.Contains(d.Trim().ToLowerInvariant()))
        {
            return (null, $"The default {d} is not one of the levels: {string.Join(", ", seen)}.");
        }
        return (string.Join(',', items), null);
    }

    /// <summary>The level a model with this list starts at: medium, else on, else its first.</summary>
    public static string UsualDefault(string levels)
    {
        var list = levels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Split(':')[0]).ToList();
        return list.Contains("medium") ? "medium" : list.Contains("on") ? "on" : list[0];
    }

    /// <summary>
    /// The model's levels after a save of its form. <paramref name="levels"/> (what the admin wrote; null: not sent) and
    /// <paramref name="level"/> (the default among them) are the admin's list; <paramref name="reset"/> goes back to the model's own
    /// (<see cref="Infer"/>); with neither, a model whose list an admin did not write follows its family again (a changed name or
    /// file, thinking switched on). Returns the problem with what was written, else null.
    /// </summary>
    public static string? Edit(IThinkingLevels m, string? levels, string? level, bool reset, string? name, string? file, ModelProfile? profile)
    {
        void Own()
        {
            var own = Infer(m.Thinking, name, file, profile);
            (m.ThinkingLevels, m.ThinkingDefault, m.ThinkingLevelsSet) = (own?.Levels, own?.Default, false);
        }
        if (!m.Thinking)
        {
            (m.ThinkingLevels, m.ThinkingDefault, m.ThinkingLevel, m.ThinkingLevelsSet) = (null, null, null, false);
            return null;
        }
        if (reset || levels is "")
        {
            Own();
            m.ThinkingLevel = null;
            return null;
        }
        if (levels is not null)
        {
            var (checkedLevels, problem) = Check(levels, level);
            if (problem is not null)
            {
                return problem;
            }
            (m.ThinkingLevels, m.ThinkingLevelsSet) = (checkedLevels, true);
            m.ThinkingLevel = level is { Length: > 0 } ? level.Trim().ToLowerInvariant() : UsualDefault(checkedLevels!);
            m.ThinkingDefault = m.ThinkingLevel;
            return null;
        }
        if (level is { Length: > 0 })
        {
            var list = (m.ThinkingLevels ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Split(':')[0]).ToList();
            var chosen = level.Trim().ToLowerInvariant();
            if (list.Count > 0 && !list.Contains(chosen))
            {
                return $"The default {level} is not one of the levels: {string.Join(", ", list)}.";
            }
            m.ThinkingLevel = chosen;
        }
        if (!m.ThinkingLevelsSet)
        {
            var before = m.ThinkingLevel;
            Own();
            m.ThinkingLevel = before;
        }
        return null;
    }

    [GeneratedRegex("^[a-z][a-z0-9_-]{0,19}$")]
    private static partial Regex LevelName();

    /// <summary>The level already recorded when the new list has it, else the list's own default.</summary>
    private static string Keep(string? recorded, Own own) =>
        recorded is { Length: > 0 } && own.Levels.Split(',').Select(p => p.Split(':')[0]).Contains(recorded) ? recorded : own.Default;

    /// <summary>
    /// The one fill for the models there already are, at every start: a model with no list gets what <see cref="Infer"/> says
    /// (and, when the level its record recorded in 8.13.1 is none of the list's, the list's default). A list an admin wrote, and a
    /// level an admin chose, are never touched; a model nothing says anything about stays without a list (looked at again at the
    /// next start, which costs one query).
    /// </summary>
    public static async Task<int> FillAsync(AppDbContext db, ModelLibrary? library, CancellationToken ct)
    {
        var filled = 0;
        foreach (var m in await db.LocalModels.Where(m => m.ThinkingLevels == null && !m.ThinkingLevelsSet).ToListAsync(ct))
        {
            ModelProfile? profile = null;
            if (library is not null && m.File.Length > 0)
            {
                try
                {
                    profile = library.Find(m.File)?.Profile;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A file that cannot be read now: the family table still speaks.
                }
            }
            if (Infer(m.Thinking, m.Name, m.File, profile) is { } own)
            {
                (m.ThinkingLevels, m.ThinkingDefault) = (own.Levels, Keep(m.ThinkingDefault, own));
                filled++;
            }
        }
        foreach (var server in await db.RemoteServers.ToListAsync(ct))
        {
            foreach (var m in server.Models.Where(m => m.ThinkingLevels is null && !m.ThinkingLevelsSet))
            {
                if (Infer(m.Thinking, m.Remote, null, null) is { } own)
                {
                    (m.ThinkingLevels, m.ThinkingDefault) = (own.Levels, Keep(m.ThinkingDefault, own));
                    filled++;
                }
            }
        }
        if (filled > 0)
        {
            await db.SaveChangesAsync(ct);
        }
        return filled;
    }
}
