// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Identity;
using Llm.Core.Safeguards;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Safeguards;

/// <summary>Which level someone has, and whether a rule applies at it.</summary>
public static class LevelRules
{
    /// <summary>
    /// A person's level and why: a level that names them (their exception: if two do, the strictest), else of the levels their
    /// groups and roles give, the strictest (the highest rank), else the default level. Null when no level exists (never set up):
    /// every rule then applies, as before levels.
    /// </summary>
    public static (SafeguardLevel? Level, string Why) Resolve(IReadOnlyList<SafeguardLevel> levels, Guid person, IReadOnlySet<Guid> groups, IReadOnlySet<Guid> roles)
    {
        if (levels.Count == 0)
        {
            return (null, "No levels are set up: every rule applies.");
        }
        var named = levels.Where(l => l.People.Contains(person)).OrderByDescending(l => l.Rank).FirstOrDefault();
        if (named is not null)
        {
            return (named, "Named on this level.");
        }
        var given = levels.Where(l => l.Groups.Any(groups.Contains) || l.Roles.Any(roles.Contains)).OrderByDescending(l => l.Rank).ToList();
        if (given.Count > 0)
        {
            var top = given[0];
            var via = top.Groups.Any(groups.Contains) ? "a group" : "a role";
            return (top, given.Count > 1 ? $"The strictest of {given.Count} levels their groups and roles give (through {via})." : $"Given through {via}.");
        }
        var fallback = levels.FirstOrDefault(l => l.Default) ?? levels.OrderByDescending(l => l.Rank).First();
        return (fallback, "The default level.");
    }

    /// <summary>A rule applies at a level when it names it, or names none and the level is not Off. No level: it applies.</summary>
    public static bool AppliesAt(SafeguardRule rule, SafeguardLevel? level) =>
        level is null || (rule.Levels.Count == 0 ? !level.Off : rule.Levels.Contains(level.Id));
}

public sealed partial class Safeguards
{
    private List<SafeguardLevel>? _levels;
    private readonly Dictionary<Guid, SafeguardLevel?> _levelOf = [];

    /// <summary>The levels, the strictest first.</summary>
    public async Task<List<SafeguardLevel>> LevelsAsync(CancellationToken ct) =>
        _levels ??= await db.SafeguardLevels.AsNoTracking().OrderByDescending(l => l.Rank).ThenBy(l => l.Name).ToListAsync(ct);

    /// <summary>Someone's level and why (an API key's is its owner's); the default level when it is no one (the system's own checks).</summary>
    public async Task<(SafeguardLevel? Level, string Why)> LevelOfAsync(AppUser? user, CancellationToken ct)
    {
        var levels = await LevelsAsync(ct);
        if (user is null)
        {
            return (levels.FirstOrDefault(l => l.Default), "No one: the default level.");
        }
        IReadOnlySet<Guid> groups = new HashSet<Guid>();
        IReadOnlySet<Guid> roles = new HashSet<Guid>();
        if (levels.Any(l => l.Groups.Count > 0 || l.Roles.Count > 0))
        {
            var member = await access.MembershipAsync(user, ct);
            groups = member.Groups;
            roles = member.Snapshot.RolesOf(member.Principal, member.Now).Select(h => h.Role.Id).ToHashSet();
        }
        return LevelRules.Resolve(levels, user.Id, groups, roles);
    }

    private async Task<SafeguardLevel?> LevelCachedAsync(AppUser? user, CancellationToken ct)
    {
        var key = user?.Id ?? Guid.Empty;
        if (!_levelOf.TryGetValue(key, out var level))
        {
            level = _levelOf[key] = (await LevelOfAsync(user, ct)).Level;
        }
        return level;
    }
}
