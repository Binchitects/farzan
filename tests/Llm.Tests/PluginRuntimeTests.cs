// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using Llm.Core.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>The plugin runtime's image (deploy/services/plugins), started once for these tests, reached over TCP with a key.</summary>
public sealed class PluginRuntimeFixture : IAsyncLifetime
{
    public string Key { get; } = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
    public string Address => $"127.0.0.1:{_container!.GetMappedPublicPort(7700)}";
    private IFutureDockerImage? _image;
    private IContainer? _container;

    public async Task InitializeAsync()
    {
        _image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(Path.GetFullPath(Path.Combine(AppFixture.PluginsPath, "..", "deploy", "services", "plugins")))
            .WithName($"arena-plugins:test-{Guid.NewGuid():N}"[..40]).WithCleanUp(true).WithDeleteIfExists(true).Build();
        await _image.CreateAsync();
        _container = new ContainerBuilder(_image)
            .WithEnvironment("PLUGINS_LISTEN", "tcp:0.0.0.0:7700").WithEnvironment("PLUGINS_KEY", Key).WithEnvironment("PLUGINS_WATCH_MS", "100")
            .WithPortBinding(7700, true).WithTmpfsMount("/work").WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("listening on"))
            .Build();
        await _container.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
        if (_image is not null)
        {
            await _image.DisposeAsync();
        }
    }
}

/// <summary>
/// Plugins v3 through the app and the real runtime: a signed package installed only once its publisher is trusted, its
/// tool and its route as a person, its frames' host API calls checked by its grants, a grant taken back refused at once,
/// its UI files served sandboxed, a dev install by API key; and the chaos plugin turned off by its breaker after five
/// crashes in a row, its admins told and the audit log saying so, and on again by an admin.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class PluginRuntimeTests(AppFixture app, PluginRuntimeFixture runtime) : IClassFixture<PluginRuntimeFixture>
{
    private static readonly string Fixtures = Path.GetFullPath(Path.Combine(AppFixture.PluginsPath, "..", "tests", "fixtures", "plugins"));

    private WebApplicationFactory<Program> NewApp(Dictionary<string, string?>? more = null, Action<IServiceCollection>? services = null) =>
        app.Create(app.ConnectionStringFor("pluginrt_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>(more ?? [])
        {
            ["Auth:DataKey"] = "a-data-key-for-plugin-runtime-tests", ["PluginRuntime:Tcp"] = runtime.Address, ["PluginRuntime:Key"] = runtime.Key,
            ["Plugins:DevInstalls"] = "true",
        }, services);

    /// <summary>
    /// The plugins' background work run by the test alone, when it says: not the app's own loop (every five seconds), which
    /// could deliver an event, or claim it, before the test looks.
    /// </summary>
    private static void ByHand(IServiceCollection services)
    {
        services.Remove(services.Single(d => d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
            && d.ImplementationFactory?.Method.ReturnType == typeof(Llm.Api.Plugins.PluginWork)));
    }

    /// <summary>tickets.example.com (the ticket desk's one host) as a name that points into the office network.</summary>
    private sealed class PrivateTickets : Llm.Api.Chat.Tools.WebResolver
    {
        public override Task<System.Net.IPAddress[]> ResolveAsync(string host, CancellationToken ct) =>
            host == "tickets.example.com" ? Task.FromResult<System.Net.IPAddress[]>([System.Net.IPAddress.Parse("10.0.0.7")]) : base.ResolveAsync(host, ct);
    }

    [Fact]
    [Trait("Control", "OPS-03")]
    public async Task A_granted_host_that_points_into_the_office_network_is_never_reached()
    {
        await using var f = NewApp(services: s => s.AddSingleton<Llm.Api.Chat.Tools.WebResolver, PrivateTickets>());
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        await InstallAsync(admin, "ticket-desk");
        var r = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method = "http.fetch", @params = new { url = "https://tickets.example.com/api/tickets" } }));
        Assert.True(r.TryGetProperty("error", out _), r.ToString());
        Assert.Equal(-32004, r.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Contains("not on the public internet", r.GetProperty("error").GetProperty("message").GetString(), StringComparison.Ordinal);
        // An address is never a host it may be granted, and plain http is not reached.
        var plain = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method = "http.fetch", @params = new { url = "http://tickets.example.com/" } }));
        Assert.True(plain.TryGetProperty("error", out _), plain.ToString());
        Assert.Equal(-32001, plain.GetProperty("error").GetProperty("code").GetInt32());
    }

    private static string Fap(string name) => Convert.ToBase64String(File.ReadAllBytes(Path.Combine(Fixtures, "packages", name + ".fap")));

    private static async Task<HttpResponseMessage> BridgeAsync(TestBrowser b, string path, object body)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        req.Headers.Add("X-Arena-Bridge", "1");
        return await b.Http.SendAsync(req);
    }

    private static async Task TrustAsync(TestBrowser admin) =>
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/admin/plugins/publishers",
            new { name = "Framework examples", publicKeyPem = await File.ReadAllTextAsync(Path.Combine(Fixtures, "keys", "publisher.pub.pem")) })).StatusCode);

    private static async Task<Guid> InstallAsync(TestBrowser admin, string name)
    {
        var res = await admin.PostAsync("/api/admin/plugins/install", new { zip = Fap(name), accept = true });
        Assert.True(res.StatusCode == HttpStatusCode.Created, await res.Content.ReadAsStringAsync());
        return (await admin.JsonAsync(res)).GetProperty("id").GetGuid();
    }

    [Fact]
    [Trait("Control", "OPS-03")]
    public async Task A_signed_plugin_installs_once_its_publisher_is_trusted_and_its_calls_are_checked_by_its_grants()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);

        // Not yet trusted: code from a key nobody here trusts does not install.
        var refused = await admin.PostAsync("/api/admin/plugins/install", new { zip = Fap("ticket-desk"), accept = true });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("not trusted here", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await TrustAsync(admin);
        var id = await InstallAsync(admin, "ticket-desk");
        var state = await admin.JsonAsync(await admin.GetAsync($"/api/admin/plugins/{id}/state"));
        Assert.Equal("on", state.GetProperty("state").GetString());
        Assert.Equal("Framework examples", state.GetProperty("publisher").GetString());

        // Its tool, from a frame, as the person: one that writes needs their yes first.
        var unconfirmed = await BridgeAsync(admin, "/api/plugins/ticket-desk/tools/create_ticket", new { arguments = new { title = "The VPN drops" } });
        Assert.Equal(HttpStatusCode.Conflict, unconfirmed.StatusCode);
        var made = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/tools/create_ticket", new { arguments = new { title = "The VPN drops" }, confirmed = true }));
        Assert.StartsWith("Opened T-1 [open] The VPN drops", made.GetProperty("content").GetString(), StringComparison.Ordinal);

        // Its routes: GET as the person; a change only through the bridge (another site cannot send its header).
        var list = await admin.JsonAsync(await admin.GetAsync("/api/p/ticket-desk/tickets"));
        Assert.Equal("T-1", list[0].GetProperty("id").GetString());
        var noBridge = await admin.PostAsync("/api/p/ticket-desk/tickets", new { title = "From another site" });
        Assert.Equal(HttpStatusCode.Forbidden, noBridge.StatusCode);
        var posted = await BridgeAsync(admin, "/api/p/ticket-desk/tickets", new { title = "Printer" });
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        Assert.Contains("sandbox", posted.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);

        // Its frames' host API calls: what it was granted, and nothing it was not.
        var caps = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method = "capabilities" }));
        Assert.Contains("storage", caps.GetProperty("result").GetProperty("scopes").EnumerateArray().Select(s => s.GetString()));
        var groups = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method = "groups.list" }));
        Assert.Equal(-32001, groups.GetProperty("error").GetProperty("code").GetInt32());
        var fetch = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method = "http.fetch", @params = new { url = "https://evil.example.net/" } }));
        Assert.Equal(-32001, fetch.GetProperty("error").GetProperty("code").GetInt32());

        // A grant taken back is refused from the next call on.
        var grants = await admin.JsonAsync(await admin.GetAsync($"/api/admin/plugins/{id}/grants"));
        var keep = grants.EnumerateArray().Select(g => g.GetProperty("key").GetString()!).Where(k => k != "scope:storage").ToList();
        Assert.Equal(HttpStatusCode.OK, (await admin.Http.PutAsJsonAsync(new Uri($"/api/admin/plugins/{id}/grants", UriKind.Relative), new { granted = keep })).StatusCode);
        var denied = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/tools/list_tickets", new { arguments = new { } }));
        Assert.True(denied.GetProperty("isError").GetBoolean());
        Assert.Contains("not granted storage", denied.GetProperty("content").GetString(), StringComparison.Ordinal);
        var beyond = await admin.Http.PutAsJsonAsync(new Uri($"/api/admin/plugins/{id}/grants", UriKind.Relative), new { granted = new[] { "scope:groups.read" } });
        Assert.Equal(HttpStatusCode.BadRequest, beyond.StatusCode);

        // Its pages: listed for the person, their files served under the frames' policy, nothing else of the package.
        var mine = await admin.JsonAsync(await admin.GetAsync("/api/plugins/mine"));
        var desk = mine.EnumerateArray().Single(p => p.GetProperty("name").GetString() == "ticket-desk");
        var basePath = desk.GetProperty("base").GetString()!;
        var page = await admin.GetAsync(basePath + "ui/board.html");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.StartsWith("sandbox allow-scripts", page.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("SAMEORIGIN", page.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(basePath + "server/index.js")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(basePath.Replace(basePath.Split('/')[^2], new string('0', 32), StringComparison.Ordinal) + "ui/board.html")).StatusCode);

        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actions = await db.AuditEvents.AsNoTracking().Where(a => a.Action.StartsWith("plugin.")).Select(a => a.Action).ToListAsync();
        Assert.Contains("plugin.publisher_trusted", actions);
        Assert.Contains("plugin.install", actions);
        Assert.Contains("plugin.ticket-desk.ticket.created", actions);
        Assert.Contains("plugin.denied", actions);
        Assert.Contains("plugin.grants", actions);
    }

    [Fact]
    [Trait("Control", "OPS-03")]
    public async Task A_plugin_that_crashes_five_times_in_a_row_is_turned_off_by_itself_and_on_again_by_an_admin()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        var chaos = await InstallAsync(admin, "chaos");
        var hello = await InstallAsync(admin, "hello");
        async Task<JsonElement> Tool(string plugin, string name, object? args = null)
        {
            var res = await BridgeAsync(admin, $"/api/plugins/{plugin}/tools/{name}", new { arguments = args ?? new { } });
            var json = await admin.JsonAsync(res);
            Assert.True(json.TryGetProperty("content", out _), $"{plugin}.{name}: {(int)res.StatusCode} {json}");
            return json;
        }

        Assert.Equal("fine", (await Tool("chaos", "ok")).GetProperty("content").GetString());
        for (var i = 0; i < 5; i++)
        {
            var crashed = await Tool("chaos", "exit");
            Assert.True(crashed.GetProperty("isError").GetBoolean());
            // The plugin beside it answers all along.
            Assert.Contains("Hello", (await Tool("hello", "greet", new { name = "Bob" })).GetProperty("content").GetString(), StringComparison.Ordinal);
        }
        var state = await admin.JsonAsync(await admin.GetAsync($"/api/admin/plugins/{chaos}/state"));
        Assert.Equal("tripped", state.GetProperty("state").GetString());
        Assert.Contains("5 failures in a row", state.GetProperty("reason").GetString(), StringComparison.Ordinal);
        // Off for everyone: its tools, routes and frames are not there until an admin turns it on.
        Assert.Equal(HttpStatusCode.NotFound, (await BridgeAsync(admin, "/api/plugins/chaos/tools/ok", new { arguments = new { } })).StatusCode);
        Assert.DoesNotContain((await admin.JsonAsync(await admin.GetAsync("/api/plugins/mine"))).EnumerateArray(), p => p.GetProperty("name").GetString() == "chaos");

        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "plugin.auto_disabled" && a.Target == "chaos"));
            Assert.True(await db.Notifications.AnyAsync(n => n.Title.Contains("Chaos was turned off")));
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.Http.PutAsJsonAsync(new Uri($"/api/admin/plugins/{chaos}/state", UriKind.Relative), new { on = true })).StatusCode);
        Assert.Equal("fine", (await Tool("chaos", "ok")).GetProperty("content").GetString());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/admin/plugins/{hello}/runtime")).StatusCode);
    }

    [Fact]
    public async Task A_chat_message_runs_the_plugins_hooks_and_events_and_a_failing_hook_never_stops_the_chat()
    {
        await using var f = NewApp(services: ByHand);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        await InstallAsync(admin, "ticket-desk");
        // The chaos plugin's before_model hook throws: it observes only and does not fail closed, so it is skipped.
        await InstallAsync(admin, "chaos");
        var chat = (await admin.JsonAsync(await admin.PostAsync("/api/chat/conversations", new { useCoreIntel = false }))).GetProperty("id").GetGuid();
        var sent = await (await admin.PostAsync($"/api/chat/conversations/{chat}/messages", new { content = "Is T-1 fixed, and T-2?" })).Content.ReadAsStringAsync();
        Assert.Contains("\"type\":\"done\"", sent, StringComparison.Ordinal);

        var host = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method = "storage.get", @params = new { key = "mentions" } }));
        Assert.Equal(2, host.GetProperty("result").GetInt32());

        // The event waits in the outbox until the background work delivers it, as the person.
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.PluginEvents.AnyAsync(e => e.Type == "chat.message.created"));
        var work = f.Services.GetRequiredService<Llm.Api.Plugins.PluginWork>();
        Assert.True(await work.EventsAsync(CancellationToken.None) >= 1);
        Assert.False(await db.PluginEvents.AnyAsync(e => e.Type == "chat.message.created" && e.ServerId == db.McpServers.Single(s => s.Plugin == "ticket-desk").Id));
        var last = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method = "storage.get", @params = new { key = "last-message-at" } }));
        Assert.Equal(JsonValueKind.String, last.GetProperty("result").ValueKind);
    }

    [Fact]
    public async Task An_answer_is_changed_by_a_plugins_after_model_hook_and_one_that_runs_past_its_deadline_is_skipped()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        await InstallAsync(admin, "ticket-desk");
        // The chaos plugin's after_model hook runs past its 500 ms: skipped, and the chat goes on.
        await InstallAsync(admin, "chaos");
        Assert.Equal(HttpStatusCode.Created, (await BridgeAsync(admin, "/api/p/ticket-desk/tickets", new { title = "The VPN drops" })).StatusCode);
        var chat = (await admin.JsonAsync(await admin.PostAsync("/api/chat/conversations", new { useCoreIntel = false }))).GetProperty("id").GetGuid();
        var sent = await (await admin.PostAsync($"/api/chat/conversations/{chat}/messages", new { content = "Is T-1 fixed?" })).Content.ReadAsStringAsync();
        Assert.Contains("\"type\":\"done\"", sent, StringComparison.Ordinal);
        // The page was told the new words, and the answer kept is the hook's: the ticket it names says its status.
        Assert.Contains("\"type\":\"replace\"", sent, StringComparison.Ordinal);
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var answer = await db.ChatMessages.AsNoTracking().Where(m => m.ConversationId == chat && m.Role == "assistant").Select(m => m.Content).SingleAsync();
        Assert.Contains("T-1 (open)", answer, StringComparison.Ordinal);
        Assert.True(await db.AuditEvents.AnyAsync(e => e.Action == "plugin.hook_modified"));
    }

    [Fact]
    public async Task An_upload_is_renamed_or_refused_by_a_plugins_before_store_hook_and_one_that_throws_is_skipped()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        await InstallAsync(admin, "ticket-desk");
        // The chaos plugin's before_store hook throws on every upload: skipped (it observes only, and fails open).
        await InstallAsync(admin, "chaos");
        async Task<HttpResponseMessage> UploadAsync(string name, string text)
        {
            using var form = new MultipartFormDataContent { { new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text)), "file", name } };
            return await admin.Http.PostAsync(new Uri("/api/chat/attachments", UriKind.Relative), form);
        }
        var kept = await UploadAsync("vpn log.txt", "the tunnel dropped at 10:02");
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.Equal("vpn-log.txt", (await admin.JsonAsync(kept)).GetProperty("fileName").GetString());
        var program = await UploadAsync("fix.exe", "MZ");
        Assert.Equal(HttpStatusCode.BadRequest, program.StatusCode);
        Assert.Contains("does not take programs (fix.exe)", await program.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.ChatAttachments.AnyAsync(a => a.FileName == "fix.exe"));
        // Kept under the name the hook gave it.
        Assert.True(await db.ChatAttachments.AnyAsync(a => a.FileName == "vpn-log.txt"));
    }

    [Fact]
    public async Task A_webhook_is_taken_only_signed_with_the_installs_secret_once_and_never_as_a_persons_route()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        var id = await InstallAsync(admin, "ticket-desk");
        Assert.Equal(HttpStatusCode.Created, (await BridgeAsync(admin, "/api/p/ticket-desk/tickets", new { title = "The VPN drops" })).StatusCode);
        var outside = f.CreateClient();
        var body = System.Text.Encoding.UTF8.GetBytes("""{"id":"T-1","status":"closed"}""");
        async Task<HttpResponseMessage> CallAsync(string? secret, long? at = null, string? signature = null, byte[]? sent = null)
        {
            var ts = (at ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/p/ticket-desk/webhooks/tracker", UriKind.Relative)) { Content = new ByteArrayContent(sent ?? body) };
            req.Content.Headers.ContentType = new("application/json");
            req.Headers.Add(Llm.Api.Plugins.PluginWebhooks.TimestampHeader, ts);
            req.Headers.Add(Llm.Api.Plugins.PluginWebhooks.SignatureHeader, signature ?? Llm.Api.Plugins.PluginWebhooks.Sign(secret ?? "x", ts, body));
            return await outside.SendAsync(req);
        }
        // No secret made yet: there is no webhook for the outside.
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync("anything")).StatusCode);
        var made = await admin.JsonAsync(await admin.PostAsync($"/api/admin/plugins/{id}/webhooks/secret", new { }));
        var secret = made.GetProperty("secret").GetString()!;
        var listed = await admin.JsonAsync(await admin.GetAsync($"/api/admin/plugins/{id}/webhooks"));
        Assert.Equal(["/api/p/ticket-desk/webhooks/tracker"], listed.GetProperty("paths").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(secret, listed.GetProperty("secret").GetString());

        // Wrong secret, an old timestamp, a body changed after signing: each refused, the plugin never asked.
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync("not-the-secret")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(secret, DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds())).StatusCode);
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(secret, long.Parse(ts, System.Globalization.CultureInfo.InvariantCulture),
            Llm.Api.Plugins.PluginWebhooks.Sign(secret, ts, body), System.Text.Encoding.UTF8.GetBytes("""{"id":"T-1","status":"open"}"""))).StatusCode);
        // Signed: taken, as the plugin; the same signature again is refused.
        var ok = await CallAsync(secret, long.Parse(ts, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("closed", (await admin.JsonAsync(ok)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await CallAsync(secret, long.Parse(ts, System.Globalization.CultureInfo.InvariantCulture))).StatusCode);
        // A person cannot reach the webhook's handler as one of the plugin's routes, which would skip the signature.
        Assert.Equal(HttpStatusCode.NotFound, (await BridgeAsync(admin, "/api/p/ticket-desk/tracker", new { id = "T-1", status = "open" })).StatusCode);
        // A new secret: the old one is refused from then on.
        await admin.PostAsync($"/api/admin/plugins/{id}/webhooks/secret", new { });
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(secret)).StatusCode);
        await using var scope = f.Services.CreateAsyncScope();
        var actions = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking().Where(e => e.Action.StartsWith("plugin.webhook")).Select(e => e.Action).ToListAsync();
        Assert.Contains("plugin.webhook_secret", actions);
        Assert.Contains("plugin.webhook", actions);
    }

    [Fact]
    public async Task A_plugin_asks_a_model_a_conversation_and_saves_a_picture_but_not_a_program_or_a_picture_that_is_not_one()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        await InstallAsync(admin, "chaos");
        async Task<JsonElement> HostAsync(string method, object args) =>
            await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/chaos/host", new { method, @params = args }));
        // The chaos plugin asks for neither models.use nor files.write: refused, as anything it was not granted.
        Assert.Equal(-32001, (await HostAsync("models.chat", new { messages = new[] { new { role = "user", content = "hi" } } })).GetProperty("error").GetProperty("code").GetInt32());
        await InstallAsync(admin, "ticket-desk");
        async Task<JsonElement> DeskAsync(string method, object args) =>
            await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method, @params = args }));
        var chat = await DeskAsync("models.chat", new { messages = new object[] { new { role = "system", content = "Be brief." }, new { role = "user", content = "Which port does Postgres use?" } }, temperature = 0.2 });
        Assert.StartsWith("Answer to: Which port does Post", chat.GetProperty("result").GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal(-32602, (await DeskAsync("models.chat", new { messages = new[] { new { role = "tool", content = "x" } } })).GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, (await DeskAsync("models.chat", new { messages = Array.Empty<object>() })).GetProperty("error").GetProperty("code").GetInt32());

        // A picture is saved as one; a program, or text called a picture, is refused.
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 2, 0, 0, 0, 0x90, 0x77, 0x53, 0xDE, 0, 0, 0, 0x0C, 0x49, 0x44, 0x41, 0x54, 0x08, 0xD7, 0x63, 0xF8, 0xCF, 0xC0, 0, 0, 0, 3, 1, 1, 0, 0x18, 0xDD, 0x8D, 0xB0, 0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];
        var saved = await DeskAsync("files.put", new { name = "dot.png", contentType = "image/png", base64 = Convert.ToBase64String(png) });
        Assert.Equal("image/png", saved.GetProperty("result").GetProperty("contentType").GetString());
        Assert.Equal(-32602, (await DeskAsync("files.put", new { name = "fix.exe", contentType = "application/x-msdownload", base64 = Convert.ToBase64String("MZ"u8.ToArray()) }))
            .GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32602, (await DeskAsync("files.put", new { name = "fake.png", contentType = "image/png", base64 = Convert.ToBase64String("not a picture"u8.ToArray()) }))
            .GetProperty("error").GetProperty("code").GetInt32());
        await using var scope = f.Services.CreateAsyncScope();
        Assert.Equal("image", await scope.ServiceProvider.GetRequiredService<AppDbContext>().ChatAttachments.AsNoTracking().Where(a => a.FileName == "dot.png").Select(a => a.Kind).SingleAsync());
    }

    [Fact]
    public async Task A_plugin_makes_a_picture_for_the_person_hears_of_it_and_streams_a_caption()
    {
        var library = Directory.CreateTempSubdirectory("plugin-media-");
        MediaStudioTests.Make3dFiles(library);
        var server = new MediaStudioTests.FakeSd();
        var studioServer = new MediaStudioTests.FakeStudio();
        await using var f = NewApp(new() { ["Modules:imagegen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName }, s =>
        {
            ByHand(s);
            s.AddHttpClient(Llm.Api.Media.StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studioServer);
            s.AddHttpClient(Llm.Api.Media.SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(Llm.Api.Models.MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server);
        });
        try
        {
            var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
            await TrustAsync(admin);
            await InstallAsync(admin, "studio");
            async Task<JsonElement> ToolAsync(string tool, object args) =>
                await admin.JsonAsync(await BridgeAsync(admin, $"/api/plugins/studio/tools/{tool}", new { arguments = args }));
            async Task<JsonElement> HostAsync(string method, object args) =>
                await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/studio/host", new { method, @params = args }));

            var made = await ToolAsync("illustrate", new { what = "a red mug" });
            Assert.StartsWith("Made ", made.GetProperty("content").GetString(), StringComparison.Ordinal);
            Assert.False(made.GetProperty("isError").GetBoolean(), made.ToString());

            // A slow answer arrives in many pieces.
            var caption = (await ToolAsync("caption", new { what = "[slow]" })).GetProperty("content").GetString()!;
            Assert.True(caption.EndsWith(" pieces]", StringComparison.Ordinal), caption);
            var pieces = int.Parse(System.Text.RegularExpressions.Regex.Match(caption, @"\[(\d+) pieces\]$").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(pieces > 5, caption);
            // Both ways of asking say what was used.
            var completed = (await HostAsync("models.complete", new { prompt = "Name a colour." })).GetProperty("result");
            Assert.Equal(100, completed.GetProperty("usage").GetProperty("input").GetInt32());
            var chatted = (await HostAsync("models.chat", new { messages = new[] { new { role = "user", content = "Name a colour." } } })).GetProperty("result");
            Assert.Equal(100, chatted.GetProperty("usage").GetProperty("input").GetInt32());

            // Told of its own job, and no other plugin is.
            await using (var scope = f.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var job = await db.MediaJobs.AsNoTracking().SingleAsync();
                Assert.Equal(("studio", "done"), (job.Plugin, job.Status));
                Assert.Equal("media.finished", (await db.PluginEvents.AsNoTracking().SingleAsync(e => e.Type == "media.finished")).Type);
                // Another plugin's job is not there for this one, and its end is not this one's news.
                var theirs = new Llm.Core.Media.MediaJob { OwnerId = job.OwnerId, Action = "make", Plugin = "other", Status = "done", Phase = null };
                db.MediaJobs.Add(theirs);
                await db.SaveChangesAsync();
                Assert.Equal(-32002, (await HostAsync("media.get", new { id = theirs.Id })).GetProperty("error").GetProperty("code").GetInt32());
                var events = scope.ServiceProvider.GetRequiredService<Llm.Api.Plugins.PluginEvents>();
                await events.EmitAsync("media.finished", [], job.OwnerId, CancellationToken.None, "other");
                Assert.Equal(1, await db.PluginEvents.CountAsync(e => e.Type == "media.finished"));
                db.MediaJobs.Remove(theirs);
                await db.SaveChangesAsync();
                Assert.Contains(await db.GatewayRequests.AsNoTracking().Where(r => r.Surface == "media").Select(r => r.Tag).ToListAsync(), t => t == "plugin:studio");
                Assert.Equal("done", (await HostAsync("media.get", new { id = job.Id })).GetProperty("result").GetProperty("status").GetString());
            }
            Assert.True(await f.Services.GetRequiredService<Llm.Api.Plugins.PluginWork>().EventsAsync(CancellationToken.None) >= 1);
            Assert.Equal("done", (await HostAsync("storage.get", new { key = "last" })).GetProperty("result").GetProperty("status").GetString());

            // Its worker's lines are kept, timed and searchable.
            await using (var scope = f.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var server2 = await db.McpServers.AsNoTracking().SingleAsync(s => s.Plugin == "studio");
                db.PluginLogs.Add(new Llm.Core.Chat.PluginLogLine { ServerId = server2.Id, At = DateTimeOffset.UtcNow, Line = "drew 100% of the mug" });
                db.PluginLogs.Add(new Llm.Core.Chat.PluginLogLine { ServerId = server2.Id, At = DateTimeOffset.UtcNow, Line = "drew 1000 mugs" });
                await db.SaveChangesAsync();
                var kept = (await admin.JsonAsync(await admin.GetAsync($"/api/admin/plugins/{server2.Id}/runtime?q=100%25"))).GetProperty("logs").EnumerateArray().ToList();
                Assert.Equal("drew 100% of the mug", Assert.Single(kept).GetProperty("line").GetString());
            }

            // A large file is read a part at a time; whole, it is refused rather than breaking the plugin's channel.
            var big = new byte[4 * 1024 * 1024];
            Random.Shared.NextBytes(big);
            Guid bigId;
            await using (var scope = f.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var owner = (await db.MediaJobs.AsNoTracking().SingleAsync()).OwnerId;
                var file = new Llm.Core.Chat.ChatAttachment { UserId = owner, FileName = "big.bin", ContentType = "video/webm", Size = big.Length, Text = "", Kind = "video", Data = big };
                db.ChatAttachments.Add(file);
                await db.SaveChangesAsync();
                bigId = file.Id;
            }
            Assert.Equal(-32602, (await HostAsync("files.content", new { id = bigId })).GetProperty("error").GetProperty("code").GetInt32());
            var part = (await HostAsync("files.content", new { id = bigId, offset = 3 * 1024 * 1024, length = 9_000_000 })).GetProperty("result");
            Assert.Equal(big.Length, part.GetProperty("size").GetInt32());
            Assert.Equal(big.AsSpan(3 * 1024 * 1024).ToArray(), Convert.FromBase64String(part.GetProperty("base64").GetString()!));

            // The worker reads it whole, a part at a time; a copy of it does not fit in one message and fails that call alone.
            Assert.Equal($"{big.Length} bytes", (await ToolAsync("measure", new { fileId = bigId })).GetProperty("content").GetString());
            var copied = await ToolAsync("measure", new { fileId = bigId, copy = true });
            Assert.True(copied.GetProperty("isError").GetBoolean(), copied.ToString());
            Assert.Contains("too large", copied.GetProperty("content").GetString(), StringComparison.Ordinal);
            Assert.False((await ToolAsync("measure", new { fileId = bigId })).GetProperty("isError").GetBoolean());

            // What its worker wrote is kept; a flood keeps only the newest.
            await using (var scope = f.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var studioId = await db.McpServers.AsNoTracking().Where(s => s.Plugin == "studio").Select(s => s.Id).SingleAsync();
                var work = f.Services.GetRequiredService<Llm.Api.Plugins.PluginWork>();
                var said = new List<string>();
                for (var i = 0; i < 100 && !said.Any(l => l.Contains($"measured {big.Length} bytes", StringComparison.Ordinal)); i++)
                {
                    await Task.Delay(50);
                    await work.LogsAsync(CancellationToken.None);
                    said = await db.PluginLogs.AsNoTracking().Where(l => l.ServerId == studioId).Select(l => l.Line).ToListAsync();
                }
                Assert.Contains(said, l => l.Contains($"measured {big.Length} bytes", StringComparison.Ordinal));
                db.PluginLogs.AddRange(Enumerable.Range(0, Llm.Core.Chat.PluginLogLine.MostKept + 5)
                    .Select(i => new Llm.Core.Chat.PluginLogLine { ServerId = studioId, At = DateTimeOffset.UtcNow, Line = "flood" }));
                await db.SaveChangesAsync();
                Assert.False((await ToolAsync("measure", new { fileId = bigId })).GetProperty("isError").GetBoolean());
                var count = 0;
                for (var i = 0; i < 100; i++)
                {
                    await Task.Delay(50);
                    await work.LogsAsync(CancellationToken.None);
                    count = await db.PluginLogs.CountAsync(l => l.ServerId == studioId);
                    if (count == Llm.Core.Chat.PluginLogLine.MostKept)
                    {
                        break;
                    }
                }
                Assert.Equal(Llm.Core.Chat.PluginLogLine.MostKept, count);
            }

            // Speech, music and a 3D model of the person's own picture, and what is refused.
            using var form = new MultipartFormDataContent { { new ByteArrayContent(Llm.Api.Media.Png.Encode(new(64, 64, new byte[64 * 64 * 4]))) { Headers = { ContentType = new("image/png") } }, "file", "mug.png" } };
            var picture = (await admin.JsonAsync(await admin.Http.PostAsync(new Uri("/api/chat/attachments", UriKind.Relative), form))).GetProperty("id").GetGuid();
            foreach (var ask in new object[] { new { kind = "speech", prompt = "Hello" }, new { kind = "music", prompt = "calm piano", seconds = 20 }, new { kind = "model3d", fileId = picture, quality = "quick" } })
            {
                var started = await HostAsync("media.start", ask);
                Assert.True(started.TryGetProperty("result", out var one), started.ToString());
                for (var i = 0; i < 200 && one.GetProperty("status").GetString() == "working"; i++)
                {
                    await Task.Delay(50);
                    one = (await HostAsync("media.get", new { id = one.GetProperty("id").GetGuid() })).GetProperty("result");
                }
                Assert.True(one.GetProperty("status").GetString() == "done", one.ToString());
                Assert.Single(one.GetProperty("files").EnumerateArray());
            }
            Assert.Equal(-32602, (await HostAsync("media.start", new { kind = "video", prompt = "waves" })).GetProperty("error").GetProperty("code").GetInt32());
            // Someone who may not make pictures may not through a plugin either.
            var (b, personId, _) = await MediaStudioTests.PersonAsync(f);
            await StatusAssert.Is(HttpStatusCode.Created, await admin.PostAsync("/api/admin/access/rules",
                new { effect = "Deny", subjectKind = "Person", subjectId = personId, resourceKind = Llm.Core.Access.ResourceKinds.Feature, resource = Llm.Core.Access.Permissions.Pictures }));
            var refused = await b.JsonAsync(await BridgeAsync(b, "/api/plugins/studio/host", new { method = "media.start", @params = new { kind = "picture", prompt = "a mug" } }));
            Assert.Equal(-32001, refused.GetProperty("error").GetProperty("code").GetInt32());

            // A message to the plugin longer than a line may be fails that call alone: the worker goes on.
            var huge = await ToolAsync("caption", new { what = new string('x', 5 * 1024 * 1024) });
            Assert.True(huge.GetProperty("isError").GetBoolean());
            Assert.Contains("4 MB", huge.GetProperty("content").GetString(), StringComparison.Ordinal);
            Assert.False((await ToolAsync("caption", new { what = "a mug" })).GetProperty("isError").GetBoolean());
        }
        finally
        {
            library.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_budget_takes_its_burst_then_one_as_each_fills_again()
    {
        var server = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        var budget = new Llm.Api.Plugins.PluginBudgets.Budget(PerSecond: 2, Burst: 3);
        Assert.True(Enumerable.Range(0, 3).All(_ => Llm.Api.Plugins.PluginBudgets.Spend(server, "t", budget, at)));
        Assert.False(Llm.Api.Plugins.PluginBudgets.Spend(server, "t", budget, at));
        // Half a second later: one more (two a second); another plugin's bucket is its own.
        Assert.True(Llm.Api.Plugins.PluginBudgets.Spend(server, "t", budget, at.AddSeconds(0.5)));
        Assert.False(Llm.Api.Plugins.PluginBudgets.Spend(server, "t", budget, at.AddSeconds(0.5)));
        Assert.True(Llm.Api.Plugins.PluginBudgets.Spend(Guid.NewGuid(), "t", budget, at));
    }

    [Fact]
    public async Task A_plugin_cannot_flood_the_bell_keep_more_than_its_share_or_pile_up_events()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        var id = await InstallAsync(admin, "ticket-desk");
        async Task<JsonElement> DeskAsync(string method, object args) =>
            await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method, @params = args }));
        // The bell: its burst of 10, then refused.
        var rang = new List<JsonElement>();
        for (var i = 0; i < 11; i++)
        {
            rang.Add(await DeskAsync("notify.bell", new { title = $"Ring {i}" }));
        }
        Assert.All(rang.Take(10), r => Assert.False(r.TryGetProperty("error", out _), r.ToString()));
        Assert.Equal(-32003, rang[10].GetProperty("error").GetProperty("code").GetInt32());

        // Storage: 64 MB in all, whoever's values they are.
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.PluginStore.Add(new Llm.Core.Chat.PluginStoreEntry { ServerId = id, OwnerId = Guid.NewGuid(), Key = "big", ValueJson = new string('x', (int)Llm.Api.Plugins.PluginHost.MostStoredBytes) });
        await db.SaveChangesAsync();
        var full = await DeskAsync("storage.set", new { key = "one-more", value = "x" });
        Assert.Equal(-32003, full.GetProperty("error").GetProperty("code").GetInt32());

        // Events: at most MostWaiting kept for a plugin that does not take them.
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO plugin_events (\"Id\", \"ServerId\", \"Type\", \"DataJson\", \"At\", \"DueAt\", \"Tries\") " +
            "SELECT gen_random_uuid(), {0}, 'chat.message.created', '{{}}', now(), now() + interval '1 day', 0 FROM generate_series(1, {1})", id, Llm.Api.Plugins.PluginEvents.MostWaiting);
        var events = scope.ServiceProvider.GetRequiredService<Llm.Api.Plugins.PluginEvents>();
        await events.EmitAsync("chat.message.created", new System.Text.Json.Nodes.JsonObject { ["chatId"] = Guid.NewGuid().ToString() }, null, CancellationToken.None);
        Assert.Equal(Llm.Api.Plugins.PluginEvents.MostWaiting, await db.PluginEvents.CountAsync(e => e.ServerId == id));
    }

    [Fact]
    public async Task The_same_plugin_installed_twice_at_once_is_installed_once_and_the_other_is_told_so()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        var zip = Fap("hello");
        var both = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => admin.PostAsync("/api/admin/plugins/install", new { zip, accept = true })));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.Conflict], both.Select(r => r.StatusCode).Order());
        await using var scope = f.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<AppDbContext>().McpServers.CountAsync(s => s.Plugin == "hello"));
    }

    [Fact]
    public async Task A_person_made_is_announced_to_the_plugins_allowed_to_them()
    {
        await using var f = NewApp(services: ByHand);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await TrustAsync(admin);
        await InstallAsync(admin, "ticket-desk");
        var name = "pc" + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" })).StatusCode);
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.PluginEvents.AnyAsync(e => e.Type == "person.created"));
        var work = f.Services.GetRequiredService<Llm.Api.Plugins.PluginWork>();
        Assert.True(await work.EventsAsync(CancellationToken.None) >= 1);
        var joined = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method = "storage.get", @params = new { key = "people-joined" } }));
        Assert.Equal(1, joined.GetProperty("result").GetInt32());
        var newest = await admin.JsonAsync(await BridgeAsync(admin, "/api/plugins/ticket-desk/host", new { method = "storage.get", @params = new { key = "newest-person" } }));
        Assert.Equal(name, newest.GetProperty("result").GetString());
    }

    [Fact]
    public async Task A_developer_pushes_a_dev_install_with_their_api_key_that_only_they_see()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "d" + Guid.NewGuid().ToString("N")[..10];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var key = made.GetProperty("apiKey").GetString()!;
        var dev = await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!);
        using var cli = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{AppFixture.Domain}") });
        cli.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        cli.DefaultRequestHeaders.Add("X-Requested-With", "arena-plugin");
        async Task<HttpResponseMessage> Push(string query)
        {
            using var content = new ByteArrayContent(File.ReadAllBytes(Path.Combine(Fixtures, "packages", "hello.fap")));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.farzan-arena.plugin");
            return await cli.PostAsync(new Uri($"/api/plugins/packages{query}", UriKind.Relative), content);
        }

        var notInstaller = await Push("");
        Assert.True(notInstaller.StatusCode == HttpStatusCode.Forbidden, await notInstaller.Content.ReadAsStringAsync());
        var pushed = await Push("?dev=true");
        var body = await pushed.Content.ReadAsStringAsync();
        Assert.True(pushed.IsSuccessStatusCode, body);
        var devName = JsonDocument.Parse(body).RootElement.GetProperty("name").GetString()!;
        Assert.StartsWith("hello--dev-", devName, StringComparison.Ordinal);
        Assert.Contains("Hello", (await dev.JsonAsync(await BridgeAsync(dev, $"/api/plugins/{devName}/tools/greet", new { arguments = new { name = "Me" } })))
            .GetProperty("content").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await BridgeAsync(admin, $"/api/plugins/{devName}/tools/greet", new { arguments = new { name = "Me" } })).StatusCode);
        Assert.True((await Push("?dev=true")).IsSuccessStatusCode, "pushed again: a new dev version");

        // Nobody else meets it by another door: not in anyone's chat tools (its developer's neither), and its host API refuses them.
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var server = await db.McpServers.AsNoTracking().SingleAsync(s => s.Plugin == devName);
        var registry = scope.ServiceProvider.GetRequiredService<Llm.Api.Chat.Tools.ToolRegistry>();
        var access = scope.ServiceProvider.GetRequiredService<Llm.Api.Access.AccessService>();
        foreach (var who in await db.Users.AsNoTracking().Where(u => u.UserName == "admin" || u.UserName == name).ToListAsync())
        {
            Assert.DoesNotContain(await registry.ForAsync(await access.MembershipAsync(who)), t => t.Tool.Id == $"mcp:{server.Id}");
        }
        var adminUser = await db.Users.AsNoTracking().SingleAsync(u => u.UserName == "admin");
        var rt = f.Services.GetRequiredService<Llm.Api.Plugins.PluginRuntime>();
        var token = rt.Mint(new Llm.Api.Plugins.PluginCallScope(server.Id, devName, adminUser.Id, null, null, DateTimeOffset.UtcNow.AddMinutes(1), true));
        var host = scope.ServiceProvider.GetRequiredService<Llm.Api.Plugins.PluginHost>();
        var refused = await Assert.ThrowsAsync<Llm.Api.Plugins.PluginHost.HostApiException>(() => host.HandleAsync(devName, "storage.get", new System.Text.Json.Nodes.JsonObject { ["key"] = "count" }, token, CancellationToken.None));
        Assert.Equal(-32001, refused.Code);
    }
}
