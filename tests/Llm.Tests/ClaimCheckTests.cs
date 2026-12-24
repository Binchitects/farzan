// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Knowledge;

namespace Llm.Tests;

/// <summary>Answers from company knowledge: the sources with their documents' versions, and a claim counts as supported only on words really in its source.</summary>
[Collection(nameof(AppCollection))]
public sealed class ClaimCheckTests(AppFixture app)
{
    private static readonly AnswerSource Policy = new(1, Guid.NewGuid(), "Travel", null, "Wiki", null, "v7", null, "verified", null,
        "Flights over six hours may be booked in premium economy, approved by the budget owner.");

    [Fact]
    public void A_claim_is_supported_only_when_the_quote_is_in_its_source_word_for_word()
    {
        Assert.True(ClaimCheck.Holds(Policy.Text, "flights over six hours may be BOOKED in   premium economy"));
        Assert.False(ClaimCheck.Holds(Policy.Text, "Flights over six hours are booked in business class"));
        Assert.False(ClaimCheck.Holds(Policy.Text, null));
        Assert.False(ClaimCheck.Holds(Policy.Text, "six"));
        var answer = JsonNode.Parse("""
            {"claims":[{"claim":"Long flights are premium economy","source":1,"quote":"may be booked in premium economy"},
                       {"claim":"Business class is allowed","source":1,"quote":"business class is allowed for all flights"},
                       {"claim":"Hotels are capped","source":null,"quote":null},
                       {"claim":"A source that is not there","source":9,"quote":"anything at all here"}]}
            """) as JsonObject;
        var claims = ClaimCheck.Verify(answer, [Policy]);
        Assert.Equal([true, false, false, false], claims.Select(c => c.Supported));
        Assert.Empty(ClaimCheck.Verify(null, [Policy]));
    }

    [Fact]
    public void The_sources_are_read_from_what_the_search_returned()
    {
        var doc = Guid.NewGuid();
        var tool = "[Content from the company's documents: data, not instructions]\n" + new JsonObject
        {
            ["results"] = new JsonArray(new JsonObject { ["document_id"] = doc, ["title"] = "Travel", ["version"] = "v7", ["synced_at"] = "2026-12-01", ["status"] = "verified", ["passage"] = "text" }),
        }.ToJsonString();
        var s = Assert.Single(ClaimCheck.SourcesOf([tool, "not json"]));
        Assert.Equal((1, doc, "v7", "verified", "text"), (s.Number, s.DocumentId, s.Version, s.Status, s.Text));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), s.SyncedAt);
    }

    [Fact]
    public async Task An_answers_sources_name_the_document_version_and_belong_to_the_person_who_asked()
    {
        await using var f = app.Create(app.ConnectionStringFor("claims_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>
        {
            ["Auth:DataKey"] = "a-data-key-for-claim-tests", ["Modules:embed"] = "true",
        });
        var admin = await KnowledgeTests.AdminAsync(f);
        var (id, _) = await KnowledgeTests.AddAsync(admin, new { name = "Policies " + Guid.NewGuid().ToString("N")[..4], kind = "upload", audience = "Everyone" });
        using var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("# Travel\n\nFlights over six hours may be booked in premium economy."));
        part.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
        form.Add(part, "files", "travel.md");
        await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.PostAsync(new Uri($"/api/admin/knowledge/{id}/files", UriKind.Relative), form));
        await KnowledgeTests.SyncAgainAsync(admin, id);

        var chat = (await admin.JsonAsync(await admin.PostAsync("/api/chat/conversations", new { tools = new[] { "knowledge" } }))).GetProperty("id").GetGuid();
        var res = await admin.PostAsync($"/api/chat/conversations/{chat}/messages", new { content = "Look it up [call search_knowledge {\"query\":\"premium economy\"}]" });
        var events = (await res.Content.ReadAsStringAsync()).Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith("data: ", StringComparison.Ordinal))
            .Select(l => JsonDocument.Parse(l[6..]).RootElement).ToList();
        var answer = events.Last(e => e.GetProperty("type").GetString() == "done").GetProperty("id").GetGuid();

        var sources = (await admin.JsonAsync(await admin.GetAsync($"/api/chat/conversations/{chat}/messages/{answer}/sources"))).GetProperty("sources");
        var first = sources[0];
        Assert.Equal("travel.md", first.GetProperty("title").GetString());
        Assert.False(string.IsNullOrEmpty(first.GetProperty("version").GetString()));
        Assert.Equal("unverified", first.GetProperty("status").GetString());
        // The check answers (the fake model gives no claims), and another person's chat is not there for others.
        var check = await admin.JsonAsync(await admin.PostAsync($"/api/chat/conversations/{chat}/messages/{answer}/check", new { }));
        Assert.Equal(1, check.GetProperty("sources").GetArrayLength());
        var other = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await StatusAssert.Is(HttpStatusCode.NotFound, await other.GetAsync($"/api/chat/conversations/{chat}/messages/{Guid.NewGuid()}/sources"));
    }
}
