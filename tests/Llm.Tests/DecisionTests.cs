// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Api.Decisions;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// The decision log: kept by hand, drafted from a room by one of its members and confirmed by them, never read by another
/// person unless an admin shares it with the company, found again by what it was about.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class DecisionTests(AppFixture app)
{
    private Task<TestBrowser> AdminAsync() => new TestBrowser(app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);

    private async Task<(Guid Id, string UserName, TestBrowser Browser)> PersonAsync(TestBrowser admin, string name)
    {
        var user = "dc" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = user, email = $"{user}@example.test", displayName = name }));
        return (made.GetProperty("id").GetGuid(), user, await new TestBrowser(app.Factory).SignedInAsync(user, made.GetProperty("password").GetString()!));
    }

    /// <summary>What the person sees: their own, and the company's (which another test may have shared).</summary>
    private static async Task<List<JsonElement>> ListAsync(TestBrowser b, bool mineOnly = true) =>
        [.. (await b.JsonAsync(await b.GetAsync("/api/decisions"))).GetProperty("decisions").EnumerateArray().Where(d => !mineOnly || d.GetProperty("mine").GetBoolean())];

    private static async Task EventuallyAsync(Func<Task<bool>> done)
    {
        for (var i = 0; i < 100 && !await done(); i++)
        {
            await Task.Delay(50);
        }
        Assert.True(await done());
    }

    [Fact]
    public async Task A_decision_is_kept_with_its_reason_stays_its_persons_and_is_found_by_what_it_was_about()
    {
        var admin = await AdminAsync();
        var (id, _, ana) = await PersonAsync(admin, "Ana");
        var (_, _, ben) = await PersonAsync(admin, "Ben");

        await StatusAssert.Is(HttpStatusCode.BadRequest, await ana.PostAsync("/api/decisions", new { decision = " " }));
        var made = await ana.JsonAsync(await ana.PostAsync("/api/decisions", new { decision = "We use Postgres for the billing ledger", why = "it needs transactions" }));
        Assert.Equal("We use Postgres for the billing ledger. Why: it needs transactions.", made.GetProperty("text").GetString());
        await ana.PostAsync("/api/decisions", new { decision = "Releases go out on Tuesdays" });

        var mine = await ListAsync(ana);
        Assert.Equal(2, mine.Count);
        Assert.All(mine, d => Assert.True(d.GetProperty("mine").GetBoolean() && !d.GetProperty("proposed").GetBoolean() && d.GetProperty("scope").GetString() == "person"));
        // A person's decision is theirs alone.
        Assert.Empty(await ListAsync(ben));

        using var scope = app.Factory.Services.CreateScope();
        var me = (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByIdAsync(id.ToString()))!;
        var log = scope.ServiceProvider.GetRequiredService<DecisionLog>();
        var found = await log.FindAsync(me, "which database holds the billing ledger", 5, CancellationToken.None);
        Assert.Equal("We use Postgres for the billing ledger. Why: it needs transactions.", found[0].Text);
        Assert.Empty(await log.FindAsync(me, "zebra", 5, CancellationToken.None));
    }

    [Fact]
    public async Task A_room_member_drafts_decisions_from_the_room_and_confirms_them_and_an_admin_shares_one_with_the_company()
    {
        var admin = await AdminAsync();
        var (_, _, owner) = await PersonAsync(admin, "Olga");
        var (memberId, _, member) = await PersonAsync(admin, "Max");
        var (_, _, outsider) = await PersonAsync(admin, "Otto");
        var room = (await owner.JsonAsync(await owner.PostAsync("/api/rooms", new { title = "Launch", userIds = new[] { memberId } }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await owner.PostAsync($"/api/chat/conversations/{room}/queue", new { content = "OK then: [decided Ship the beta on 3 March.]" }));
        await EventuallyAsync(async () => (await (await member.GetAsync($"/api/chat/conversations/{room}")).Content.ReadAsStringAsync()).Contains("Ship the beta", StringComparison.Ordinal));

        // A person outside the room cannot draft from it, and nothing is drafted until a member asks.
        await StatusAssert.Is(HttpStatusCode.Conflict, await outsider.PostAsync("/api/decisions/draft", new { roomId = room }));
        Assert.Empty(await ListAsync(member));

        var drafted = await member.JsonAsync(await member.PostAsync("/api/decisions/draft", new { roomId = room }));
        Assert.Equal(1, drafted.GetProperty("drafted").GetInt32());
        var waiting = Assert.Single(await ListAsync(member));
        Assert.Equal(("room", true, "Launch"), (waiting.GetProperty("source").GetString(), waiting.GetProperty("proposed").GetBoolean(), waiting.GetProperty("sourceTitle").GetString()));
        Assert.Equal($"/chat/{room}", waiting.GetProperty("link").GetString());
        // The owner did not ask: nothing is theirs.
        Assert.Empty(await ListAsync(owner));

        // Asking again drafts nothing new; the human confirms.
        Assert.Equal(0, (await member.JsonAsync(await member.PostAsync("/api/decisions/draft", new { roomId = room }))).GetProperty("drafted").GetInt32());
        var decisionId = waiting.GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NotFound, await owner.PostAsync($"/api/decisions/{decisionId}/confirm"));
        await StatusAssert.Is(HttpStatusCode.OK, await member.PostAsync($"/api/decisions/{decisionId}/confirm"));
        Assert.False(Assert.Single(await ListAsync(member)).GetProperty("proposed").GetBoolean());

        // Sharing with the company takes someone who keeps company knowledge.
        await StatusAssert.Is(HttpStatusCode.Forbidden, await member.PostAsync($"/api/decisions/{decisionId}/share"));
        Assert.DoesNotContain(await ListAsync(outsider, mineOnly: false), d => d.GetProperty("text").GetString()!.Contains("beta", StringComparison.Ordinal));
        await admin.PostAsync("/api/decisions", new { decision = "Support answers within one day" });
        var shared = (await ListAsync(admin)).Single(d => d.GetProperty("text").GetString()!.StartsWith("Support", StringComparison.Ordinal)).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync($"/api/decisions/{shared}/share"));
        var seen = Assert.Single(await ListAsync(outsider, mineOnly: false), d => d.GetProperty("text").GetString()!.StartsWith("Support", StringComparison.Ordinal));
        Assert.Equal(("company", false), (seen.GetProperty("scope").GetString(), seen.GetProperty("mine").GetBoolean()));
    }
}
