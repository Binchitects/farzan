// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using CoreIntel.Packs;
using CoreIntel.Store;
using CoreIntel.Util;
using Microsoft.Data.Sqlite;

namespace CoreIntel.Indexing;

/// <summary>
/// What each file says, as vectors for questions about a whole scope (030_passages.sql): a card for the file (its path, its
/// symbols' names and the first sentence of their doc comments) and chunks of it, cut where its symbols begin (a document's
/// headings), so no chunk starts mid-symbol. Built after the symbols' vectors, only for files whose blob changed; searched
/// as the symbols are (a coarse pass over bits, the int8 vectors rescored), only within the rows a person may read.
/// </summary>
public static class Passages
{
    public const string TextVersion = "1";
    public const string Card = "card", Chunk = "chunk";
    public const int Flush = 128;
    const int MostBytes = 256 * 1024;
    const int MostLines = 80, WindowLines = 60, LeastLines = 8, MostChars = 1800, CardChars = 1500;

    static string CreateBin => $"CREATE VIRTUAL TABLE IF NOT EXISTS vec_passages_bin USING vec0(passage_id INTEGER PRIMARY KEY, embedding bit[{Embed.Dim}])";
    static string CreateI8 => $"CREATE VIRTUAL TABLE IF NOT EXISTS vec_passages_i8 USING vec0(passage_id INTEGER PRIMARY KEY, embedding int8[{Embed.Dim}])";

    public static void EnsureVecTables(SqliteConnection conn)
    {
        PackFormat.LoadVecExtension(conn);
        Sql.Exec(conn, CreateBin);
        Sql.Exec(conn, CreateI8);
    }

    /// <summary>A passage to embed: its kind, its lines, its text.</summary>
    public sealed record Piece(string Kind, int Start, int End, string Text);

    /// <summary>A file's passages: its card, then its chunks.</summary>
    public static List<Piece> Cut(string repo, string path, string content, IReadOnlyList<(string Name, string Kind, int Line, string? Doc)> symbols)
    {
        var lines = content.Split('\n');
        var pieces = new List<Piece>();
        var card = new StringBuilder();
        card.Append(path).Append(" -- ").Append(path.Replace('/', ' ').Replace('_', ' ').Replace('.', ' ')).Append('\n').Append(repo).Append('\n');
        foreach (var s in symbols.Take(60))
        {
            card.Append(s.Kind).Append(' ').Append(s.Name);
            if (s.Doc is { Length: > 0 } doc) card.Append(": ").Append(FirstSentence(doc));
            card.Append('\n');
            if (card.Length > CardChars) break;
        }
        if (symbols.Count == 0) card.Append(string.Join('\n', lines.Take(20)));
        pieces.Add(new Piece(Card, 1, lines.Length, Cap(card.ToString(), CardChars)));

        var starts = new SortedSet<int> { 1 };
        foreach (var s in symbols) if (s.Line >= 1 && s.Line <= lines.Length) starts.Add(s.Line);
        if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            for (var i = 0; i < lines.Length; i++) if (lines[i].StartsWith('#')) starts.Add(i + 1);
        var bounds = starts.ToList();
        bounds.Add(lines.Length + 1);
        var spans = new List<(int Start, int End)>();
        for (var i = 0; i < bounds.Count - 1; i++)
        {
            var (a, b) = (bounds[i], bounds[i + 1] - 1);
            if (b < a) continue;
            // A short span joins the one before it; a long one is cut into windows.
            if (spans.Count > 0 && b - a + 1 < LeastLines && spans[^1].End - spans[^1].Start + 1 + (b - a + 1) <= MostLines)
                spans[^1] = (spans[^1].Start, b);
            else
                for (var s = a; s <= b; s += WindowLines) spans.Add((s, Math.Min(b, s + (b - s + 1 > MostLines ? WindowLines : MostLines) - 1)));
        }
        foreach (var (start, end) in spans)
        {
            var body = string.Join('\n', lines[(start - 1)..end]);
            if (body.Trim().Length < 20) continue;
            pieces.Add(new Piece(Chunk, start, end, Cap($"{path}\n{body}", MostChars)));
        }
        return pieces;
    }

    static string FirstSentence(string doc)
    {
        var text = doc.Replace('\n', ' ').Trim();
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end > 0 && end < 200 ? text[..(end + 1)] : PyStr.Prefix(text, 200);
    }

    static string Cap(string text, int chars) => text.Length <= chars ? text : text[..chars];

    /// <summary>The passages of the files whose blob changed since theirs were made (or that have none), embedded; returns how many.</summary>
    public static int Build(SqliteConnection conn, Func<IReadOnlyList<string>, List<double[]>>? embedFn = null, IReadOnlyList<long>? repoIds = null,
        Action<int, int>? progress = null)
    {
        embedFn ??= texts => Embed.EmbedBatch(texts);
        EnsureVecTables(conn);
        var version = TextVersion;
        var where = repoIds is null ? "" : repoIds.Count == 0 ? " AND 0" : $" AND f.repo_id IN ({Sql.Marks(repoIds.Count)})";
        var args = new List<object?> { version, Embed.Model, (long)Embed.Dim, (long)MostBytes };
        if (repoIds is not null) args.AddRange(repoIds.Cast<object?>());
        var stale = Sql.QueryList(conn,
            "SELECT f.id, f.repo_id, f.path, f.blob_sha, r.path_with_namespace FROM files f JOIN repos r ON r.id = f.repo_id" +
            " WHERE f.is_vendored = 0 AND NOT EXISTS (SELECT 1 FROM passages p WHERE p.file_id = f.id AND p.text_sha = f.blob_sha AND p.text_version = ?" +
            "   AND p.model = ? AND p.dim = ?) AND f.size <= ?" + where, [.. args]);
        var done = 0;
        var queue = new List<(long FileId, long RepoId, string Sha, Piece Piece)>();
        void FlushQueue()
        {
            if (queue.Count == 0) return;
            var vectors = embedFn([.. queue.Select(q => q.Piece.Text)]);
            if (vectors.Count != queue.Count) throw new InvalidOperationException($"embedder returned {vectors.Count} vectors for {queue.Count} inputs");
            using var tx = conn.BeginTransaction();
            for (var i = 0; i < queue.Count; i++)
            {
                var (fileId, repoId, sha, piece) = queue[i];
                Sql.Exec(conn, "INSERT INTO passages (file_id, repo_id, kind, start_line, end_line, text_sha, model, dim, text_version) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
                    fileId, repoId, piece.Kind, (long)piece.Start, (long)piece.End, sha, Embed.Model, (long)Embed.Dim, version);
                var id = Convert.ToInt64(Sql.Scalar(conn, "SELECT last_insert_rowid()"));
                Sql.Exec(conn, "INSERT INTO vec_passages_bin (passage_id, embedding) VALUES (?, vec_bit(?))", id, Quantize.ToBits(vectors[i]));
                Sql.Exec(conn, "INSERT INTO vec_passages_i8 (passage_id, embedding) VALUES (?, vec_int8(?))", id, Quantize.ToInt8(vectors[i]));
            }
            tx.Commit();
            queue.Clear();
        }
        foreach (var f in stale)
        {
            var fileId = f.Long("id");
            Forget(conn, fileId);
            var content = Sql.One(conn, "SELECT content FROM files WHERE id = ?", fileId)?.Str("content") ?? "";
            var symbols = Sql.Query(conn, "SELECT name, kind, line, doc FROM symbols WHERE file_id = ? ORDER BY line", fileId)
                .Select(s => (s.Str("name"), s.Str("kind"), (int)s.Long("line"), s.StrOrNull("doc"))).ToList();
            foreach (var piece in Cut(f.Str("path_with_namespace"), f.Str("path"), content, symbols))
            {
                queue.Add((fileId, f.Long("repo_id"), f.Str("blob_sha"), piece));
                if (queue.Count >= Flush) FlushQueue();
            }
            done++;
            if (done % 200 == 0) progress?.Invoke(done, stale.Count);
        }
        FlushQueue();
        PruneOrphans(conn);
        progress?.Invoke(done, stale.Count);
        return done;
    }

    /// <summary>A file's passages and their vectors gone (before it is cut again).</summary>
    static void Forget(SqliteConnection conn, long fileId)
    {
        foreach (var id in Sql.Query(conn, "SELECT id FROM passages WHERE file_id = ?", fileId).Select(r => r.Long("id")).ToList())
        {
            Sql.Exec(conn, "DELETE FROM vec_passages_bin WHERE passage_id = ?", id);
            Sql.Exec(conn, "DELETE FROM vec_passages_i8 WHERE passage_id = ?", id);
        }
        Sql.Exec(conn, "DELETE FROM passages WHERE file_id = ?", fileId);
    }

    /// <summary>Vectors whose passage is gone (a file deleted: vec0 tables have no cascade).</summary>
    public static int PruneOrphans(SqliteConnection conn)
    {
        var live = Sql.Query(conn, "SELECT id FROM passages").Select(r => r.Long("id")).ToHashSet();
        var dropped = 0;
        foreach (var table in new[] { "vec_passages_bin", "vec_passages_i8" })
        {
            List<long> present;
            try { present = Sql.Query(conn, $"SELECT passage_id FROM {table}").Select(r => Convert.ToInt64(r[0])).ToList(); }
            catch (SqliteException) { continue; }
            foreach (var id in present.Where(id => !live.Contains(id)))
            {
                Sql.Exec(conn, $"DELETE FROM {table} WHERE passage_id = ?", id);
                dropped++;
            }
        }
        return dropped;
    }

    /// <summary>A passage found: its file, lines and score.</summary>
    public sealed record Hit(long PassageId, long RepoId, string Repo, long FileId, string Path, string Kind, int Start, int End, double Score);

    /// <summary>The passages nearest the question, of these rows only (a coarse pass over bits, the int8 vectors rescored).</summary>
    public static List<Hit> Search(SqliteConnection conn, IReadOnlyList<long> repos, IReadOnlyList<double> query, int limit, string? kind = null)
    {
        if (repos.Count == 0) return [];
        PackFormat.LoadVecExtension(conn);
        if (Sql.Scalar(conn, "SELECT 1 FROM sqlite_master WHERE name = 'vec_passages_i8'") is null) return [];
        var list = "[" + string.Join(",", repos) + "]";
        var kindSql = kind is null ? "" : " AND p.kind = ?";
        object?[] Args(params object?[] a) => kind is null ? a : [.. a, kind];
        var readable = Convert.ToInt64(Sql.Scalar(conn, $"SELECT COUNT(*) FROM passages p WHERE p.repo_id IN (SELECT value FROM json_each(?)){kindSql}", Args(list)));
        if (readable == 0) return [];
        var candidates = new List<(long, byte[])>();
        if (readable <= Queries.SemanticExact)
        {
            foreach (var row in Sql.Query(conn, "SELECT v.passage_id, v.embedding FROM passages p CROSS JOIN vec_passages_i8 v ON v.passage_id = p.id" +
                         $" WHERE p.repo_id IN (SELECT value FROM json_each(?)){kindSql}", Args(list)))
                candidates.Add((row.Long("passage_id"), row.Bytes("embedding") ?? []));
        }
        else
        {
            for (long k = Math.Max(Queries.SemanticCoarse, limit * 8); ; k *= 4)
            {
                var near = "[" + string.Join(",", Sql.Query(conn, "SELECT passage_id FROM vec_passages_bin WHERE embedding MATCH vec_bit(?) AND k = ?",
                    Quantize.ToBits(query), k).Select(r => Convert.ToInt64(r[0]))) + "]";
                candidates.Clear();
                foreach (var row in Sql.Query(conn, "SELECT v.passage_id, v.embedding FROM passages p CROSS JOIN vec_passages_i8 v ON v.passage_id = p.id" +
                             $" WHERE p.id IN (SELECT value FROM json_each(?)) AND p.repo_id IN (SELECT value FROM json_each(?)){kindSql}", Args(near, list)))
                    candidates.Add((row.Long("passage_id"), row.Bytes("embedding") ?? []));
                if (candidates.Count >= limit || k >= Queries.SemanticCoarse * 16L) break;
            }
        }
        var ranked = Quantize.Rescore(query, candidates).Take(limit).ToList();
        if (ranked.Count == 0) return [];
        var scores = ranked.ToDictionary(r => r.Id, r => r.Score);
        var rows = Sql.Query(conn, "SELECT p.id, p.repo_id, r.path_with_namespace, p.file_id, f.path, p.kind, p.start_line, p.end_line" +
            " FROM passages p JOIN files f ON f.id = p.file_id JOIN repos r ON r.id = p.repo_id WHERE p.id IN (SELECT value FROM json_each(?))",
            "[" + string.Join(",", scores.Keys) + "]");
        return [.. rows.Select(r => new Hit(r.Long("id"), r.Long("repo_id"), r.Str("path_with_namespace"), r.Long("file_id"), r.Str("path"), r.Str("kind"),
            (int)r.Long("start_line"), (int)r.Long("end_line"), scores[r.Long("id")])).OrderByDescending(h => h.Score)];
    }
}
