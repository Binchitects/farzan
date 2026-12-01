// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;
using CoreIntel.Util;
using Microsoft.Data.Sqlite;

namespace CoreIntel.Store;

/// <summary>
/// Search by words for a question in plain language: its words (stop words left out, a name split into its parts as well as
/// kept whole) matched by any of them, ranked by BM25 over the files' paths and contents, the path counting more. Unlike
/// search_code, which takes an FTS5 query and wants every term, it answers a sentence.
/// </summary>
public static partial class Lexical
{
    public sealed record Hit(long RepoId, string Repo, string Path, double Score);

    static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "can", "do", "does", "for", "from", "has", "have", "how", "i", "if", "in", "into", "is",
        "it", "its", "of", "on", "or", "so", "that", "the", "their", "them", "then", "there", "these", "this", "to", "was", "we", "what",
        "when", "where", "which", "who", "why", "will", "with", "you", "your", "our", "us", "all", "any", "each", "every", "not", "no",
        "one", "own", "same", "than", "too", "very", "also", "about", "after", "before", "between", "through", "while", "would", "should",
        "could", "may", "might", "must", "get", "gets", "got", "make", "makes", "made", "use", "uses", "used", "using", "work", "works",
        "happen", "happens", "way", "ways", "thing", "things", "code", "file", "files",
    };

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9_]*")]
    private static partial Regex Word();

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|_+")]
    private static partial Regex Parts();

    /// <summary>The words searched for a question: each kept as written (lowercase) and, for a name, its parts too.</summary>
    public static List<string> Terms(string question)
    {
        var terms = new List<string>();
        foreach (Match m in Word().Matches(question))
        {
            var w = m.Value;
            var lower = w.ToLowerInvariant();
            if (lower.Length >= 2 && !Stop.Contains(lower)) terms.Add(lower);
            foreach (var part in Parts().Split(w))
            {
                var p = part.ToLowerInvariant();
                if (p.Length >= 3 && p != lower && !Stop.Contains(p)) terms.Add(p);
            }
        }
        return [.. terms.Distinct(StringComparer.Ordinal).Take(24)];
    }

    /// <summary>The files of these repository rows that hold any of the question's words, best first.</summary>
    /// <param name="table">files_fts (the files as written) or files_words (their names split into words as well).</param>
    public static List<Hit> Search(SqliteConnection conn, IReadOnlyList<long> repos, string question, int limit, string table = "files_fts")
    {
        var terms = Terms(question);
        if (terms.Count == 0 || repos.Count == 0) return [];
        // Each word quoted (an FTS5 string), a prefix match for longer ones (decode matches decoder, decoding).
        var match = string.Join(" OR ", terms.Select(t => t.Length >= 5 ? $"\"{t}\"*" : $"\"{t}\""));
        var list = "[" + string.Join(",", repos) + "]";
        // bm25(files_fts, path, content): lower is better; the path's words weigh more than the body's.
        return [.. Sql.Query(conn,
                $"SELECT f.repo_id, r.path_with_namespace, f.path, bm25({table}, 4.0, 1.0) AS score" +
                $"  FROM {table} JOIN files f ON f.id = {table}.rowid JOIN repos r ON r.id = f.repo_id" +
                $"  WHERE {table} MATCH ? AND f.repo_id IN (SELECT value FROM json_each(?))" +
                "  ORDER BY score LIMIT ?", match, list, (long)limit)
            .Select(r => new Hit(r.Long("repo_id"), r.Str("path_with_namespace"), r.Str("path"), -r.Double("score")))];
    }
}
