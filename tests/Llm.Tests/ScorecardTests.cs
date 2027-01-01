// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Llm.Api.Scorecard;
using Llm.Core.Chat;
using Llm.Core.Compliance;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Models;
using Llm.Core.Projects;
using Llm.Core.Scorecard;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

public sealed class ScorecardArithmeticTests
{
    [Theory]
    [InlineData(20, 20, 80, 0)]
    [InlineData(50, 20, 80, 50)]
    [InlineData(95, 20, 80, 100)]
    [InlineData(5, 20, 80, 0)]
    // Less is better: the floor is above the target.
    [InlineData(15, 15, 3, 0)]
    [InlineData(9, 15, 3, 50)]
    [InlineData(1, 15, 3, 100)]
    public void A_number_is_scored_between_its_floor_and_target(double value, double floor, double target, double score) =>
        Assert.Equal(score, KpiCatalog.Score(value, floor, target));

    [Fact]
    public void What_is_missing_is_left_out_never_zero_and_a_gate_marks_it_off_track()
    {
        var none = new Dictionary<string, double>();
        List<Scored> values =
        [
            new("a", KpiCatalog.Adoption, 100, 0, 100, 1),
            new("b", KpiCatalog.Adoption, null, 0, 100, 3),
            new("c", KpiCatalog.Safety, 60, 0, 100, 1),
            new("d", KpiCatalog.People, null, 0, 100, 1),
        ];
        var card = KpiCatalog.Card(values, none, [], 75, 50);
        var adoption = card.Domains.Single(d => d.Domain == KpiCatalog.Adoption);
        Assert.Equal((100d, "on_track", 0.25), (adoption.Score, adoption.Band, adoption.Covered));
        var people = card.Domains.Single(d => d.Domain == KpiCatalog.People);
        Assert.Equal(((double?)null, "no_data"), (people.Score, people.Band));
        // The two domains with numbers, evenly; people and the empty ones do not pull it down.
        Assert.Equal((80d, "on_track"), (card.Score, card.Band));

        var gated = KpiCatalog.Card(values, none, [new Gate(KpiCatalog.Safety, "an incident")], 75, 50);
        Assert.Equal("off_track", gated.Band);
        Assert.Equal("off_track", gated.Domains.Single(d => d.Domain == KpiCatalog.Safety).Band);
        Assert.Equal(80d, gated.Score);
        Assert.Equal("no_data", KpiCatalog.Card([], none, [], 75, 50).Band);
    }

    [Theory]
    [InlineData("2026-12-07", "2026-12-07")]
    [InlineData("2026-12-13", "2026-12-07")]
    [InlineData("2027-01-01", "2026-12-28")]
    public void A_week_starts_on_Monday(string day, string monday) =>
        Assert.Equal(DateOnly.Parse(monday, System.Globalization.CultureInfo.InvariantCulture), KpiCatalog.WeekOf(DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Every_KPI_that_comes_with_Arena_has_a_domain_and_a_scale()
    {
        Assert.Equal(KpiCatalog.All.Count, KpiCatalog.All.Select(k => k.Key).Distinct().Count());
        Assert.All(KpiCatalog.All, k =>
        {
            Assert.Contains(KpiCatalog.Domains, d => d.Key == k.Domain);
            Assert.NotEqual(k.Floor, k.Target);
            Assert.True(KpiCatalog.Advice.ContainsKey(k.Key), k.Key);
        });
    }
}

[Collection(nameof(AppCollection))]
public sealed class ScorecardTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp() =>
        app.Create(app.ConnectionStringFor("scorecard_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway());

    private static async Task<(Guid Id, TestBrowser Browser)> PersonAsync(WebApplicationFactory<Program> f, TestBrowser admin)
    {
        var name = "sc" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        return (made.GetProperty("id").GetGuid(), await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!));
    }

    private static GatewayRequest Request(Guid person, DateTimeOffset at, string surface = "chat", string status = "done", string? tag = null) => new()
    {
        StartedAt = at, EndedAt = at.AddSeconds(5), FirstTokenAt = at.AddSeconds(2), Surface = surface, Call = "chat", CreditKind = "chat", UserId = person, Model = "m", Status = status, Tag = tag,
    };

    private static async Task<JsonElement> ScorecardAsync(TestBrowser admin, string query = "") =>
        await admin.JsonAsync(await admin.GetAsync("/api/admin/scorecard" + query));

    private static JsonElement Kpi(JsonElement card, string key) => card.GetProperty("card").GetProperty("kpis").EnumerateArray().Single(k => k.GetProperty("key").GetString() == key);

    private static double? Value(JsonElement card, string key) =>
        Kpi(card, key).GetProperty("value") is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;

    [Fact]
    public async Task The_last_week_is_measured_from_what_people_did_once_and_kept()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (ana, _) = await PersonAsync(f, admin);
        var (bo, _) = await PersonAsync(f, admin);
        var week = KpiCatalog.WeekOf(DateTimeOffset.UtcNow).AddDays(-7);
        var monday = KpiCatalog.Start(week).AddHours(9);
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.CreatedAt, monday.AddDays(-30)));
            // Ana: two days, chat and API. The app's own requests, a benchmark's among them, are not anyone's use.
            db.GatewayRequests.AddRange(
                Request(ana, monday), Request(ana, monday.AddDays(1), "api"), Request(ana, monday.AddDays(1), status: "failed"),
                Request(bo, monday, "app", tag: "benchmark"), Request(bo, monday, "app", tag: "title"));
            // A search's vectors, which worked: no answer to anyone.
            var vectors = Request(bo, monday, "app");
            vectors.Call = "embedding";
            db.GatewayRequests.Add(vectors);
            var project = new Project { Name = "Launch", OwnerId = ana };
            db.Projects.Add(project);
            var due = week.AddDays(2);
            db.ProjectTasks.AddRange(
                new ProjectTask { ProjectId = project.Id, Title = "in time", DueOn = due, Done = true, Status = "done", DoneAt = monday.AddDays(1), CreatedAt = monday.AddDays(-3) },
                new ProjectTask { ProjectId = project.Id, Title = "late", DueOn = due, Done = true, Status = "done", DoneAt = monday.AddDays(4), CreatedAt = monday.AddDays(-3) },
                new ProjectTask { ProjectId = project.Id, Title = "stuck", DueOn = due, Status = "blocked", CreatedAt = monday.AddDays(-3) },
                new ProjectTask { ProjectId = project.Id, Title = "later", DueOn = week.AddDays(20), CreatedAt = monday.AddDays(-3) });
            db.Incidents.Add(new Incident { Title = "A leaked key", Severity = "critical", DetectedAt = monday, OpenedBy = "admin" });
            db.BenchmarkRuns.AddRange(
                new BenchmarkRun { BenchmarkKey = "guard", BenchmarkVersion = "1", Kind = "guardrail", Model = "m", ByEmail = "a", CreatedAt = monday, FinishedAt = monday, Status = "done", Score = 0, Scored = 4, Passed = 0, CriticalFailed = 2 },
                // A later run of the same model replaces it.
                new BenchmarkRun { BenchmarkKey = "guard", BenchmarkVersion = "1", Kind = "guardrail", Model = "m", ByEmail = "a", CreatedAt = monday.AddDays(1), FinishedAt = monday.AddDays(1), Status = "done", Score = 75, Scored = 4, Passed = 3, CriticalFailed = 1 });
            db.LoadRuns.AddRange(
                new LoadRun { Model = "m", Target = "gateway", ByEmail = "a", StartedAt = monday, FinishedAt = monday, Status = "done", KneeUsers = 8 },
                // The latest test of the model counts: the first step already past the limits is no users.
                new LoadRun { Model = "m", Target = "gateway", ByEmail = "a", StartedAt = monday.AddDays(1), FinishedAt = monday.AddDays(1), Status = "done", KneeUsers = 24 },
                new LoadRun { Model = "n", Target = "gateway", ByEmail = "a", StartedAt = monday, FinishedAt = monday, Status = "done", KneeUsers = null },
                new LoadRun { Model = "o", Target = "gateway", ByEmail = "a", StartedAt = monday, FinishedAt = monday, Status = "stopped", KneeUsers = 500 });
            await db.SaveChangesAsync();
        }

        var measured = await admin.JsonAsync(await admin.PostAsync("/api/admin/scorecard/measure"));
        Assert.Equal(1, measured.GetProperty("measured").GetInt32());
        var card = await ScorecardAsync(admin);
        Assert.Equal(week.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), card.GetProperty("card").GetProperty("week").GetString());
        // One of the three accounts (the admin's with them) used it.
        Assert.Equal(33.33, Value(card, "active_people"));
        Assert.Equal(2, Value(card, "active_days"));
        Assert.Equal(2, Value(card, "ways_used"));
        Assert.Equal(50, Value(card, "tasks_on_time"));
        Assert.Equal(50, Value(card, "tasks_overdue"));
        Assert.Equal(50, Value(card, "tasks_blocked"));
        // The platform answers the app's own requests too (the title's, not the benchmark's): three of four.
        Assert.Equal(75, Value(card, "request_success"));
        Assert.Equal(2, Value(card, "first_token"));
        Assert.Equal(75, Value(card, "guardrail_pass"));
        Assert.Equal(1, Value(card, "serious_incidents"));
        // Two models' latest load tests: 24 users carried, and none (the model that failed its first step); the stopped one is not a result.
        Assert.Equal(12, Value(card, "load_users"));
        // Nothing to count, no monitoring, nothing typed: not there, and not zero.
        foreach (var missing in new[] { "budgets_kept", "pulse_satisfaction", "answers_liked", "benchmark_quality", "availability", "gpu_use", "training_done" })
        {
            Assert.Null(Value(card, missing));
            Assert.Equal("no_data", Kpi(card, missing).GetProperty("band").GetString());
        }
        var score = card.GetProperty("card").GetProperty("score");
        Assert.Equal("off_track", score.GetProperty("band").GetString());
        var safety = score.GetProperty("domains").EnumerateArray().Single(d => d.GetProperty("domain").GetString() == "safety");
        Assert.Equal(2, safety.GetProperty("gates").GetArrayLength());
        var kept = score.GetProperty("score").GetDouble();

        // Measured once: another look changes nothing, and new targets leave the week as it was.
        Assert.Equal(0, (await admin.JsonAsync(await admin.PostAsync("/api/admin/scorecard/measure"))).GetProperty("measured").GetInt32());
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.PutAsJsonAsync(new Uri("/api/admin/scorecard/kpis/active_people", UriKind.Relative), new { floor = 0, target = 33, weight = 5 }));
        Assert.Equal(kept, (await ScorecardAsync(admin)).GetProperty("card").GetProperty("score").GetProperty("score").GetDouble());
    }

    [Fact]
    public async Task Numbers_of_ones_own_are_typed_or_imported_and_measured_ones_are_not()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var week = KpiCatalog.WeekOf(DateTimeOffset.UtcNow).AddDays(-14).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Task<HttpResponseMessage> Put(string path, object body) => admin.Http.PutAsJsonAsync(new Uri("/api/admin/scorecard/" + path, UriKind.Relative), body);

        await StatusAssert.Is(HttpStatusCode.NoContent, await Put("kpis/tickets_closed", new { name = "Tickets closed", domain = "delivery", unit = "tickets", floor = 10, target = 50, weight = 1 }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await Put("kpis/half_made", new { name = "No domain", floor = 1, target = 2 }));
        await StatusAssert.Is(HttpStatusCode.NoContent, await Put("values", new { week, kpi = "tickets_closed", value = 30 }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await Put("values", new { week, kpi = "active_people", value = 99 }));

        // One bad line: nothing of the file is kept.
        var bad = await admin.PostAsync("/api/admin/scorecard/values/import", new { csv = $"week,group,kpi,value\n{week},,training_done,55\n{week},,active_people,1" });
        await StatusAssert.Is(HttpStatusCode.BadRequest, bad);
        Assert.Contains("Line 3", await bad.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain((await ScorecardAsync(admin)).GetProperty("card").GetProperty("kpis").EnumerateArray(), k => k.GetProperty("key").GetString() == "training_done");
        var imported = await admin.JsonAsync(await admin.PostAsync("/api/admin/scorecard/values/import", new { csv = $"week,group,kpi,value\n{week},,training_done,55" }));
        Assert.Equal(1, imported.GetProperty("imported").GetInt32());

        var card = await ScorecardAsync(admin);
        Assert.Equal(30, Value(card, "tickets_closed"));
        Assert.Equal(55, Value(card, "training_done"));
        Assert.Equal(50, Kpi(card, "tickets_closed").GetProperty("score").GetDouble());
        Assert.Equal("admin", Kpi(card, "training_done").GetProperty("enteredBy").GetString());
        var audited = (await admin.JsonAsync(await admin.GetAsync("/api/admin/audit?action=scorecard."))).ToString();
        Assert.Contains("scorecard.entered", audited, StringComparison.Ordinal);
        Assert.Contains("scorecard.imported", audited, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_group_is_scored_on_its_members_and_the_pulse_shows_only_totals()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var people = new List<(Guid Id, TestBrowser Browser)>();
        for (var i = 0; i < 3; i++)
        {
            people.Add(await PersonAsync(f, admin));
        }
        foreach (var (_, browser) in people)
        {
            await StatusAssert.Is(HttpStatusCode.NoContent, await browser.Http.PutAsJsonAsync(new Uri("/api/pulse", UriKind.Relative), new { satisfaction = 4, helped = 5 }));
        }
        await StatusAssert.Is(HttpStatusCode.BadRequest, await people[0].Browser.Http.PutAsJsonAsync(new Uri("/api/pulse", UriKind.Relative), new { satisfaction = 9, helped = 5 }));
        Assert.Equal(4, (await people[0].Browser.JsonAsync(await people[0].Browser.GetAsync("/api/pulse"))).GetProperty("answer").GetProperty("satisfaction").GetInt32());
        // The scorecard is not for everyone.
        await StatusAssert.Is(HttpStatusCode.Forbidden, await people[0].Browser.GetAsync("/api/admin/scorecard"));

        var group = Guid.CreateVersion7();
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Groups.Add(new Llm.Core.Access.Group { Id = group, Name = "Support, EU" });
            db.GroupMembers.Add(new Llm.Core.Access.GroupMember { GroupId = group, UserId = people[0].Id });
            db.GatewayRequests.Add(Request(people[0].Id, DateTimeOffset.UtcNow.AddSeconds(-30)));
            await db.SaveChangesAsync();
        }
        var preview = await admin.JsonAsync(await admin.GetAsync("/api/admin/scorecard/preview"));
        var satisfied = preview.GetProperty("kpis").EnumerateArray().Single(k => k.GetProperty("key").GetString() == "pulse_satisfaction");
        Assert.Equal((4d, 3), (satisfied.GetProperty("value").GetDouble(), satisfied.GetProperty("sample").GetInt32()));
        Assert.True(preview.GetProperty("preview").GetBoolean());

        // One member's answer would be their own: the group's pulse is not shown.
        var theirs = await admin.JsonAsync(await admin.GetAsync($"/api/admin/scorecard/preview?group={group}"));
        var kpis = theirs.GetProperty("kpis").EnumerateArray().ToList();
        Assert.Equal(JsonValueKind.Null, kpis.Single(k => k.GetProperty("key").GetString() == "pulse_satisfaction").GetProperty("value").ValueKind);
        Assert.Equal(100, kpis.Single(k => k.GetProperty("key").GetString() == "active_people").GetProperty("value").GetDouble());
        Assert.DoesNotContain(kpis, k => k.GetProperty("key").GetString() == "serious_incidents");

        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.PutAsJsonAsync(new Uri("/api/admin/scorecard/settings", UriKind.Relative),
            new { onTrack = 80, atRisk = 40, domainWeights = new { adoption = 50 }, groups = new[] { group } }));
        Assert.Equal(2, (await admin.JsonAsync(await admin.PostAsync("/api/admin/scorecard/measure"))).GetProperty("measured").GetInt32());
        Assert.Equal("Support, EU", (await ScorecardAsync(admin, $"?group={group}")).GetProperty("groups")[0].GetProperty("name").GetString());
    }
}
