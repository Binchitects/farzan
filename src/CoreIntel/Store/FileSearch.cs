// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using CoreIntel.Indexing;
using CoreIntel.Util;
using Microsoft.Data.Sqlite;

namespace CoreIntel.Store;

/// <summary>
/// semantic_search: the files that answer a question about a whole scope. What the question's words find in the files
/// (BM25 over their paths and contents, any of the words: <see cref="Lexical"/>) and what its meaning finds among the symbols
/// (their kind, name, doc, scope, signature and path), fused by rank, the words weighed three times the symbols. Each file
/// comes with the lines that answered and, where a symbol did, that symbol.
/// </summary>
/// <remarks>
/// Measured on 148 questions from three repositories' docs and commits (docs/measurements/retrieval.md): nDCG@10 on the
/// test split 0.536 against 0.377 for the symbols alone (semantic_search before 8.4) and 0.513 for the words alone. Passage
/// vectors, a reranker (bge-reranker-v2-m3), the symbol graph's neighbours, the first files' folders and a map of folders
/// were each measured beside it and left out: none helped, and the reranker made it worse.
/// </remarks>
public static class FileSearch
{
    /// <summary>How many candidates each pass gives.</summary>
    public const int PerPass = 40;

    /// <summary>The weights of the two passes in the fusion: the words', the symbols'.</summary>
    public const double Words = 3, Symbols = 1;

    /// <summary>A file found: its repository row and path, the lines that answered, its symbol when one did, its score (the best 1), and what found it.</summary>
    public sealed record Found(long RepoId, string Repo, string Path, int Line, int EndLine, JsonObject? Symbol, double Score, string How);

    public static List<Found> Search(IReadOnlyList<long> repos, SqliteConnection conn, string question, int limit)
    {
        if (repos.Count == 0 || question.Trim().Length == 0) return [];
        var lexical = Lexical.Search(conn, repos, question, PerPass);
        List<JsonObject> symbols;
        try { symbols = Queries.SemanticSearch(repos, conn, Embed.EmbedBatch([question])[0], PerPass * 2); }
        catch (EmbeddingUnavailable) { symbols = []; }
        var fused = new Dictionary<(long, string), (double Score, string Repo, List<string> How)>();
        void Add(long repo, string name, string path, int rank, double weight, string pass)
        {
            var key = (repo, path);
            var had = fused.TryGetValue(key, out var h) ? h : (0, name, []);
            if (!had.How.Contains(pass)) had.How.Add(pass);
            fused[key] = (had.Score + weight / (60 + rank + 1), had.Repo, had.How);
        }
        var firstSymbol = new Dictionary<(long, string), JsonObject>();
        var seen = new HashSet<(long, string)>();
        foreach (var h in lexical)
            if (seen.Add((h.RepoId, h.Path))) Add(h.RepoId, h.Repo, h.Path, seen.Count - 1, Words, "words");
        seen.Clear();
        foreach (var s in symbols)
        {
            var key = (s["repo_id"]!.GetValue<long>(), s["path"]!.GetValue<string>());
            firstSymbol.TryAdd(key, s);
            if (seen.Add(key) && seen.Count <= PerPass) Add(key.Item1, s["path_with_namespace"]!.GetValue<string>(), key.Item2, seen.Count - 1, Symbols, "symbols");
        }
        var best = fused.Count == 0 ? 1 : fused.Values.Max(v => v.Score);
        return [.. fused.OrderByDescending(p => p.Value.Score).ThenBy(p => p.Key.Item2, StringComparer.Ordinal).Take(limit).Select(p =>
        {
            var symbol = firstSymbol.GetValueOrDefault(p.Key);
            var line = (int)(symbol?["line"]?.GetValue<long>() ?? FirstLine(conn, p.Key.Item1, p.Key.Item2, question));
            var end = (int)(symbol?["end_line"]?.GetValue<long?>() ?? line + 15);
            return new Found(p.Key.Item1, p.Value.Repo, p.Key.Item2, line, end, symbol, Math.Round(p.Value.Score / best, 4), string.Join("+", p.Value.How));
        })];
    }

    /// <summary>The first line of a file that holds one of the question's words (1 when none does).</summary>
    static long FirstLine(SqliteConnection conn, long repo, string path, string question)
    {
        var content = Sql.One(conn, "SELECT content FROM files WHERE repo_id = ? AND path = ?", repo, path)?.Str("content") ?? "";
        var terms = Lexical.Terms(question);
        var lines = content.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var lower = lines[i].ToLowerInvariant();
            if (terms.Any(t => lower.Contains(t, StringComparison.Ordinal))) return i + 1;
        }
        return 1;
    }
}
