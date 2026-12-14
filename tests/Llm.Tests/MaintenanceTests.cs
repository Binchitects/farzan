// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;

namespace Llm.Tests;

/// <summary>Maintenance mode: the API to those who manage the service alone; everyone else is told, and signing in stays.</summary>
[Collection(nameof(AppCollection))]
public sealed class MaintenanceTests(AppFixture app)
{
    [Fact]
    public async Task Only_those_who_manage_the_service_use_it_while_it_is_on()
    {
        await using var f = app.Create(app.ConnectionStringFor("maintenance_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway());
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var visitor = new TestBrowser(f);
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = "pat", email = "pat@example.test" }));
        var person = await new TestBrowser(f).SignedInAsync("pat", made.GetProperty("password").GetString()!);
        await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.PutAsJsonAsync(new Uri("/api/admin/config", UriKind.Relative),
            new { changes = new[] { new { key = "Maintenance:On", value = "true" }, new { key = "Maintenance:Message", value = "Back at noon." } } }));

        var info = await visitor.JsonAsync(await visitor.GetAsync("/api/info"));
        Assert.Equal("Back at noon.", info.GetProperty("maintenance").GetString());
        // The admin works as always.
        await StatusAssert.Is(HttpStatusCode.OK, await admin.GetAsync("/api/admin/people"));
        await StatusAssert.Is(HttpStatusCode.ServiceUnavailable, await person.GetAsync("/api/chats"));
        // Anyone else, and keys, are told.
        var refused = await visitor.GetAsync("/api/admin/people");
        await StatusAssert.Is(HttpStatusCode.ServiceUnavailable, refused);
        Assert.Equal("Back at noon.", (await visitor.JsonAsync(refused)).GetProperty("error").GetString());
        var gateway = await visitor.GetAsync("/v1/models");
        await StatusAssert.Is(HttpStatusCode.ServiceUnavailable, gateway);
        Assert.Equal("maintenance", (await visitor.JsonAsync(gateway)).GetProperty("error").GetProperty("code").GetString());

        await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.PutAsJsonAsync(new Uri("/api/admin/config", UriKind.Relative),
            new { changes = new[] { new { key = "Maintenance:On", value = "false" } } }));
        await StatusAssert.Is(HttpStatusCode.Unauthorized, await visitor.GetAsync("/api/admin/people"));
    }
}
