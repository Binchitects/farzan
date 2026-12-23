// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Core.Data;
using Llm.Core.Experts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// The expert finder over real documents: the author a GitLab issue names is found by its subject, only by people who may read the
/// issue, never when they opted out (and what was kept about them goes), and a person's own view of what is held.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class ExpertTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp() => app.Create(app.ConnectionStringFor("experts_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
        new Dictionary<string, string?> { ["Auth:DataKey"] = "a-data-key-for-expert-tests", ["GitLab:Url"] = "https://gitlab.test", ["GitLab:BotToken"] = "bot-token", ["Modules:embed"] = "true" });

    private static async Task<List<JsonElement>> FindAsync(TestBrowser b, string q) =>
        [.. (await b.JsonAsync(await b.GetAsync($"/api/experts?q={Uri.EscapeDataString(q)}"))).GetProperty("experts").EnumerateArray()];

    [Fact]
    [Trait("Control", "DAT-10")]
    public async Task The_author_of_an_issue_is_found_by_its_subject_only_by_those_who_may_read_it_and_never_after_opting_out()
    {
        app.Mcp.ResetKnowledge();
        await using var f = NewApp();
        var admin = await KnowledgeTests.AdminAsync(f);
        var (alice, aliceId) = await KnowledgeTests.PersonAsync(f, admin, "alice");
        var (dave, _) = await KnowledgeTests.PersonAsync(f, admin, "dave");
        var (carol, _) = await KnowledgeTests.PersonAsync(f, admin, "carol");
        await KnowledgeTests.AddAsync(admin, new { name = "Engineering", kind = "gitlab", location = "group" });

        // Issue #12 was written by alice in group/app, which dave reads (a Guest) and carol does not.
        var found = await FindAsync(dave, "decoder drops frames ring buffer");
        var expert = Assert.Single(found);
        Assert.Equal(("alice", "author"), (expert.GetProperty("login").GetString(), expert.GetProperty("evidence")[0].GetProperty("kind").GetString()));
        Assert.Equal("https://gitlab.test/group/app/-/issues/12", expert.GetProperty("evidence")[0].GetProperty("url").GetString());
        // No email, anywhere in the answer.
        Assert.DoesNotContain("@example.test", expert.GetRawText(), StringComparison.Ordinal);
        // Someone who may not read the issue is told no one, and is told nothing of it.
        var none = await carol.JsonAsync(await carol.GetAsync($"/api/experts?q={Uri.EscapeDataString("decoder drops frames ring buffer")}"));
        Assert.Empty(none.GetProperty("experts").EnumerateArray());
        Assert.DoesNotContain("alice", none.GetRawText(), StringComparison.Ordinal);

        // Alice sees what is held about her, and opts out: it is forgotten at once and she is never named.
        var mine = await alice.JsonAsync(await alice.GetAsync("/api/experts/me"));
        Assert.True(mine.GetProperty("findable").GetBoolean());
        Assert.Contains(mine.GetProperty("held").EnumerateArray(), h => h.GetProperty("title").GetString()!.Contains("Decoder drops frames", StringComparison.Ordinal));
        var out_ = await alice.JsonAsync(await alice.PutAsync("/api/experts/me", new { findable = false }));
        Assert.True(out_.GetProperty("forgotten").GetInt32() > 0);
        Assert.Empty((await alice.JsonAsync(await alice.GetAsync("/api/experts/me"))).GetProperty("held").EnumerateArray());
        Assert.Empty(await FindAsync(dave, "decoder drops frames ring buffer"));
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True(await db.ExpertOptOuts.AnyAsync(o => o.UserId == aliceId));
            Assert.False(await db.ExpertSignals.AnyAsync(s => s.Person == "alice"));
        }
        // Nothing is kept about her again when the source is read again, even once the issue changes.
        await KnowledgeTests.SyncAgainAsync(admin, (await admin.JsonAsync(await admin.GetAsync("/api/admin/knowledge"))).GetProperty("sources")[0].GetProperty("id").GetGuid());
        using (var scope = f.Services.CreateScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().ExpertSignals.AnyAsync(s => s.Person == "alice"));
        }
        // Back in: findable again.
        await StatusAssert.Is(HttpStatusCode.OK, await alice.PutAsync("/api/experts/me", new { findable = true }));
        Assert.True((await alice.JsonAsync(await alice.GetAsync("/api/experts/me"))).GetProperty("findable").GetBoolean());
    }
}
