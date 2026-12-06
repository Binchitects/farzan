// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Api.Decks;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Llm.Tests;

/// <summary>Starters for decks: the built-in outlines are real decks, a person's own are saved from a deck, shared and used, and nobody changes another's.</summary>
[Collection(nameof(AppCollection))]
public sealed class DeckStartersTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp() =>
        app.Create(app.ConnectionStringFor("starters_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>());

    private static async Task<TestBrowser> PersonAsync(TestBrowser admin, WebApplicationFactory<Program> f)
    {
        var name = "k" + Guid.NewGuid().ToString("N")[..10];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test", displayName = "Kim" }));
        return await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!);
    }

    [Fact]
    public void Every_built_in_starter_is_a_whole_deck_in_valid_layouts_that_reads_back_the_same()
    {
        Assert.True(DeckStarters.All.Count >= 8);
        Assert.Equal(DeckStarters.All.Count, DeckStarters.All.Select(s => s.Id).Distinct().Count());
        foreach (var s in DeckStarters.All)
        {
            var outline = DeckStarters.Clean(s.Outline);
            Assert.True(DeckOutline.Looks(outline), s.Id);
            var (title, slides) = DeckOutline.Parse(outline);
            Assert.False(string.IsNullOrWhiteSpace(title), s.Id);
            Assert.InRange(slides.Count, 5, 12);
            Assert.Equal("title", slides[0].Layout);
            Assert.All(slides, x => Assert.Contains(x.Layout, DeckModel.Layouts));
            // Written and read again, the same slides.
            var (_, again) = DeckOutline.Parse(DeckOutline.Write(title, slides));
            Assert.Equal(DeckModel.Write(slides), DeckModel.Write(again));
        }
    }

    [Fact]
    public async Task A_deck_is_made_from_a_built_in_as_it_is_or_for_a_topic_and_a_saved_starter_is_kept_shared_and_guarded()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var kim = await PersonAsync(admin, f);
        var lee = await PersonAsync(admin, f);

        var list = await kim.JsonAsync(await kim.GetAsync("/api/decks/starters"));
        Assert.True(list.GetProperty("builtIn").GetArrayLength() >= 8);
        Assert.Equal(0, list.GetProperty("mine").GetArrayLength());

        // As it is: no model, its own transition and animation kept.
        var made = await kim.JsonAsync(await kim.PostAsync("/api/decks/starters/builtin:quarterly/use", new { }));
        Assert.Equal("[Team] quarterly review", made.GetProperty("title").GetString());
        var slides = made.GetProperty("slides").EnumerateArray().ToList();
        Assert.Equal("fade", slides[0].GetProperty("transition").GetString());
        Assert.Equal("zoom", slides[2].GetProperty("animation").GetString());
        await StatusAssert.Is(HttpStatusCode.NotFound, await kim.PostAsync("/api/decks/starters/builtin:nothing/use", new { }));

        // For a topic: the model writes it, the slides it kept as the starter had them keep the starter's motion.
        var written = await kim.JsonAsync(await kim.PostAsync("/api/decks/starters/builtin:quarterly/use", new { about = "Our quarter for the board [nojson]: North sold 120, South 80" }));
        Assert.Equal("Our quarter", written.GetProperty("title").GetString());
        Assert.Equal("fade", written.GetProperty("slides")[0].GetProperty("transition").GetString());

        // Saved from a deck: its own file ids and where its slides came from are left out.
        var deckId = made.GetProperty("id").GetGuid();
        var saved = await kim.JsonAsync(await kim.PostAsync("/api/decks/starters", new { name = "Board quarter", description = "For the board", deckId, shared = false }));
        var starterId = saved.GetProperty("id").GetString()!;
        Assert.Contains("# [Team] quarterly review", saved.GetProperty("outline").GetString(), StringComparison.Ordinal);
        Assert.Equal(6, saved.GetProperty("slides").GetInt32());
        await StatusAssert.Is(HttpStatusCode.Conflict, await kim.PostAsync("/api/decks/starters", new { name = "Board quarter", deckId }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await kim.PostAsync("/api/decks/starters", new { name = "x", outline = "just words" }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await kim.PostAsync("/api/decks/starters", new { name = " ", outline = "# A\n## B {bullets}\n- c" }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await kim.PostAsync("/api/decks/starters", new { name = "Not mine", deckId = Guid.NewGuid() }));

        // Private: Lee sees and uses nothing of it, until it is shared.
        Assert.Equal(0, (await lee.JsonAsync(await lee.GetAsync("/api/decks/starters"))).GetProperty("shared").GetArrayLength());
        await StatusAssert.Is(HttpStatusCode.NotFound, await lee.PostAsync($"/api/decks/starters/{starterId}/use", new { }));
        await kim.PutAsync($"/api/decks/starters/{starterId}", new { shared = true });
        var seen = (await lee.JsonAsync(await lee.GetAsync("/api/decks/starters"))).GetProperty("shared").EnumerateArray().Single();
        Assert.Equal("Board quarter", seen.GetProperty("name").GetString());
        Assert.False(seen.GetProperty("mine").GetBoolean());
        Assert.Equal("[Team] quarterly review", (await lee.JsonAsync(await lee.PostAsync($"/api/decks/starters/{starterId}/use", new { }))).GetProperty("title").GetString());

        // Only the owner changes or removes it.
        await StatusAssert.Is(HttpStatusCode.NotFound, await lee.PutAsync($"/api/decks/starters/{starterId}", new { name = "Mine now" }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await lee.Http.DeleteAsync(new Uri($"/api/decks/starters/{starterId}", UriKind.Relative)));
        var renamed = await kim.JsonAsync(await kim.PutAsync($"/api/decks/starters/{starterId}", new { name = "Board", outline = "# A talk\n## One {bullets}\n- point" }));
        Assert.Equal(("Board", 2), (renamed.GetProperty("name").GetString(), renamed.GetProperty("slides").GetInt32()));
        await StatusAssert.Is(HttpStatusCode.NoContent, await kim.Http.DeleteAsync(new Uri($"/api/decks/starters/{starterId}", UriKind.Relative)));
        Assert.Equal(0, (await lee.JsonAsync(await lee.GetAsync("/api/decks/starters"))).GetProperty("shared").GetArrayLength());
    }
}
