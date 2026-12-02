// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Api.Gateway;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Costs recalculated over the whole history as a job, a day at a time: stopped part-way and resumed it ends with the same
/// totals as in one go, its report has them by month, model and person, every step is audited, and only who may change
/// settings starts one (those who read usage see them).
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class CostRecalculationJobTests(AppFixture app)
{
    private static readonly DateTimeOffset Day0 = new(2023, 6, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Five days, a free request each (booked before the model had a price), two models, and one already priced.</summary>
    private static async Task<List<GatewayRequest>> SeedAsync(WebApplicationFactory<Program> f)
    {
        var rows = Enumerable.Range(0, 5).Select(d => new GatewayRequest
        {
            StartedAt = Day0.AddDays(d).AddHours(10), EndedAt = Day0.AddDays(d).AddHours(10), Surface = "api", Call = "chat", CreditKind = "api",
            Person = $"p{d % 2}@example.test", Model = d % 2 == 0 ? "model-a" : "model-b", Status = "done",
            PromptTokens = 1000 * (d + 1), CachedTokens = 100 * d, CompletionTokens = 200 * (d + 1), Cost = 0,
        }).ToList();
        rows.Add(new GatewayRequest
        {
            StartedAt = Day0.AddDays(2).AddHours(11), EndedAt = Day0.AddDays(2).AddHours(11), Surface = "api", Call = "chat", CreditKind = "api",
            Person = "p0@example.test", Model = "model-a", Status = "done", PromptTokens = 10, CompletionTokens = 10, Cost = 0.5m,
        });
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.GatewayRequests.AddRange(rows);
        await db.SaveChangesAsync();
        return rows;
    }

    /// <summary>At the default prices: $0.20, $0.02 and $0.80 a million tokens in, cached and out.</summary>
    private static decimal Priced(GatewayRequest r) => ((r.PromptTokens - r.CachedTokens) * 0.20m + r.CachedTokens * 0.02m + r.CompletionTokens * 0.80m) / 1_000_000m;

    private static async Task<JsonElement> JobAsync(TestBrowser admin, string id) =>
        (await admin.JsonAsync(await admin.GetAsync("/api/admin/costs/recalculations"))).EnumerateArray().Single(j => j.GetProperty("id").GetString() == id);

    /// <summary>The runners' lock, taken on a connection of the test's own: no run steps a job until it is closed.</summary>
    private static async Task<Npgsql.NpgsqlConnection> HoldAsync(WebApplicationFactory<Program> f)
    {
        var held = new Npgsql.NpgsqlConnection(Llm.Api.DatabaseSettings.ConnectionString(f.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()));
        await held.OpenAsync();
        await using var take = new Npgsql.NpgsqlCommand($"select pg_advisory_lock({CostRecalculationRunner.LockKey})", held);
        await take.ExecuteNonQueryAsync();
        return held;
    }

    [Fact]
    [Trait("Control", "DAT-09")]
    public async Task A_recalculation_stopped_part_way_and_resumed_ends_with_the_totals_of_one_go_and_its_report_by_month_model_and_person()
    {
        await using var f = app.Create(app.ConnectionStringFor("recjob_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway());
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var rows = await SeedAsync(f);
        var free = rows.Where(r => r.Cost == 0).ToList();

        // Held here while two days are stepped by hand, so the runner's loop takes no step meanwhile.
        await using var held = await HoldAsync(f);
        string id;
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var recalculation = scope.ServiceProvider.GetRequiredService<CostRecalculation>();
            var by = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.FirstAsync(u => u.UserName == "admin")).Id;
            var job = await recalculation.StartAsync(by, Day0, Day0.AddDays(5), onlyFree: true, apply: true, CancellationToken.None);
            id = job.Id.ToString();
            Assert.False(await recalculation.StepAsync(job, CancellationToken.None));
            Assert.False(await recalculation.StepAsync(job, CancellationToken.None));
        }
        var stopped = await admin.JsonAsync(await admin.PostAsync($"/api/admin/costs/recalculations/{id}/stop", new { }));
        Assert.Equal("stopped", stopped.GetProperty("state").GetString());
        Assert.Equal(0.4, stopped.GetProperty("done").GetDouble(), 3);
        Assert.Equal(2, stopped.GetProperty("requestRows").GetInt32());
        await held.CloseAsync();
        // Stopped: the runner leaves it. Resumed: it goes on from its third day.
        await f.Services.GetRequiredService<CostRecalculationRunner>().RunAsync(CancellationToken.None);
        Assert.Equal("stopped", (await JobAsync(admin, id)).GetProperty("state").GetString());
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync($"/api/admin/costs/recalculations/{id}/resume", new { }));
        JsonElement done = default;
        for (var tries = 0; tries < 400; tries++)
        {
            await f.Services.GetRequiredService<CostRecalculationRunner>().RunAsync(CancellationToken.None);
            done = await JobAsync(admin, id);
            if (done.GetProperty("state").GetString() == "done")
            {
                break;
            }
            await Task.Delay(25);
        }
        Assert.Equal("done", done.GetProperty("state").GetString());
        Assert.Equal(free.Count, done.GetProperty("requestRows").GetInt32());
        Assert.Equal(0m, done.GetProperty("requestsBefore").GetDecimal());
        Assert.Equal(free.Sum(Priced), done.GetProperty("requestsAfter").GetDecimal());
        var months = done.GetProperty("breakdown").GetProperty("months");
        Assert.Equal(free.Count, months.GetProperty("2023-06").GetProperty("rows").GetInt32());
        var models = done.GetProperty("breakdown").GetProperty("models");
        Assert.Equal(free.Where(r => r.Model == "model-a").Sum(Priced), models.GetProperty("model-a").GetProperty("after").GetDecimal());
        Assert.Equal(3, done.GetProperty("breakdown").GetProperty("people").GetProperty("p0@example.test").GetProperty("rows").GetInt32());

        // The ledger itself: each free one at today's prices, the one priced already left alone.
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var booked = await scope.ServiceProvider.GetRequiredService<AppDbContext>().GatewayRequests.AsNoTracking().Where(r => r.StartedAt >= Day0 && r.StartedAt < Day0.AddDays(5))
                .ToListAsync();
            Assert.Equal(free.Sum(Priced) + 0.5m, booked.Sum(r => Math.Round(r.Cost, 12)));
        }
        // Audited: started, stopped, resumed, and the end with the old and new totals.
        var actions = (await admin.JsonAsync(await admin.GetAsync("/api/admin/audit?action=usage.recalculate"))).EnumerateArray().Select(e => e.GetProperty("detail").GetString()!).ToList();
        Assert.Contains(actions, d => d.Contains($"{free.Count} requests", StringComparison.Ordinal));
        foreach (var step in new[] { "usage.recalculate.started", "usage.recalculate.stopped", "usage.recalculate.resumed" })
        {
            Assert.NotEmpty((await admin.JsonAsync(await admin.GetAsync($"/api/admin/audit?action={step}"))).EnumerateArray());
        }

        // Its report, as each file.
        var csv = await (await admin.GetAsync($"/api/admin/costs/recalculations/{id}/file?format=csv")).Content.ReadAsStringAsync();
        Assert.Contains("By month", csv, StringComparison.Ordinal);
        Assert.Contains("model-b", csv, StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.OK, await admin.GetAsync($"/api/admin/costs/recalculations/{id}/file?format=xlsx"));
    }

    [Fact]
    public async Task Who_reads_usage_sees_the_recalculations_only_who_may_change_settings_starts_one_and_one_at_a_time()
    {
        await using var f = app.Create(app.ConnectionStringFor("recperm_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway());
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "rc" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var role = await admin.JsonAsync(await admin.PostAsync("/api/admin/access/roles", new { name = "Usage reader", permissions = new[] { "usage.read" } }));
        await StatusAssert.Is(HttpStatusCode.Created, await admin.PostAsync("/api/admin/access/assignments",
            new { roleId = role.GetProperty("id").GetGuid(), subjectKind = "Person", subjectId = made.GetProperty("id").GetGuid() }));
        var reader = await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!);
        await StatusAssert.Is(HttpStatusCode.OK, await reader.GetAsync("/api/admin/costs/recalculations"));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await reader.PostAsync("/api/admin/costs/recalculations", new { apply = true }));

        // The whole history by default; a second while it is under way (the runner held off here) is refused.
        await using var held = await HoldAsync(f);
        var first = await admin.JsonAsync(await admin.PostAsync("/api/admin/costs/recalculations", new { }));
        Assert.False(first.GetProperty("apply").GetBoolean());
        await StatusAssert.Is(HttpStatusCode.Conflict, await admin.PostAsync("/api/admin/costs/recalculations", new { apply = true }));
    }
}
