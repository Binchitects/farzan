// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Chat;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Knowledge;

/// <summary>What <see cref="KnowledgeAccess"/> found out about one document and one person.</summary>
/// <param name="Found">A document with that link or key exists.</param>
/// <param name="CanRead">The person may read it: by the same rule a search applies.</param>
/// <param name="Title">Its title, only when the person may read it.</param>
/// <param name="Reasons">Why, in words: never another person's name, a passage or a title the person may not read.</param>
public sealed record AccessVerdict(bool Found, bool CanRead, string? Title, string? Source, IReadOnlyList<string> Reasons);

/// <summary>
/// Why a person can or cannot read one company document: the document's readers set against the readers the person is, by
/// the rule a search uses (<see cref="KnowledgeSearch.ReadersAsync"/>). It names the source and the kind of rule, counts
/// people and never lists them, so it tells a person nothing about who else may read a document they may not.
/// </summary>
public sealed class KnowledgeAccess(AppDbContext db, KnowledgeSearch search, TimeProvider clock)
{
    /// <summary>A person's logins at code hosts they linked (Account → Code hosts), as readers name them: "codehost:github:ann".</summary>
    public static async Task<List<string>> LinkedLoginsAsync(AppDbContext db, Guid userId, CancellationToken ct) =>
        [.. (await db.PersonCredentials.AsNoTracking().Where(c => c.UserId == userId && c.ToolId.StartsWith(CoreIntelMcp.CodeHostPrefix) && c.Account != null)
            .Select(c => new { c.ToolId, c.Account }).ToListAsync(ct))
            .Select(c => GitHubConnector.Login(c.ToolId[CoreIntelMcp.CodeHostPrefix.Length..], c.Account!))];

    /// <param name="which">The document's link, or its key within its source.</param>
    public async Task<AccessVerdict> ExplainAsync(AppUser user, string which, CancellationToken ct)
    {
        which = which.Trim();
        var doc = which.Length == 0 ? null
            : await db.KnowledgeDocuments.AsNoTracking().Where(d => d.SourceId != null && (d.Url == which || d.Key == which))
                .OrderBy(d => d.Url == which ? 0 : 1).ThenBy(d => d.Title).FirstOrDefaultAsync(ct);
        if (doc is null)
        {
            return new AccessVerdict(false, false, null, null, ["No company document has that link or key. Give the link as it is cited, or the document's key in its source."]);
        }
        var source = await db.KnowledgeSources.AsNoTracking().Where(s => s.Id == doc.SourceId).Select(s => new { s.Name, s.Kind }).FirstAsync(ct);
        var mine = (await search.ReadersAsync(user, ct)).ToHashSet(StringComparer.Ordinal);
        var readable = doc.Readers.Any(mine.Contains) && doc.Requires.All(mine.Contains);
        var reasons = new List<string>();
        foreach (var token in doc.Readers)
        {
            reasons.Add((mine.Contains(token) ? "Yes: " : "No: ") + await DescribeAsync(user, doc, source.Name, token, mine, ct));
        }
        foreach (var token in doc.Requires)
        {
            reasons.Add((mine.Contains(token) ? "Required, and you are: " : "Required, and you are not: ") + await DescribeAsync(user, doc, source.Name, token, mine, ct));
        }
        if (doc.Readers.Count == 0)
        {
            reasons.Add("Nobody may read it: its source names no reader for it.");
        }
        reasons.Insert(0, readable
            ? $"You may read it ({source.Name}): one of its readers is you{(doc.Requires.Count > 0 ? " and you meet what it requires" : "")}."
            : $"You may not read it ({source.Name}): none of its readers is you{(doc.Requires.Count > 0 && doc.Readers.Any(mine.Contains) ? ", or you do not meet what it requires" : "")}.");
        return new AccessVerdict(true, readable, readable ? doc.Title : null, source.Name, reasons);
    }

    /// <summary>One reader of a document, in words.</summary>
    private async Task<string> DescribeAsync(AppUser user, KnowledgeDocument doc, string source, string token, HashSet<string> mine, CancellationToken ct)
    {
        if (token == Readers.Everyone)
        {
            return "everyone who signs in may read it.";
        }
        if (token.StartsWith("chosen:", StringComparison.Ordinal))
        {
            return mine.Contains(token)
                ? $"you are among the people an admin chose for {source} (Admin → Knowledge, who may read it)."
                : $"the people an admin chose for {source} read it where the source does not say, and you are not among them.";
        }
        if (token.StartsWith("person:", StringComparison.Ordinal))
        {
            return mine.Contains(token) ? "it was shared with you by your email." : "it was shared with a person whose email is not yours.";
        }
        if (token.StartsWith("directory:", StringComparison.Ordinal))
        {
            var group = token["directory:".Length..];
            return mine.Contains(token) ? $"you are in the directory group {group}." : $"it was shared with the directory group {group}, and you are not in it.";
        }
        var row = await db.KnowledgeReaders.AsNoTracking().FirstOrDefaultAsync(r => r.SourceId == doc.SourceId && r.Key == token, ct);
        if (row is null)
        {
            return "the people its source lists as readers are not known now (the source has not been read since): nobody reads it by that list.";
        }
        var name = string.IsNullOrWhiteSpace(row.Name) ? "its source's list" : row.Name;
        if (mine.Contains(token))
        {
            return $"you are among the {row.People.Count:N0} people {source} lists for {name}.";
        }
        var identities = await IdentitiesAsync(user, ct);
        if (identities.Any(row.People.Contains))
        {
            return $"you are among the people {source} lists for {name}, but that list was read {Ago(clock.GetUtcNow() - row.FetchedAt)} ago and is no longer counted: the next sync of the source reads it again.";
        }
        return $"{source} lists {row.People.Count:N0} {(row.People.Count == 1 ? "person" : "people")} for {name}, and none is you (matched by your username, your email and the code host logins you linked under Account → Code hosts).";
    }

    private async Task<List<string>> IdentitiesAsync(AppUser user, CancellationToken ct)
    {
        var ids = new List<string>();
        foreach (var n in new[] { user.UserName, user.Email })
        {
            if (n?.Trim().ToLowerInvariant() is { Length: > 0 } x)
            {
                ids.Add(x);
            }
        }
        ids.AddRange(await LinkedLoginsAsync(db, user.Id, ct));
        return ids;
    }

    private static string Ago(TimeSpan span) => span.TotalDays >= 1 ? $"{(int)span.TotalDays} days" : span.TotalHours >= 1 ? $"{(int)span.TotalHours} hours" : $"{Math.Max(1, (int)span.TotalMinutes)} minutes";
}
