// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Llm.Api.Scorecard;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

public sealed class SkillRuleTests
{
    private static readonly Guid Who = Guid.CreateVersion7();
    private static readonly DateOnly Monday = new(2026, 11, 2);

    private static SkillScore Of(string skill, params Evidence[] evidence) => SkillRules.Score(evidence, new SkillSettings()).Skills.Single(s => s.Key == skill);

    [Fact]
    public void Days_count_not_volume_and_a_days_cap_holds()
    {
        // A thousand chats in one day are worth the day's cap; ten days with one each are worth far more.
        var flood = Of("conversation", new Evidence(Who, Monday, SkillRules.Chat, 1000));
        Assert.Equal((1, 1.75), (flood.Days, flood.Points));
        var steady = Of("conversation", [.. Enumerable.Range(0, 10).Select(i => new Evidence(Who, Monday.AddDays(i), SkillRules.Chat, 1))]);
        Assert.Equal((10, 10.0, 33.3), (steady.Days, steady.Points, steady.Score));
        // Two kinds of work of one skill on one day are one day.
        var mixed = Of("programming", new Evidence(Who, Monday, SkillRules.Api, 1), new Evidence(Who, Monday, SkillRules.CodeReviews, 1));
        Assert.Equal((1, 1.25), (mixed.Days, mixed.Points));
    }

    [Fact]
    public void What_a_person_only_says_of_themselves_counts_half()
    {
        Assert.Equal(0.5, Of("teamwork", new Evidence(Who, Monday, SkillRules.TasksDone, 1)).Points);
        Assert.Equal(1.25, Of("teamwork", new Evidence(Who, Monday, SkillRules.TasksDone, 1), new Evidence(Who, Monday, SkillRules.Meetings, 1)).Points);
    }

    [Fact]
    public void A_persons_score_is_their_best_skills_and_one_strong_skill_is_not_five()
    {
        var one = SkillRules.Score(Enumerable.Range(0, 60).Select(i => new Evidence(Who, Monday.AddDays(i), SkillRules.Chat, 4)), new SkillSettings());
        Assert.Equal(100, one.Skills.Single(s => s.Key == "conversation").Score);
        Assert.Equal((20, "Regular"), (one.Score, one.Level));
        var alone = SkillRules.Score([], new SkillSettings());
        Assert.Equal((0, "Starting"), (alone.Score, alone.Level));
    }

    [Fact]
    public void Every_signal_a_skill_names_is_one_that_is_measured()
    {
        var known = new[]
        {
            SkillRules.Chat, SkillRules.Api, SkillRules.CodeReviews, SkillRules.CodeFixes, SkillRules.DataQueries, SkillRules.Decks, SkillRules.Media, SkillRules.Workflows,
            SkillRules.SkillsMade, SkillRules.AssistantsMade, SkillRules.Meetings, SkillRules.TasksDone, SkillRules.Rated, SkillRules.Compared,
        };
        Assert.All(SkillRules.All.SelectMany(s => s.Signals), s => Assert.True(known.Contains(s) || s.StartsWith(SkillRules.ToolPrefix, StringComparison.Ordinal), s));
    }
}

[Collection(nameof(AppCollection))]
public sealed class PeopleSkillTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp() =>
        app.Create(app.ConnectionStringFor("skillx_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway());

    private static async Task<(Guid Id, string Name, TestBrowser Browser)> PersonAsync(WebApplicationFactory<Program> f, TestBrowser admin)
    {
        var name = "pk" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        return (made.GetProperty("id").GetGuid(), name, await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!));
    }

    [Fact]
    public async Task Skills_come_from_a_persons_own_work_are_kept_each_week_and_restricted_people_are_left_out()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var ana = await PersonAsync(f, admin);
        var bo = await PersonAsync(f, admin);
        var now = DateTimeOffset.UtcNow;
        var lastWeek = KpiCatalog.Start(KpiCatalog.WeekOf(now).AddDays(-7)).AddHours(10);
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            GatewayRequest Chat(Guid who, DateTimeOffset at, string surface = "chat", string? tag = null) => new()
            {
                StartedAt = at, EndedAt = at, Surface = surface, Call = "chat", CreditKind = "chat", UserId = who, Model = "m", Status = "done", ConversationId = Guid.CreateVersion7(), Tag = tag,
            };
            db.GatewayRequests.AddRange(Chat(ana.Id, lastWeek), Chat(ana.Id, lastWeek.AddDays(1)), Chat(ana.Id, lastWeek.AddDays(1), "api"),
                Chat(bo.Id, lastWeek), Chat(bo.Id, lastWeek, "app", "benchmark"));
            await db.SaveChangesAsync();
            Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<PeopleSkills>().MeasureLastWeekAsync(default));
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<PeopleSkills>().MeasureLastWeekAsync(default));
        }

        var mine = await ana.Browser.JsonAsync(await ana.Browser.GetAsync("/api/account/skills"));
        Assert.True(mine.GetProperty("scored").GetBoolean());
        var conversation = mine.GetProperty("mine").GetProperty("now").GetProperty("skills").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "conversation");
        Assert.Equal(2, conversation.GetProperty("days").GetInt32());
        Assert.Single(mine.GetProperty("mine").GetProperty("history").EnumerateArray());
        Assert.Empty(mine.GetProperty("mine").GetProperty("moved").EnumerateArray());

        // Everyone sees everyone, the most skilled first.
        async Task<List<string?>> RankedAsync() =>
            [.. (await bo.Browser.JsonAsync(await bo.Browser.GetAsync("/api/arena/people"))).GetProperty("people").EnumerateArray().Select(p => p.GetProperty("id").GetString())];
        Assert.Equal([ana.Id.ToString(), bo.Id.ToString()], await RankedAsync());

        // Restricted: neither scored nor shown, the week already kept among it.
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Users.Where(u => u.Id == ana.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.ProcessingRestrictedAt, DateTimeOffset.UtcNow));
        }
        Assert.Equal([bo.Id.ToString()], await RankedAsync());
        await using (var scope = f.Services.CreateAsyncScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<PeopleSkills>().OfAsync(ana.Id, default));
        }

        // The rules are an admin's to change, within bounds.
        await StatusAssert.Is(HttpStatusCode.Forbidden, await bo.Browser.GetAsync("/api/admin/scorecard/skills"));
        var rules = new Uri("/api/admin/scorecard/skills", UriKind.Relative);
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.Http.PutAsJsonAsync(rules, new { windowDays = 1, dayCap = 4, fullPoints = 30, best = 5, levels = new[] { new { name = "All", from = 0 } } }));
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.PutAsJsonAsync(rules, new { windowDays = 30, dayCap = 2, fullPoints = 10, best = 1, levels = new[] { new { name = "All", from = 0 } } }));
        var again = await bo.Browser.JsonAsync(await bo.Browser.GetAsync("/api/account/skills"));
        Assert.Equal(("All", 10.0), (again.GetProperty("mine").GetProperty("now").GetProperty("level").GetString(), again.GetProperty("mine").GetProperty("now").GetProperty("score").GetDouble()));
    }
}
