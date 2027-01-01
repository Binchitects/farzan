// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Api.Chat.Tools;
using Llm.Api.Gateway;
using Llm.Api.Knowledge;
using Llm.Api.Load;
using Llm.Api.Models;
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Models outside their working hours, with a clock the test moves and the engine as its router runs it (a request for a model
/// that is not loaded loads it): unloaded at closing, loaded by nothing and asked by nothing until they open, loaded again then.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class WorkingHoursEngineTests(AppFixture app) : IDisposable
{
    private const string Big = "Qwen3.8-Flash-Next";
    private const string Tiny = "tiny-a";
    private const string Far = "far-away";

    private readonly string _dir = Directory.CreateTempSubdirectory("llm-hours-").FullName;

    private string Config => Path.Combine(_dir, "config");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Every request the gateway sends on, by its model: none may reach an engine for a model that is closed.</summary>
    private sealed class Upstream(AppFixture app) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _model = new(app.Model, disposeHandler: false);

        public ConcurrentQueue<string> Asked { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null && JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken))?["model"]?.GetValue<string>() is { } model)
            {
                Asked.Enqueue(model);
            }
            return await _model.SendAsync(request, cancellationToken);
        }
    }

    private sealed record Setup(WebApplicationFactory<Program> App, MovableClock Clock, Upstream Upstream, FakeLaya Laya) : IAsyncDisposable
    {
        public T Get<T>() where T : notnull => App.Services.GetRequiredService<T>();

        public Task RoundAsync() => LoopRounds.SeenAsync(Get<EngineWatcher>());

        public async Task<List<(string Action, string? Target, string? Detail)>> AuditAsync(string action)
        {
            await using var scope = App.Services.CreateAsyncScope();
            return [.. (await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking().Where(e => e.Action == action).OrderBy(e => e.Id).ToListAsync())
                .Select(e => (e.Action, e.Target, e.Detail))];
        }

        public async Task<List<string>> OwedAsync()
        {
            await using var scope = App.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().ModelClosures.AsNoTracking().Select(c => c.Model).ToListAsync();
        }

        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    /// <summary>The next Monday, 10:00 UTC: after the real clock, which the browser's cookies go by.</summary>
    private static DateTimeOffset Monday()
    {
        var day = DateTimeOffset.UtcNow.UtcDateTime.Date.AddDays(1);
        while (day.DayOfWeek != DayOfWeek.Monday)
        {
            day = day.AddDays(1);
        }
        return new DateTimeOffset(day.AddHours(10), TimeSpan.Zero);
    }

    /// <summary>An app of its own on a Monday at 10:00 UTC: two places, <see cref="Big"/> loaded, <see cref="Tiny"/> beside it, <see cref="Far"/> on another server.</summary>
    private Setup New(string? database = null, MovableClock? at = null, bool reset = true, Dictionary<string, string?>? more = null, Action<IServiceCollection>? services = null)
    {
        var library = Path.Combine(_dir, "library");
        GgufFile.Language("qwen3", name: "Flash", layerBytes: 1 << 16).Write(Path.Combine(library, "flash", "Flash-Q4_K_M.gguf"));
        GgufFile.Language("qwen3", name: Tiny, layerBytes: 4096).Write(Path.Combine(library, Tiny, "Tiny-Q4_K_M.gguf"));
        Directory.CreateDirectory(Config);
        if (reset)
        {
            app.Engine.Reset(Path.Combine(Config, "models.ini"));
            app.Engine.Max = 2;
        }
        var clock = at ?? new MovableClock(Monday());
        var upstream = new Upstream(app);
        var laya = new FakeLaya();
        var gateway = new FakeGateway();
        gateway.Models.RemoveAll(m => m.Name == Big);
        var settings = new Dictionary<string, string?>
        {
            ["Engine:Enabled"] = "true", ["Engine:ApiKey"] = FakeEngine.Key, ["Engine:ConfigDir"] = Config, ["Engine:LibraryDir"] = library, ["Engine:ModelsMax"] = "2",
            ["Replicas:Enabled"] = "false", ["Modules:laya"] = "true", ["Modules:embed"] = "true", ["ModelHours:TimeZone"] = "UTC", ["Knowledge:RerankUrl"] = "http://rerank:8080",
        }.Concat(more ?? []).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value);
        var f = app.Create(app.ConnectionStringFor(database ?? "hours_" + Guid.NewGuid().ToString("N")[..8]), gateway, settings, s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddHttpClient(ModelGateway.Upstream).ConfigurePrimaryHttpMessageHandler(() => upstream);
            s.AddHttpClient(ModelGateway.UpstreamUnchecked).ConfigurePrimaryHttpMessageHandler(() => upstream);
            s.AddHttpClient(LayaClient.Client).ConfigurePrimaryHttpMessageHandler(() => laya);
            services?.Invoke(s);
        });
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!db.LocalModels.Any())
        {
            db.LocalModels.Add(new LocalModel { Name = Big, File = "flash/Flash-Q4_K_M.gguf", Context = 8192, Parallel = 1 });
            db.LocalModels.Add(new LocalModel { Name = Tiny, File = $"{Tiny}/Tiny-Q4_K_M.gguf", Context = 8192, Parallel = 1 });
            db.RemoteServers.Add(new RemoteServer
            {
                Name = "gpu2", BaseUrl = "http://engine.test/v1", ApiKeyProtected = scope.ServiceProvider.GetRequiredService<RemoteServerClient>().Protect("remote-" + "secret"),
                Models = [new RemoteModel { Remote = Far, Name = Far, Context = 8192, Parallel = 2 }],
            });
            db.SaveChanges();
        }
        var catalog = scope.ServiceProvider.GetRequiredService<ModelCatalog>();
        catalog.WritePresetsAsync().GetAwaiter().GetResult();
        catalog.SyncGatewayAsync().GetAwaiter().GetResult();
        return new Setup(f, clock, upstream, laya);
    }

    private static Task<TestBrowser> AdminAsync(Setup s) => new TestBrowser(s.App).SignedInAsync("admin", AppFixture.AdminPassword);

    private static object Office(string name, string scope, string[] models, int prewarm = 0, int finish = 0, bool loadAtOpen = true, string start = "08:00", string end = "18:00") => new
    {
        name, scope, models, windows = new[] { new { days = new[] { 1, 2, 3, 4, 5 }, start, end } }, prewarmMinutes = prewarm, finishMinutes = finish, loadAtOpen,
    };

    private static async Task<Guid> ScheduleAsync(TestBrowser admin, object body)
    {
        var res = await admin.PostAsync("/api/admin/working-hours", body);
        await StatusAssert.Is(HttpStatusCode.Created, res);
        return (await admin.JsonAsync(res)).GetProperty("id").GetGuid();
    }

    /// <summary>A person's API key, and a client of the gateway's address with it.</summary>
    private static async Task<HttpClient> ApiAsync(Setup s, TestBrowser admin)
    {
        var name = "wh" + Guid.NewGuid().ToString("N")[..8];
        var key = (await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }))).GetProperty("apiKey").GetString()!;
        var client = s.App.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
        client.DefaultRequestHeaders.Authorization = new("Bearer", key);
        return client;
    }

    private static async Task<(HttpResponseMessage Res, string Body)> SendAsync(HttpClient api, string path, string model)
    {
        var res = await api.PostAsync(new Uri(path, UriKind.Relative),
            new StringContent($$"""{"model":"{{model}}","max_tokens":20,"messages":[{"role":"user","content":"Say hi"}]}""", Encoding.UTF8, "application/json"));
        return (res, await res.Content.ReadAsStringAsync());
    }

    private static string? Header(HttpResponseMessage res, string name) => res.Headers.TryGetValues(name, out var v) ? v.Single() : null;

    private async Task LoadedAsync(Setup s, string model, string status, string what)
    {
        for (var i = 0; i < 200; i++)
        {
            await s.RoundAsync();
            if (app.Engine.StatusOf(model) == status)
            {
                return;
            }
        }
        Assert.Fail($"Never: {what} ({model} is {app.Engine.StatusOf(model)})");
    }

    private static string Iso(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task At_closing_it_unloads_and_every_way_to_it_is_refused_with_its_hours_and_it_loads_again_as_it_opens()
    {
        await using var s = New();
        var admin = await AdminAsync(s);
        using var api = await ApiAsync(s, admin);
        await s.RoundAsync();
        await ScheduleAsync(admin, Office("Office", "model", [Big]));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "/v1/chat/completions", Big)).Res.StatusCode);
        Assert.Equal("loaded", app.Engine.StatusOf(Big));

        // 18:00, before the watcher looks: refused at once, by the clock.
        s.Clock.Now = s.Clock.Now.Date.AddHours(18).ToUniversalTimeOffset();
        var opens = s.Clock.Now.AddHours(14);
        s.Upstream.Asked.Clear();
        var message = $"{Big} is outside its working hours (Office: Mon-Fri 08:00-18:00, UTC). It opens Tue {opens:yyyy-MM-dd} 08:00.";
        var (res, body) = await SendAsync(api, "/v1/chat/completions", Big);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        var error = JsonNode.Parse(body)!["error"]!;
        Assert.Equal((message, "model_out_of_hours", "503"), (error["message"]!.GetValue<string>(), error["type"]!.GetValue<string>(), error["code"]!.ToString()));
        Assert.Equal((Iso(opens), "false"), (Header(res, "x-arena-opens-at"), Header(res, "x-should-retry")));
        Assert.Equal((14 * 3600).ToString(System.Globalization.CultureInfo.InvariantCulture), Header(res, "Retry-After"));
        // Anthropic's shape, the Responses API's, and its tokens counted.
        var (claude, said) = await SendAsync(api, "/v1/messages", Big);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "false"), (claude.StatusCode, Header(claude, "x-should-retry")));
        Assert.Equal(("error", message), (JsonNode.Parse(said)!["type"]!.GetValue<string>(), JsonNode.Parse(said)!["error"]!["message"]!.GetValue<string>()));
        var responses = await api.PostAsync(new Uri("/v1/responses", UriKind.Relative), new StringContent($$"""{"model":"{{Big}}","input":"hi"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, responses.StatusCode);
        Assert.Contains(message, await responses.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await SendAsync(api, "/v1/messages/count_tokens", Big);

        // The chat, by a person (signed in again: eight idle hours ended the session).
        admin = await AdminAsync(s);
        var chat = (await admin.JsonAsync(await admin.PostAsync("/api/chat/conversations", new { model = Big, thinking = "off", tools = Array.Empty<string>() }))).GetProperty("id").GetGuid();
        Assert.Contains(message, await (await admin.PostAsync($"/api/chat/conversations/{chat}/messages", new { content = "hi" })).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        // What sends with no admission before it (agents, reviews, scheduled runs): the route and the gateway.
        var route = await Assert.ThrowsAsync<ChatGatewayException>(() => s.Get<EngineRoute>().TakeAsync(Big, null, default));
        Assert.Equal((message, 503), (route.Message, route.Status));
        var direct = await Assert.ThrowsAsync<ChatGatewayException>(() => s.Get<ModelGateway>().ChatAsync(
            new JsonObject { ["model"] = Big, ["messages"] = new JsonArray() }, new GatewayCaller("agent@example.test", new ModelSource(SourceKind.Other, (string?)null, "test")), [], default));
        Assert.Equal(message, direct.Message);
        // An admin's Load, a quick test, a load test; an engine asked to load by anything else.
        foreach (var (path, ask) in new (string, object)[]
        {
            ($"/api/admin/models/{Big}/load", new { }), ($"/api/admin/benchmarks/quick/models/{Big}", new { }),
            ("/api/admin/benchmarks/load/runs", new { model = Big, target = "engine", confirm = true, parameters = new { startUsers = 1, stepUsers = 1, maxUsers = 1, stepSeconds = 1, thinkSeconds = 0, promptTokens = 16, maxTokens = 16, stream = true, requestTimeoutSeconds = 20 } }),
        })
        {
            var no = await admin.PostAsync(path, ask);
            await StatusAssert.Is(HttpStatusCode.Conflict, no);
            Assert.Contains("is outside its working hours", await no.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        await Assert.ThrowsAsync<ModelClosedException>(() => s.Get<EngineClient>().LoadAsync(Big, default));
        Assert.Empty(s.Upstream.Asked);
        Assert.Equal(0, app.Engine.LoadsOf(Big));

        // The watcher unloads it, says so, and the engine's script leaves it out at a start.
        await LoadedAsync(s, Big, "unloaded", "unloaded at closing");
        Assert.Equal([Big], await s.OwedAsync());
        Assert.Equal((Big, message), (await s.AuditAsync("model.closed")).Select(e => (e.Target, e.Detail)).Single());
        Assert.Contains(Big, await File.ReadAllLinesAsync(Path.Combine(Config, "closed")));
        Assert.DoesNotContain(Tiny, await File.ReadAllLinesAsync(Path.Combine(Config, "closed")));
        // At night nothing loads it: neither the watcher (it is the one new chats use) nor anything that asks.
        s.Clock.Now = s.Clock.Now.AddHours(9);
        await s.RoundAsync();
        await SendAsync(api, "/v1/chat/completions", Big);
        Assert.Equal(("unloaded", 0), (app.Engine.StatusOf(Big), app.Engine.LoadsOf(Big)));
        // One the engine loaded by itself is unloaded again.
        app.Engine.Set(Big, "loaded");
        await LoadedAsync(s, Big, "unloaded", "one found loaded at night is unloaded");
        Assert.Empty(s.Upstream.Asked);

        // 08:00: it loads, nobody asking, and answers.
        s.Clock.Now = opens;
        await LoadedAsync(s, Big, "loaded", "loaded as it opened");
        await s.RoundAsync();
        Assert.Empty(await s.OwedAsync());
        Assert.Equal(Big, (await s.AuditAsync("model.opened")).Single().Target);
        Assert.DoesNotContain(Big, await File.ReadAllLinesAsync(Path.Combine(Config, "closed")));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "/v1/chat/completions", Big)).Res.StatusCode);
        // The refusals: one entry at first and one later, not one each.
        Assert.InRange((await s.AuditAsync("model.refused_closed")).Count, 1, 3);
    }

    [Fact]
    public async Task What_closing_unloaded_loads_as_it_opens_though_the_app_restarted_at_night_and_an_admins_unload_takes_that_back()
    {
        var database = "hours_" + Guid.NewGuid().ToString("N")[..8];
        var clock = new MovableClock(Monday());
        // Tiny is not the model new chats use: nothing but its closing owes it a load.
        await using (var s = New(database, clock))
        {
            var admin = await AdminAsync(s);
            await s.RoundAsync();
            await StatusAssert.Is(HttpStatusCode.Accepted, await admin.PostAsync($"/api/admin/models/{Tiny}/load"));
            await LoadedAsync(s, Tiny, "loaded", "loaded by an admin");
            await ScheduleAsync(admin, Office("Both", "group", [Tiny, Big]));
            clock.Now = clock.Now.AddHours(9);
            await LoadedAsync(s, Tiny, "unloaded", "unloaded at closing");
            await LoadedAsync(s, Big, "unloaded", "unloaded at closing");
            Assert.Equal([Big, Tiny], (await s.OwedAsync()).Order(StringComparer.Ordinal));
        }
        var loads = (app.Engine.LoadsOf(Tiny), app.Engine.LoadsOf(Big));
        clock.Now = clock.Now.AddHours(6);
        await using (var s = New(database, clock, reset: false))
        {
            await s.RoundAsync();
            Assert.Equal(loads, (app.Engine.LoadsOf(Tiny), app.Engine.LoadsOf(Big)));
            clock.Now = clock.Now.Date.AddHours(8).ToUniversalTimeOffset();
            await LoadedAsync(s, Tiny, "loaded", "loaded as it opened after a restart");
            await LoadedAsync(s, Big, "loaded", "loaded as it opened after a restart");
            // The next night an admin takes Tiny's load back.
            clock.Now = clock.Now.AddHours(12);
            await LoadedAsync(s, Tiny, "unloaded", "unloaded at closing");
            await LoadedAsync(s, Big, "unloaded", "unloaded at closing");
            var admin = await AdminAsync(s);
            Assert.True((await admin.PostAsync($"/api/admin/models/{Tiny}/unload")).IsSuccessStatusCode);
            Assert.Equal([Big], await s.OwedAsync());
            clock.Now = clock.Now.AddHours(12);
            var before = app.Engine.LoadsOf(Tiny);
            await LoadedAsync(s, Big, "loaded", "the other loads as it opens");
            await s.RoundAsync();
            Assert.Equal(before, app.Engine.LoadsOf(Tiny));
        }
    }

    [Fact]
    public async Task A_model_kept_loaded_is_not_kept_outside_its_hours_and_warms_up_before_them_with_its_requests_still_refused()
    {
        await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Config).FullName, "keep"), Big + "\n");
        await using var s = New();
        var admin = await AdminAsync(s);
        using var api = await ApiAsync(s, admin);
        await ScheduleAsync(admin, Office("Office", "all", [], prewarm: 30));
        s.Clock.Now = s.Clock.Now.Date.AddHours(20).ToUniversalTimeOffset();
        await LoadedAsync(s, Big, "unloaded", "a kept model is unloaded at closing");
        var loads = app.Engine.LoadsOf(Big);
        s.Clock.Now = s.Clock.Now.Date.AddDays(1).AddHours(7).AddMinutes(29).ToUniversalTimeOffset();
        await s.RoundAsync();
        Assert.Equal(loads, app.Engine.LoadsOf(Big));
        s.Clock.Now = s.Clock.Now.AddMinutes(1);
        await LoadedAsync(s, Big, "loaded", "warmed up half an hour before it opens");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(api, "/v1/chat/completions", Big)).Res.StatusCode);
        Assert.Empty(s.Upstream.Asked);
        // Still warm, not unloaded again; open at eight.
        await s.RoundAsync();
        Assert.Equal("loaded", app.Engine.StatusOf(Big));
        s.Clock.Now = s.Clock.Now.AddMinutes(30);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "/v1/chat/completions", Big)).Res.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public async Task An_answer_under_way_at_closing_is_cut_unless_its_schedule_gives_it_time(int minutes)
    {
        await using var s = New();
        var admin = await AdminAsync(s);
        await s.RoundAsync();
        await ScheduleAsync(admin, Office("Office", "model", [Big], finish: minutes));
        app.Engine.BusySlots[Big] = [0];
        s.Clock.Now = s.Clock.Now.Date.AddHours(18).AddMinutes(1).ToUniversalTimeOffset();
        if (minutes > 0)
        {
            await s.RoundAsync();
            Assert.Equal("loaded", app.Engine.StatusOf(Big));
            // New ones are refused all the same.
            Assert.False(s.Get<WorkingHoursBook>().IsOpen(Big));
            s.Clock.Now = s.Clock.Now.AddMinutes(minutes);
        }
        await LoadedAsync(s, Big, "unloaded", "unloaded though it answers");
    }

    [Fact]
    public async Task Not_loaded_at_opening_when_its_schedule_says_so_and_removing_the_schedule_opens_it_at_once()
    {
        await using var s = New();
        var admin = await AdminAsync(s);
        using var api = await ApiAsync(s, admin);
        await s.RoundAsync();
        await StatusAssert.Is(HttpStatusCode.Accepted, await admin.PostAsync($"/api/admin/models/{Tiny}/load"));
        await LoadedAsync(s, Tiny, "loaded", "loaded by an admin");
        // Nights only: closed from now.
        var id = await ScheduleAsync(admin, Office("Nights", "model", [Tiny], loadAtOpen: false, start: "20:00", end: "06:00"));
        await LoadedAsync(s, Tiny, "unloaded", "a schedule is in force as it is saved");
        Assert.Empty(await s.OwedAsync());
        var loads = app.Engine.LoadsOf(Tiny);
        s.Clock.Now = s.Clock.Now.AddHours(11);
        await s.RoundAsync();
        Assert.Equal(loads, app.Engine.LoadsOf(Tiny));
        s.Clock.Now = s.Clock.Now.AddHours(12);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(api, "/v1/chat/completions", Tiny)).Res.StatusCode);
        admin = await AdminAsync(s);
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"/api/admin/working-hours/{id}", UriKind.Relative)));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "/v1/chat/completions", Tiny)).Res.StatusCode);
    }

    [Fact]
    public async Task A_fallback_answers_only_while_it_is_open_itself()
    {
        await using var s = New();
        var admin = await AdminAsync(s);
        using var api = await ApiAsync(s, admin);
        await using (var scope = s.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.LocalModels.SingleAsync(m => m.Name == Big)).Fallback = Tiny;
            await db.SaveChangesAsync();
        }
        await s.RoundAsync();
        await ScheduleAsync(admin, Office("Big's", "model", [Big]));
        var tiny = await ScheduleAsync(admin, Office("Tiny's", "model", [Tiny], end: "22:00"));
        s.Clock.Now = s.Clock.Now.Date.AddHours(19).ToUniversalTimeOffset();
        await LoadedAsync(s, Big, "unloaded", "unloaded at closing");
        s.Upstream.Asked.Clear();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "/v1/chat/completions", Big)).Res.StatusCode);
        Assert.Equal([Tiny], s.Upstream.Asked.Distinct());
        // Both closed: nothing answers, and the words are about the model asked for.
        s.Upstream.Asked.Clear();
        s.Clock.Now = s.Clock.Now.AddHours(4);
        var (res, body) = await SendAsync(api, "/v1/chat/completions", Big);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Contains($"{Big} is outside its working hours (Big's", body, StringComparison.Ordinal);
        Assert.Empty(s.Upstream.Asked);
        Assert.NotEqual(Guid.Empty, tiny);
    }

    [Fact]
    public async Task Another_servers_model_is_refused_here_and_said_to_be_blocked_only_and_the_lists_and_metrics_tell_the_hours()
    {
        await using var s = New();
        var admin = await AdminAsync(s);
        using var api = await ApiAsync(s, admin);
        await s.RoundAsync();
        await ScheduleAsync(admin, Office("Office", "group", [Far, Big]));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(api, "/v1/chat/completions", Far)).Res.StatusCode);
        s.Clock.Now = s.Clock.Now.Date.AddHours(18).ToUniversalTimeOffset();
        s.Upstream.Asked.Clear();
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await SendAsync(api, "/v1/chat/completions", Far)).Res.StatusCode);
        Assert.Empty(s.Upstream.Asked);

        var listed = JsonNode.Parse(await api.GetStringAsync(new Uri("/v1/models", UriKind.Relative)))!["data"]!.AsArray().ToDictionary(m => m!["id"]!.GetValue<string>(), m => m!);
        Assert.Equal(("closed", "closed", true, Iso(s.Clock.Now.AddHours(14))), (listed[Far]["status"]!.GetValue<string>(), listed[Far]["working_hours"]!["state"]!.GetValue<string>(),
            listed[Far]["working_hours"]!["blocked_only"]!.GetValue<bool>(), listed[Far]["working_hours"]!["opens_at"]!.GetValue<string>()));
        Assert.False(listed[Big]["working_hours"]!["blocked_only"]!.GetValue<bool>());
        Assert.Null(listed[Tiny]["working_hours"]);
        Assert.NotEqual("closed", listed[Tiny]["status"]!.GetValue<string>());
        var info = JsonNode.Parse(await api.GetStringAsync(new Uri("/v1/model/info", UriKind.Relative)))!["data"]!.AsArray().Single(m => m!["model_name"]!.GetValue<string>() == Far)!;
        Assert.Equal("Mon-Fri 08:00-18:00", info["model_info"]!["working_hours"]!["windows"]!.GetValue<string>());
        admin = await AdminAsync(s);
        // The Models page's rows, the working hours page, and the chat's list.
        var rows = (await admin.JsonAsync(await admin.GetAsync("/api/admin/models"))).GetProperty("models").EnumerateArray().ToList();
        Assert.Equal([(Big, false), (Far, true)], rows.Where(r => r.TryGetProperty("hours", out var h) && h.ValueKind == JsonValueKind.Object)
            .Select(r => (r.GetProperty("name").GetString()!, r.GetProperty("hours").GetProperty("blocked_only").GetBoolean())).OrderBy(r => r.Item1, StringComparer.Ordinal));
        var page = await admin.JsonAsync(await admin.GetAsync("/api/admin/working-hours"));
        Assert.Equal("closed", page.GetProperty("schedules")[0].GetProperty("state").GetString());
        var config = await admin.JsonAsync(await admin.GetAsync("/api/chat/config"));
        Assert.Contains("is outside its working hours", config.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == Far).GetProperty("closed").GetProperty("message").GetString(),
            StringComparison.Ordinal);
        using var inside = s.App.CreateClient();
        var metrics = await inside.GetStringAsync(new Uri("/metrics", UriKind.Relative));
        Assert.Contains($"arena_model_open{{model=\"{Far}\"}} 0\n", metrics, StringComparison.Ordinal);
        Assert.Contains($"arena_model_next_change_timestamp_seconds{{model=\"{Far}\"}} {s.Clock.Now.AddHours(14).ToUnixTimeSeconds()}\n", metrics, StringComparison.Ordinal);
        Assert.DoesNotContain($"arena_model_open{{model=\"{Tiny}\"", metrics, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_most_specific_schedule_applies_whole_and_the_app_warns_of_the_models_it_needs_itself()
    {
        await using var s = New();
        var admin = await AdminAsync(s);
        var book = s.Get<WorkingHoursBook>();
        await ScheduleAsync(admin, Office("Everyone", "all", [], start: "20:00", end: "22:00"));
        Assert.False(book.IsOpen(Big));
        var group = await ScheduleAsync(admin, Office("Group", "group", [Big, Tiny]));
        Assert.Equal((true, true, false), (book.IsOpen(Big), book.IsOpen(Tiny), book.IsOpen(Far)));
        // A copy of a model (NAME@1) goes by its model's.
        Assert.True(book.IsOpen(Big + "@1"));
        var own = await ScheduleAsync(admin, Office("Own", "model", [Big], start: "01:00", end: "02:00"));
        Assert.Equal((false, true), (book.IsOpen(Big), book.IsOpen(Tiny)));
        // Off: as if it were not there.
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PatchAsync($"/api/admin/working-hours/{own}", new { enabled = false }));
        Assert.True(book.IsOpen(Big));
        Assert.Equal("Group", book.Of(Big)!.Schedule.Name);

        foreach (var (body, status, code) in new (object, HttpStatusCode, string)[]
        {
            (Office("Group 2", "group", [Tiny]), HttpStatusCode.Conflict, "taken"), (Office("All 2", "all", []), HttpStatusCode.Conflict, "taken"),
            (Office("Own 2", "model", [Big]), HttpStatusCode.Conflict, "taken"), (Office("group", "model", [Far]), HttpStatusCode.Conflict, "exists"),
            (Office("x", "model", [Far, Tiny]), HttpStatusCode.BadRequest, "models"), (Office("x", "model", ["no-such"]), HttpStatusCode.BadRequest, "models"),
            (Office("x", "team", [Far]), HttpStatusCode.BadRequest, "scope"), (Office("x", "model", [Far], finish: 61), HttpStatusCode.BadRequest, "finishMinutes"),
            (Office("x", "model", [Far], prewarm: -1), HttpStatusCode.BadRequest, "prewarmMinutes"), (Office("x", "model", [Far], start: "25:00"), HttpStatusCode.BadRequest, "time"),
            (new { name = "x", scope = "model", models = new[] { Far }, timeZone = "Mars/Olympus" }, HttpStatusCode.BadRequest, "timeZone"),
            (new { name = "x", scope = "model", models = new[] { Far }, holidays = new[] { "25.12.2027" } }, HttpStatusCode.BadRequest, "holidays"),
        })
        {
            var res = await admin.PostAsync("/api/admin/working-hours", body);
            await StatusAssert.Is(status, res);
            Assert.Contains($"\"{code}\"", await res.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        var models = (await admin.JsonAsync(await admin.GetAsync("/api/admin/working-hours"))).GetProperty("models").EnumerateArray().ToDictionary(m => m.GetProperty("name").GetString()!);
        Assert.Contains("indexing", models["nomic-embed-text"].GetProperty("neededFor").GetString(), StringComparison.Ordinal);
        Assert.Contains("Laya", models["laya"].GetProperty("neededFor").GetString(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, models[Tiny].GetProperty("neededFor").ValueKind);
        // A person without the right neither reads nor changes them.
        var name = "p" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var person = await new TestBrowser(s.App).SignedInAsync(name, made.GetProperty("password").GetString()!);
        await StatusAssert.Is(HttpStatusCode.Forbidden, await person.GetAsync("/api/admin/working-hours"));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await person.PostAsync("/api/admin/working-hours", Office("y", "model", [Far])));
        // A model removed leaves its schedules; one left with none goes.
        Assert.True((await admin.Http.DeleteAsync(new Uri($"/api/admin/models/{Big}", UriKind.Relative))).IsSuccessStatusCode);
        Assert.Equal([group], book.Schedules.Where(x => x.Scope != "all").Select(x => x.Id));
        Assert.Equal([Tiny], book.Schedules.Single(x => x.Id == group).Models);
        Assert.Equal(["Everyone", "Group", "Own"], (await s.AuditAsync("model.schedule_add")).Select(a => a.Target));
    }

    [Fact]
    public async Task The_embedder_and_Laya_outside_their_hours_are_not_asked_and_say_which_work_waits()
    {
        await using var s = New();
        var admin = await AdminAsync(s);
        await ScheduleAsync(admin, Office("Helpers", "group", ["nomic-embed-text", "laya"]));
        var embedder = s.Get<Embedder>();
        Assert.NotEmpty(await embedder.QueryAsync("hello", null, new ModelSource(SourceKind.Other, (string?)null, "test"), default));
        s.Clock.Now = s.Clock.Now.Date.AddHours(18).ToUniversalTimeOffset();
        var embed = await Assert.ThrowsAsync<EmbedderException>(() => embedder.QueryAsync("hello", null, new ModelSource(SourceKind.Other, (string?)null, "test"), default));
        Assert.Contains("nomic-embed-text is outside its working hours (Helpers: Mon-Fri 08:00-18:00, UTC)", embed.Message, StringComparison.Ordinal);
        Assert.Contains("Blocked until then: searching and indexing company knowledge", embed.Message, StringComparison.Ordinal);
        // The reranker, closed by the same hour: its own work waits, and a search keeps its order.
        await ScheduleAsync(await AdminAsync(s), Office("Ranking", "model", ["bge-reranker-v2-m3"]));
        var rank = await Assert.ThrowsAsync<InvalidDataException>(() => s.Get<Reranker>().ScoreAsync("q", ["a"], null, new ModelSource(SourceKind.Other, (string?)null, "test"), default));
        Assert.Contains("Blocked until then: ranking what a search", rank.Message, StringComparison.Ordinal);
        var laya = s.Get<LayaClient>();
        Assert.Contains("Blocked until then: the Decide tool", await laya.NotReadyAsync(default), StringComparison.Ordinal);
        await Assert.ThrowsAsync<LayaException>(() => laya.ForwardAsync(HttpMethod.Get, "/v1/models", null, default));
        // The embedder's server reads that it is to stop.
        await s.RoundAsync();
        Assert.Equal(["bge-reranker-v2-m3", "laya", "nomic-embed-text"], await File.ReadAllLinesAsync(Path.Combine(Config, "closed")));
        s.Clock.Now = s.Clock.Now.AddHours(14);
        Assert.NotEmpty(await embedder.QueryAsync("hello", null, new ModelSource(SourceKind.Other, (string?)null, "test"), default));
        await s.RoundAsync();
        Assert.Empty(await File.ReadAllTextAsync(Path.Combine(Config, "closed")));
    }

    [Fact]
    public async Task A_vllm_model_leaves_its_engines_list_at_closing_and_nothing_puts_it_back_or_wakes_it_until_it_opens()
    {
        var status = Path.Combine(_dir, "vllm-status");
        var hardware = Path.Combine(_dir, "hardware.json");
        await File.WriteAllTextAsync(hardware, $$"""{"ram_bytes": {{1L << 40}}, "gpus": [{"index": 0, "name": "GPU", "vendor": "nvidia", "backend": "cuda", "total_bytes": {{97887L << 20}}}]}""");
        var snapshot = Directory.CreateDirectory(Path.Combine(_dir, "library", "hf", "org", "flash@r")).FullName;
        await File.WriteAllTextAsync(Path.Combine(snapshot, "config.json"), """{"num_hidden_layers":4,"num_attention_heads":4,"num_key_value_heads":4,"head_dim":64,"max_position_embeddings":131072}""");
        await File.WriteAllTextAsync(Path.Combine(snapshot, "model.safetensors"), "w");
        var clock = new MovableClock(Monday());
        var vllm = new FakeVllm(Path.Combine(Config, "vllm"), Path.Combine(status, "vllm")) { Clock = clock };
        await using var s = New(at: clock, more: new() { ["Engine:VllmStatusDir"] = status, ["Engine:HardwareFile"] = hardware, ["Engine:ImageReserveBytes"] = "0" },
            services: x => x.AddHttpClient(VllmBackend.Client).ConfigurePrimaryHttpMessageHandler(() => vllm));
        await using (var scope = s.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.LocalModels.Add(new LocalModel { Name = "flash", File = "hf/org/flash@r", EngineKind = EngineKinds.Vllm, KvType = "fp8", Context = 8192, Parallel = 8, Devices = "0" });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<ModelCatalog>().WriteVllmPresetsAsync();
        }
        var backend = s.Get<VllmBackends>().All[0];
        async Task SeenAsync(Func<bool> check, string what)
        {
            for (var i = 0; !check(); i++)
            {
                Assert.True(i < 200, $"Never: {what}");
                vllm.Tick();
                await s.RoundAsync();
            }
        }
        var state = s.Get<EngineState>();
        // The supervisor writes its heartbeat on a tick: without one a load finds no engine (a status that is already "unloaded" ends the wait above before any tick).
        vllm.Tick();
        await SeenAsync(() => state.StatusOf("flash") == "unloaded", "listed");
        await ScheduleAsync(await AdminAsync(s), Office("Office", "model", ["flash"]));
        await s.Get<EngineClient>().LoadAsync("flash", default);
        await SeenAsync(() => state.StatusOf("flash") == "loaded", "loaded in its hours");
        s.Clock.Now = s.Clock.Now.Date.AddHours(18).ToUniversalTimeOffset();
        await SeenAsync(() => state.StatusOf("flash") == "unloaded", "unloaded at closing");
        Assert.Empty(backend.Desired());
        await Assert.ThrowsAsync<ModelClosedException>(() => backend.LoadAsync("flash", default));
        await Assert.ThrowsAsync<ModelClosedException>(() => backend.SleepAsync("flash", false, default));
        await s.RoundAsync();
        Assert.Empty(backend.Desired());
        s.Clock.Now = s.Clock.Now.AddHours(14);
        await SeenAsync(() => state.StatusOf("flash") == "loaded", "loaded as it opened");
    }

    [Fact]
    public async Task A_load_test_under_way_ends_as_the_models_hours_do()
    {
        await using var s = New();
        var admin = await AdminAsync(s);
        await ScheduleAsync(admin, Office("Office", "model", [Big]));
        var sent = 0;
        var target = new OpenHoursTarget(new Counting(() => sent++), Big, s.Get<WorkingHoursBook>());
        await target.SendAsync(new LoadCall("hi", 8, true), () => { }, default);
        s.Clock.Now = s.Clock.Now.Date.AddHours(18).ToUniversalTimeOffset();
        await Assert.ThrowsAsync<ModelClosedException>(() => target.SendAsync(new LoadCall("hi", 8, true), () => { }, default));
        Assert.Equal(1, sent);
    }

    private sealed class Counting(Action sent) : ILoadTarget
    {
        public Task<LoadReply> SendAsync(LoadCall request, Action firstToken, CancellationToken ct)
        {
            sent();
            return Task.FromResult(new LoadReply(1));
        }
    }
}

internal static class UtcDates
{
    /// <summary>A wall-clock moment taken as UTC's.</summary>
    public static DateTimeOffset ToUniversalTimeOffset(this DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), TimeSpan.Zero);
}
