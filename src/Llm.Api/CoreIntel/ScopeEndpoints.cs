// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Endpoints;
using Llm.Api.Operations;
using Llm.Core.CoreIntel;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Branding;

namespace Llm.Api.CoreIntel;

/// <summary>A scope's item as it is set: a source, its refs and paths, or taken out of the parent's.</summary>
public sealed record ScopeItemRequest(Guid SourceId, string[]? Refs = null, string[]? Paths = null, bool Excluded = false);

/// <summary>A scope as it is set: what is left out stays as it was. Parent: an empty id takes the parent away.</summary>
public sealed record ScopeRequest(string? Key = null, string? Name = null, string? Description = null, Guid? Parent = null, ScopeItemRequest[]? Items = null);

/// <summary>Who may use a scope, and how: each person or group with read or admin.</summary>
public sealed record ScopeMemberRequest(string Kind, Guid Id, string Role);

/// <summary>
/// Core Intel's scopes: a person lists those they may use; a scope's admins (and whoever has core-intel.scopes) change it and
/// who may use it; and Core Intel asks, with its own credential, what a scope holds for a person (/api/authz/scope). A scope the
/// person may not use answers as one that does not exist.
/// </summary>
public static class ScopeEndpoints
{
    public const int MostItems = 2000;
    public const int MostMembers = 2000;

    public static void MapScopes(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/core-intel").PersonOnly();
        g.MapGet("/scopes", ListAsync);
        g.MapGet("/scopes/{id}", GetAsync);
        g.MapPost("/scopes", CreateAsync).RequirePermission(Core.Access.Permissions.CoreIntelScopes);
        g.MapPatch("/scopes/{id:guid}", UpdateAsync);
        g.MapPut("/scopes/{id:guid}/members", MembersAsync);
        g.MapDelete("/scopes/{id:guid}", DeleteAsync).RequirePermission(Core.Access.Permissions.CoreIntelScopes);
        g.MapGet("/sources", SourcesAsync);
        g.MapGet("/principals", PrincipalsAsync);
        g.MapPut("/chats/{id:guid}/scope", ChatScopeAsync);
        g.MapPut("/projects/{id:guid}/scope", ProjectScopeAsync);
        g.MapPut("/workflows/{id:guid}/scope", WorkflowScopeAsync);
        g.MapPost("/sources/sync", SyncAsync).RequirePermission(Core.Access.Permissions.CoreIntelScopes);

        app.MapPost("/api/authz/scope", ForCoreIntelAsync)
            .AllowAnonymous($"{Brand.CoreIntel} asks what a scope holds for a person: {Brand.CoreIntel}'s own credential is checked.");
        app.MapPost("/api/authz/scopes", MineForCoreIntelAsync)
            .AllowAnonymous($"{Brand.CoreIntel} asks which scopes a person may use: {Brand.CoreIntel}'s own credential is checked.");
    }

    private static async Task<AppUser> Me(ClaimsPrincipal p, UserManager<AppUser> users) => (await users.GetUserAsync(p))!;

    private static object View(Scope s, string role, string? parentKey) =>
        new { s.Id, s.Key, s.Name, s.Description, parent = parentKey, role, s.CreatedAt, s.UpdatedAt };

    /// <summary>The scopes the person may use, and their role on each. A parent is named only when they may use it too.</summary>
    private static async Task<IResult> ListAsync(ClaimsPrincipal p, UserManager<AppUser> users, ScopeService scopes, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        var roles = await scopes.RolesAsync(me, ct);
        var list = await scopes.ReadableAsync(me, ct);
        var keys = list.ToDictionary(s => s.Id, s => s.Key);
        // What each holds of its own, for its admins only: a reader is told the names of only the sources they may read, so
        // never how many there are (the count would say what the scope keeps from them).
        var adminOf = list.Where(s => roles[s.Id] != ScopeMember.Read).Select(s => s.Id).ToList();
        var held = (await db.ScopeItems.AsNoTracking().Where(i => adminOf.Contains(i.ScopeId) && !i.Excluded)
            .Join(db.CoreIntelSources.AsNoTracking(), i => i.SourceId, s => s.Id, (i, s) => new { i.ScopeId, s.Kind, Refs = i.Refs.Count })
            .ToListAsync(ct)).GroupBy(i => i.ScopeId).ToDictionary(g => g.Key, g => g.ToList());
        var people = await db.ScopeMembers.AsNoTracking().Where(m => adminOf.Contains(m.ScopeId)).GroupBy(m => m.ScopeId)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        object? Counts(Guid id) => !held.TryGetValue(id, out var rows)
            ? (adminOf.Contains(id) ? new { repos = 0, branches = 0, documents = 0, data = 0, packs = 0, people = people.GetValueOrDefault(id) } : null)
            : new
            {
                repos = rows.Count(r => r.Kind == SourceKinds.Repo),
                // A repository with no refs named holds every ref it is indexed at: one entry, however many.
                branches = rows.Where(r => r.Kind == SourceKinds.Repo).Sum(r => Math.Max(1, r.Refs)),
                documents = rows.Count(r => r.Kind == SourceKinds.Documents),
                data = rows.Count(r => r.Kind == SourceKinds.Data),
                packs = rows.Count(r => r.Kind == SourceKinds.Pack),
                people = people.GetValueOrDefault(id),
            };
        return Results.Ok(new
        {
            scopes = list.Select(s => new
            {
                s.Id, s.Key, s.Name, s.Description, parent = s.ParentId is { } pid && keys.TryGetValue(pid, out var k) ? k : null, role = roles[s.Id], s.CreatedAt, s.UpdatedAt,
                counts = Counts(s.Id),
            }),
            manage = await scopes.ManagesAllAsync(me, ct),
        });
    }

    /// <summary>One scope: what it holds (its own items and, resolved, with its parents'); its members for its admins.</summary>
    private static async Task<IResult> GetAsync(string id, ClaimsPrincipal p, UserManager<AppUser> users, ScopeService scopes, AppDbContext db, SourceReach reach, CancellationToken ct)
    {
        var me = await Me(p, users);
        var scope = await scopes.FindAsync(me, id, "the scope's page", ct);
        if (scope is null)
        {
            return AuthEndpoints.Problem(404, "scope", ScopeService.NoSuchScope);
        }
        var roles = await scopes.RolesAsync(me, ct);
        var role = roles[scope.Id];
        var items = await db.ScopeItems.AsNoTracking().Where(i => i.ScopeId == scope.Id)
            .Join(db.CoreIntelSources.AsNoTracking(), i => i.SourceId, s => s.Id, (i, s) => new
            {
                source = s.Id, s.Kind, s.Name, s.Present, i.Refs, i.Paths, i.Excluded,
            }).OrderBy(i => i.Kind).ThenBy(i => i.Name).ToListAsync(ct);
        var resolved = await scopes.ResolveAsync(scope, ct);
        var hidden = 0;
        if (role == ScopeMember.Read)
        {
            // A reader is told the names of only the sources they may read themselves: the scope gives them nothing more
            // (access is the intersection), and its other sources' names are not theirs to learn.
            var readable = await reach.ReadableAsync(me, ct);
            var refs = await db.CoreIntelSources.AsNoTracking().Where(s => readable.Contains(s.Id)).Select(s => s.Ref).ToListAsync(ct);
            var mine = refs.ToHashSet(StringComparer.Ordinal);
            hidden = items.Count(i => !readable.Contains(i.source));
            items = [.. items.Where(i => readable.Contains(i.source))];
            resolved = resolved with
            {
                Repos = [.. resolved.Repos.Where(r => mine.Contains(r.Key))],
                Documents = [.. resolved.Documents.Where(d => mine.Contains(d.SourceId.ToString()))],
                Data = [.. resolved.Data.Where(d => mine.Contains(d.SourceId.ToString()))],
                Missing = [],
            };
        }
        string? parentKey = null;
        if (scope.ParentId is { } pid && roles.ContainsKey(pid))
        {
            parentKey = await db.Scopes.AsNoTracking().Where(s => s.Id == pid).Select(s => s.Key).FirstOrDefaultAsync(ct);
        }
        object? members = null;
        if (role is "admin" or "manager")
        {
            var rows = await db.ScopeMembers.AsNoTracking().Where(m => m.ScopeId == scope.Id).ToListAsync(ct);
            var people = rows.Where(r => r.Kind == ScopeMember.Person).Select(r => r.PrincipalId).ToList();
            var groups = rows.Where(r => r.Kind == ScopeMember.Group).Select(r => r.PrincipalId).ToList();
            var names = await db.Users.AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName != "" ? u.DisplayName : u.UserName ?? u.Email ?? "", ct);
            var groupNames = await db.Groups.AsNoTracking().Where(x => groups.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            members = rows.Select(r => new
            {
                kind = r.Kind, id = r.PrincipalId, r.Role,
                name = r.Kind == ScopeMember.Person ? names.GetValueOrDefault(r.PrincipalId) : groupNames.GetValueOrDefault(r.PrincipalId),
            }).OrderBy(r => r.kind).ThenBy(r => r.name);
        }
        return Results.Ok(new
        {
            scope = View(scope, role, parentKey), items,
            resolved = new { repos = resolved.Repos, documents = resolved.Documents, data = resolved.Data, packs = resolved.Packs, missing = resolved.Missing },
            members, hidden,
        });
    }

    private static async Task<IResult?> CheckAsync(ScopeRequest body, Guid? self, AppDbContext db, ScopeService scopes, SourceReach reach, AppUser me, CancellationToken ct)
    {
        if (body.Key is { } key && !ScopeService.KeyShape().IsMatch(key.Trim().ToLowerInvariant()))
        {
            return AuthEndpoints.Problem(400, "key", "A scope's key is letters, digits, dots, dashes and underscores, up to 100, starting with a letter or digit: product-v3.3.");
        }
        if (body.Name is { } name && name.Trim().Length is 0 or > 200)
        {
            return AuthEndpoints.Problem(400, "name", "Give it a name, up to 200 characters.");
        }
        if (body.Description is { Length: > 2000 })
        {
            return AuthEndpoints.Problem(400, "description", "The description is up to 2,000 characters.");
        }
        if (body.Items is { } items)
        {
            if (items.Length > MostItems || items.DistinctBy(i => i.SourceId).Count() != items.Length)
            {
                return AuthEndpoints.Problem(400, "items", $"Each source once, at most {MostItems}.");
            }
            var ids = items.Select(i => i.SourceId).ToList();
            if (await db.CoreIntelSources.CountAsync(s => ids.Contains(s.Id), ct) != ids.Count)
            {
                return AuthEndpoints.Problem(400, "items", "A source named is not one of Core Intel's.");
            }
            var kinds = await db.CoreIntelSources.Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Kind, ct);
            if (items.Any(i => kinds[i.SourceId] is SourceKinds.Repo or SourceKinds.Pack && (i.Paths?.Length ?? 0) > 0))
            {
                return AuthEndpoints.Problem(400, "items", "A repository is narrowed by its refs, a pack not at all: paths are for documents and data.");
            }
            if (!await scopes.ManagesAllAsync(me, ct))
            {
                // Who does not manage every scope adds only sources they may read themselves (those already in it stay).
                var had = self is { } own ? await db.ScopeItems.Where(i => i.ScopeId == own).Select(i => i.SourceId).ToListAsync(ct) : [];
                var readable = await reach.ReadableAsync(me, ct);
                if (ids.Any(i => !had.Contains(i) && !readable.Contains(i)))
                {
                    return AuthEndpoints.Problem(400, "items", "A source named is not one of Core Intel's.");
                }
            }
            if (items.Any(i => (i.Refs?.Length ?? 0) > 100 || (i.Paths?.Length ?? 0) > 500 || (i.Refs ?? []).Concat(i.Paths ?? []).Any(r => r.Trim().Length is 0 or > 500)))
            {
                return AuthEndpoints.Problem(400, "items", "An item's refs (at most 100) and paths (at most 500) are each 1 to 500 characters.");
            }
        }
        if (body.Parent is { } parent && parent != Guid.Empty)
        {
            // A parent is one the person may use: deriving from another would show them its sources.
            if (!await db.Scopes.AnyAsync(s => s.Id == parent, ct) || !(await scopes.RolesAsync(me, ct)).ContainsKey(parent))
            {
                return AuthEndpoints.Problem(400, "parent", ScopeService.NoSuchScope);
            }
            if (self is { } id && await scopes.WouldCycleAsync(id, parent, ct))
            {
                return AuthEndpoints.Problem(400, "parent", "A scope cannot derive from itself, nor from one that derives from it.");
            }
        }
        return null;
    }

    private static void SetItems(AppDbContext db, Guid scope, ScopeItemRequest[] items, List<ScopeItem> had)
    {
        db.ScopeItems.RemoveRange(had);
        db.ScopeItems.AddRange(items.Select(i => new ScopeItem
        {
            ScopeId = scope, SourceId = i.SourceId, Excluded = i.Excluded,
            Refs = [.. (i.Refs ?? []).Select(r => r.Trim()).Distinct(StringComparer.Ordinal)],
            Paths = [.. (i.Paths ?? []).Select(r => r.Trim()).Distinct(StringComparer.Ordinal)],
        }));
    }

    private static async Task<IResult> CreateAsync(ScopeRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, ScopeService scopes,
        SourceReach reach, Identity.Audit audit, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Key) || string.IsNullOrWhiteSpace(body.Name))
        {
            return AuthEndpoints.Problem(400, "key", "A scope needs a key (product-v3.3) and a name.");
        }
        var me = await Me(p, users);
        if (await CheckAsync(body, null, db, scopes, reach, me, ct) is { } bad)
        {
            return bad;
        }
        var key = body.Key.Trim().ToLowerInvariant();
        if (await db.Scopes.AnyAsync(s => s.Key == key, ct))
        {
            return AuthEndpoints.Problem(409, "key", $"There is a scope {key} already.");
        }
        var scope = new Scope
        {
            Key = key, Name = body.Name.Trim(), Description = body.Description?.Trim() ?? "", CreatedBy = me.Id,
            ParentId = body.Parent is { } parent && parent != Guid.Empty ? parent : null,
        };
        db.Scopes.Add(scope);
        SetItems(db, scope.Id, body.Items ?? [], []);
        // Its maker may change it, whatever their role later.
        db.ScopeMembers.Add(new ScopeMember { ScopeId = scope.Id, Kind = ScopeMember.Person, PrincipalId = me.Id, Role = ScopeMember.Admin });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("core-intel.scope.created", key, detail: $"{body.Items?.Length ?? 0} items{(scope.ParentId is null ? "" : ", derived")}", actor: me);
        return Results.Created($"/api/core-intel/scopes/{scope.Id}", View(scope, "manager", null));
    }

    /// <summary>Whether the person may change the scope: one of its admins, or a manager of every scope. Null when they may not even use it.</summary>
    private static async Task<(Scope? Scope, bool Admin)> AdminOfAsync(Guid id, AppUser me, ScopeService scopes, string via, CancellationToken ct)
    {
        var scope = await scopes.FindAsync(me, id.ToString(), via, ct);
        if (scope is null)
        {
            return (null, false);
        }
        var role = (await scopes.RolesAsync(me, ct))[scope.Id];
        return (scope, role is "admin" or "manager");
    }

    private static async Task<IResult> UpdateAsync(Guid id, ScopeRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, ScopeService scopes,
        SourceReach reach, Identity.Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        var (found, admin) = await AdminOfAsync(id, me, scopes, "changing the scope", ct);
        if (found is null)
        {
            return AuthEndpoints.Problem(404, "scope", ScopeService.NoSuchScope);
        }
        if (!admin)
        {
            await audit.WriteAsync("core-intel.scope.denied", found.Key, success: false, detail: "may use it, not change it", actor: me);
            return AuthEndpoints.Problem(403, "scope", "Only the scope's admins change it.");
        }
        if (await CheckAsync(body, id, db, scopes, reach, me, ct) is { } bad)
        {
            return bad;
        }
        var scope = await db.Scopes.FirstAsync(s => s.Id == id, ct);
        var changed = new List<string>();
        if (body.Key is { } key && !string.Equals(key.Trim(), scope.Key, StringComparison.OrdinalIgnoreCase))
        {
            var k = key.Trim().ToLowerInvariant();
            if (await db.Scopes.AnyAsync(s => s.Key == k && s.Id != id, ct))
            {
                return AuthEndpoints.Problem(409, "key", $"There is a scope {k} already.");
            }
            changed.Add($"key {scope.Key} to {k}");
            scope.Key = k;
        }
        if (body.Name is { } name)
        {
            scope.Name = name.Trim();
            changed.Add("name");
        }
        if (body.Description is { } description)
        {
            scope.Description = description.Trim();
            changed.Add("description");
        }
        if (body.Parent is { } parent)
        {
            scope.ParentId = parent == Guid.Empty ? null : parent;
            changed.Add(parent == Guid.Empty ? "no parent" : "parent");
        }
        if (body.Items is { } items)
        {
            SetItems(db, id, items, await db.ScopeItems.Where(i => i.ScopeId == id).ToListAsync(ct));
            changed.Add($"{items.Length} items");
        }
        scope.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("core-intel.scope.changed", scope.Key, detail: string.Join(", ", changed), actor: me);
        return Results.Ok(View(scope, (await scopes.RolesAsync(me, ct))[scope.Id], null));
    }

    /// <summary>Who may use the scope, set whole. An admin cannot take away their own admin unless they manage every scope.</summary>
    private static async Task<IResult> MembersAsync(Guid id, ScopeMemberRequest[] body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db,
        ScopeService scopes, Identity.Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        var (scope, admin) = await AdminOfAsync(id, me, scopes, "its members", ct);
        if (scope is null)
        {
            return AuthEndpoints.Problem(404, "scope", ScopeService.NoSuchScope);
        }
        if (!admin)
        {
            await audit.WriteAsync("core-intel.scope.denied", scope.Key, success: false, detail: "may use it, not choose who may", actor: me);
            return AuthEndpoints.Problem(403, "scope", "Only the scope's admins choose who may use it.");
        }
        if (body.Length > MostMembers || body.Any(m => m.Kind is not (ScopeMember.Person or ScopeMember.Group) || m.Role is not (ScopeMember.Read or ScopeMember.Admin))
            || body.DistinctBy(m => (m.Kind, m.Id)).Count() != body.Length)
        {
            return AuthEndpoints.Problem(400, "members", $"Each person or group once (kind person or group, role read or admin), at most {MostMembers}.");
        }
        var people = body.Where(m => m.Kind == ScopeMember.Person).Select(m => m.Id).ToList();
        var groups = body.Where(m => m.Kind == ScopeMember.Group).Select(m => m.Id).ToList();
        if (await db.Users.CountAsync(u => people.Contains(u.Id), ct) != people.Count || await db.Groups.CountAsync(x => groups.Contains(x.Id), ct) != groups.Count)
        {
            return AuthEndpoints.Problem(400, "members", "A person or group named is not there.");
        }
        if (!await scopes.ManagesAllAsync(me, ct) && !body.Any(m => m.Kind == ScopeMember.Person && m.Id == me.Id && m.Role == ScopeMember.Admin))
        {
            return AuthEndpoints.Problem(400, "members", "You would no longer be its admin: keep yourself as admin, or ask someone who manages every scope.");
        }
        var had = await db.ScopeMembers.Where(m => m.ScopeId == id).ToListAsync(ct);
        db.ScopeMembers.RemoveRange(had);
        db.ScopeMembers.AddRange(body.Select(m => new ScopeMember { ScopeId = id, Kind = m.Kind, PrincipalId = m.Id, Role = m.Role }));
        await db.SaveChangesAsync(ct);
        var before = had.Select(m => $"{m.Kind}:{m.PrincipalId}:{m.Role}").ToHashSet();
        var after = body.Select(m => $"{m.Kind}:{m.Id}:{m.Role}").ToHashSet();
        await audit.WriteAsync("core-intel.scope.access", scope.Key,
            detail: $"added {string.Join(" ", after.Except(before))}; removed {string.Join(" ", before.Except(after))}".Trim(), actor: me);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, Identity.Audit audit, CancellationToken ct)
    {
        var scope = await db.Scopes.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (scope is null)
        {
            return AuthEndpoints.Problem(404, "scope", ScopeService.NoSuchScope);
        }
        if (await db.Scopes.AnyAsync(s => s.ParentId == id, ct))
        {
            return AuthEndpoints.Problem(409, "scope", "Other scopes derive from it: give them another parent, or none, first.");
        }
        db.Scopes.Remove(scope);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("core-intel.scope.deleted", scope.Key, actor: await Me(p, users));
        return Results.NoContent();
    }

    /// <summary>The sources a scope can be made of: for who manages scopes or admins one.</summary>
    private static async Task<IResult> SourcesAsync(string? kind, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, ScopeService scopes, SourceReach reach,
        CancellationToken ct)
    {
        var me = await Me(p, users);
        var all = await scopes.ManagesAllAsync(me, ct);
        if (!all && !(await scopes.RolesAsync(me, ct)).Values.Any(r => r == ScopeMember.Admin))
        {
            return AuthEndpoints.Problem(403, "sources", "For people who make or change scopes.");
        }
        var q = db.CoreIntelSources.AsNoTracking();
        if (!all)
        {
            // A scope's admin who does not manage every scope chooses among the sources they may read themselves.
            var readable = await reach.ReadableAsync(me, ct);
            q = q.Where(s => readable.Contains(s.Id));
        }
        if (kind is { Length: > 0 })
        {
            q = q.Where(s => s.Kind == kind);
        }
        return Results.Ok(new { sources = await q.OrderBy(s => s.Kind).ThenBy(s => s.Name).Select(s => new { s.Id, s.Kind, s.Ref, s.Name, s.Detail, s.Present, s.SeenAt }).ToListAsync(ct) });
    }

    /// <summary>People and groups by name or email, for choosing who may use a scope: for who manages scopes or admins one.</summary>
    private static async Task<IResult> PrincipalsAsync(string? q, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, ScopeService scopes, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (!await scopes.ManagesAllAsync(me, ct) && !(await scopes.RolesAsync(me, ct)).Values.Any(r => r == ScopeMember.Admin))
        {
            return AuthEndpoints.Problem(403, "principals", "For people who make or change scopes.");
        }
        var words = (q ?? "").Trim();
        if (words.Length is 0 or > 100)
        {
            return Results.Ok(new { people = Array.Empty<object>(), groups = Array.Empty<object>() });
        }
        var like = "%" + words.Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
        var people = await db.Users.AsNoTracking()
            .Where(u => !u.IsDisabled && (EF.Functions.ILike(u.DisplayName, like) || EF.Functions.ILike(u.Email ?? "", like) || EF.Functions.ILike(u.UserName ?? "", like)))
            .OrderBy(u => u.DisplayName).Take(20).Select(u => new { u.Id, name = u.DisplayName != "" ? u.DisplayName : u.UserName, u.Email }).ToListAsync(ct);
        var groups = await db.Groups.AsNoTracking().Where(x => EF.Functions.ILike(x.Name, like)).OrderBy(x => x.Name).Take(20)
            .Select(x => new { x.Id, x.Name, kind = x.Scim ? "scim" : x.Directory != null ? "directory" : "app" }).ToListAsync(ct);
        return Results.Ok(new { people, groups });
    }

    private static async Task<IResult> SyncAsync(SourceRegistry registry, CancellationToken ct) => Results.Ok(new { present = await registry.SyncAsync(ct) });

    /// <summary>The scope to lock to, by key or id; null or empty: none.</summary>
    public sealed record ScopeChoice(string? Scope);

    /// <summary>
    /// The person locks their chat to a scope they may use, or takes the lock off: only they do (a model never does), and the
    /// change is audited with where it was and is. A scope they may not use answers as one that is not there.
    /// </summary>
    private static async Task<IResult> ChatScopeAsync(Guid id, ScopeChoice body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db,
        ScopeService scopes, Identity.Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await Chat.RoomAccess.FindAsync(db, id, me, Chat.Need.Manage, ct) is not { } c)
        {
            return Results.NotFound();
        }
        Scope? scope = null;
        if (body.Scope is { Length: > 0 } wanted && (scope = await scopes.FindAsync(me, wanted, "a chat's scope", ct)) is null)
        {
            return AuthEndpoints.Problem(404, "scope", ScopeService.NoSuchScope);
        }
        var was = c.ScopeId;
        c.ScopeId = scope?.Id;
        await db.SaveChangesAsync(ct);
        if (was != c.ScopeId)
        {
            await audit.WriteAsync("core-intel.scope.chat", id.ToString(), detail: $"{was?.ToString() ?? "none"} to {scope?.Key ?? "none"}", actor: me);
        }
        return Results.Ok(new { scopeId = c.ScopeId, scope = scope?.Key, name = scope?.Name });
    }

    /// <summary>A project's scope: its new chats start locked to it. Its owners set it, to a scope they may use.</summary>
    private static async Task<IResult> ProjectScopeAsync(Guid id, ScopeChoice body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db,
        ScopeService scopes, AccessService access, Identity.Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        var (project, role) = await Projects.ProjectAccess.FindAsync(db, id, me.Id, await access.MembershipAsync(me, ct), ct);
        if (project is null)
        {
            return Results.NotFound();
        }
        if (!Projects.ProjectAccess.Holds(role, Core.Projects.ProjectMember.Owner))
        {
            return AuthEndpoints.Problem(403, "project", "Only the project's owners choose its scope.");
        }
        Scope? scope = null;
        if (body.Scope is { Length: > 0 } wanted && (scope = await scopes.FindAsync(me, wanted, "a project's scope", ct)) is null)
        {
            return AuthEndpoints.Problem(404, "scope", ScopeService.NoSuchScope);
        }
        var row = await db.Set<Core.Projects.Project>().FirstAsync(x => x.Id == id, ct);
        var was = row.ScopeId;
        row.ScopeId = scope?.Id;
        await db.SaveChangesAsync(ct);
        if (was != row.ScopeId)
        {
            await audit.WriteAsync("core-intel.scope.project", row.Name, detail: $"{was?.ToString() ?? "none"} to {scope?.Key ?? "none"}", actor: me);
        }
        return Results.Ok(new { scopeId = row.ScopeId, scope = scope?.Key, name = scope?.Name });
    }

    /// <summary>An agent's (a workflow's) scope: its runs' chats and tool steps answer only from it. Its owner sets it, to a scope they may use.</summary>
    private static async Task<IResult> WorkflowScopeAsync(Guid id, ScopeChoice body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db,
        ScopeService scopes, Identity.Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        var flow = await db.Workflows.FirstOrDefaultAsync(w => w.Id == id && w.OwnerId == me.Id, ct);
        if (flow is null)
        {
            return Results.NotFound();
        }
        Scope? scope = null;
        if (body.Scope is { Length: > 0 } wanted && (scope = await scopes.FindAsync(me, wanted, "an agent's scope", ct)) is null)
        {
            return AuthEndpoints.Problem(404, "scope", ScopeService.NoSuchScope);
        }
        var was = flow.ScopeId;
        flow.ScopeId = scope?.Id;
        await db.SaveChangesAsync(ct);
        if (was != flow.ScopeId)
        {
            await audit.WriteAsync("core-intel.scope.agent", flow.Name, detail: $"{was?.ToString() ?? "none"} to {scope?.Key ?? "none"}", actor: me);
        }
        return Results.Ok(new { scopeId = flow.ScopeId, scope = scope?.Key, name = scope?.Name });
    }

    private sealed record AuthzBody(string? Email, string? Scope);

    /// <summary>
    /// For Core Intel: what a scope holds for a person (its repositories and refs, its packs), or found: false for a scope that is
    /// not there or not theirs (the same answer). The person's own access to each source is applied by Core Intel on top.
    /// </summary>
    private static async Task<IResult> ForCoreIntelAsync(HttpContext ctx, UserManager<AppUser> users, ScopeService scopes, IOptions<CoreIntelOptions> coreIntel,
        IOptionsMonitor<ChatOptions> chat, CancellationToken ct)
    {
        if (Oidc.KeyCheck.Caller(ctx, coreIntel.Value, chat.CurrentValue) is { } refused)
        {
            return refused;
        }
        var body = await ReadAsync(ctx);
        if (string.IsNullOrWhiteSpace(body?.Email) || string.IsNullOrWhiteSpace(body.Scope))
        {
            return Results.Json(new { error = "Send {\"email\": \"...\", \"scope\": \"key or id\"}." }, statusCode: StatusCodes.Status400BadRequest);
        }
        var user = await users.FindByEmailAsync(body.Email.Trim());
        var scope = user is null || user.IsDisabled ? null : await scopes.FindAsync(user, body.Scope, Brand.CoreIntel, ct);
        if (scope is null)
        {
            return Results.Ok(new { found = false, error = ScopeService.NoSuchScope });
        }
        var r = await scopes.ResolveAsync(scope, ct);
        return Results.Ok(new
        {
            found = true, id = r.Id, key = r.Key, name = r.Name,
            repos = r.Repos.Select(x => new { path = x.Path, refs = x.Refs, paths = x.Paths }),
            packs = r.Packs,
        });
    }

    /// <summary>For Core Intel: the scopes a person may use (scope_list).</summary>
    private static async Task<IResult> MineForCoreIntelAsync(HttpContext ctx, UserManager<AppUser> users, ScopeService scopes, IOptions<CoreIntelOptions> coreIntel,
        IOptionsMonitor<ChatOptions> chat, CancellationToken ct)
    {
        if (Oidc.KeyCheck.Caller(ctx, coreIntel.Value, chat.CurrentValue) is { } refused)
        {
            return refused;
        }
        var body = await ReadAsync(ctx);
        if (string.IsNullOrWhiteSpace(body?.Email))
        {
            return Results.Json(new { error = "Send {\"email\": \"...\"}." }, statusCode: StatusCodes.Status400BadRequest);
        }
        var user = await users.FindByEmailAsync(body.Email.Trim());
        var list = user is null || user.IsDisabled ? [] : await scopes.ReadableAsync(user, ct);
        return Results.Ok(new { scopes = list.Select(s => new { s.Id, s.Key, s.Name, s.Description }) });
    }

    private static async Task<AuthzBody?> ReadAsync(HttpContext ctx)
    {
        try
        {
            return await ctx.Request.ReadFromJsonAsync<AuthzBody>(ctx.RequestAborted);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
