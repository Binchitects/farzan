// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.CoreIntel;

/// <summary>The kinds of source Core Intel knows: one model for code, documents, data and packs.</summary>
public static class SourceKinds
{
    /// <summary>A repository in a code host, indexed at one or more refs. Ref: its key, "gitlab:group/project".</summary>
    public const string Repo = "repo";
    /// <summary>A knowledge source (a wiki, Confluence, SharePoint, a folder, a website, uploads). Ref: its id.</summary>
    public const string Documents = "documents";
    /// <summary>A data connection of Ask your data. Ref: its id.</summary>
    public const string Data = "data";
    /// <summary>An installed knowledge pack. Ref: its name.</summary>
    public const string Pack = "pack";

    public static readonly string[] All = [Repo, Documents, Data, Pack];
}

/// <summary>
/// One source Core Intel can answer from, whatever its kind, with an id that stays: what scopes name. Kept in step with
/// what exists (<c>CoreIntelSources</c> in the app): a repository indexed, a knowledge source added, a data connection
/// made, a pack installed. One that is gone stays, marked, so a scope that names it says so instead of losing the line.
/// </summary>
public sealed class CoreIntelSource
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>One of <see cref="SourceKinds"/>.</summary>
    public required string Kind { get; set; }
    /// <summary>What it is in its own store: a repository's key, a knowledge source's or data connection's id, a pack's name.</summary>
    public required string Ref { get; set; }
    public required string Name { get; set; }
    /// <summary>For people: a repository's indexed refs, a knowledge source's kind, a data connection's engine, a pack's version.</summary>
    public string? Detail { get; set; }
    /// <summary>Still there, as its store last said.</summary>
    public bool Present { get; set; } = true;
    public DateTimeOffset SeenAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A named set of sources: product v3.3 is these repositories at these branches or tags, these document spaces, these
/// data connections and these packs. A scope may derive from another (its parent): it has the parent's items, adds its
/// own, and its own item for a source the parent names replaces the parent's (or takes it out, when excluded). Who may
/// read or manage it is its own (<see cref="ScopeMember"/>), never the parent's. A scope only narrows: a reader sees a
/// source of it only where that source already lets them read.
/// </summary>
public sealed class Scope
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>Its short name, unique, as people type it: "product-v3.3" (letters, digits, . _ -).</summary>
    public required string Key { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public Guid? ParentId { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A source in a scope, and which part of it.</summary>
public sealed class ScopeItem
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ScopeId { get; set; }
    public Guid SourceId { get; set; }
    /// <summary>A repository: the branches and tags, as names or globs (v3.3, release/3.3.*); empty: every ref it is indexed at.</summary>
    public List<string> Refs { get; set; } = [];
    /// <summary>
    /// The part of the source: a repository's folders (src/billing/), a knowledge source's documents by the start of their key
    /// (a Confluence space, a folder), a data connection's tables; empty: all of it.
    /// </summary>
    public List<string> Paths { get; set; } = [];
    /// <summary>In a derived scope: the parent's item for this source is taken out, not replaced.</summary>
    public bool Excluded { get; set; }
}

/// <summary>Who may use a scope: a person, or a group (the app's own, a directory group, a SCIM group, or the company sign-in's).</summary>
public sealed class ScopeMember
{
    public const string Person = "person", Group = "group";
    public const string Read = "read", Admin = "admin";

    public Guid ScopeId { get; set; }
    /// <summary><see cref="Person"/> or <see cref="Group"/>.</summary>
    public required string Kind { get; set; }
    public Guid PrincipalId { get; set; }
    /// <summary><see cref="Read"/>: may use it; <see cref="Admin"/>: may also change it and who may use it.</summary>
    public required string Role { get; set; }
    public DateTimeOffset AddedAt { get; set; } = DateTimeOffset.UtcNow;
}
