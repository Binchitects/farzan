// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Safeguards;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Safeguards;

/// <summary>A level as the admin's form sends it.</summary>
public sealed record LevelRequest(string Name, int Rank, string? Description = null, bool Default = false, bool Off = false,
    List<Guid>? Groups = null, List<Guid>? Roles = null, List<Guid>? People = null);

/// <summary>
/// Admin → Safeguards → Levels: how strictly the rules treat people. A level goes to groups, roles and people; a rule says
/// which levels it applies at. What someone gets is shown per person, and every rule against every level.
/// </summary>
public static class SafeguardLevelEndpoints
{
    public static void Map(RouteGroupBuilder g)
    {
        g.MapGet("/levels", LevelsAsync);
        g.MapPost("/levels", CreateAsync);
        g.MapPut("/levels/{id:guid}", UpdateAsync);
        g.MapDelete("/levels/{id:guid}", DeleteAsync);
        g.MapGet("/levels/person/{id:guid}", PersonAsync);
    }

    private static object Shape(SafeguardLevel l) => new { l.Id, l.Name, l.Description, l.Rank, l.Default, l.Off, l.Groups, l.Roles, l.People, l.UpdatedAt };

    /// <summary>What is wrong with a level; null when it can be saved.</summary>
    public static string? Invalid(LevelRequest r, IReadOnlyList<SafeguardLevel> others)
    {
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 100)
        {
            return "Give the level a name of up to 100 characters.";
        }
        if (others.Any(o => string.Equals(o.Name, r.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return $"There is a level named {r.Name.Trim()} already.";
        }
        if (r.Rank is < 0 or > 100)
        {
            return "The rank is 0 to 100: the higher, the stricter.";
        }
        if (r.Default && r.Off)
        {
            return "The default level cannot be Off: everyone would have no rules.";
        }
        return r.Description is { Length: > 1000 } ? "The description is up to 1,000 characters." : null;
    }

    private static async Task<string?> UnknownAsync(LevelRequest r, AppDbContext db, CancellationToken ct)
    {
        var groups = (r.Groups ?? []).Distinct().ToList();
        if (groups.Count > 0 && await db.Groups.CountAsync(x => groups.Contains(x.Id), ct) != groups.Count)
        {
            return "A group is not known.";
        }
        var roles = (r.Roles ?? []).Distinct().ToList();
        if (roles.Count > 0 && await db.AccessRoles.CountAsync(x => roles.Contains(x.Id), ct) != roles.Count)
        {
            return "A role is not known.";
        }
        var people = (r.People ?? []).Distinct().ToList();
        return people.Count > 0 && await db.Users.CountAsync(x => people.Contains(x.Id), ct) != people.Count ? "A person is not known." : null;
    }

    private static void Apply(SafeguardLevel l, LevelRequest r)
    {
        l.Name = r.Name.Trim();
        l.Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
        l.Rank = r.Rank;
        l.Default = r.Default;
        l.Off = r.Off;
        l.Groups = [.. (r.Groups ?? []).Distinct()];
        l.Roles = [.. (r.Roles ?? []).Distinct()];
        l.People = [.. (r.People ?? []).Distinct()];
        l.UpdatedAt = DateTimeOffset.UtcNow;
    }

    private static string Describe(SafeguardLevel l) =>
        $"rank {l.Rank}{(l.Default ? ", default" : "")}{(l.Off ? ", off" : "")}; {l.Groups.Count} groups, {l.Roles.Count} roles, {l.People.Count} people";

    /// <summary>The levels, and every rule against every level: what applies where.</summary>
    private static async Task<IResult> LevelsAsync(AppDbContext db, CancellationToken ct)
    {
        var levels = await db.SafeguardLevels.AsNoTracking().OrderByDescending(l => l.Rank).ThenBy(l => l.Name).ToListAsync(ct);
        var rules = await db.SafeguardRules.AsNoTracking().OrderBy(r => r.Order).ThenBy(r => r.CreatedAt).ToListAsync(ct);
        return Results.Ok(new
        {
            levels = levels.Select(Shape),
            table = rules.Select(r => new
            {
                rule = r.Id, name = r.Name, r.Enabled, r.Action, r.Detector, named = r.Levels,
                at = levels.ToDictionary(l => l.Id.ToString(), l => LevelRules.AppliesAt(r, l)),
            }),
        });
    }

    private static async Task<IResult> CreateAsync(LevelRequest body, AppDbContext db, UserManager<AppUser> users, HttpContext http, Audit audit, CancellationToken ct)
    {
        var all = await db.SafeguardLevels.ToListAsync(ct);
        if ((Invalid(body, all) ?? await UnknownAsync(body, db, ct)) is { } wrong)
        {
            return AuthEndpoints.Problem(400, "level", wrong);
        }
        var me = await users.GetUserAsync(http.User);
        var level = new SafeguardLevel { Name = body.Name.Trim(), CreatedById = me?.Id };
        Apply(level, body);
        if (level.Default)
        {
            foreach (var other in all.Where(o => o.Default))
            {
                other.Default = false;
            }
            await db.SaveChangesAsync(ct);
        }
        db.SafeguardLevels.Add(level);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("safeguard.level", level.Name, detail: "added: " + Describe(level), actor: me);
        return Results.Created($"/api/admin/safeguards/levels/{level.Id}", Shape(level));
    }

    private static async Task<IResult> UpdateAsync(Guid id, LevelRequest body, AppDbContext db, UserManager<AppUser> users, HttpContext http, Audit audit, CancellationToken ct)
    {
        var all = await db.SafeguardLevels.ToListAsync(ct);
        if (all.FirstOrDefault(l => l.Id == id) is not { } level)
        {
            return Results.NotFound();
        }
        var wrong = Invalid(body, [.. all.Where(l => l.Id != id)]) ?? await UnknownAsync(body, db, ct);
        if (wrong is null && level.Default && !body.Default)
        {
            wrong = "This is the default level: make another level the default instead.";
        }
        if (wrong is not null)
        {
            return AuthEndpoints.Problem(400, "level", wrong);
        }
        var before = Describe(level);
        if (body.Default && !level.Default)
        {
            // The default moves: the one index allows one, so the old one is cleared first.
            foreach (var other in all.Where(o => o.Default))
            {
                other.Default = false;
            }
            await db.SaveChangesAsync(ct);
        }
        Apply(level, body);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("safeguard.level", level.Name, detail: $"changed: {before} -> {Describe(level)}", actor: await users.GetUserAsync(http.User));
        return Results.Ok(Shape(level));
    }

    private static async Task<IResult> DeleteAsync(Guid id, AppDbContext db, UserManager<AppUser> users, HttpContext http, Audit audit, CancellationToken ct)
    {
        if (await db.SafeguardLevels.FindAsync([id], ct) is not { } level)
        {
            return Results.NotFound();
        }
        if (level.Default)
        {
            return AuthEndpoints.Problem(400, "level", "This is the default level: make another level the default first.");
        }
        // A rule that named it applies at one level less; one that named only it would apply at every level, so it is switched off.
        var named = await db.SafeguardRules.Where(r => r.Levels.Contains(id)).ToListAsync(ct);
        foreach (var rule in named)
        {
            rule.Levels = [.. rule.Levels.Where(l => l != id)];
            if (rule.Levels.Count == 0)
            {
                rule.Enabled = false;
            }
        }
        db.SafeguardLevels.Remove(level);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("safeguard.level", level.Name, detail: $"removed; {named.Count} rules named it", actor: await users.GetUserAsync(http.User));
        return Results.NoContent();
    }

    /// <summary>What a person gets: their level, why, and the rules that apply to them at it (those limited to groups or people say so).</summary>
    private static async Task<IResult> PersonAsync(Guid id, Safeguards safeguards, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        if (await users.FindByIdAsync(id.ToString()) is not { } person)
        {
            return Results.NotFound();
        }
        var (level, why) = await safeguards.LevelOfAsync(person, ct);
        var rules = (await db.SafeguardRules.AsNoTracking().Where(r => r.Enabled).OrderBy(r => r.Order).ThenBy(r => r.CreatedAt).ToListAsync(ct))
            .Where(r => LevelRules.AppliesAt(r, level)).ToList();
        return Results.Ok(new
        {
            person = new { person.Id, person.UserName, person.DisplayName },
            level = level is null ? null : Shape(level),
            why,
            rules = rules.Select(r => new { r.Id, r.Name, r.Action, r.Detector, r.Stages, r.Monitor, limited = r.Groups.Count + r.People.Count > 0 }),
        });
    }
}
