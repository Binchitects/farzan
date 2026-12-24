// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using Llm.Api.Knowledge;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.IncidentMemory;

/// <summary>
/// A ticket's words from its link, to look up similar incidents. Nothing is fetched from the address: the link must be one of a
/// company document the knowledge sources already hold (a GitLab or GitHub issue, a Jira ticket, a Confluence page) that the
/// person may read, by the rule a search applies. A link that is not held, or that the person may not read, gets the same answer, so it
/// tells them nothing about a document they may not read.
/// </summary>
public sealed class TicketReader(AppDbContext db, KnowledgeSearch search)
{
    public const int MostChars = 6_000;
    public const string NotFound = "That link is not a document the company's knowledge holds for you: paste the ticket's text instead.";

    public async Task<(string? Title, string? Text, string? Problem)> ReadAsync(AppUser user, string link, CancellationToken ct)
    {
        link = link.Trim();
        if (link.Length == 0 || link.Length > 2_000)
        {
            return (null, null, NotFound);
        }
        var trimmed = link.TrimEnd('/');
        var docs = await db.KnowledgeDocuments.AsNoTracking().Where(d => d.SourceId != null && d.Url != null && (d.Url == link || d.Url == trimmed || d.Url == trimmed + "/"))
            .OrderBy(d => d.Url == link ? 0 : 1).Take(5).ToListAsync(ct);
        var mine = (await search.ReadersAsync(user, ct)).ToHashSet(StringComparer.Ordinal);
        var doc = docs.FirstOrDefault(d => d.Readers.Any(mine.Contains) && d.Requires.All(mine.Contains));
        if (doc is null)
        {
            return (null, null, NotFound);
        }
        var text = new StringBuilder(doc.Title).Append('\n');
        await foreach (var chunk in db.KnowledgeChunks.AsNoTracking().Where(c => c.DocumentId == doc.Id).OrderBy(c => c.Ordinal).Select(c => c.Text).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (text.Length >= MostChars)
            {
                break;
            }
            text.Append('\n').Append(chunk);
        }
        return (doc.Title, text.Length > MostChars ? text.ToString(0, MostChars) : text.ToString(), null);
    }
}
