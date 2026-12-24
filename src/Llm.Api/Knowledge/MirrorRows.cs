// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Knowledge;

/// <summary>
/// The readers rows of one source that mirrors who may read what (GitHub and Gitea, Jira, Notion): made or brought up to
/// date as a sync learns them, and dropped at its end for what the source no longer has. A sync that fails or stops early
/// neither refreshes nor drops them (they go stale, and a stale row reads nobody).
/// </summary>
internal sealed class MirrorRows
{
    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;
    private readonly Guid _source;
    private readonly Dictionary<string, KnowledgeReaders> _rows;
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);

    private MirrorRows(AppDbContext db, TimeProvider clock, Guid source, Dictionary<string, KnowledgeReaders> rows)
    {
        _db = db;
        _clock = clock;
        _source = source;
        _rows = rows;
    }

    public static async Task<MirrorRows> LoadAsync(AppDbContext db, TimeProvider clock, Guid source, CancellationToken ct) =>
        new(db, clock, source, await db.KnowledgeReaders.Where(r => r.SourceId == source).ToDictionaryAsync(r => r.Key, StringComparer.Ordinal, ct));

    /// <summary>
    /// The key documents name these readers by: the kind, the source (a key is matched across every source, so another
    /// source's people never read this one's documents) and what it is of; shortened by a hash when too long to keep.
    /// </summary>
    public string Key(string kind, string of)
    {
        var head = $"{kind}:{_source.ToString("N")[..12]}/";
        return head.Length + of.Length <= 100 ? head + of : head + Readers.Hash(of)[..32];
    }

    /// <summary>The readers row of this key, made or brought up to date with these people now; its key.</summary>
    public string Put(string key, string name, IEnumerable<string> people)
    {
        if (!_rows.TryGetValue(key, out var row))
        {
            row = new KnowledgeReaders { SourceId = _source, Key = key };
            _db.KnowledgeReaders.Add(row);
            _rows[key] = row;
        }
        row.Name = name.Length > 500 ? name[..500] : name;
        row.People = [.. people.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        row.FetchedAt = _clock.GetUtcNow();
        _used.Add(key);
        return key;
    }

    /// <summary>The rows made so far, for the count a source shows.</summary>
    public Task SaveAsync(CancellationToken ct) => _db.SaveChangesAsync(ct);

    /// <summary>What the source no longer has goes: call it only when the whole source was read.</summary>
    public Task DropUnusedAsync(CancellationToken ct)
    {
        _db.KnowledgeReaders.RemoveRange(_rows.Values.Where(r => !_used.Contains(r.Key)));
        return _db.SaveChangesAsync(ct);
    }
}
