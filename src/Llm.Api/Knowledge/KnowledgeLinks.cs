// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Llm.Api.Knowledge;

/// <summary>
/// The links one company document makes to another of its source, kept as <see cref="KnowledgeLink"/> rows: a Markdown link or a web
/// address in its text that is another document's address or path. Nothing is guessed: each row is something the document says, so a
/// question about one document finds the ones it leans on and the ones that lean on it. Made again for a source whenever a sync
/// changed it.
/// </summary>
public sealed partial class KnowledgeLinks(AppDbContext db)
{
    public const string Link = "link";
    /// <summary>The most documents one document links out to that are kept (a table of contents links to everything).</summary>
    public const int MaxOut = 24;

    private static readonly string[] Suffixes = ["", ".md", ".html", ".htm", ".mdx", ".rst", ".txt", "/index.md", "/README.md", "/index.html"];

    [GeneratedRegex(@"\]\(\s*<?([^)\s>]+)[^)]*\)|href=""([^""]+)""|(https?://[^\s<>)\]""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex Target();

    /// <summary>The targets a text links to, in order, each once: as written, minus any #fragment.</summary>
    public static IEnumerable<string> Targets(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Target().Matches(text))
        {
            var t = (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Trim().TrimEnd('.', ',', ';');
            var hash = t.IndexOf('#', StringComparison.Ordinal);
            t = hash >= 0 ? t[..hash] : t;
            if (t.Length > 0 && !t.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && seen.Add(t))
            {
                yield return t;
            }
        }
    }

    /// <summary>A web address as it is compared: its host in lower case, no fragment, no trailing slash.</summary>
    public static string? Address(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            return null;
        }
        return u.Scheme + "://" + u.Authority.ToLowerInvariant() + u.AbsolutePath.TrimEnd('/') + u.Query;
    }

    /// <summary>A relative target resolved against the folder of the document it is in ("a/b/c.md" + "../d" = "a/d"); null when it leaves the root.</summary>
    public static string? Resolve(string key, string target)
    {
        var dir = key.Contains('/', StringComparison.Ordinal) ? key[..key.LastIndexOf('/')] : "";
        var parts = new List<string>();
        foreach (var seg in (target.StartsWith('/') ? target[1..] : dir.Length == 0 ? target : dir + "/" + target).Split('/'))
        {
            if (seg is "" or ".")
            {
                continue;
            }
            if (seg == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(Uri.UnescapeDataString(seg));
        }
        return string.Join('/', parts);
    }

    /// <summary>The links of the documents in one source, made again from their text: a document's own links first, at most <see cref="MaxOut"/>.</summary>
    public async Task RebuildAsync(Guid source, CancellationToken ct)
    {
        var docs = await db.KnowledgeDocuments.AsNoTracking().Where(d => d.SourceId == source).Select(d => new { d.Id, d.Key, d.Url }).ToListAsync(ct);
        var byKey = docs.ToDictionary(d => d.Key, d => d.Id, StringComparer.Ordinal);
        var byAddress = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var d in docs.Where(d => d.Url is not null))
        {
            if (Address(d.Url!) is { } a)
            {
                byAddress.TryAdd(a, d.Id);
            }
        }
        var keys = docs.ToDictionary(d => d.Id, d => d.Key);
        var found = new List<KnowledgeLink>();
        // One document's whole text at a time, from its passages (their overlap repeats a sentence, not a link).
        await foreach (var doc in db.Database.SqlQueryRaw<DocumentText>(
            "SELECT c.\"DocumentId\" AS \"Id\", string_agg(c.\"Text\", E'\\n' ORDER BY c.\"Ordinal\") AS \"Text\" FROM knowledge_chunks c JOIN knowledge_documents d ON d.\"Id\" = c.\"DocumentId\" " +
            "WHERE d.\"SourceId\" = @source GROUP BY c.\"DocumentId\"", new NpgsqlParameter("source", source)).AsAsyncEnumerable().WithCancellation(ct))
        {
            var counts = new Dictionary<Guid, int>();
            foreach (var target in Targets(doc.Text))
            {
                Guid? dst = null;
                if (Address(target) is { } address)
                {
                    dst = byAddress.TryGetValue(address, out var id) ? id : null;
                }
                else if (!target.Contains("://", StringComparison.Ordinal) && Resolve(keys[doc.Id], target) is { } path)
                {
                    foreach (var suffix in Suffixes)
                    {
                        if (byKey.TryGetValue(path + suffix, out var id))
                        {
                            dst = id;
                            break;
                        }
                    }
                }
                if (dst is { } to && to != doc.Id)
                {
                    counts[to] = counts.GetValueOrDefault(to) + 1;
                }
            }
            found.AddRange(counts.OrderByDescending(c => c.Value).Take(MaxOut).Select(c => new KnowledgeLink { SrcId = doc.Id, DstId = c.Key, Kind = Link, N = c.Value }));
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM knowledge_links l USING knowledge_documents d WHERE l.\"SrcId\" = d.\"Id\" AND d.\"SourceId\" = @p0", [source], ct);
        db.KnowledgeLinks.AddRange(found);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
    }

    private sealed class DocumentText
    {
        public Guid Id { get; init; }
        public required string Text { get; init; }
    }
}

/// <summary>A document found for what another document links to, or what links to it.</summary>
public sealed class RelatedDocument
{
    public Guid Seed { get; init; }
    public Guid Id { get; init; }
    public required string Title { get; init; }
    public string? Url { get; init; }
    public string? Source { get; init; }
    /// <summary>"links to this" when it links to the seed; "linked from this" when the seed links to it.</summary>
    public required string How { get; init; }
}
