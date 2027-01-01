// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Llm.Api.Gateway;
using Llm.Api.Retention;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Money that adds up: an account's balance is its payments less what its requests cost; a prepaid one used up refuses;
/// entries are never changed, only reversed; and no balance moves when a price is worked out again or an old line goes.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class BillingTests(AppFixture app)
{
    private static readonly DateTimeOffset Now = new(2024, 5, 15, 12, 0, 0, TimeSpan.Zero);

    private WebApplicationFactory<Program> NewApp(MovableClock clock) =>
        app.Create(app.ConnectionStringFor("billing_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Credit:Refresh"] = "00:00:00", ["Retention:GatewayLogDays"] = "30", ["Modules:imagegen"] = "true" }, s => s.AddSingleton<TimeProvider>(clock));

    private static async Task<(TestBrowser Browser, Guid Id, string Email)> PersonAsync(WebApplicationFactory<Program> f, TestBrowser admin)
    {
        var name = "bl" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        return (await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!), made.GetProperty("id").GetGuid(), $"{name}@example.test");
    }

    private static async Task<Guid> OpenAsync(TestBrowser admin, string kind, Guid subject, bool prepaid) =>
        (await admin.JsonAsync(await admin.Http.PutAsJsonAsync(new Uri("/api/admin/billing/accounts", UriKind.Relative), new { kind, subjectId = subject, prepaid }))).GetProperty("id").GetGuid();

    private static async Task<Guid> EnterAsync(TestBrowser admin, Guid account, string kind, decimal amount, string? note = null) =>
        (await admin.JsonAsync(await admin.PostAsync($"/api/admin/billing/accounts/{account}/entries", new { kind, amount, method = "bank", reference = "=R1", note }))).GetProperty("id").GetGuid();

    private static async Task SpendAsync(WebApplicationFactory<Program> f, string email, decimal cost)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var at = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        await scope.ServiceProvider.GetRequiredService<SpendLog>().BookPicturesAsync(email, "qwen", 1, cost, at, at, new ModelSource(SourceKind.Chat), default);
    }

    private static async Task<JsonElement> LedgerAsync(TestBrowser admin, Guid account) => await admin.JsonAsync(await admin.GetAsync($"/api/admin/billing/accounts/{account}"));

    private static (decimal Paid, decimal Charged, decimal Balance) Money(JsonElement account) =>
        (account.GetProperty("paid").GetDecimal(), account.GetProperty("charged").GetDecimal(), account.GetProperty("balance").GetDecimal());

    [Fact]
    public async Task A_prepaid_balance_is_payments_less_charges_and_refuses_when_used_up_until_paid_again()
    {
        var clock = new MovableClock(Now);
        await using var f = NewApp(clock);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (person, id, email) = await PersonAsync(f, admin);
        var account = await OpenAsync(admin, "person", id, prepaid: true);

        // Opened and nothing paid: nothing may be asked.
        var refused = await GroupCreditTests.GuardrailAsync(f, email, "hello");
        Assert.Contains("prepaid balance is used up", refused.GetProperty("blocked_reason").GetString(), StringComparison.Ordinal);

        var payment = await EnterAsync(admin, account, "payment", 10);
        Assert.Equal("NONE", (await GroupCreditTests.GuardrailAsync(f, email, "hello")).GetProperty("action").GetString());
        await SpendAsync(f, email, 4);
        await SpendAsync(f, email, 7);
        Assert.Contains("(-$1.00)", (await GroupCreditTests.GuardrailAsync(f, email, "hello")).GetProperty("blocked_reason").GetString(), StringComparison.Ordinal);

        await EnterAsync(admin, account, "payment", 5);
        await EnterAsync(admin, account, "refund", 1);
        var ledger = await LedgerAsync(admin, account);
        Assert.Equal((14m, 11m, 3m), Money(ledger.GetProperty("account")));
        var lines = ledger.GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal(ledger.GetProperty("closing").GetDecimal(), ledger.GetProperty("opening").GetDecimal() + lines.Sum(l => l.GetProperty("amount").GetDecimal()));
        Assert.Equal(3m, ledger.GetProperty("closing").GetDecimal());
        Assert.Equal((11m, 14m, 3m), ledger.GetProperty("days").EnumerateArray().Last() is var day
            ? (day.GetProperty("charged").GetDecimal(), day.GetProperty("paid").GetDecimal(), day.GetProperty("balance").GetDecimal()) : default);

        // A reversal undoes an entry once, and only once; a reversal is not reversed.
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync($"/api/admin/billing/entries/{payment}/reverse", new { note = "bounced" }));
        await StatusAssert.Is(HttpStatusCode.Conflict, await admin.PostAsync($"/api/admin/billing/entries/{payment}/reverse", new { }));
        Assert.Equal((4m, 11m, -7m), Money((await LedgerAsync(admin, account)).GetProperty("account")));

        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync($"/api/admin/billing/accounts/{account}/entries", new { kind = "payment", amount = -1 }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync($"/api/admin/billing/accounts/{account}/entries", new { kind = "adjustment", amount = -1 }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync($"/api/admin/billing/accounts/{account}/entries", new { kind = "payment", amount = 1, at = Now.AddDays(3) }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync($"/api/admin/billing/accounts/{account}/entries", new { kind = "charges", amount = 1 }));

        var csv = await (await admin.GetAsync($"/api/admin/billing/accounts/{account}?format=csv")).Content.ReadAsStringAsync();
        Assert.Contains(",'=R1,", csv, StringComparison.Ordinal);

        // Their own page shows it; they may enter nothing and read nobody's.
        var mine = await person.JsonAsync(await person.GetAsync("/api/billing/me"));
        Assert.Equal(-7m, mine.GetProperty("account").GetProperty("balance").GetDecimal());
        await StatusAssert.Is(HttpStatusCode.Forbidden, await person.GetAsync("/api/admin/billing"));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await person.PostAsync($"/api/admin/billing/accounts/{account}/entries", new { kind = "payment", amount = 1 }));
    }

    [Fact]
    public async Task A_groups_account_pays_for_its_members_without_one_of_their_own_and_old_lines_going_moves_no_balance()
    {
        var clock = new MovableClock(Now);
        await using var f = NewApp(clock);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (_, id, email) = await PersonAsync(f, admin);
        var (_, _, outsider) = await PersonAsync(f, admin);
        var group = (await admin.JsonAsync(await admin.PostAsync("/api/admin/groups", new { name = "payers" }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync($"/api/admin/groups/{group}/members", new { userIds = new[] { id } }));
        var account = await OpenAsync(admin, "group", group, prepaid: true);
        await EnterAsync(admin, account, "payment", 20);
        await SpendAsync(f, email, 6);
        await SpendAsync(f, outsider, 100);
        Assert.Equal((20m, 6m, 14m), Money((await LedgerAsync(admin, account)).GetProperty("account")));

        clock.Now = Now.AddDays(40);
        await using (var scope = f.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<RecordRetention>().SweepAsync(default);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(0, await db.GatewayRequests.CountAsync(r => r.AccountId != null));
            var carried = await db.AccountEntries.SingleAsync(e => e.Kind == AccountEntry.Charges);
            Assert.Equal((-6m, "qwen", new DateTimeOffset(2024, 5, 15, 23, 59, 59, TimeSpan.Zero)), (carried.Amount, carried.Note, carried.At));
        }
        // Forty days on, the admin signs in again.
        admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var ledger = await LedgerAsync(admin, account);
        Assert.Equal((20m, 6m, 14m), Money(ledger.GetProperty("account")));
        Assert.Equal(14m, ledger.GetProperty("closing").GetDecimal());
        Assert.Single(ledger.GetProperty("lines").EnumerateArray(), l => l.GetProperty("kind").GetString() == "charges" && l.GetProperty("amount").GetDecimal() == -6m);
    }

    [Fact]
    public async Task A_billing_role_held_for_some_groups_reaches_only_their_accounts()
    {
        var clock = new MovableClock(Now);
        await using var f = NewApp(clock);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (clerk, clerkId, _) = await PersonAsync(f, admin);
        var (_, inside, _) = await PersonAsync(f, admin);
        var (_, outside, _) = await PersonAsync(f, admin);
        var group = (await admin.JsonAsync(await admin.PostAsync("/api/admin/groups", new { name = "theirs" }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync($"/api/admin/groups/{group}/members", new { userIds = new[] { inside } }));
        var theirs = await OpenAsync(admin, "person", inside, prepaid: false);
        var others = await OpenAsync(admin, "person", outside, prepaid: false);
        var payment = await EnterAsync(admin, others, "payment", 3);
        var overview = await admin.JsonAsync(await admin.GetAsync("/api/admin/access"));
        var billing = overview.GetProperty("roles").EnumerateArray().First(r => r.GetProperty("name").GetString() == "Billing").GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.Created, await admin.PostAsync("/api/admin/access/assignments",
            new { roleId = billing, subjectKind = "Person", subjectId = clerkId, scope = new { groups = new[] { group } } }));

        var seen = await clerk.JsonAsync(await clerk.GetAsync("/api/admin/billing"));
        Assert.Equal([theirs], seen.EnumerateArray().Select(a => a.GetProperty("id").GetGuid()));
        await StatusAssert.Is(HttpStatusCode.OK, await clerk.GetAsync($"/api/admin/billing/accounts/{theirs}"));
        await EnterAsync(clerk, theirs, "payment", 1);
        await StatusAssert.Is(HttpStatusCode.NotFound, await clerk.GetAsync($"/api/admin/billing/accounts/{others}"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await clerk.PostAsync($"/api/admin/billing/accounts/{others}/entries", new { kind = "payment", amount = 1 }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await clerk.PostAsync($"/api/admin/billing/entries/{payment}/reverse", new { }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await clerk.Http.PutAsJsonAsync(new Uri("/api/admin/billing/accounts", UriKind.Relative), new { kind = "person", subjectId = outside, prepaid = true }));
    }

    [Fact]
    public async Task A_used_up_prepaid_balance_refuses_the_chat_and_the_media_studio_too()
    {
        var clock = new MovableClock(Now);
        await using var f = NewApp(clock);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (person, id, _) = await PersonAsync(f, admin);
        await OpenAsync(admin, "person", id, prepaid: true);
        Assert.Contains("prepaid balance is used up", await GroupCreditTests.AskAsync(person, "hello"), StringComparison.Ordinal);

        var made = await person.PostAsync("/api/media/jobs", new { action = "make", prompt = "an apple" });
        var text = await made.Content.ReadAsStringAsync();
        if (made.IsSuccessStatusCode)
        {
            var job = JsonDocument.Parse(text).RootElement.GetProperty("id").GetGuid();
            await f.Services.GetRequiredService<Llm.Api.Media.MediaJobs>().Finished(job);
            text = (await person.JsonAsync(await person.GetAsync("/api/media/jobs"))).EnumerateArray().Single(j => j.GetProperty("id").GetGuid() == job).GetProperty("error").GetString()!;
        }
        Assert.Contains("prepaid balance is used up", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cost_worked_out_again_keeps_the_first_one_and_shows_the_difference_on_its_own_line()
    {
        var clock = new MovableClock(Now);
        await using var f = NewApp(clock);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (_, id, email) = await PersonAsync(f, admin);
        var account = await OpenAsync(admin, "person", id, prepaid: false);
        await SpendAsync(f, email, 0);
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var prices = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<PriceOptions>>().CurrentValue;
            await scope.ServiceProvider.GetRequiredService<SpendLog>().RepriceAsync(Now.AddDays(-1), Now.AddDays(1), onlyFree: true,
                new Dictionary<string, TokenPrice>(), prices, apply: true, default);
            var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().GatewayRequests.AsNoTracking().SingleAsync(r => r.AccountId == account);
            Assert.Equal((0m, prices.PerImage), (row.FirstCost, row.Cost));
        }
        var ledger = await LedgerAsync(admin, account);
        var recalculated = Assert.Single(ledger.GetProperty("lines").EnumerateArray(), l => l.GetProperty("kind").GetString() == "recalculation");
        Assert.True(recalculated.GetProperty("amount").GetDecimal() < 0);
        Assert.Equal(ledger.GetProperty("closing").GetDecimal(), ledger.GetProperty("account").GetProperty("balance").GetDecimal());
    }
}
