// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;
using Llm.Api.Access;
using Llm.Core.CoreIntel;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.CoreIntel;

/// <summary>A repository in a resolved scope: its key (gitlab:group/project), its path, the refs (globs; none: every one) and folders.</summary>
public sealed record ScopeRepo(string Key, string Path, IReadOnlyList<string> Refs, IReadOnlyList<string> Paths);

/// <summary>A knowledge source in a resolved scope, and the starts of the keys of its documents in it (none: all of them).</summary>
public sealed record ScopeDocuments(Guid SourceId, IReadOnlyList<string> Prefixes);

/// <summary>A data connection in a resolved scope, and its tables in it (none: all of them).</summary>
public sealed record ScopeData(Guid SourceId, IReadOnlyList<string> Tables);

/// <summary>
/// A scope as it applies: its items with its parents' (a derived scope's own replacing or taking out theirs), by kind. A scope
/// only narrows: each surface still applies the source's own access on top of it.
/// </summary>
public sealed record ResolvedScope(Guid Id, string Key, string Name, IReadOnlyList<ScopeRepo> Repos, IReadOnlyList<ScopeDocuments> Documents,
    IReadOnlyList<ScopeData> Data, IReadOnlyList<string> Packs, IReadOnlyList<string> Missing)
{
    /// <summary>What a chat locked to a scope its person may no longer use answers from: nothing.</summary>
    public static ResolvedScope Closed(Guid id) => new(id, "", "", [], [], [], [], []);

    /// <summary>The documents' filter as one array for SQL: "SOURCEID|PREFIX" (an empty prefix: the whole source).</summary>
    public string[] DocumentKeys => [.. Documents.SelectMany(d => d.Prefixes.Count == 0 ? [$"{d.SourceId}|"] : d.Prefixes.Select(p => $"{d.SourceId}|{p}"))];

    /// <summary>Whether a document of this source, by its key, is inside.</summary>
    public bool HasDocument(Guid? sourceId, string key) =>
        sourceId is { } s && Documents.Any(d => d.SourceId == s && (d.Prefixes.Count == 0 || d.Prefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal))));

    public bool HasData(Guid sourceId) => Data.Any(d => d.SourceId == sourceId);

    /// <summary>A data connection's tables inside (null: every one), or none at all when the connection is not in it.</summary>
    public IReadOnlyList<string>? TablesOf(Guid sourceId) => Data.FirstOrDefault(d => d.SourceId == sourceId) is { } d ? (d.Tables.Count == 0 ? null : d.Tables) : [];

    /// <summary>Whether a repository (gitlab:group/project or group/project), at a ref when one is named, is inside.</summary>
    public bool HasRepo(string repo, string? @ref = null)
    {
        var key = repo.Contains(':', StringComparison.Ordinal) ? repo : "gitlab:" + repo;
        return Repos.Any(r => r.Key.Equals(key, StringComparison.Ordinal) && (@ref is null || r.Refs.Count == 0 || r.Refs.Any(g => ScopeService.Glob(g, @ref))));
    }
}

/// <summary>
/// Scopes: which a person may use, what one holds, and who may change it. The answer for a scope a person may not use is the
/// same as for one that does not exist (null), so a scope's name never reaches who may not use it; each such refusal of a
/// scope that does exist is audited (core-intel.scope.denied).
/// </summary>
public sealed partial class ScopeService(AppDbContext db, AccessService access, Identity.Audit audit)
{
    /// <summary>The answer for a scope that is not there or not the person's: the same words for both.</summary>
    public const string NoSuchScope = "No such scope.";

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,99}$")]
    public static partial Regex KeyShape();

    /// <summary>A branch or tag against a name or glob (* any run, ? one character), case as written.</summary>
    public static bool Glob(string pattern, string name) =>
        pattern == name || (pattern.IndexOfAny(['*', '?']) >= 0 && Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$"));

    /// <summary>Whether the person manages every scope (core-intel.scopes).</summary>
    public async Task<bool> ManagesAllAsync(AppUser me, CancellationToken ct) =>
        (await access.MembershipAsync(me, ct)).Has(Core.Access.Permissions.CoreIntelScopes);

    /// <summary>The person's role on each scope they may use: "manager" (every scope), "admin" or "read".</summary>
    public async Task<Dictionary<Guid, string>> RolesAsync(AppUser me, CancellationToken ct)
    {
        var member = await access.MembershipAsync(me, ct);
        if (member.Has(Core.Access.Permissions.CoreIntelScopes))
        {
            return await db.Scopes.AsNoTracking().ToDictionaryAsync(s => s.Id, _ => "manager", ct);
        }
        var groups = member.Groups.ToList();
        var rows = await db.ScopeMembers.AsNoTracking()
            .Where(m => (m.Kind == ScopeMember.Person && m.PrincipalId == me.Id) || (m.Kind == ScopeMember.Group && groups.Contains(m.PrincipalId)))
            .Select(m => new { m.ScopeId, m.Role }).ToListAsync(ct);
        return rows.GroupBy(r => r.ScopeId).ToDictionary(g => g.Key, g => g.Any(r => r.Role == ScopeMember.Admin) ? ScopeMember.Admin : ScopeMember.Read);
    }

    /// <summary>The scopes the person may use, by name.</summary>
    public async Task<List<Scope>> ReadableAsync(AppUser me, CancellationToken ct)
    {
        var roles = await RolesAsync(me, ct);
        var ids = roles.Keys.ToList();
        return await db.Scopes.AsNoTracking().Where(s => ids.Contains(s.Id)).OrderBy(s => s.Name).ToListAsync(ct);
    }

    /// <summary>
    /// A scope by its id or key, when the person may use it; null (the same as none) otherwise. A refusal of one that exists is
    /// audited with what asked for it.
    /// </summary>
    /// <param name="audited">False where the same refusal was audited already (a locked chat's every tool call).</param>
    public async Task<Scope?> FindAsync(AppUser me, string idOrKey, string via, CancellationToken ct, bool audited = true)
    {
        var scope = await LookUpAsync(idOrKey, ct);
        if (scope is not null && (await RolesAsync(me, ct)).ContainsKey(scope.Id))
        {
            return scope;
        }
        // One not there and one not theirs are audited alike, so not even the time an answer takes tells them apart.
        if (audited)
        {
            var asked = idOrKey.Trim();
            await audit.WriteAsync("core-intel.scope.denied", asked.Length > 100 ? asked[..100] : asked, success: false,
                detail: $"{me.Email ?? me.UserName} may not use it, or it is not there ({via})", actor: me);
        }
        return null;
    }

    /// <summary>The locked chats whose refusal was audited lately: once an hour each, not at every tool call.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Chat, Guid Scope), DateTimeOffset> RefusedChats = new();

    /// <summary>A scope by its id or key, whoever asks: for code that has checked already.</summary>
    public async Task<Scope?> LookUpAsync(string idOrKey, CancellationToken ct)
    {
        var text = idOrKey.Trim();
        if (Guid.TryParse(text, out var id))
        {
            return await db.Scopes.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        }
        var key = text.ToLowerInvariant();
        return await db.Scopes.AsNoTracking().FirstOrDefaultAsync(s => s.Key == key, ct);
    }

    /// <summary>The scope locked to, for a person: resolved, or null when they may no longer use it (then nothing is answered from it).</summary>
    public async Task<ResolvedScope?> ResolveForAsync(AppUser me, Guid? scopeId, string via, CancellationToken ct)
    {
        if (scopeId is not { } id)
        {
            return null;
        }
        var scope = await FindAsync(me, id.ToString(), via, ct);
        return scope is null ? null : await ResolveAsync(scope, ct);
    }

    /// <summary>
    /// The scope a chat is locked to, for its person: resolved; <see cref="ResolvedScope.Closed"/> (nothing) when they may no longer
    /// use it, so a locked chat never widens to everything; null when it is locked to none.
    /// </summary>
    public async Task<ResolvedScope?> ForChatAsync(AppUser me, Core.Chat.Conversation chat, CancellationToken ct)
    {
        if (chat.ScopeId is not { } id)
        {
            return null;
        }
        var now = DateTimeOffset.UtcNow;
        var key = (chat.Id, id);
        var audited = !RefusedChats.TryGetValue(key, out var at) || now - at > TimeSpan.FromHours(1);
        var scope = await FindAsync(me, id.ToString(), "a chat", ct, audited);
        if (scope is not null)
        {
            return await ResolveAsync(scope, ct);
        }
        if (audited)
        {
            if (RefusedChats.Count > 10_000) RefusedChats.Clear();
            RefusedChats[key] = now;
        }
        return ResolvedScope.Closed(id);
    }

    /// <summary>What a scope holds, its parents' items under its own.</summary>
    public async Task<ResolvedScope> ResolveAsync(Scope scope, CancellationToken ct)
    {
        // Root first: each scope's own items over its parent's.
        var chain = new List<Scope> { scope };
        var seen = new HashSet<Guid> { scope.Id };
        for (var parent = scope.ParentId; parent is { } p && seen.Add(p);)
        {
            var next = await db.Scopes.AsNoTracking().FirstOrDefaultAsync(s => s.Id == p, ct);
            if (next is null)
            {
                break;
            }
            chain.Add(next);
            parent = next.ParentId;
        }
        chain.Reverse();
        var ids = chain.Select(c => c.Id).ToList();
        var items = await db.ScopeItems.AsNoTracking().Where(i => ids.Contains(i.ScopeId)).ToListAsync(ct);
        var effective = new Dictionary<Guid, ScopeItem>();
        foreach (var c in chain)
        {
            foreach (var item in items.Where(i => i.ScopeId == c.Id))
            {
                if (item.Excluded)
                {
                    effective.Remove(item.SourceId);
                }
                else
                {
                    effective[item.SourceId] = item;
                }
            }
        }
        var sourceIds = effective.Keys.ToList();
        var sources = await db.CoreIntelSources.AsNoTracking().Where(s => sourceIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        List<ScopeRepo> repos = [];
        List<ScopeDocuments> documents = [];
        List<ScopeData> data = [];
        List<string> packs = [];
        List<string> missing = [];
        foreach (var (sourceId, item) in effective)
        {
            if (!sources.TryGetValue(sourceId, out var s))
            {
                continue;
            }
            if (!s.Present)
            {
                missing.Add(s.Name);
            }
            switch (s.Kind)
            {
                case SourceKinds.Repo:
                    repos.Add(new ScopeRepo(s.Ref, s.Ref.Contains(':', StringComparison.Ordinal) ? s.Ref[(s.Ref.IndexOf(':', StringComparison.Ordinal) + 1)..] : s.Ref, item.Refs, item.Paths));
                    break;
                case SourceKinds.Documents when Guid.TryParse(s.Ref, out var d):
                    documents.Add(new ScopeDocuments(d, item.Paths));
                    break;
                case SourceKinds.Data when Guid.TryParse(s.Ref, out var d):
                    data.Add(new ScopeData(d, item.Paths));
                    break;
                case SourceKinds.Pack:
                    packs.Add(s.Ref);
                    break;
            }
        }
        return new ResolvedScope(scope.Id, scope.Key, scope.Name, [.. repos.OrderBy(r => r.Key, StringComparer.Ordinal)], documents, data,
            [.. packs.Order(StringComparer.Ordinal)], [.. missing.Order(StringComparer.Ordinal)]);
    }

    /// <summary>Whether a parent would make a cycle (the scope among its own ancestors).</summary>
    public async Task<bool> WouldCycleAsync(Guid scope, Guid? parent, CancellationToken ct)
    {
        var seen = new HashSet<Guid>();
        for (var p = parent; p is { } id; )
        {
            if (id == scope || !seen.Add(id))
            {
                return true;
            }
            p = await db.Scopes.AsNoTracking().Where(s => s.Id == id).Select(s => s.ParentId).FirstOrDefaultAsync(ct);
        }
        return false;
    }
}
