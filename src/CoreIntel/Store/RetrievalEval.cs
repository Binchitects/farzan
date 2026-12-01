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
    public static readonly string[] Methods = ["symbols", "search_code", "words", "semantic_search"];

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
        // semantic_search before 8.4: one vector per public symbol (its kind, name, doc, scope, signature, path).
        "symbols" => Distinct(Queries.SemanticSearch(repos, conn, Embed.EmbedBatch([text])[0], k * 4)
            .Select(r => $"{r["path_with_namespace"]}:{r["path"]}"), k),
        // search_code: the question as an FTS5 query (every word must be in the file).
        "search_code" => Distinct(Queries.SearchCode(repos, conn, text, k * 4).Select(r => $"{r.Str("path_with_namespace")}:{r.Str("path")}"), k),
        // The words alone: BM25 over the files, any of the question's words (Lexical).
        "words" => Distinct(Lexical.Search(conn, repos, text, k * 4).Select(r => $"{r.Repo}:{r.Path}"), k),
        // semantic_search from 8.4: the words and the symbols, fused (FileSearch).
        "semantic_search" => Distinct(FileSearch.Search(repos, conn, text, k).Select(f => $"{f.Repo}:{f.Path}"), k),
        _ => throw new QueryError($"no way of searching named {method}: {string.Join(", ", Methods)}"),
    };

    static List<string> Distinct(IEnumerable<string> files, int k) => [.. files.Distinct(StringComparer.Ordinal).Take(k)];
}
