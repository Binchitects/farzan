// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Llm.Api.Knowledge;

/// <summary>A passage found for a question: its text and place, and the document it is from.</summary>
public sealed class Passage
{
    public Guid DocumentId { get; init; }
    public required string Title { get; init; }
    public string? Url { get; init; }
    /// <summary>The source's name; null for a chat's file.</summary>
    public string? Source { get; init; }
    public Guid? AttachmentId { get; init; }
    public int Line { get; init; }
    public int EndLine { get; init; }
    public string? Heading { get; init; }
    /// <summary>What the document was when read (its source's version or a hash), and when it was read.</summary>
    public string? Version { get; init; }
    public DateTimeOffset SyncedAt { get; init; }
    public required string Text { get; init; }
    /// <summary>How well it matches: cosine similarity to the question, -1 to 1, for a search by meaning; 0 to 1 for a fused search.</summary>
    public double Score { get; init; }

    public Passage WithScore(double score) => new()
    {
        DocumentId = DocumentId, Title = Title, Url = Url, Source = Source, AttachmentId = AttachmentId, Line = Line, EndLine = EndLine, Heading = Heading, Version = Version, SyncedAt = SyncedAt, Text = Text, Score = score,
    };
}

/// <summary>Only documents verified since <see cref="Since"/> and not past their review day (<see cref="Today"/>).</summary>
public sealed record TrustWindow(DateTimeOffset Since, DateOnly Today);

/// <summary>
/// Whether Postgres compares vectors with pgvector. The stack's Postgres image has it: the extension is
/// made once, if it can be. Without it (another Postgres) the comparison is plain SQL, slower but the same.
/// </summary>
public sealed partial class VectorSupport(IOptionsMonitor<KnowledgeOptions> options, ILogger<VectorSupport> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool? _has;

    public async Task<bool> HasAsync(AppDbContext db, CancellationToken ct)
    {
        if (!options.CurrentValue.PgVector)
        {
            return false;
        }
        if (_has is { } known)
        {
            return known;
        }
        await _gate.WaitAsync(ct);
        try
        {
            if (_has is null)
            {
                try
                {
                    await db.Database.ExecuteSqlRawAsync("CREATE EXTENSION IF NOT EXISTS vector", ct);
                    _has = true;
                    // A database made with an older pgvector keeps that version's SQL until the extension is updated (after
                    // an image upgrade: 0.8.0 to 0.8.7). Only its owner may; a company Postgres another owns keeps its own.
                    try
                    {
                        await db.Database.ExecuteSqlRawAsync("ALTER EXTENSION vector UPDATE", ct);
                    }
                    catch (PostgresException)
                    {
                        // Not the owner, or no newer version: the one there serves.
                    }
                }
                catch (PostgresException ex)
                {
                    LogNoVector(logger, ex.MessageText);
                    _has = false;
                }
            }
            return _has.Value;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    [LoggerMessage(Level = LogLevel.Warning, Message = "pgvector is not available ({Reason}): knowledge is compared in plain SQL, which is slower")]
    private static partial void LogNoVector(ILogger logger, string reason);
}

/// <summary>Documents and their passages in Postgres: saved whole (a document's passages replaced at once), and searched by meaning.</summary>
public sealed class KnowledgeStore(AppDbContext db, VectorSupport vectors)
{
    /// <summary>A document with its passages and their vectors, replacing what it had, in one transaction.</summary>
    public async Task SaveAsync(KnowledgeDocument doc, IReadOnlyList<Chunker.Chunk> chunks, IReadOnlyList<float[]> embeddings, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.KnowledgeDocuments.AnyAsync(d => d.Id == doc.Id, ct))
        {
            await db.KnowledgeChunks.Where(c => c.DocumentId == doc.Id).ExecuteDeleteAsync(ct);
            db.KnowledgeDocuments.Update(doc);
        }
        else
        {
            db.KnowledgeDocuments.Add(doc);
        }
        var rows = chunks.Select((c, i) => new KnowledgeChunk
        {
            DocumentId = doc.Id, Ordinal = i, Line = c.Line, EndLine = c.EndLine, Heading = Cut(c.Heading, 500), Text = c.Text, Embedding = embeddings[i],
        }).ToList();
        db.KnowledgeChunks.AddRange(rows);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        // Nothing of it stays tracked: a sync saves thousands.
        db.Entry(doc).State = EntityState.Detached;
        rows.ForEach(r => db.Entry(r).State = EntityState.Detached);
    }

    /// <summary>The passages nearest the question among the documents these readers may read: one of its readers, and all it requires.</summary>
    /// <param name="scope">A scope's documents (<see cref="CoreIntel.ResolvedScope.DocumentKeys"/>): only those; null: no scope.</param>
    public Task<List<Passage>> SearchAsync(float[] query, IReadOnlyCollection<string> readers, int limit, CancellationToken ct, string[]? scope = null, TrustWindow? trusted = null) =>
        NearestAsync("d.\"Readers\" && @filter AND d.\"Requires\" <@ @filter" + InScope(scope) + Trusted(trusted), new NpgsqlParameter("filter", readers.ToArray()), query, limit, ct, ScopeArg(scope), trusted);

    /// <summary>
    /// The passages that hold the question's words (any of them: a question is not a list of words all in one place), best first,
    /// among the documents these readers may read: BM25 over each passage's heading and text (the words
    /// kept by Postgres's full-text index), a document's title that holds a word counting too. Words that carry no meaning (a short word, "the", "what") are left out.
    /// </summary>
    public async Task<List<Passage>> SearchWordsAsync(string question, IReadOnlyCollection<string> readers, int limit, CancellationToken ct, string[]? scope = null, TrustWindow? trusted = null)
    {
        var terms = Words(question);
        if (terms.Length == 0)
        {
            return [];
        }
        // BM25 (k1 1.2, b 0.75) over what Postgres kept of each passage: a word's count in it from its positions, the passage's length
        // by its characters against about 900 (the chunker's target), and a word's weight from how many passages hold it.
        var sql = string.Concat(
            "WITH q AS (SELECT to_tsquery('simple', @tsq) AS v), ",
            "total AS MATERIALIZED (SELECT count(*)::double precision AS n FROM knowledge_chunks), ",
            "terms AS MATERIALIZED (SELECT t.term, (SELECT count(*) FROM knowledge_chunks k WHERE k.\"Search\" @@ to_tsquery('simple', quote_literal(t.term)))::double precision AS df FROM unnest(@terms) AS t(term)), ",
            "hits AS (SELECT c.\"Id\", sum(ln(1 + (total.n - terms.df + 0.5) / (terms.df + 0.5)) * (f.tf * 2.2) / (f.tf + 1.2 * (0.25 + 0.75 * length(c.\"Text\") / 900.0))) AS bm25 ",
            "FROM knowledge_chunks c JOIN knowledge_documents d ON d.\"Id\" = c.\"DocumentId\", q, total, ",
            "LATERAL unnest(c.\"Search\") AS u(lexeme, positions, weights) JOIN terms ON terms.term = u.lexeme, ",
            "LATERAL (SELECT coalesce(array_length(u.positions, 1), 1)::double precision AS tf) AS f ",
            "WHERE d.\"Readers\" && @readers AND d.\"Requires\" <@ @readers", InScope(scope), Trusted(trusted), " AND c.\"Search\" @@ q.v GROUP BY c.\"Id\") ",
            "SELECT c.\"DocumentId\", d.\"Title\", d.\"Url\", s.\"Name\" AS \"Source\", d.\"AttachmentId\", c.\"Line\", c.\"EndLine\", c.\"Heading\", d.\"Version\", d.\"SyncedAt\", c.\"Text\", ",
            "(hits.bm25 + CASE WHEN d.\"TitleSearch\" @@ (SELECT v FROM q) THEN 1.0 ELSE 0 END)::double precision AS \"Score\" ",
            "FROM hits JOIN knowledge_chunks c ON c.\"Id\" = hits.\"Id\" JOIN knowledge_documents d ON d.\"Id\" = c.\"DocumentId\" LEFT JOIN knowledge_sources s ON s.\"Id\" = d.\"SourceId\" ",
            "ORDER BY \"Score\" DESC, c.\"Id\" LIMIT @limit");
        List<NpgsqlParameter> args = [new("tsq", string.Join(" | ", terms.Select(t => "'" + t + "'"))), new("terms", terms), new("readers", readers.ToArray()), new("limit", limit)];
        if (ScopeArg(scope) is { } sa)
        {
            args.Add(sa);
        }
        args.AddRange(TrustArgs(trusted));
        return await db.Database.SqlQueryRaw<Passage>(sql, [.. args]).ToListAsync(ct);
    }

    /// <summary>
    /// The passages the two ways of searching agree on come first: by meaning and by words, each way's list fused by rank
    /// (reciprocal rank fusion: 1/(60 + rank), the words' share weighed by <paramref name="wordsWeight"/>). Without
    /// a question's words that mean anything it is the search by meaning alone.
    /// </summary>
    public async Task<List<Passage>> SearchHybridAsync(float[] query, string question, IReadOnlyCollection<string> readers, int limit, CancellationToken ct,
        string[]? scope = null, double wordsWeight = 1, TrustWindow? trusted = null)
    {
        var meaning = await SearchAsync(query, readers, limit, ct, scope, trusted);
        var words = await SearchWordsAsync(question, readers, limit, ct, scope, trusted);
        return Fuse(meaning, words, wordsWeight);
    }

    /// <summary>Two ranked lists as one: a passage's score is the sum of 1/(60 + its rank) in each, the second list's weighed; 0 to 1.</summary>
    public static List<Passage> Fuse(IReadOnlyList<Passage> meaning, IReadOnlyList<Passage> words, double wordsWeight)
    {
        const double K = 60;
        var scores = new Dictionary<(Guid, int, int), (Passage Passage, double Score)>();
        void Add(IReadOnlyList<Passage> list, double weight)
        {
            for (var i = 0; i < list.Count; i++)
            {
                var p = list[i];
                var key = (p.DocumentId, p.Line, p.EndLine);
                scores[key] = (scores.TryGetValue(key, out var seen) ? seen.Passage : p, (scores.TryGetValue(key, out seen) ? seen.Score : 0) + weight / (K + i + 1));
            }
        }
        Add(meaning, 1);
        Add(words, wordsWeight);
        var most = (1 + wordsWeight) / (K + 1);
        return [.. scores.Values.OrderByDescending(v => v.Score).Select(v => v.Passage.WithScore(v.Score / most))];
    }

    private static readonly HashSet<string> Plain = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "that", "this", "from", "what", "which", "how", "are", "was", "were", "has", "have", "its", "into", "about", "when",
        "where", "who", "why", "does", "did", "can", "not", "but", "you", "your", "they", "their", "there", "our", "all", "any", "will", "than", "then", "also",
    };

    /// <summary>The words of a question that mean something (lower case, each once, at most 24); none when it has none.</summary>
    public static string[] Words(string question) =>
        [.. System.Text.RegularExpressions.Regex.Matches(question.ToLowerInvariant(), @"[\p{L}\p{N}]+")
            .Select(m => m.Value).Where(w => w.Length >= 3 && !Plain.Contains(w)).Distinct(StringComparer.Ordinal).Take(24)];

    /// <summary>
    /// The documents that link to these, and those they link to (their own text's links), among the documents these readers may read:
    /// at most <paramref name="perSeed"/> of each seed's, the ones its text links most often first.
    /// </summary>
    public async Task<List<RelatedDocument>> RelatedAsync(IReadOnlyCollection<Guid> seeds, IReadOnlyCollection<string> readers, int perSeed, CancellationToken ct, string[]? scope = null)
    {
        if (seeds.Count == 0)
        {
            return [];
        }
        var sql = string.Concat(
            "SELECT r.\"Seed\", r.\"Id\", r.\"Title\", r.\"Url\", r.\"Source\", r.\"How\" FROM (SELECT x.\"Seed\", d.\"Id\", d.\"Title\", d.\"Url\", s.\"Name\" AS \"Source\", x.\"How\", ",
            "row_number() OVER (PARTITION BY x.\"Seed\" ORDER BY x.\"N\" DESC, d.\"Title\") AS rn FROM (",
            "SELECT l.\"SrcId\" AS \"Seed\", l.\"DstId\" AS \"Other\", l.\"N\", 'linked from this' AS \"How\" FROM knowledge_links l WHERE l.\"SrcId\" = ANY(@seeds) ",
            "UNION ALL SELECT l.\"DstId\", l.\"SrcId\", l.\"N\", 'links to this' FROM knowledge_links l WHERE l.\"DstId\" = ANY(@seeds)) x ",
            "JOIN knowledge_documents d ON d.\"Id\" = x.\"Other\" LEFT JOIN knowledge_sources s ON s.\"Id\" = d.\"SourceId\" ",
            "WHERE d.\"Readers\" && @readers AND d.\"Requires\" <@ @readers", InScope(scope), ") r WHERE r.rn <= @per ORDER BY r.\"Seed\", r.rn");
        List<NpgsqlParameter> args = [new("seeds", seeds.ToArray()), new("readers", readers.ToArray()), new("per", perSeed)];
        if (ScopeArg(scope) is { } sa)
        {
            args.Add(sa);
        }
        return await db.Database.SqlQueryRaw<RelatedDocument>(sql, [.. args]).ToListAsync(ct);
    }

    /// <summary>The passages nearest the question in these chat files.</summary>
    public Task<List<Passage>> SearchFilesAsync(float[] query, IReadOnlyCollection<Guid> attachments, int limit, CancellationToken ct) =>
        NearestAsync("d.\"AttachmentId\" = ANY(@filter)", new NpgsqlParameter("filter", attachments.ToArray()), query, limit, ct);

    private async Task<List<Passage>> NearestAsync(string filter, NpgsqlParameter filterValue, float[] query, int limit, CancellationToken ct, NpgsqlParameter? scope = null, TrustWindow? trusted = null)
    {
        // The vectors are of unit length: cosine is their dot product. Vectors of another size (another model's) are left out.
        var distance = await vectors.HasAsync(db, ct)
            ? "(c.\"Embedding\"::vector <=> @q::real[]::vector)"
            : "(1 - (SELECT sum(a * b) FROM unnest(c.\"Embedding\", @q) AS t(a, b)))";
        var sql = string.Concat(
            "SELECT c.\"DocumentId\", d.\"Title\", d.\"Url\", s.\"Name\" AS \"Source\", d.\"AttachmentId\", c.\"Line\", c.\"EndLine\", c.\"Heading\", d.\"Version\", d.\"SyncedAt\", c.\"Text\", ",
            "(1 - ", distance, ")::double precision AS \"Score\" ",
            "FROM knowledge_chunks c JOIN knowledge_documents d ON d.\"Id\" = c.\"DocumentId\" LEFT JOIN knowledge_sources s ON s.\"Id\" = d.\"SourceId\" ",
            "WHERE ", filter, " AND cardinality(c.\"Embedding\") = @dims ",
            "ORDER BY ", distance, " LIMIT @limit");
        List<NpgsqlParameter> args = [new("q", query), filterValue, new("dims", query.Length), new("limit", limit)];
        if (scope is not null)
        {
            args.Add(scope);
        }
        args.AddRange(TrustArgs(trusted));
        return await db.Database.SqlQueryRaw<Passage>(sql, [.. args]).ToListAsync(ct);
    }

    /// <summary>Only verified, recent documents not past their review day.</summary>
    private static string Trusted(TrustWindow? w) => w is null ? "" :
        " AND EXISTS (SELECT 1 FROM knowledge_trust t WHERE t.\"DocumentId\" = d.\"Id\" AND t.\"VerifiedAt\" >= @trustSince AND (t.\"ReviewBy\" IS NULL OR t.\"ReviewBy\" >= @trustToday))";

    private static NpgsqlParameter[] TrustArgs(TrustWindow? w) => w is null ? [] : [new("trustSince", w.Since), new("trustToday", w.Today)];

    private const string Readable = "d.\"Readers\" && @readers AND d.\"Requires\" <@ @readers";

    /// <summary>Only a scope's documents: their key, after their source's id, starts with one of the scope's "SOURCEID|PREFIX".</summary>
    private static string InScope(string[]? scope) =>
        scope is null ? "" : " AND d.\"SourceId\" IS NOT NULL AND EXISTS (SELECT 1 FROM unnest(@scope) AS k(v) WHERE starts_with(d.\"SourceId\"::text || '|' || d.\"Key\", k.v))";

    private static NpgsqlParameter? ScopeArg(string[]? scope) => scope is null ? null : new NpgsqlParameter("scope", scope);

    /// <summary>
    /// The passages that hold these words (all of them, any case), among the documents these readers may read: for the wiki,
    /// where people search without a model. A title that holds them counts most.
    /// </summary>
    public async Task<List<Passage>> KeywordAsync(string words, IReadOnlyCollection<string> readers, int limit, CancellationToken ct, string[]? scope = null)
    {
        var terms = words.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8)
            .Select(t => "%" + t.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%").ToArray();
        if (terms.Length == 0)
        {
            return [];
        }
        var sql = string.Concat(
            "SELECT c.\"DocumentId\", d.\"Title\", d.\"Url\", s.\"Name\" AS \"Source\", d.\"AttachmentId\", c.\"Line\", c.\"EndLine\", c.\"Heading\", d.\"Version\", d.\"SyncedAt\", c.\"Text\", ",
            "(CASE WHEN d.\"Title\" ILIKE ALL(@terms) THEN 1.0 ELSE 0.5 END)::double precision AS \"Score\" ",
            "FROM knowledge_chunks c JOIN knowledge_documents d ON d.\"Id\" = c.\"DocumentId\" LEFT JOIN knowledge_sources s ON s.\"Id\" = d.\"SourceId\" ",
            "WHERE ", Readable, InScope(scope), " AND d.\"SourceId\" IS NOT NULL AND (c.\"Text\" ILIKE ALL(@terms) OR d.\"Title\" ILIKE ALL(@terms)) ",
            "ORDER BY \"Score\" DESC, d.\"Title\", c.\"Ordinal\" LIMIT @limit");
        List<NpgsqlParameter> args = [new("readers", readers.ToArray()), new("terms", terms), new("limit", limit)];
        if (ScopeArg(scope) is { } sa)
        {
            args.Add(sa);
        }
        return await db.Database.SqlQueryRaw<Passage>(sql, [.. args]).ToListAsync(ct);
    }

    /// <summary>A source's documents these readers may read, by title (its words, when given), a page at a time.</summary>
    public async Task<List<WikiDocument>> DocumentsAsync(Guid? source, IReadOnlyCollection<string> readers, string? words, int skip, int take, CancellationToken ct,
        string[]? scope = null)
    {
        var sql = string.Concat(
            "SELECT d.\"Id\", d.\"Title\", d.\"Url\", d.\"SourceId\", s.\"Name\" AS \"Source\", d.\"SyncedAt\", ",
            "(SELECT count(*) FROM knowledge_chunks c WHERE c.\"DocumentId\" = d.\"Id\")::int AS \"Passages\" ",
            "FROM knowledge_documents d JOIN knowledge_sources s ON s.\"Id\" = d.\"SourceId\" ",
            "WHERE ", Readable, InScope(scope), source is null ? "" : " AND d.\"SourceId\" = @source", words is null ? "" : " AND d.\"Title\" ILIKE @words",
            " ORDER BY d.\"Title\" OFFSET @skip LIMIT @take");
        List<NpgsqlParameter> args = [new("readers", readers.ToArray()), new("skip", skip), new("take", take)];
        if (ScopeArg(scope) is { } sa)
        {
            args.Add(sa);
        }
        if (source is { } id)
        {
            args.Add(new("source", id));
        }
        if (words is not null)
        {
            args.Add(new("words", "%" + words.Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%"));
        }
        return await db.Database.SqlQueryRaw<WikiDocument>(sql, [.. args]).ToListAsync(ct);
    }

    /// <summary>How many documents of each source these readers may read.</summary>
    public async Task<Dictionary<Guid, int>> CountsAsync(IReadOnlyCollection<string> readers, CancellationToken ct, string[]? scope = null) =>
        (await db.Database.SqlQueryRaw<SourceCount>(string.Concat("SELECT d.\"SourceId\" AS \"Source\", count(*)::int AS \"Count\" FROM knowledge_documents d WHERE ",
            Readable, InScope(scope), " AND d.\"SourceId\" IS NOT NULL GROUP BY d.\"SourceId\""),
            [new NpgsqlParameter("readers", readers.ToArray()), .. scope is null ? Array.Empty<NpgsqlParameter>() : [new NpgsqlParameter("scope", scope)]]).ToListAsync(ct))
        .ToDictionary(c => c.Source, c => c.Count);

    /// <summary>A whole document's passages, in order, when these readers may read it; null when they may not (or it is not there).</summary>
    public async Task<(WikiDocument Document, List<KnowledgeChunk> Passages)?> ReadAsync(Guid id, IReadOnlyCollection<string> readers, CancellationToken ct,
        string[]? scope = null)
    {
        var doc = (await db.Database.SqlQueryRaw<WikiDocument>(string.Concat(
            "SELECT d.\"Id\", d.\"Title\", d.\"Url\", d.\"SourceId\", s.\"Name\" AS \"Source\", d.\"SyncedAt\", 0 AS \"Passages\" ",
            "FROM knowledge_documents d JOIN knowledge_sources s ON s.\"Id\" = d.\"SourceId\" WHERE d.\"Id\" = @id AND ", Readable, InScope(scope)),
            [new NpgsqlParameter("id", id), new NpgsqlParameter("readers", readers.ToArray()), .. scope is null ? Array.Empty<NpgsqlParameter>() : [new NpgsqlParameter("scope", scope)]])
            .ToListAsync(ct)).FirstOrDefault();
        if (doc is null)
        {
            return null;
        }
        var passages = await db.KnowledgeChunks.AsNoTracking().Where(c => c.DocumentId == id).OrderBy(c => c.Ordinal).ToListAsync(ct);
        return (doc, passages);
    }

    private static string? Cut(string? text, int max) => text is null || text.Length <= max ? text : text[..max];
}

/// <summary>A document as the wiki lists it.</summary>
public sealed class WikiDocument
{
    public Guid Id { get; init; }
    public required string Title { get; init; }
    public string? Url { get; init; }
    public Guid? SourceId { get; init; }
    public string? Source { get; init; }
    public DateTimeOffset SyncedAt { get; init; }
    public int Passages { get; init; }
}

internal sealed class SourceCount
{
    public Guid Source { get; init; }
    public int Count { get; init; }
}
