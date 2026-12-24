// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Access;

namespace Llm.Core.Chat;

/// <summary>
/// Where company knowledge comes from: a GitLab project or group (its wikis and issues), a folder
/// the app can read, a website, Confluence spaces, or SharePoint sites and libraries. Synced into
/// documents and their passages, each document with who may read it, so a search returns only what
/// the asker may read.
/// </summary>
public sealed class KnowledgeSource
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    /// <summary>"gitlab", "folder", "website", "confluence" or "sharepoint".</summary>
    public required string Kind { get; set; }
    /// <summary>
    /// A GitLab project's or group's path (group/app), a folder (/knowledge/handbook), a website's first page, a Confluence
    /// site's address, or SharePoint sites and libraries by their addresses, one a line.
    /// </summary>
    public required string Location { get; set; }
    /// <summary>GitLab: its projects' wikis are read.</summary>
    public bool Wiki { get; set; } = true;
    /// <summary>GitLab: who wrote each wiki page and who last changed it is read from the wiki's git history, for the expert finder (the wiki is cloned when its project changed).</summary>
    public bool WikiAuthors { get; set; }
    /// <summary>GitLab: its projects' issues are read (never confidential ones).</summary>
    public bool Issues { get; set; } = true;
    /// <summary>A website: the hosts its pages may be on, comma separated; empty: the first page's host.</summary>
    public string? Hosts { get; set; }
    /// <summary>A website: the most pages read.</summary>
    public int MaxPages { get; set; } = 200;
    /// <summary>Confluence: the spaces read, by their keys, comma separated; empty: every space the account may read.</summary>
    public string? Spaces { get; set; }
    /// <summary>Confluence: blog posts are read as well as pages.</summary>
    public bool BlogPosts { get; set; }
    /// <summary>SharePoint: the sites' pages are read as well as their libraries' files.</summary>
    public bool SitePages { get; set; } = true;
    /// <summary>Confluence Cloud: the account's email (empty for Data Center); SharePoint: the app's client (application) ID.</summary>
    public string? Account { get; set; }
    /// <summary>SharePoint: the Microsoft Entra tenant's ID or domain.</summary>
    public string? Tenant { get; set; }
    /// <summary>Confluence's API token or personal access token, or the SharePoint app's client secret, encrypted with APP_DATA_KEY. Never shown.</summary>
    public string? SecretEncrypted { get; set; }
    /// <summary>new, syncing, synced or failed.</summary>
    public string State { get; set; } = "new";
    /// <summary>Why the last sync failed, or what it could not read.</summary>
    public string? Error { get; set; }
    /// <summary>Confluence and SharePoint: what the last sync could mirror of who may read it, and where the fallback applies, in words.</summary>
    public string? Mirror { get; set; }
    /// <summary>SharePoint: where each library's changes were read up to (Graph's delta links, as JSON), so the next sync reads only what changed.</summary>
    public string? Cursor { get; set; }
    public DateTimeOffset? SyncStartedAt { get; set; }
    public DateTimeOffset? SyncedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A document a source holds (a wiki page, an issue, a file, a web page), or a chat's file that answers
/// read by its passages; with who may read it. Its passages are <see cref="KnowledgeChunk"/>s.
/// </summary>
public sealed class KnowledgeDocument
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? SourceId { get; set; }
    /// <summary>A chat attachment or project file, read by its passages instead of inlined.</summary>
    public Guid? AttachmentId { get; set; }
    /// <summary>What it is within its source: "7/wiki/deploy", "7/issues/12", a file's path, a page's address.</summary>
    public required string Key { get; set; }
    public required string Title { get; set; }
    /// <summary>Where people open it (a wiki page, an issue, a web page); null for a file in a folder.</summary>
    public string? Url { get; set; }
    /// <summary>What it was when read (an update time, a hash of its text): unchanged, it is not read again.</summary>
    public string? Version { get; set; }
    /// <summary>The embedding model its passages were embedded with: another model's vectors do not compare.</summary>
    public string? Model { get; set; }
    /// <summary>
    /// Who may read it, any of: "everyone", "gitlab:{project id}" or "confluence:{space}" (people kept in
    /// <see cref="KnowledgeReaders"/>), "person:{email}", "directory:{group}" (a directory group, by its name or ID), or
    /// "chosen:{source id}" (whom the access rules on the source allow: a folder's or a website's readers, and what
    /// Confluence's or SharePoint's own permissions cannot tell).
    /// </summary>
    public List<string> Readers { get; set; } = [];
    /// <summary>What a reader must also be, every one: a Confluence page's read restrictions, its own and its ancestors' ("confluence:{space}/{page id}").</summary>
    public List<string> Requires { get; set; } = [];
    public DateTimeOffset SyncedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Who answers for a company document and when it was last checked: its owner, when a person last verified it (and who), and the day
/// it is to be looked at again. Kept apart from the document, so reading its source again never loses it.
/// </summary>
public sealed class KnowledgeTrust
{
    public Guid DocumentId { get; set; }
    /// <summary>Who owns it: a sign-in name or an email.</summary>
    public string? Owner { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public string? VerifiedBy { get; set; }
    public DateOnly? ReviewBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>The night's report of what in company knowledge needs a person's look (Admin → Knowledge), one a day.</summary>
public sealed class KnowledgeReport
{
    public DateOnly Day { get; set; }
    public required string Json { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A question put to company knowledge and how many passages answered it, kept without who asked, for the knowledge-gap report
/// (what nobody could answer). Kept <c>Knowledge:QuestionDays</c> days.
/// </summary>
public sealed class KnowledgeQuestion
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public required string Query { get; set; }
    public int Results { get; set; }
}

/// <summary>How often a document was found in a day's searches (to tell which are never used).</summary>
public sealed class KnowledgeHit
{
    public Guid DocumentId { get; set; }
    public DateOnly Day { get; set; }
    public int Count { get; set; }
}

/// <summary>A question a person sent to a document's owner, because the answer was missing or wrong.</summary>
public sealed class KnowledgeAsk
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? DocumentId { get; set; }
    public Guid FromUserId { get; set; }
    public required string Query { get; set; }
    /// <summary>The owner the document names; null when it has none (the admins read it).</summary>
    public string? Owner { get; set; }
    public string State { get; set; } = "open";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A link one company document makes to another of its source (a Markdown link or an address in its text): what it leans on.</summary>
public sealed class KnowledgeLink
{
    public Guid SrcId { get; set; }
    public Guid DstId { get; set; }
    /// <summary>What the link is: "link" (the document's text links to the other).</summary>
    public required string Kind { get; set; }
    /// <summary>How many times the text links to it.</summary>
    public int N { get; set; }
}

/// <summary>
/// A file uploaded into a source of kind "upload" (Admin → Knowledge): kept here whole, read like a folder's files (an
/// archive's files each on its own), with text read from pictures and scans.
/// </summary>
public sealed class KnowledgeFile
{
    public const long MaxBytes = 200L * 1024 * 1024;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid SourceId { get; set; }
    /// <summary>Its name, with the folders it was uploaded in ("contracts/2026/acme.pdf").</summary>
    public required string Path { get; set; }
    public string? ContentType { get; set; }
    public long Size { get; set; }
    /// <summary>Its SHA-256, in hex: the same file uploaded again is not read again.</summary>
    public required string Sha256 { get; set; }
    public required byte[] Bytes { get; set; }
    public Guid? UploadedById { get; set; }
    public DateTimeOffset UploadedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A passage of a document, about 1,000 characters cut at headings and paragraphs, with its embedding.</summary>
public sealed class KnowledgeChunk
{
    public long Id { get; set; }
    public Guid DocumentId { get; set; }
    public int Ordinal { get; set; }
    /// <summary>Its first and last line in the document, from 1.</summary>
    public int Line { get; set; }
    public int EndLine { get; set; }
    /// <summary>The heading it is under, if any.</summary>
    public string? Heading { get; set; }
    public required string Text { get; set; }
    /// <summary>Of unit length; compared as pgvector's vector type in the search.</summary>
    public required float[] Embedding { get; set; }
}

/// <summary>
/// Who may read a GitLab project's documents (its members' usernames), a Confluence space's (who may view it) or a
/// restricted Confluence page's: read from GitLab or Confluence and kept fresh.
/// </summary>
public sealed class KnowledgeReaders
{
    public Guid SourceId { get; set; }
    /// <summary>"gitlab:{project id}", "confluence:{space}" or "confluence:{space}/{page id}", as its documents name their readers.</summary>
    public required string Key { get; set; }
    /// <summary>The project's path, or the space or page, for the admin page.</summary>
    public string? Name { get; set; }
    /// <summary>The GitLab usernames (lower case) of its active members, inherited ones too; Confluence's people by their email or username (lower case).</summary>
    public List<string> People { get; set; } = [];
    /// <summary>The project's last activity when its wiki and issues were last read: unchanged, they are not read again (for a day).</summary>
    public string? Activity { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
    /// <summary>When its members were last read from GitLab.</summary>
    public DateTimeOffset FetchedAt { get; set; } = DateTimeOffset.UtcNow;
}
