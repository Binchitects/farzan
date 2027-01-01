// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Llm.Api.Knowledge;
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Llm.Tests;

/// <summary>
/// Company knowledge found by meaning and by words together (the lists fused by rank), a reranker's second look, and the links
/// one document makes to another. The numbers on whether it finds more are in docs/measurements/knowledge-retrieval.md; these
/// are what must stay true.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class KnowledgeHybridTests(AppFixture app)
{
    private static Passage P(Guid doc, int line, string text = "x") => new() { DocumentId = doc, Title = "T", Line = line, EndLine = line + 1, Text = text, Score = 0 };

    private sealed class Opts(KnowledgeOptions o) : IOptionsMonitor<KnowledgeOptions>
    {
        public KnowledgeOptions CurrentValue => o;
        public KnowledgeOptions Get(string? name) => o;
        public IDisposable? OnChange(Action<KnowledgeOptions, string?> listener) => null;
    }

    private async Task<(AppDbContext Db, KnowledgeStore Store)> StoreAsync()
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseNpgsql(app.ConnectionStringFor("hybrid_" + Guid.NewGuid().ToString("N")[..8]));
        builder.UseOpenIddict<Guid>();
        var db = new AppDbContext(builder.Options);
        await db.Database.MigrateAsync();
        return (db, new KnowledgeStore(db, new VectorSupport(new Opts(new KnowledgeOptions()), NullLogger<VectorSupport>.Instance)));
    }

    private static async Task<Guid> AddAsync(AppDbContext db, Guid source, string key, string title, string text, string? url = null, params string[] readers)
    {
        var doc = new KnowledgeDocument { SourceId = source, Key = key, Title = title, Url = url, Readers = readers.Length == 0 ? [Readers.Everyone] : [.. readers], Version = "1" };
        var chunk = new KnowledgeChunk { DocumentId = doc.Id, Line = 1, EndLine = 3, Text = text, Embedding = Vector(text) };
        db.KnowledgeDocuments.Add(doc);
        db.KnowledgeChunks.Add(chunk);
        await db.SaveChangesAsync();
        return doc.Id;
    }

    private static float[] Vector(string text) => FakeEmbedder.Vector(text);

    private static async Task<Guid> SourceAsync(AppDbContext db)
    {
        var source = new KnowledgeSource { Name = "Wiki " + Guid.NewGuid().ToString("N")[..6], Kind = "folder", Location = "/knowledge" };
        db.KnowledgeSources.Add(source);
        await db.SaveChangesAsync();
        return source.Id;
    }

    [Fact]
    public void A_passage_both_ways_find_comes_before_one_only_one_way_finds_and_the_score_stays_between_0_and_1()
    {
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var meaning = new[] { P(a, 1), P(b, 1), P(c, 1) };
        var words = new[] { P(c, 1), P(b, 1) };
        var fused = KnowledgeStore.Fuse(meaning, words, 1);
        // b is second and then second, c third and then first: c 1/63+1/61 just before b 1/62+1/62, and a only 1/61.
        Assert.Equal([c, b, a], fused.Select(p => p.DocumentId));
        Assert.All(fused, p => Assert.InRange(p.Score, 0, 1));
        // A passage only the words find is kept, and a heavier words' share puts its list first.
        Assert.Equal(c, KnowledgeStore.Fuse(meaning, words, 4)[0].DocumentId);
        Assert.Equal(a, KnowledgeStore.Fuse([P(a, 1)], [], 1).Single().DocumentId);
        // The same place in two lists is one passage.
        Assert.Single(KnowledgeStore.Fuse([P(a, 1)], [P(a, 1)], 1));
        Assert.Equal(2, KnowledgeStore.Fuse([P(a, 1)], [P(a, 5)], 1).Count);
    }

    [Fact]
    public void The_words_of_a_question_are_the_ones_that_mean_something()
    {
        Assert.Equal(["rollback", "payments", "service", "work"], KnowledgeStore.Words("How does the Rollback of the payments service work? Rollback!"));
        Assert.Empty(KnowledgeStore.Words("what is it?"));
        // A quote in the question cannot make a query of its own.
        Assert.Equal(["drop", "table", "users"], KnowledgeStore.Words("'); DROP TABLE users; --"));
        Assert.True(KnowledgeStore.Words(string.Join(' ', Enumerable.Range(0, 100).Select(i => "word" + i))).Length <= 24);
    }

    [Fact]
    public void A_documents_links_are_the_addresses_and_paths_its_text_names()
    {
        Assert.Equal(["a/b.md", "https://wiki.test/x", "https://wiki.test/y"],
            KnowledgeLinks.Targets("See [b](a/b.md#top) and [x](https://wiki.test/x) or https://wiki.test/y. [mail](mailto:a@b.c) [again](a/b.md)"));
        Assert.Equal("https://wiki.test/x/y?q=1", KnowledgeLinks.Address("HTTPS://Wiki.Test/x/y/?q=1#frag".Replace("?q=1#frag", "?q=1")));
        Assert.Null(KnowledgeLinks.Address("a/b.md"));
        Assert.Equal("a/d", KnowledgeLinks.Resolve("a/b/c.md", "../d"));
        Assert.Equal("d", KnowledgeLinks.Resolve("c.md", "./d"));
        Assert.Equal("x/y", KnowledgeLinks.Resolve("a/b.md", "/x/y"));
        Assert.Null(KnowledgeLinks.Resolve("a.md", "../../out"));
    }

    [Fact]
    public async Task Passages_stored_before_the_full_text_columns_are_found_by_their_words_after_the_upgrade()
    {
        var cs = app.ConnectionStringFor("hybrid_up_" + Guid.NewGuid().ToString("N")[..8]);
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        builder.UseNpgsql(cs);
        builder.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(builder.Options);
        var all = db.Database.GetMigrations().ToList();
        var before = all[all.FindIndex(m => m.EndsWith("_KnowledgeFullText", StringComparison.Ordinal)) - 1];
        await db.GetService<IMigrator>().MigrateAsync(before);
        var (source, doc) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await V61MigrationTests.InsertAsync(conn, "knowledge_sources", new() { ["Id"] = source, ["Name"] = "Old wiki", ["Kind"] = "folder" });
            await V61MigrationTests.InsertAsync(conn, "knowledge_documents", new() { ["Id"] = doc, ["SourceId"] = source, ["Key"] = "old.md", ["Title"] = "Zebrafish runbook", ["SyncedAt"] = DateTimeOffset.UtcNow });
            await using var chunk = new NpgsqlCommand(
                "insert into knowledge_chunks (\"DocumentId\", \"Ordinal\", \"Line\", \"EndLine\", \"Text\", \"Embedding\") values (@d, 0, 1, 2, 'Restart the quokka gateway first.', @e)", conn);
            chunk.Parameters.AddWithValue("d", doc);
            chunk.Parameters.AddWithValue("e", Vector("quokka"));
            await chunk.ExecuteNonQueryAsync();
            await using var readers = new NpgsqlCommand("update knowledge_documents set \"Readers\" = '{everyone}'", conn);
            await readers.ExecuteNonQueryAsync();
        }
        await db.Database.MigrateAsync();
        var store = new KnowledgeStore(db, new VectorSupport(new Opts(new KnowledgeOptions()), NullLogger<VectorSupport>.Instance));
        var hit = Assert.Single(await store.SearchWordsAsync("where is the quokka gateway", [Readers.Everyone], 5, default));
        Assert.Equal(doc, hit.DocumentId);
        // A passage must hold a word: one only a title holds finds nothing by itself.
        Assert.Empty(await store.SearchWordsAsync("zebrafish", [Readers.Everyone], 5, default));
        Assert.Equal(0, await db.KnowledgeLinks.CountAsync());
    }

    [Fact]
    public async Task The_words_find_a_rare_name_the_meaning_misses_and_only_documents_the_asker_may_read()
    {
        var (db, store) = await StoreAsync();
        await using var _ = db;
        var source = await SourceAsync(db);
        var open = await AddAsync(db, source, "open.md", "Ledger", "The reconciliation job for ACME-4471 runs nightly and posts to the ledger.");
        await AddAsync(db, source, "other.md", "Ledger", "Nightly jobs post to the ledger after the batch closes.");
        await AddAsync(db, source, "secret.md", "Salaries", "ACME-4471 is the code of the salary reconciliation.", null, "person:boss@example.com");
        var found = await store.SearchWordsAsync("what is ACME-4471", [Readers.Everyone], 5, default);
        Assert.Equal([open], found.Select(p => p.DocumentId));
        Assert.Equal(2, (await store.SearchWordsAsync("ACME-4471", ["person:boss@example.com", Readers.Everyone], 5, default)).Count);
        var fused = await store.SearchHybridAsync(Vector("what is ACME-4471"), "what is ACME-4471", [Readers.Everyone], 5, default);
        Assert.Equal(open, fused[0].DocumentId);
        // Nothing in the question that means something: the search by meaning alone.
        Assert.NotEmpty(await store.SearchHybridAsync(Vector("ledger"), "is it?", [Readers.Everyone], 5, default));
    }

    [Fact]
    public async Task Documents_that_link_to_a_result_or_are_linked_from_it_come_with_it_but_never_one_the_asker_may_not_read()
    {
        var (db, store) = await StoreAsync();
        await using var _ = db;
        var source = await SourceAsync(db);
        var runbook = await AddAsync(db, source, "ops/runbook.md", "Runbook", "Deploy: see [rollback](rollback.md), [the secret plan](../hr/plan.md) and https://wiki.test/pages/oncall.", "https://wiki.test/pages/runbook");
        var rollback = await AddAsync(db, source, "ops/rollback.md", "Rollback", "Restore the previous release.", "https://wiki.test/pages/rollback");
        var oncall = await AddAsync(db, source, "ops/oncall.md", "On call", "Who is on call.", "https://wiki.test/pages/oncall/");
        var plan = await AddAsync(db, source, "hr/plan.md", "Plan", "Private.", null, "person:boss@example.com");
        var index = await AddAsync(db, source, "index.md", "Index", "All pages: [runbook](ops/runbook.md).");
        await new KnowledgeLinks(db).RebuildAsync(source, default);

        Assert.Equal(3, await db.KnowledgeLinks.CountAsync(l => l.SrcId == runbook));
        var related = await store.RelatedAsync([runbook], [Readers.Everyone], 5, default);
        // What the runbook links to (not the plan: its asker may not read it), and what links to the runbook.
        Assert.Equal(new[] { oncall, rollback, index }.Order(), related.Select(r => r.Id).Order());
        Assert.Equal("links to this", related.Single(r => r.Id == index).How);
        Assert.Equal("linked from this", related.Single(r => r.Id == rollback).How);
        Assert.Contains(plan, (await store.RelatedAsync([runbook], ["person:boss@example.com", Readers.Everyone], 5, default)).Select(r => r.Id));
        // Made again after a document changes, a link that went is gone; a document deleted takes its links.
        await db.KnowledgeChunks.Where(c => c.DocumentId == runbook).ExecuteUpdateAsync(u => u.SetProperty(c => c.Text, "Deploy: see [rollback](rollback.md)."));
        await new KnowledgeLinks(db).RebuildAsync(source, default);
        Assert.Equal(1, await db.KnowledgeLinks.CountAsync(l => l.SrcId == runbook));
        await db.KnowledgeDocuments.Where(d => d.Id == rollback).ExecuteDeleteAsync();
        Assert.Equal(0, await db.KnowledgeLinks.CountAsync(l => l.DstId == rollback || l.SrcId == rollback));
    }

    [Fact]
    public async Task A_search_through_the_chat_finds_the_passage_by_its_words_and_names_the_documents_linked_with_it()
    {
        await using var f = app.Create(app.ConnectionStringFor("hybridchat_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>
        {
            ["Auth:DataKey"] = "a-data-key-for-hybrid-tests", ["Modules:embed"] = "true",
        });
        var admin = await KnowledgeTests.AdminAsync(f);
        var (id, _) = await KnowledgeTests.AddAsync(admin, new { name = "Ops notes " + Guid.NewGuid().ToString("N")[..4], kind = "upload", audience = "Everyone" });
        using var form = new MultipartFormDataContent();
        foreach (var (name, text) in new[]
        {
            ("failover.md", "# Failover\n\nPromote the standby with the command pgpromote9. Then follow [the checklist](checklist.md)."),
            ("checklist.md", "# Checklist\n\nCheck the replicas lag and the alerts."),
        })
        {
            var part = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text));
            part.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
            form.Add(part, "files", name);
        }
        await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.PostAsync(new Uri($"/api/admin/knowledge/{id}/files", UriKind.Relative), form));
        await KnowledgeTests.SyncAgainAsync(admin, id);
        var found = await KnowledgeTests.SearchAsync(app, admin, "pgpromote9");
        Assert.Equal("failover.md", found.GetProperty("results")[0].GetProperty("title").GetString());
        var related = found.GetProperty("related").EnumerateArray().First(r => r.GetProperty("title").GetString() == "checklist.md");
        Assert.Equal("checklist.md", related.GetProperty("title").GetString());
        Assert.Contains("linked from this", related.GetProperty("how").GetString(), StringComparison.Ordinal);
    }

    private static readonly ModelSource Search = new(SourceKind.Rerank, name: "Company knowledge");

    [Fact]
    public async Task Without_a_reranker_the_passages_stay_as_they_were_and_a_reranker_that_fails_changes_nothing()
    {
        var o = new KnowledgeOptions();
        var found = new[] { P(Guid.NewGuid(), 1, "a"), P(Guid.NewGuid(), 1, "b") };
        var lines = new KeptLines();
        var off = new Reranker(new NoHttp(), new Opts(o), NullLogger<Reranker>.Instance, lines, TimeProvider.System);
        Assert.False(off.On);
        Assert.Equal(found.Select(p => p.DocumentId), (await off.RankAsync("q", found, null, Search, default)).Select(p => p.DocumentId));
        o.RerankUrl = "http://rerank.invalid:1";
        var down = new Reranker(new NoHttp(), new Opts(o), NullLogger<Reranker>.Instance, lines, TimeProvider.System);
        Assert.Equal(found.Select(p => p.DocumentId), (await down.RankAsync("q", found, null, Search, default)).Select(p => p.DocumentId));
        // One line in the ledger, of the one that was asked: failed, and nothing of what was searched.
        var (caller, use) = Assert.Single(lines.All);
        Assert.Equal((SourceKind.Rerank, "rerank", "failed"), (caller.Source.Kind, use.Call, use.Status));
    }

    [Fact]
    public async Task A_reranker_orders_the_best_passages_by_what_it_scores_each_with_the_question()
    {
        var o = new KnowledgeOptions { RerankUrl = "http://rerank.test", RerankDepth = 2 };
        var (a, b, c) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var lines = new KeptLines();
        var rerank = new Reranker(new Scores(new Dictionary<string, double> { ["T\n\nfirst"] = -5, ["T\n\nsecond"] = 3 }), new Opts(o), NullLogger<Reranker>.Instance, lines, TimeProvider.System);
        var ranked = await rerank.RankAsync("q", [P(a, 1, "first"), P(b, 1, "second"), P(c, 1, "third")], null, Search, default);
        // Only the first two are read, the second scored higher; the third (not read) is dropped.
        Assert.Equal([b, a], ranked.Select(p => p.DocumentId));
        Assert.True(ranked[0].Score > 0.9 && ranked[1].Score < 0.1);
        Assert.Equal(("rerank", "done", true), Assert.Single(lines.All).Use is { } use ? (use.Call, use.Status, use.PromptTokens > 0) : default);
    }

    [Fact]
    public async Task Each_embedding_is_one_line_in_the_ledger_with_whose_and_what_it_was_for_and_none_of_the_text()
    {
        var server = new FakeEmbedder();
        var (lines, who, source) = (new KeptLines(), Guid.NewGuid(), new ModelSource(SourceKind.EmbeddingBuild, "chat-1", "Company knowledge"));
        var embedder = new Embedder(new One(server), new Opts(new KnowledgeOptions()), null!, lines, TimeProvider.System);
        await embedder.DocumentsAsync([.. Enumerable.Range(0, 70).Select(i => $"zebrafinch passage {i}")], null, source, default);
        await embedder.QueryAsync("zebrafinch?", who, source, default);
        server.Down = true;
        await Assert.ThrowsAsync<EmbedderException>(() => embedder.QueryAsync("zebrafinch?", who, source, default));
        // 70 passages are three batches, and one line.
        Assert.Equal([("done", (Guid?)null), ("done", who), ("failed", who)], lines.All.Select(l => (l.Use.Status, l.Use.UserId)));
        Assert.All(lines.All, l => Assert.Equal(("embedding", source), (l.Use.Call, l.Caller.Source)));
        Assert.True(lines.All[0].Use.PromptTokens > lines.All[1].Use.PromptTokens && lines.All[1].Use.PromptTokens > 0);
        Assert.DoesNotContain("zebrafinch", string.Join("\n", lines.All), StringComparison.Ordinal);
    }

    private sealed class One(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Refuse());
        private sealed class Refuse : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("refused");
        }
    }

    private sealed class Scores(Dictionary<string, double> by) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Answer(by));
        private sealed class Answer(Dictionary<string, double> by) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
                var results = body.GetProperty("documents").EnumerateArray().Select((d, i) => new { index = i, relevance_score = by.GetValueOrDefault(d.GetString()!, 0) });
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { results }), System.Text.Encoding.UTF8, "application/json") };
            }
        }
    }
}
