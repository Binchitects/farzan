// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;
using Llm.Api.Access;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Arena's own groups: a new person joins Guests (unless the admin chose other default groups) and the groups their account
/// says (Local accounts; Administrators for an Owner), kept so; none can be removed and the kept ones' members are not
/// chosen by hand; they give nobody anything by themselves.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class BuiltInGroupsTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp() => app.Create(app.ConnectionStringFor("big_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway());

    private static async Task<HashSet<string>> KindsOfAsync(WebApplicationFactory<Program> f, Guid person)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return [.. await db.GroupMembers.Where(m => m.UserId == person).Join(db.Groups, m => m.GroupId, g => g.Id, (m, g) => g.BuiltIn).Where(k => k != null).Select(k => k!).ToListAsync()];
    }

    private static async Task<Guid> GroupAsync(WebApplicationFactory<Program> f, string key)
    {
        await using var scope = f.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Groups.Where(g => g.BuiltIn == key).Select(g => g.Id).SingleAsync();
    }

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task A_new_person_joins_guests_and_the_groups_their_account_says_kept_by_arena_and_none_can_be_removed()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "bg" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var ana = made.GetProperty("id").GetGuid();
        Assert.Equal(["guests", "local"], (await KindsOfAsync(f, ana)).Order(StringComparer.Ordinal));
        // The admin is an Owner: Administrators, once Arena looks.
        Guid adminId;
        await using (var scope = f.Services.CreateAsyncScope())
        {
            adminId = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(u => u.UserName == "admin")).Id;
            await BuiltInGroups.SyncAsync(scope.ServiceProvider, null, CancellationToken.None);
        }
        Assert.Contains("administrators", await KindsOfAsync(f, adminId));
        Assert.DoesNotContain("administrators", await KindsOfAsync(f, ana));

        // None removed; the kept ones' members not chosen by hand; Guests' are.
        var local = await GroupAsync(f, "local");
        var guests = await GroupAsync(f, "guests");
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.Http.DeleteAsync(new Uri($"/api/admin/groups/{guests}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.Http.DeleteAsync(new Uri($"/api/admin/groups/{local}/members/{ana}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync($"/api/admin/groups/{local}/members", new { userIds = new[] { adminId } }));
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"/api/admin/groups/{guests}/members/{ana}", UriKind.Relative)));

        // Other default groups chosen: a new person joins those, not Guests.
        var team = (await admin.JsonAsync(await admin.PostAsync("/api/admin/groups", new { name = "Team " + Guid.NewGuid().ToString("N")[..6] }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.PutAsJsonAsync(new Uri("/api/admin/access/defaults", UriKind.Relative), new { groups = new[] { team } }));
        var bo = "bg" + Guid.NewGuid().ToString("N")[..8];
        var boId = (await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = bo, email = $"{bo}@example.test" }))).GetProperty("id").GetGuid();
        Assert.Equal(["local"], await KindsOfAsync(f, boId));
        // A kept group cannot be made a default.
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.Http.PutAsJsonAsync(new Uri("/api/admin/access/defaults", UriKind.Relative), new { groups = new[] { local } }));
    }

    [Theory]
    [InlineData(UserSource.Ldap, "CN=Ana Silva,OU=Staff,DC=corp,DC=example", false, "directory,windows")]
    [InlineData(UserSource.Ldap, "uid=ana,ou=people,dc=example,dc=org", false, "directory")]
    [InlineData(UserSource.Oidc, null, true, "company-sign-in,windows")]
    [InlineData(UserSource.Oidc, null, false, "company-sign-in")]
    [InlineData(UserSource.Local, null, true, "local")]
    public void Windows_is_an_active_directory_account_by_its_entry_or_its_identity_provider(UserSource source, string? dn, bool microsoft, string kinds) =>
        Assert.Equal(kinds, string.Join(",", BuiltInGroups.Of(new AppUser { UserName = "ana", Source = source, LdapDn = dn }, owner: false, hasKey: false, microsoft).Order(StringComparer.Ordinal)));

    [Theory]
    [InlineData("https://login.microsoftonline.com/tenant/v2.0", true)]
    [InlineData("https://sts.windows.net/tenant/", true)]
    [InlineData("https://fs.corp.example/adfs", true)]
    [InlineData("https://accounts.google.com", false)]
    public void Microsofts_identity_providers_are_told_apart(string issuer, bool microsoft) => Assert.Equal(microsoft, BuiltInGroups.IsMicrosoft(issuer));
}
