// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Llm.Tests;

/// <summary>Similar incidents from a ticket's link: read only from a company document the asker may read, never fetched, and the same answer for a link that is not held and one that may not be read.</summary>
[Collection(nameof(AppCollection))]
public sealed class TicketLinkTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp() => app.Create(app.ConnectionStringFor("tickets_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
        new Dictionary<string, string?> { ["Auth:DataKey"] = "a-data-key-for-ticket-tests", ["GitLab:Url"] = "https://gitlab.test", ["GitLab:BotToken"] = "bot-token", ["Modules:embed"] = "true" });

    [Fact]
    public async Task A_ticket_link_is_read_from_the_knowledge_the_person_may_read_and_finds_the_incident_like_it()
    {
        app.Mcp.ResetKnowledge();
        await using var f = NewApp();
        var admin = await KnowledgeTests.AdminAsync(f);
        var (dave, _) = await KnowledgeTests.PersonAsync(f, admin, "dave");
        var (carol, _) = await KnowledgeTests.PersonAsync(f, admin, "carol");
        await KnowledgeTests.AddAsync(admin, new { name = "Engineering", kind = "gitlab", location = "group" });
        const string link = "https://gitlab.test/group/app/-/issues/12";

        await StatusAssert.Is(HttpStatusCode.OK, await dave.PostAsync("/api/incidents", new
        {
            title = "Frames dropped by the decoder", symptoms = "The decoder drops frames when the ring buffer is full", cause = "ring buffer too small", fix = "grew the ring buffer",
        }));
        var found = await dave.JsonAsync(await dave.PostAsync("/api/incidents/similar", new { link }));
        Assert.Equal("Frames dropped by the decoder", found.GetProperty("similar")[0].GetProperty("title").GetString());
        Assert.Contains("Decoder drops frames", found.GetProperty("ticket").GetString(), StringComparison.Ordinal);

        // A person who may not read the issue, and a link nothing holds, get the same answer.
        var denied = await carol.PostAsync("/api/incidents/similar", new { link });
        var unknown = await dave.PostAsync("/api/incidents/similar", new { link = "https://gitlab.test/group/app/-/issues/9999" });
        await StatusAssert.Is(HttpStatusCode.NotFound, denied);
        await StatusAssert.Is(HttpStatusCode.NotFound, unknown);
        Assert.Equal(await denied.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
    }
}
