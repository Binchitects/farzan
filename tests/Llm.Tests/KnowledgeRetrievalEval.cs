// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Knowledge;
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Llm.Tests;

/// <summary>
/// Not a test that gates anything: the company-knowledge retrieval eval (docs/measurements/knowledge-retrieval.md). It indexes a
/// folder of Markdown with the real chunker, the real embedder and the real store, asks each question of evals/knowledge-questions.json
/// of each way of searching, and scores where the section the question was cut from comes. It runs only when
/// KNOWLEDGE_EVAL_EMBED_URL (an embeddings server) and KNOWLEDGE_EVAL_POSTGRES (a server with pgvector) are set; run by
/// evals/run_knowledge_retrieval.sh.
/// </summary>
public sealed class KnowledgeRetrievalEval
{
    private static readonly ModelSource Eval = new(SourceKind.EmbeddingBuild, name: "Company knowledge");

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    private sealed class Http(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class Opts(KnowledgeOptions o) : IOptionsMonitor<KnowledgeOptions>
    {
        public KnowledgeOptions CurrentValue => o;
        public KnowledgeOptions Get(string? name) => o;
        public IDisposable? OnChange(Action<KnowledgeOptions, string?> listener) => null;
    }

    private sealed record Question(string Id, string Kind, string Split, string Text, string File, int Line, int EndLine);

    [Fact]
    public async Task Measure()
    {
        if (Env("KNOWLEDGE_EVAL_EMBED_URL") is not { } embedUrl || Env("KNOWLEDGE_EVAL_POSTGRES") is not { } server)
        {
            return;
        }
        var repo = AppFixture.DashboardsPath;
        while (!File.Exists(Path.Combine(repo, "LlmService.slnx")))
        {
            repo = Path.GetDirectoryName(repo)!;
        }
        var corpus = Env("KNOWLEDGE_EVAL_CORPUS") ?? Path.Combine(repo, "docs");
        var questions = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Env("KNOWLEDGE_EVAL_QUESTIONS") ?? Path.Combine(repo, "evals", "knowledge-questions.json")))
            .EnumerateArray().Select(q => new Question(q.GetProperty("id").GetString()!, q.GetProperty("kind").GetString()!, q.GetProperty("split").GetString()!,
                q.GetProperty("question").GetString()!, q.GetProperty("file").GetString()!, q.GetProperty("line").GetInt32(), q.GetProperty("endLine").GetInt32())).ToList();
        if (int.TryParse(Env("KNOWLEDGE_EVAL_EVERY"), out var every) && every > 1)
        {
            questions = [.. questions.Where((_, i) => i % every == 0)];
        }
        var ways = (Env("KNOWLEDGE_EVAL_WAYS") ?? "vector").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var options = new KnowledgeOptions { EmbedUrl = embedUrl, EmbedModel = Env("KNOWLEDGE_EVAL_EMBED_MODEL") ?? "nomic-embed-text" };
        var opts = new Opts(options);
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var embedder = new Embedder(new Http(client), opts, null!, new KeptLines(), TimeProvider.System);
        if (Env("KNOWLEDGE_EVAL_RERANK_URL") is { } rerankUrl)
        {
            options.RerankUrl = rerankUrl;
        }
        var reranker = new Reranker(new Http(client), opts, NullLogger<Reranker>.Instance, new KeptLines(), TimeProvider.System);

        var database = "knowledge_eval_" + Guid.NewGuid().ToString("N")[..8];
        var builder = new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = "postgres", Pooling = false };
        await using (var admin = new Npgsql.NpgsqlConnection(builder.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new Npgsql.NpgsqlCommand($"create database \"{database}\"", admin);
            await create.ExecuteNonQueryAsync();
        }
        var cs = new Npgsql.NpgsqlConnectionStringBuilder(server) { Database = database, Pooling = false }.ConnectionString;
        try
        {
            var dbBuilder = new DbContextOptionsBuilder<AppDbContext>();
            dbBuilder.UseNpgsql(cs);
            dbBuilder.UseOpenIddict<Guid>();
            var dbOptions = dbBuilder.Options;
            await using var db = new AppDbContext(dbOptions);
            await db.Database.MigrateAsync();
            var store = new KnowledgeStore(db, new VectorSupport(opts, NullLogger<VectorSupport>.Instance));

            // The corpus, as a source's documents: each file in passages with their vectors.
            var ids = new Dictionary<Guid, string>();
            var started = System.Diagnostics.Stopwatch.StartNew();
            var chunks = 0;
            foreach (var file in Directory.EnumerateFiles(corpus, "*.md", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var rel = Path.GetRelativePath(corpus, file).Replace('\\', '/');
                if (rel.StartsWith("measurements/", StringComparison.Ordinal) || rel == "plan.md")
                {
                    continue;
                }
                var text = await File.ReadAllTextAsync(file);
                var title = text.Split('\n').FirstOrDefault(l => l.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim() ?? rel;
                var split = Chunker.Split(text);
                var vectors = split.Count == 0 ? [] : await embedder.DocumentsAsync([.. split.Select(c => Chunker.ForEmbedding(title, c))], null, Eval, default);
                var doc = new KnowledgeDocument { Key = rel, Title = title, Model = embedder.Model, Readers = [Readers.Everyone], Version = "v1" };
                await store.SaveAsync(doc, split, vectors, default);
                ids[doc.Id] = rel;
                chunks += split.Count;
            }
            Console.WriteLine($"eval: {ids.Count} documents, {chunks} passages embedded in {started.Elapsed.TotalSeconds:F0} s");

            var result = new JsonObject { ["documents"] = ids.Count, ["passages"] = chunks, ["questions"] = questions.Count, ["ways"] = new JsonObject() };
            foreach (var way in ways)
            {
                var rows = new List<(Question Q, int Doc, int Section, double Ms)>();
                foreach (var q in questions)
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var found = await SearchAsync(way, store, embedder, reranker, q.Text);
                    var best = KnowledgeSearch.Best(found, 12);
                    var ms = watch.Elapsed.TotalMilliseconds;
                    var doc = best.FindIndex(p => ids.TryGetValue(p.DocumentId, out var f) && f == q.File);
                    var section = best.FindIndex(p => ids.TryGetValue(p.DocumentId, out var f) && f == q.File && p.Line <= q.EndLine && p.EndLine >= q.Line);
                    rows.Add((q, doc, section, ms));
                }
                result["ways"]![way] = Summary(rows);
            }
            var json = result.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine(json);
            if (Env("KNOWLEDGE_EVAL_OUT") is { } outFile)
            {
                await File.WriteAllTextAsync(outFile, json + "\n");
            }
        }
        finally
        {
            await using var admin = new Npgsql.NpgsqlConnection(builder.ConnectionString);
            await admin.OpenAsync();
            await using var drop = new Npgsql.NpgsqlCommand($"drop database if exists \"{database}\" with (force)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static async Task<List<Passage>> SearchAsync(string way, KnowledgeStore store, Embedder embedder, Reranker reranker, string question)
    {
        if (way.EndsWith("+rerank", StringComparison.Ordinal))
        {
            // The first way's passages, read again by the reranker: hybrid+rerank, vector+rerank.
            return await reranker.RankAsync(question, await SearchAsync(way[..^7], store, embedder, reranker, question), null, Eval, default);
        }
        List<string> readers = [Readers.Everyone];
        switch (way)
        {
            case "vector":
                return await store.SearchAsync(await embedder.QueryAsync(question, null, Eval, default), readers, 24, default);
            case "words":
                return await store.SearchWordsAsync(question, readers, 24, default);
            case var w when w.StartsWith("hybrid", StringComparison.Ordinal):
                // hybrid or hybrid:2 (the words' weight)
                return await store.SearchHybridAsync(await embedder.QueryAsync(question, null, Eval, default), question, readers, 24, default,
                    wordsWeight: w.Contains(':', StringComparison.Ordinal) ? double.Parse(w[(w.IndexOf(':', StringComparison.Ordinal) + 1)..], System.Globalization.CultureInfo.InvariantCulture) : 1);
            default:
                throw new ArgumentException("no way called " + way);
        }
    }

    /// <summary>Per split and kind: how often the question's section (and its document) is among the first 3, 6 and 12 passages, and where it first comes.</summary>
    private static JsonObject Summary(List<(Question Q, int Doc, int Section, double Ms)> rows)
    {
        static double Hit(IEnumerable<int> ranks, int k) => ranks.Count() is var n and > 0 ? ranks.Count(r => r >= 0 && r < k) / (double)n : 0;
        static double Mrr(IEnumerable<int> ranks) => ranks.Count() is var n and > 0 ? ranks.Sum(r => r >= 0 ? 1.0 / (r + 1) : 0) / n : 0;
        static JsonObject Of(List<(Question Q, int Doc, int Section, double Ms)> r)
        {
            var section = r.Select(x => x.Section).ToList();
            var doc = r.Select(x => x.Doc).ToList();
            var ms = r.Select(x => x.Ms).Order().ToList();
            return new JsonObject
            {
                ["n"] = r.Count,
                ["section_recall_at_3"] = Math.Round(Hit(section, 3), 3), ["section_recall_at_6"] = Math.Round(Hit(section, 6), 3), ["section_recall_at_12"] = Math.Round(Hit(section, 12), 3),
                ["section_mrr"] = Math.Round(Mrr(section), 3),
                ["document_recall_at_3"] = Math.Round(Hit(doc, 3), 3), ["document_recall_at_6"] = Math.Round(Hit(doc, 6), 3), ["document_recall_at_12"] = Math.Round(Hit(doc, 12), 3),
                ["median_ms"] = ms.Count == 0 ? 0 : Math.Round(ms[ms.Count / 2], 1),
            };
        }
        var o = new JsonObject();
        foreach (var split in new[] { "dev", "test" })
        {
            foreach (var kind in new string?[] { null, "sentence", "heading" })
            {
                o[$"{split}{(kind is null ? "" : "/" + kind)}"] = Of([.. rows.Where(x => x.Q.Split == split && (kind is null || x.Q.Kind == kind))]);
            }
        }
        return o;
    }
}
