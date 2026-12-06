// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Api.Safeguards;
using Llm.Core.Safeguards;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Llm.Tests;

/// <summary>Safeguard levels: who has which level, and which rules apply at it.</summary>
[Collection(nameof(AppCollection))]
public sealed class SafeguardLevelsTests(AppFixture app)
{
    private static SafeguardLevel Level(string name, int rank, bool isDefault = false, bool off = false, Guid[]? groups = null, Guid[]? roles = null, Guid[]? people = null) =>
        new() { Name = name, Rank = rank, Default = isDefault, Off = off, Groups = [.. groups ?? []], Roles = [.. roles ?? []], People = [.. people ?? []] };

    private static HashSet<Guid> Set(params Guid[] ids) => [.. ids];

    [Fact]
    public void A_person_has_the_level_that_names_them_else_the_strictest_their_groups_and_roles_give_else_the_default()
    {
        var (g1, g2, role, ana) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var strict = Level("Strict", 3, groups: [g1]);
        var standard = Level("Standard", 2, isDefault: true);
        var relaxed = Level("Relaxed", 1, groups: [g2], roles: [role]);
        var off = Level("Off", 0, off: true, people: [ana]);
        SafeguardLevel[] levels = [strict, standard, relaxed, off];

        // Named: Off, though a group of theirs gives Strict (the exception wins).
        Assert.Same(off, LevelRules.Resolve(levels, ana, Set(g1), Set()).Level);
        // Several given: the strictest, whether through a group or a role.
        var person = Guid.NewGuid();
        var strictest = LevelRules.Resolve(levels, person, Set(g1, g2), Set(role));
        Assert.Same(strict, strictest.Level);
        Assert.Contains("strictest of 2", strictest.Why, StringComparison.Ordinal);
        Assert.Same(relaxed, LevelRules.Resolve(levels, person, Set(), Set(role)).Level);
        // Nothing given: the default.
        Assert.Same(standard, LevelRules.Resolve(levels, person, Set(Guid.NewGuid()), Set()).Level);
        // No levels set up: none, and every rule applies.
        var none = LevelRules.Resolve([], person, Set(), Set());
        Assert.Null(none.Level);
        Assert.True(LevelRules.AppliesAt(new SafeguardRule { Name = "r", Detector = "words", Action = "block" }, null));
    }

    [Fact]
    public void A_rule_applies_at_the_levels_it_names_or_at_every_level_but_off()
    {
        var (strict, off) = (Level("Strict", 3), Level("Off", 0, off: true));
        var open = new SafeguardRule { Name = "all", Detector = "words", Action = "block" };
        var named = new SafeguardRule { Name = "strict only", Detector = "words", Action = "block", Levels = [strict.Id] };
        var always = new SafeguardRule { Name = "even off", Detector = "words", Action = "block", Levels = [off.Id, strict.Id] };
        Assert.True(LevelRules.AppliesAt(open, strict));
        Assert.False(LevelRules.AppliesAt(open, off));
        Assert.True(LevelRules.AppliesAt(named, strict));
        Assert.False(LevelRules.AppliesAt(named, Level("Standard", 2)));
        Assert.True(LevelRules.AppliesAt(always, off));
    }

    private WebApplicationFactory<Program> NewApp() =>
        app.Create(app.ConnectionStringFor("lvl_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>());

    private static async Task<(TestBrowser Person, Guid Id)> PersonAsync(WebApplicationFactory<Program> f, TestBrowser admin)
    {
        var name = "lv" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var people = (await admin.JsonAsync(await admin.GetAsync("/api/admin/people"))).GetProperty("people").EnumerateArray();
        var id = people.Single(p => p.GetProperty("userName").GetString() == name).GetProperty("id").GetGuid();
        return (await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!), id);
    }

    private static async Task<HttpResponseMessage> SayAsync(TestBrowser b, string text)
    {
        var chat = (await b.JsonAsync(await b.PostAsync("/api/chat/conversations", new { useCoreIntel = false }))).GetProperty("id").GetGuid();
        return await b.PostAsync($"/api/chat/conversations/{chat}/messages", new { content = text });
    }

    private static async Task<JsonElement> LevelOf(TestBrowser admin, string name)
    {
        var all = await admin.JsonAsync(await admin.GetAsync("/api/admin/safeguards/levels"));
        return all.GetProperty("levels").EnumerateArray().Single(l => l.GetProperty("name").GetString() == name);
    }

    private static object Body(JsonElement level, params Guid[] people) => new
    {
        name = level.GetProperty("name").GetString(), rank = level.GetProperty("rank").GetInt32(), off = level.GetProperty("off").GetBoolean(),
        @default = level.GetProperty("default").GetBoolean(), people,
    };

    [Fact]
    public async Task The_levels_come_with_the_app_and_decide_which_rules_a_person_meets()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (person, id) = await PersonAsync(f, admin);
        await SafeguardTestRules.ChangeAsync(f, SafeguardTestRules.BlockedWords, r => (r.Enabled, r.Patterns) = (true, "project falcon"));

        // Strict, Standard (the default), Relaxed, Off; the rule that names no level applies at all but Off.
        var table = await admin.JsonAsync(await admin.GetAsync("/api/admin/safeguards/levels"));
        Assert.Equal(["Strict", "Standard", "Relaxed", "Off"], table.GetProperty("levels").EnumerateArray().Select(l => l.GetProperty("name").GetString()));
        var standard = await LevelOf(admin, "Standard");
        Assert.True(standard.GetProperty("default").GetBoolean());
        var words = table.GetProperty("table").EnumerateArray().Single(r => r.GetProperty("name").GetString() == SafeguardTestRules.BlockedWords).GetProperty("at");
        Assert.True(words.GetProperty(standard.GetProperty("id").GetString()!).GetBoolean());
        Assert.False(words.GetProperty((await LevelOf(admin, "Off")).GetProperty("id").GetString()!).GetBoolean());

        await StatusAssert.Is(HttpStatusCode.Forbidden, await SayAsync(person, "Tell me about Project Falcon"));
        // Named on Off: the rule no longer applies; the audit says who changed it.
        var off = await LevelOf(admin, "Off");
        (await admin.PutAsync($"/api/admin/safeguards/levels/{off.GetProperty("id").GetString()}", Body(off, id))).EnsureSuccessStatusCode();
        (await SayAsync(person, "Tell me about Project Falcon")).EnsureSuccessStatusCode();
        var lookup = await admin.JsonAsync(await admin.GetAsync($"/api/admin/safeguards/levels/person/{id}"));
        Assert.Equal("Off", lookup.GetProperty("level").GetProperty("name").GetString());
        Assert.Empty(lookup.GetProperty("rules").EnumerateArray());
        Assert.Contains("Off", await (await admin.GetAsync("/api/admin/audit?action=safeguard.level")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        // Taken off it: back to the default level and the rule.
        (await admin.PutAsync($"/api/admin/safeguards/levels/{off.GetProperty("id").GetString()}", Body(off))).EnsureSuccessStatusCode();
        await StatusAssert.Is(HttpStatusCode.Forbidden, await SayAsync(person, "Tell me about Project Falcon"));
    }

    [Fact]
    public async Task A_rule_naming_only_strict_applies_to_those_on_strict_and_the_default_cannot_be_removed_or_turned_off()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (person, id) = await PersonAsync(f, admin);
        var strict = await LevelOf(admin, "Strict");
        var rule = await admin.JsonAsync(await admin.PostAsync("/api/admin/safeguards/rules", new
        {
            name = "Strict only", detector = "words", stages = new[] { "question" }, action = "block", patterns = "quarterly forecast", levels = new[] { strict.GetProperty("id").GetGuid() },
        }));
        await StatusAssert.Is(HttpStatusCode.OK, await SayAsync(person, "The quarterly forecast is ready"));
        (await admin.PutAsync($"/api/admin/safeguards/levels/{strict.GetProperty("id").GetString()}", Body(strict, id))).EnsureSuccessStatusCode();
        await StatusAssert.Is(HttpStatusCode.BadRequest, await SayAsync(person, "The quarterly forecast is ready"));

        var standard = await LevelOf(admin, "Standard");
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.Http.DeleteAsync(new Uri($"/api/admin/safeguards/levels/{standard.GetProperty("id").GetString()}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PutAsync($"/api/admin/safeguards/levels/{standard.GetProperty("id").GetString()}", new { name = "Standard", rank = 2, @default = false }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/safeguards/levels", new { name = "Nothing", rank = 5, @default = true, off = true }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/safeguards/levels", new { name = "strict", rank = 5 }));

        // A rule that named only a level that goes is switched off, not widened to everyone.
        (await admin.Http.DeleteAsync(new Uri($"/api/admin/safeguards/levels/{strict.GetProperty("id").GetString()}", UriKind.Relative))).EnsureSuccessStatusCode();
        var rules = (await admin.JsonAsync(await admin.GetAsync("/api/admin/safeguards/rules"))).GetProperty("rules").EnumerateArray();
        Assert.False(rules.Single(r => r.GetProperty("rule").GetProperty("id").GetGuid() == rule.GetProperty("id").GetGuid()).GetProperty("rule").GetProperty("enabled").GetBoolean());
        await StatusAssert.Is(HttpStatusCode.OK, await SayAsync(person, "The quarterly forecast is ready"));
    }
}
