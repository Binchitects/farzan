// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Llm.Api.Oidc;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Llm.Tests;

/// <summary>
/// The network's finer controls: addresses kept from signing in by themselves, seen and lifted once for every replica; the
/// block list's Block and Unblock; the admin API only from the admins' (and the Owners') addresses; API keys only from
/// theirs; and no change that shuts out the person making it. Every change audited.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class NetworkAccessTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp(Dictionary<string, string?>? settings = null) =>
        app.Create(app.ConnectionStringFor("net_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), settings);

    private static async Task<HttpResponseMessage> SaveAsync(TestBrowser who, string key, string value) =>
        await who.Http.PutAsJsonAsync(new Uri("/api/admin/config", UriKind.Relative), new { changes = new[] { new { key, value } } });

    [Fact]
    [Trait("Control", "IAM-01")]
    public async Task An_address_that_guesses_is_kept_from_signing_in_for_every_replica_until_an_admin_unblocks_it()
    {
        var db = "net_" + Guid.NewGuid().ToString("N")[..8];
        var settings = new Dictionary<string, string?> { ["Throttle:MaxFailuresPerAccount"] = "2" };
        await using var f = app.Create(app.ConnectionStringFor(db), new FakeGateway(), settings);
        var admin = await new TestBrowser(f, "192.0.2.10").SignedInAsync("admin", AppFixture.AdminPassword);
        var guesser = new TestBrowser(f, "198.51.100.23");
        for (var i = 0; i < 2; i++)
        {
            await guesser.PostAsync("/api/auth/login", new { userName = "admin", password = "wrong-" + i });
        }
        // Banned: even the right password is refused from there now.
        async Task<bool> SignsInAsync(WebApplicationFactory<Program> on) =>
            (await (await new TestBrowser(on, "198.51.100.23").PostAsync("/api/auth/login", new { userName = "admin", password = AppFixture.AdminPassword })).Content.ReadAsStringAsync())
                .Contains("\"status\":\"ok\"", StringComparison.Ordinal);
        Assert.False(await SignsInAsync(f));
        var view = await admin.JsonAsync(await admin.GetAsync("/api/admin/security/network"));
        Assert.Equal("192.0.2.10", view.GetProperty("mine").GetString());
        var ban = Assert.Single(view.GetProperty("bans").EnumerateArray());
        Assert.Equal(("198.51.100.23", "admin", "account-guessing"), (ban.GetProperty("address").GetString(), ban.GetProperty("login").GetString(), ban.GetProperty("reason").GetString()));

        // Another replica (another app on the same database) refuses it too, though it counted none of the failures.
        await using var other = app.Create(app.ConnectionStringFor(db), new FakeGateway(), settings);
        Assert.False(await SignsInAsync(other));
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync($"/api/admin/security/network/bans/{ban.GetProperty("id").GetString()}/lift", new { }));
        Assert.Empty((await admin.JsonAsync(await admin.GetAsync("/api/admin/security/network"))).GetProperty("bans").EnumerateArray());
        Assert.True(await SignsInAsync(other));
        Assert.NotEmpty((await admin.JsonAsync(await admin.GetAsync("/api/admin/audit?action=network.ban.lifted"))).EnumerateArray());
    }

    [Fact]
    [Trait("Control", "NET-02")]
    public async Task Block_and_unblock_change_the_block_list_never_with_the_admins_own_address_and_a_wider_range_is_left_to_the_admin()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f, "192.0.2.10").SignedInAsync("admin", AppFixture.AdminPassword);
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync("/api/admin/security/network/block", new { address = "203.0.113.7" }));
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync("/api/admin/security/network/block", new { address = "198.51.100.0/24" }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/security/network/block", new { address = "192.0.2.0/24" }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/security/network/block", new { address = "nonsense" }));
        Assert.Equal("203.0.113.7\n198.51.100.0/24", (await admin.JsonAsync(await admin.GetAsync("/api/admin/security/network"))).GetProperty("block").GetString());

        var inRange = await admin.PostAsync("/api/admin/security/network/unblock", new { address = "198.51.100.9" });
        await StatusAssert.Is(HttpStatusCode.Conflict, inRange);
        Assert.Contains("198.51.100.0/24", await inRange.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync("/api/admin/security/network/unblock", new { address = "203.0.113.7" }));
        Assert.Equal("198.51.100.0/24", (await admin.JsonAsync(await admin.GetAsync("/api/admin/security/network"))).GetProperty("block").GetString());
        foreach (var action in new[] { "network.blocked", "network.unblocked" })
        {
            Assert.NotEmpty((await admin.JsonAsync(await admin.GetAsync($"/api/admin/audit?action={action}"))).EnumerateArray());
        }
    }

    [Fact]
    [Trait("Control", "NET-02")]
    public async Task The_admin_api_answers_only_from_the_admins_and_owners_addresses_and_no_list_shuts_out_its_saver()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f, "192.0.2.10").SignedInAsync("admin", AppFixture.AdminPassword);
        foreach (var key in new[] { NetworkAccess.AdminKey, NetworkAccess.OwnerKey })
        {
            var refused = await SaveAsync(admin, key, "10.0.0.0/8");
            await StatusAssert.Is(HttpStatusCode.BadRequest, refused);
            Assert.Contains("your own address would be refused", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        await StatusAssert.Is(HttpStatusCode.OK, await SaveAsync(admin, NetworkAccess.AdminKey, "192.0.2.0/24\n203.0.113.0/24"));
        await StatusAssert.Is(HttpStatusCode.OK, await SaveAsync(admin, NetworkAccess.OwnerKey, "192.0.2.10"));

        // The Owner from an admins' address that is not an Owners' one: refused on the admin API, not elsewhere.
        var elsewhere = await new TestBrowser(f, "203.0.113.5").SignedInAsync("admin", AppFixture.AdminPassword);
        var no = await elsewhere.GetAsync("/api/admin/people");
        await StatusAssert.Is(HttpStatusCode.Forbidden, no);
        Assert.Contains("the Owners' addresses", await no.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.OK, await elsewhere.GetAsync("/api/auth/me"));
        await StatusAssert.Is(HttpStatusCode.OK, await admin.GetAsync("/api/admin/people"));
        var outside = await new TestBrowser(f, "198.51.100.1").SignedInAsync("admin", AppFixture.AdminPassword);
        Assert.Contains("the admins' addresses", await (await outside.GetAsync("/api/admin/people")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Control", "IAM-06")]
    public async Task An_api_key_is_used_only_from_the_keys_addresses()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f, "192.0.2.10").SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "nk" + Guid.NewGuid().ToString("N")[..8];
        var key = (await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }))).GetProperty("apiKey").GetString()!;
        await StatusAssert.Is(HttpStatusCode.OK, await SaveAsync(admin, NetworkAccess.KeysKey, "10.20.0.0/16"));
        async Task<HttpResponseMessage> AskAsync(string from)
        {
            var client = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri("/v1/chat/completions", UriKind.Relative))
            {
                Content = new StringContent(JsonSerializer.Serialize(new { model = "Qwen3.8-Flash-Next", messages = new[] { new { role = "user", content = "hi" } } }), Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new("Bearer", key);
            req.Headers.Add("X-Forwarded-For", from);
            var res = await client.SendAsync(req);
            await res.Content.LoadIntoBufferAsync();
            return res;
        }
        var refused = await AskAsync("198.51.100.4");
        await StatusAssert.Is(HttpStatusCode.Forbidden, refused);
        Assert.Contains("API keys are used only from the company's addresses", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.OK, await AskAsync("10.20.3.4"));
    }
}
