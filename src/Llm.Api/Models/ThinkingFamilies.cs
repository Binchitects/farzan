// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;

using Llm.Core.Data;
using Llm.Core.Models;

using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Models;

/// <summary>
/// What a model's thinking level is when nobody asks, as far as the model itself says: the level its family ships with, else
/// what its chat template takes (<see cref="ModelProfile.ThinkingStyle"/>: reasoning_effort gives low, medium or high; enable_thinking
/// gives on, which is medium). Null when neither says: the model then follows the company's default. A model that does not think has none.
/// </summary>
public static partial class ThinkingFamilies
{
    /// <summary>The families that think, by their name (matched in the model's name and its file's name): the level each ships with.</summary>
    public static readonly IReadOnlyList<(string Family, Regex Name, string Default)> Known =
    [
        ("gpt-oss", Pattern(@"gpt[-_ ]?oss"), "medium"),
        ("Qwen3 and later", Pattern(@"qwen[-_ ]?(?:3|4)|qwq"), "medium"),
        ("DeepSeek R1 and V3.x", Pattern(@"deepseek[-_ ]?(?:r1|v3|v4)"), "medium"),
        ("GLM 4.5 and later", Pattern(@"glm[-_ ]?(?:4\.[5-9]|[5-9])"), "medium"),
        ("Kimi K2", Pattern(@"kimi[-_ ]?k2"), "medium"),
        ("MiniMax M2", Pattern(@"minimax[-_ ]?m2"), "medium"),
        ("Nemotron", Pattern(@"nemotron"), "medium"),
        ("Magistral", Pattern(@"magistral"), "medium"),
        ("Phi-4 reasoning", Pattern(@"phi[-_ ]?4[-_ ]?(?:mini[-_ ])?reasoning"), "medium"),
        ("SmolLM3", Pattern(@"smollm3"), "medium"),
        ("Seed-OSS", Pattern(@"seed[-_ ]?oss"), "medium"),
        ("Hunyuan", Pattern(@"hunyuan|(?:^|[^a-z])hy[-_ ]?[0-9]"), "medium"),
    ];

    private static Regex Pattern(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// The level the model's own record starts with: null for a model that does not think (<paramref name="thinks"/> false, or its file's
    /// template has no thinking), else the family's, else the template's, else null (nothing says).
    /// </summary>
    public static string? Infer(bool thinks, string? name, string? file, ModelProfile? profile)
    {
        if (!thinks || profile?.Thinking == false)
        {
            return null;
        }
        var text = $"{name} {Path.GetFileName(file)}";
        foreach (var (_, pattern, level) in Known)
        {
            if (pattern.IsMatch(text))
            {
                return level;
            }
        }
        return profile?.ThinkingStyle is "effort" or "toggle" ? "medium" : null;
    }

    /// <summary>
    /// The one-time fill for the models there already are, at every start: a model whose record has no level yet gets what
    /// <see cref="Infer"/> says. A level an admin set, and one already recorded, are never touched; a model nothing says
    /// anything about stays empty (and is looked at again at the next start, which costs one query).
    /// </summary>
    public static async Task<int> FillAsync(AppDbContext db, ModelLibrary? library, CancellationToken ct)
    {
        var filled = 0;
        foreach (var m in await db.LocalModels.Where(m => m.ThinkingDefault == null).ToListAsync(ct))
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
            if (Infer(m.Thinking, m.Name, m.File, profile) is { } level)
            {
                m.ThinkingDefault = level;
                filled++;
            }
        }
        foreach (var server in await db.RemoteServers.ToListAsync(ct))
        {
            foreach (var m in server.Models.Where(m => m.ThinkingDefault is null))
            {
                if (Infer(m.Thinking, m.Remote, null, null) is { } level)
                {
                    m.ThinkingDefault = level;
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
