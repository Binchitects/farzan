// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;

namespace Llm.Tests;

/// <summary>A person's own GitHub token: checked through core-intel as it is linked, never shown again, and passed to core-intel with their requests.</summary>
[Collection(nameof(AppCollection))]
public sealed class CodeHostLinkTests(AppFixture app)
{
    [Fact]
    public async Task A_linked_token_goes_to_CoreIntel_with_the_persons_requests_until_unlinked()
    {
        await using var f = app.Create(app.ConnectionStringFor("codehost_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Auth:DataKey"] = "a-data-key-for-code-host-tests" });
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var user = "ch" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = user, email = $"{user}@example.test" }));
        var email = $"{user}@example.test";
        var me = await new TestBrowser(f).SignedInAsync(user, made.GetProperty("password").GetString()!);
        // The fake is every test's: another one's person may have linked an account of their own before this.
        app.CoreIntel.HostTokens.Clear();

        await StatusAssert.Is(HttpStatusCode.BadRequest, await me.Http.PutAsJsonAsync(new Uri("/api/account/code-hosts/github", UriKind.Relative), new { token = "ghp-not-this-one" }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await me.Http.PutAsJsonAsync(new Uri("/api/account/code-hosts/bitbucket", UriKind.Relative), new { token = FakeCoreIntel.GoodGitHubToken }));
        var linked = await me.Http.PutAsJsonAsync(new Uri("/api/account/code-hosts/github", UriKind.Relative), new { token = FakeCoreIntel.GoodGitHubToken });
        await StatusAssert.Is(HttpStatusCode.OK, linked);
        Assert.Equal("octocat", (await me.JsonAsync(linked)).GetProperty("account").GetString());
        var list = await me.GetAsync("/api/account/code-hosts");
        var text = await list.Content.ReadAsStringAsync();
        Assert.Contains("\"account\":\"octocat\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeCoreIntel.GoodGitHubToken, text, StringComparison.Ordinal);

        // The person's requests to core-intel carry it; nobody else's do.
        await me.GetAsync("/api/code/mrs?project=github:octo/app");
        Assert.Contains(app.CoreIntel.HostTokens, t => t.Email == email && t.GitHub == FakeCoreIntel.GoodGitHubToken);
        Assert.DoesNotContain(app.CoreIntel.HostTokens, t => t.Email != email && t.GitHub is not null);

        await StatusAssert.Is(HttpStatusCode.NoContent, await me.Http.DeleteAsync(new Uri("/api/account/code-hosts/github", UriKind.Relative)));
        app.CoreIntel.HostTokens.Clear();
        await me.GetAsync("/api/code/mrs?project=github:octo/app");
        Assert.All(app.CoreIntel.HostTokens.Where(t => t.Email == email), t => Assert.Null(t.GitHub));
    }
}
