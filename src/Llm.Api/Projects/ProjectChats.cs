// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Access;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Projects;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Projects;

/// <summary>
/// Which project a Code Arena session goes in as it is made: the one it was started in (chosen in Code Arena: for its folder,
/// or with /project), else the project its repository is in, when the person may add to it.
/// </summary>
public static class ProjectChats
{
    /// <summary>
    /// Of these projects, the one with this repository (a session's key: host/group/name; or a repository's path). The first
    /// by name when several have it; null for a folder that is no clone ("local/...") or a repository in none.
    /// </summary>
    public static async Task<Guid?> OfRepositoryAsync(AppDbContext db, IReadOnlyCollection<Guid> projects, string key, CancellationToken ct)
    {
        var slash = key.IndexOf('/');
        if (key.StartsWith("local/", StringComparison.Ordinal) || slash < 0)
        {
            return null;
        }
        // host/group/name: the path is after the host (a path of a repository alone has no dot before its first slash).
        var host = key[..slash].Contains('.') || key[..slash].Contains(':') ? key[..slash].ToLowerInvariant() : null;
        var path = host is null ? key : key[(slash + 1)..];
        // Code hosts take paths in any case: the same path, as ILIKE matches it (its wildcards taken as letters).
        var like = path.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
        var hits = await db.ProjectRepositories.AsNoTracking()
            .Where(r => projects.Contains(r.ProjectId) && EF.Functions.ILike(r.Path, like) && (r.Host == null || host == null || r.Host == host))
            .Join(db.Projects, r => r.ProjectId, p => p.Id, (r, p) => new { p.Id, p.Name }).OrderBy(p => p.Name).ToListAsync(ct);
        return hits.Count > 0 ? hits[0].Id : null;
    }

    /// <summary>The Core Intel scope a project's chats start locked to (its owners choose it): null for none, or no project.</summary>
    public static async Task<Guid?> ScopeOfAsync(AppDbContext db, Guid? project, CancellationToken ct) =>
        project is { } id ? await db.Projects.AsNoTracking().Where(p => p.Id == id).Select(p => p.ScopeId).FirstOrDefaultAsync(ct) : null;

    /// <summary>
    /// A chat moved from one project to another: locked to the new project's scope when it had none, or had the old project's
    /// (one the person chose for the chat stays).
    /// </summary>
    public static async Task MoveScopeAsync(AppDbContext db, Conversation c, Guid? from, Guid? to, CancellationToken ct)
    {
        if (c.ScopeId is null || c.ScopeId == await ScopeOfAsync(db, from, ct))
        {
            c.ScopeId = await ScopeOfAsync(db, to, ct);
        }
    }

    /// <summary>The project a new chat, room or meeting of the person goes in: the first an admin put on them, else none.</summary>
    public static async Task<Guid?> StartAsync(AppDbContext db, AccessService access, AppUser me, CancellationToken ct) =>
        (await ProjectAccess.ForcedAsync(db, me.Id, await access.MembershipAsync(me, ct), ct)).Cast<Guid?>().FirstOrDefault();

    /// <summary>
    /// The project a new session goes in: <paramref name="asked"/> when the person may add to it, else its repository's; null
    /// for none. With projects an admin put on the person, one of those: the one asked or its repository's when it is one, else the first.
    /// </summary>
    public static async Task<Guid?> ForNewSessionAsync(AppDbContext db, AccessService access, AppUser me, Guid? asked, string? repositoryKey, CancellationToken ct)
    {
        var m = await access.MembershipAsync(me, ct);
        var forced = await ProjectAccess.ForcedAsync(db, me.Id, m, ct);
        if (forced.Count > 0)
        {
            return asked is { } a && forced.Contains(a) ? a
                : repositoryKey is { Length: > 0 } repo && await OfRepositoryAsync(db, forced, repo, ct) is { } of ? of
                : forced[0];
        }
        if (asked is { } id && await db.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id && p.Status == Project.Active, ct) is { } chosen
            && ProjectAccess.Holds(await ProjectAccess.RoleAsync(db, chosen, me.Id, m, ct), ProjectMember.Contributor))
        {
            return id;
        }
        if (repositoryKey is not { Length: > 0 } key)
        {
            return null;
        }
        var candidates = await ProjectAccess.Visible(db, me.Id, m).AsNoTracking().Where(p => p.Status == Project.Active).ToListAsync(ct);
        var open = new List<Guid>();
        foreach (var p in candidates)
        {
            if (ProjectAccess.Holds(await ProjectAccess.RoleAsync(db, p, me.Id, m, ct), ProjectMember.Contributor))
            {
                open.Add(p.Id);
            }
        }
        return open.Count == 0 ? null : await OfRepositoryAsync(db, open, key, ct);
    }

    /// <summary>The chat's project as its page shows it: its id and name, or null.</summary>
    public static async Task<object?> BriefAsync(AppDbContext db, Conversation c, CancellationToken ct) =>
        c.WorkProjectId is { } id ? await db.Projects.AsNoTracking().Where(p => p.Id == id).Select(p => new { p.Id, p.Name, p.Global }).SingleOrDefaultAsync(ct) : null;
}
