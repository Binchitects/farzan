// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using CoreIntel.Indexing;
using CoreIntel.Packs;
using CoreIntel.Util;
using Microsoft.Data.Sqlite;

namespace CoreIntel.Store;

/// <summary>
/// The retrieval measurement (<c>core-intel retrieval-eval</c>): each question asked of each way of searching, over every
/// repository row of the index, and the files each returns in order, for evals/run_retrieval.py to grade against the files that
/// answer it. A way is measured as it answers people (the same code as the tools), never a copy of it.
/// </summary>
public static class RetrievalEval
{
    /// <summary>The ways of searching measured, by name.</summary>
    public static readonly string[] Methods = ["semantic", "search_code", "bm25", "cards", "chunks", "passages", "hybrid"];

    /// <param name="questions">[{"id", "question"}]: what to ask.</param>
    public static JsonObject Run(SqliteConnection conn, JsonArray questions, IReadOnlyList<string> methods, int k)
    {
        PackFormat.LoadVecExtension(conn);
        var all = Sql.Query(conn, "SELECT id FROM repos").Select(r => r.Long("id")).ToList();
        var defaults = Sql.Query(conn, "SELECT id FROM repos WHERE branch = default_branch").Select(r => r.Long("id")).ToList();
        var rows = new JsonArray();
        foreach (var q in questions.OfType<JsonObject>())
        {
            var text = q["question"]?.GetValue<string>() ?? "";
            var answers = new JsonObject();
            foreach (var method in methods)
            {
                var started = DateTimeOffset.UtcNow;
                List<string> files;
                string? error = null;
                try { files = Ask(conn, method, text, defaults.Count > 0 ? defaults : all, k); }
                catch (Exception exc) when (exc is QueryError or SqliteException or EmbeddingUnavailable)
                {
                    files = [];
                    error = exc.Message;
                }
                answers[method] = new JsonObject
                {
                    ["files"] = new JsonArray([.. files.Select(f => (JsonNode)f)]),
                    ["ms"] = Math.Round((DateTimeOffset.UtcNow - started).TotalMilliseconds, 1),
                    ["error"] = error,
                };
            }
            rows.Add(new JsonObject { ["id"] = q["id"]?.DeepClone(), ["answers"] = answers });
        }
        return new JsonObject { ["methods"] = new JsonArray([.. methods.Select(m => (JsonNode)m)]), ["k"] = k, ["rows"] = rows };
    }

    static List<string> Ask(SqliteConnection conn, string method, string text, IReadOnlyList<long> repos, int k) => method switch
    {
        // semantic_search as it is: one vector per public symbol (its kind, name, doc, scope, signature, path).
        "semantic" => Distinct(Queries.SemanticSearch(repos, conn, Embed.EmbedBatch([text])[0], k * 4)
            .Select(r => $"{r["repo"] ?? r["path_with_namespace"]}:{r["path"]}"), k),
        // search_code as it is: the question as an FTS5 query (every word must be in the file).
        "search_code" => Distinct(Queries.SearchCode(repos, conn, text, k * 4).Select(r => $"{r.Str("path_with_namespace")}:{r.Str("path")}"), k),
        // BM25 over the files with the question's words, any of them (its stop words left out).
        "bm25" => Distinct(Lexical.Search(conn, repos, text, k * 4).Select(r => $"{r.Repo}:{r.Path}"), k),
        // What each file says, by meaning: its card, its chunks, or both (each file at its best passage).
        "cards" => Distinct(Passages.Search(conn, repos, Embed.EmbedBatch([text])[0], k * 4, Passages.Card).Select(h => $"{h.Repo}:{h.Path}"), k),
        "chunks" => Distinct(Passages.Search(conn, repos, Embed.EmbedBatch([text])[0], k * 6, Passages.Chunk).Select(h => $"{h.Repo}:{h.Path}"), k),
        "passages" => Distinct(Passages.Search(conn, repos, Embed.EmbedBatch([text])[0], k * 6).Select(h => $"{h.Repo}:{h.Path}"), k),
        // Every way at once, fused by their ranks (reciprocal rank fusion).
        "hybrid" => Fuse(k, Ask(conn, "semantic", text, repos, k * 2), Ask(conn, "bm25", text, repos, k * 2), Ask(conn, "passages", text, repos, k * 2)),
        _ => throw new QueryError($"no way of searching named {method}: {string.Join(", ", Methods)}"),
    };

    /// <summary>Reciprocal rank fusion: each list's file counts 1 / (60 + its rank), summed over the lists.</summary>
    public static List<string> Fuse(int k, params List<string>[] lists)
    {
        var score = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var list in lists)
            for (var i = 0; i < list.Count; i++) score[list[i]] = score.GetValueOrDefault(list[i]) + 1.0 / (60 + i + 1);
        return [.. score.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key).Take(k)];
    }

    static List<string> Distinct(IEnumerable<string> files, int k) => [.. files.Distinct(StringComparer.Ordinal).Take(k)];
}
