// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text;
using System.Text.Json;
using Llm.Api.Gateway;
using Llm.Api.Studio;
using Llm.Core.Chat;
using Llm.Core.Code;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Model use: what every request to a model was for, over the whole way (a chat, an assistant, an automation, a key); who may
/// read it and where it links to; and that nobody's words, no key and no error's text is in it.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class ModelUseTests(AppFixture app)
{
    private sealed record Person(TestBrowser Browser, Guid Id, string Name, string Email, string Key);

    private WebApplicationFactory<Program> NewApp() =>
        app.Create(app.ConnectionStringFor("modeluse_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>());

    private static async Task<Person> PersonAsync(TestBrowser admin, WebApplicationFactory<Program> f)
    {
        var name = "mu" + Guid.NewGuid().ToString("N")[..10];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test", displayName = "Person " + name }));
        return new(await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!), made.GetProperty("id").GetGuid(), name, $"{name}@example.test", made.GetProperty("apiKey").GetString()!);
    }

    private static async Task<string> ReadAsync(TestBrowser b, string path)
    {
        var res = await b.GetAsync(path);
        await StatusAssert.Is(HttpStatusCode.OK, res);
        return await res.Content.ReadAsStringAsync();
    }

    private static async Task<List<JsonElement>> RowsAsync(TestBrowser b, string path) =>
        [.. JsonDocument.Parse(await ReadAsync(b, path)).RootElement.GetProperty("items").EnumerateArray()];

    private static string? Text(JsonElement row, string name) => row.GetProperty(name).GetString();

    private static string? To(JsonElement row) => row.GetProperty("link") is { ValueKind: JsonValueKind.Object } link ? link.GetProperty("to").GetString() : null;

    private static async Task<Guid> ChatAsync(TestBrowser b, string words, Guid? assistant = null)
    {
        var chat = (await b.JsonAsync(await b.PostAsync("/api/chat/conversations", new { assistantId = assistant }))).GetProperty("id").GetGuid();
        var res = await b.PostAsync($"/api/chat/conversations/{chat}/messages", new { content = words });
        await StatusAssert.Is(HttpStatusCode.OK, res);
        await res.Content.LoadIntoBufferAsync();
        return chat;
    }

    private static async Task<HttpResponseMessage> KeyAsync(WebApplicationFactory<Program> f, string key, string words, params (string Header, string Value)[] headers)
    {
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri("/v1/chat/completions", UriKind.Relative))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { model = "Qwen3.8-Flash-Next", messages = new[] { new { role = "user", content = words } } }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new("Bearer", key);
        foreach (var (header, value) in headers)
        {
            req.Headers.TryAddWithoutValidation(header, value);
        }
        var res = await client.SendAsync(req);
        await res.Content.ReadAsStringAsync();
        return res;
    }

    private static GatewayRequest Line(Person p, SourceKind kind, string reference = "", string name = "", DateTimeOffset? at = null) => new()
    {
        StartedAt = at ?? DateTimeOffset.UtcNow.AddMinutes(-5), EndedAt = at ?? DateTimeOffset.UtcNow.AddMinutes(-5), DurationMs = 100, Surface = "app", Call = "chat", Protocol = GatewayRequest.Internal,
        CreditKind = "chat", Person = p.Email, UserId = p.Id, Model = "Qwen3.8-Flash-Next", PromptTokens = 10, CompletionTokens = 5, Status = GatewayRequest.Done, HttpStatus = 200,
        SourceKind = kind, SourceRef = reference, SourceName = name,
    };

    private static async Task AddAsync(WebApplicationFactory<Program> f, params object[] rows)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private static object Flow(string words) => new { trigger = new { kind = "manual" }, steps = new object[] { new { id = "ask", kind = "ask", prompt = words } } };

    [Fact]
    public async Task Each_request_says_what_it_was_for_and_an_agent_and_an_automation_show_their_own()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (ana, ben) = (await PersonAsync(admin, f), await PersonAsync(admin, f));
        // Two agents of one name: a history is the agent's, not the name's.
        async Task<Guid> Agent(TestBrowser b) => (await b.JsonAsync(await b.PostAsync("/api/assistants", new { name = "Helper", instructions = "Help." }))).GetProperty("id").GetGuid();
        var (agent, twin) = (await Agent(ana.Browser), await Agent(ana.Browser));
        var (plain, helped, other) = (await ChatAsync(ana.Browser, "Good morning"), await ChatAsync(ana.Browser, "Help me", agent), await ChatAsync(ana.Browser, "And me", twin));
        var flow = (await ana.Browser.JsonAsync(await ana.Browser.PostAsync("/api/studio", new { name = "Morning notes", flow = Flow("Write the notes") }))).GetProperty("workflow").GetProperty("id").GetGuid();
        var run = (await ana.Browser.JsonAsync(await ana.Browser.PostAsync($"/api/studio/{flow}/run", new { text = "" }))).GetProperty("id").GetGuid();
        await f.Services.GetRequiredService<StudioRuns>().Finished(run).WaitAsync(TimeSpan.FromSeconds(30));
        // A key that says it is that run, or that chat: its word, so it is in neither's history.
        await StatusAssert.Is(HttpStatusCode.OK, await KeyAsync(f, ben.Key, "hello", ("X-Arena-Source", "automation"), ("X-Arena-Session", run.ToString())));
        await StatusAssert.Is(HttpStatusCode.OK, await KeyAsync(f, ben.Key, "hello", ("X-Arena-Source", "agent"), ("X-Arena-Session", helped.ToString()), ("X-Arena-Agent", "Helper")));
        await StatusAssert.Is(HttpStatusCode.OK, await KeyAsync(f, ben.Key, "hello"));
        await f.Services.GetRequiredService<ModelGateway>().FlushAsync(default);

        var mine = await RowsAsync(ana.Browser, "/api/usage/model-use");
        JsonElement Of(Guid reference, string kind) => mine.First(r => Text(r, "ref") == reference.ToString() && Text(r, "kind") == kind);
        Assert.Equal(("", $"/chat/{plain}"), (Text(Of(plain, "chat"), "name"), To(Of(plain, "chat"))));
        Assert.Equal(("Helper", $"/chat/{helped}"), (Text(Of(helped, "agent"), "name"), To(Of(helped, "agent"))));
        Assert.Equal(("Morning notes", $"/studio/{flow}?run={run}"), (Text(Of(run, "workflow"), "name"), To(Of(run, "workflow"))));
        Assert.DoesNotContain(mine, r => Text(r, "kind") == "unknown");

        // The agent's history: its chats, and no others'.
        var history = JsonDocument.Parse(await ReadAsync(ana.Browser, $"/api/assistants/{agent}/history")).RootElement;
        Assert.False(history.GetProperty("everyone").GetBoolean());
        Assert.All(history.GetProperty("items").EnumerateArray(), r => Assert.Equal(helped.ToString(), Text(r, "ref")));
        Assert.Equal(history.GetProperty("items").GetArrayLength(), history.GetProperty("totals").GetProperty("requests").GetInt32());
        Assert.True(history.GetProperty("totals").GetProperty("promptTokens").GetInt64() > 0);
        Assert.NotEqual(Guid.Empty, other);
        await StatusAssert.Is(HttpStatusCode.NotFound, await ben.Browser.GetAsync($"/api/assistants/{agent}/history"));

        // The automation's: its run, for its owner alone.
        var runs = await RowsAsync(ana.Browser, $"/api/studio/{flow}/history");
        Assert.NotEmpty(runs);
        Assert.All(runs, r => Assert.Equal((run.ToString(), "workflow"), (Text(r, "ref"), Text(r, "kind"))));
        await StatusAssert.Is(HttpStatusCode.NotFound, await ben.Browser.GetAsync($"/api/studio/{flow}/history"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.GetAsync($"/api/studio/{flow}/history"));

        // What a key says is shown as said, with no link to what is not its person's; one that says nothing says so.
        var bens = await RowsAsync(ben.Browser, "/api/usage/model-use");
        Assert.Equal(["agent", "api-key", "automation"], bens.Select(r => Text(r, "kind")).Order(StringComparer.Ordinal));
        Assert.All(bens, r => Assert.Null(To(r)));
        Assert.False(bens.Single(r => Text(r, "kind") == "api-key").GetProperty("sourceSent").GetBoolean());
        Assert.True(bens.Single(r => Text(r, "kind") == "agent").GetProperty("sourceSent").GetBoolean());
    }

    [Fact]
    public async Task Everyones_is_a_reviewers_alone_and_audited_and_a_person_sees_only_their_own()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (ana, ben) = (await PersonAsync(admin, f), await PersonAsync(admin, f));
        await AddAsync(f, Line(ana, SourceKind.Chat, name: "Anas"), Line(ben, SourceKind.Meeting, name: "Bens"));

        foreach (var path in new[] { "/api/admin/requests/model-use", "/api/admin/requests/model-use/names" })
        {
            await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.Browser.GetAsync(path));
            await StatusAssert.Is(HttpStatusCode.Unauthorized, await new TestBrowser(f).GetAsync(path));
        }
        // Asking for another's gets one's own all the same.
        foreach (var asked in new[] { "", $"?person={ben.Name}", $"?userId={ben.Id}", $"?person={ben.Email}" })
        {
            var body = await ReadAsync(ana.Browser, "/api/usage/model-use" + asked);
            Assert.Contains("Anas", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Bens", body, StringComparison.Ordinal);
            Assert.DoesNotContain(ben.Name, body, StringComparison.Ordinal);
        }

        var all = await RowsAsync(admin, "/api/admin/requests/model-use");
        Assert.Equal(new[] { ana.Name, ben.Name }.Order(), all.Select(r => r.GetProperty("person").GetProperty("userName").GetString()).Order());
        foreach (var named in new[] { ben.Name, ben.Email })
        {
            Assert.Equal("Bens", Text(Assert.Single(await RowsAsync(admin, $"/api/admin/requests/model-use?person={named}&kind=meeting")), "name"));
        }
        var audit = (await admin.JsonAsync(await admin.GetAsync("/api/admin/audit?action=requests.viewed"))).EnumerateArray().Select(a => Text(a, "detail")).ToList();
        Assert.Contains(audit, d => d!.Contains($"model use; source meeting; person {ben.Name}", StringComparison.Ordinal) && d.EndsWith("1 shown", StringComparison.Ordinal));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.GetAsync("/api/admin/requests/model-use?person=nobody-here"));
    }

    [Fact]
    public async Task It_is_filtered_paged_and_totalled()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var ana = await PersonAsync(admin, f);
        // 120 at one moment: a page ends within it, and none is shown twice or left out.
        var at = DateTimeOffset.UtcNow.AddHours(-1);
        var lines = Enumerable.Range(0, 120).Select(_ => Line(ana, SourceKind.Automation, name: "Nightly", at: at)).ToList();
        var failed = Line(ana, SourceKind.Review, name: "Code review", at: at.AddMinutes(1));
        (failed.Status, failed.Model, failed.Cost) = (GatewayRequest.Failed, "other-model", 2.5m);
        var old = Line(ana, SourceKind.Deck, at: at.AddDays(-20));
        await AddAsync(f, [.. lines, failed, old]);

        var seen = new List<Guid>();
        string? next = null;
        var pages = 0;
        do
        {
            var page = JsonDocument.Parse(await ReadAsync(ana.Browser, $"/api/usage/model-use?kind=automation&before={next}")).RootElement;
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));
            // The totals are the whole filter's, with the first page only.
            Assert.Equal(pages == 0 ? JsonValueKind.Object : JsonValueKind.Null, page.GetProperty("totals").ValueKind);
            if (pages++ == 0)
            {
                Assert.Equal(120, page.GetProperty("totals").GetProperty("requests").GetInt32());
            }
            next = page.GetProperty("next").GetString();
        }
        while (next is not null);
        Assert.Equal(3, pages);
        Assert.Equal(lines.Select(l => l.Id).Order(), seen.Order());

        foreach (var q in new[] { "kind=review", "name=Code%20review", "model=other-model", "status=failed", $"from={Uri.EscapeDataString(at.AddSeconds(30).ToString("O"))}" })
        {
            Assert.Equal(failed.Id, Assert.Single(await RowsAsync(ana.Browser, "/api/usage/model-use?" + q)).GetProperty("id").GetGuid());
        }
        // The last week, unless it says another time.
        Assert.Empty(await RowsAsync(ana.Browser, "/api/usage/model-use?kind=deck"));
        Assert.Single(await RowsAsync(ana.Browser, $"/api/usage/model-use?kind=deck&from={Uri.EscapeDataString(at.AddDays(-30).ToString("O"))}"));
        var totals = JsonDocument.Parse(await ReadAsync(ana.Browser, "/api/usage/model-use")).RootElement.GetProperty("totals");
        Assert.Equal((121, 1, 2.5m), (totals.GetProperty("requests").GetInt32(), totals.GetProperty("failed").GetInt32(), totals.GetProperty("cost").GetDecimal()));
        Assert.Equal(["review", "automation"], totals.GetProperty("kinds").EnumerateArray().Select(k => Text(k, "kind")));

        Assert.Equal(["Nightly", "Code review"], JsonDocument.Parse(await ReadAsync(admin, "/api/admin/requests/model-use/names")).RootElement.EnumerateArray().Select(n => n.GetString()));
        Assert.Equal(["Code review"], JsonDocument.Parse(await ReadAsync(admin, "/api/admin/requests/model-use/names?kind=review")).RootElement.EnumerateArray().Select(n => n.GetString()));
        foreach (var wrong in new[] { "kind=nonsense", "status=nonsense", "before=nonsense", "before=99999999999999999999_x", "from=2026-12-02T00:00:00Z&to=2026-12-01T00:00:00Z" })
        {
            await StatusAssert.Is(HttpStatusCode.BadRequest, await ana.Browser.GetAsync("/api/usage/model-use?" + wrong));
        }
    }

    [Fact]
    public async Task A_link_goes_only_to_what_the_viewer_may_open()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (ana, ben) = (await PersonAsync(admin, f), await PersonAsync(admin, f));
        var chat = new Conversation { UserId = ana.Id, Model = "Qwen3.8-Flash-Next" };
        var fix = new CodeFix { UserId = ana.Id, Project = "group/app", Branch = "main", BaseSha = "abc", Title = "Fix", Ask = "Fix it", Source = "ask", Model = "Qwen3.8-Flash-Next" };
        var bench = Guid.NewGuid();
        await AddAsync(f, chat, fix);
        // Code Arena's session is the chat it keeps here: a link for its own person, none for another who names it.
        var arena = Line(ana, SourceKind.CodeArena, $"{chat.Id}/job-1");
        arena.KeyHash = "hash";
        var taken = Line(ben, SourceKind.CodeArena, chat.Id.ToString());
        taken.KeyHash = "hash";
        // A session with an id of its own, whose request's tags named the chat.
        var tagged = Line(ana, SourceKind.ApiKey, "session-7");
        (tagged.KeyHash, tagged.ConversationId) = ("hash", chat.Id);
        // Written as another's, which the app never does: a link is checked against the thing's owner, not the row's.
        await AddAsync(f, arena, taken, tagged, Line(ana, SourceKind.Chat, chat.Id.ToString()), Line(ana, SourceKind.Agent, fix.Id.ToString(), "Fix it"), Line(ana, SourceKind.Benchmark, bench.ToString()),
            Line(ben, SourceKind.Judge, chat.Id.ToString()), Line(ben, SourceKind.Agent, fix.Id.ToString()));

        var anas = await RowsAsync(ana.Browser, "/api/usage/model-use");
        string? Kind(List<JsonElement> rows, string kind) => To(rows.Single(r => Text(r, "kind") == kind));
        Assert.Equal($"/chat/{chat.Id}", Kind(anas, "api-key"));
        Assert.Equal(($"/chat/{chat.Id}", $"/chat/{chat.Id}", $"/code/fixes/{fix.Id}", null), (Kind(anas, "chat"), Kind(anas, "code-arena"), Kind(anas, "agent"), Kind(anas, "benchmark")));
        Assert.All(await RowsAsync(ben.Browser, "/api/usage/model-use"), r => Assert.Null(To(r)));
        var reviewed = await RowsAsync(admin, $"/api/admin/requests/model-use?person={ana.Name}");
        // A reviewer: in the log, where the look is audited, not the chat itself; the fix is not theirs to open.
        Assert.Equal(($"/admin/requests?run={chat.Id}", null, "/admin/benchmarks"), (Kind(reviewed, "chat"), Kind(reviewed, "agent"), Kind(reviewed, "benchmark")));
        Assert.Null(Kind(await RowsAsync(admin, $"/api/admin/requests/model-use?person={ben.Name}"), "code-arena"));

        // A chat its person deleted, kept for a legal hold: no link for them, and the log for a reviewer.
        await using (var scope = f.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Conversations.Where(c => c.Id == chat.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.DeletedAt, DateTimeOffset.UtcNow));
        }
        Assert.Null(Kind(await RowsAsync(ana.Browser, "/api/usage/model-use"), "chat"));
        Assert.Equal($"/admin/requests?run={chat.Id}", Kind(await RowsAsync(admin, $"/api/admin/requests/model-use?person={ana.Name}"), "chat"));
    }

    [Fact]
    public async Task A_comparison_not_voted_on_yet_stays_blind_to_its_person_whatever_they_filter_by()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var ana = await PersonAsync(admin, f);
        var chat = new Conversation { UserId = ana.Id, Model = "Qwen3.8-Flash-Next" };
        await AddAsync(f, chat);
        var match = new ArenaMatch { UserId = ana.Id, ConversationId = chat.Id, ModelA = "left-model", ModelB = "right-model", CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2) };
        var (before, a) = (Line(ana, SourceKind.Chat, chat.Id.ToString()), Line(ana, SourceKind.Chat, chat.Id.ToString(), at: DateTimeOffset.UtcNow.AddMinutes(-1)));
        (a.Model, a.Cost) = ("left-model", 7);
        await AddAsync(f, match, before, a);

        foreach (var q in new[] { "", "?model=left-model", "?model=right-model" })
        {
            var body = await ReadAsync(ana.Browser, "/api/usage/model-use" + q);
            Assert.DoesNotContain("left-model", body, StringComparison.Ordinal);
            var found = JsonDocument.Parse(body).RootElement;
            Assert.Equal((q.Length == 0 ? 1 : 0, 0m, 1), (found.GetProperty("items").GetArrayLength(), found.GetProperty("totals").GetProperty("cost").GetDecimal(), found.GetProperty("blind").GetInt32()));
        }
        // Anyone else who may see it, sees it; and so does the person once they vote.
        Assert.Single(await RowsAsync(admin, "/api/admin/requests/model-use?model=left-model"));
        await using (var scope = f.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().ArenaMatches.ExecuteUpdateAsync(s => s.SetProperty(m => m.Vote, "a"));
        }
        Assert.Single(await RowsAsync(ana.Browser, "/api/usage/model-use?model=left-model"));
    }

    [Fact]
    public async Task Core_Intel_tells_its_own_embedding_requests_with_its_credential_alone()
    {
        var name = "nomic-" + Guid.NewGuid().ToString("N")[..8];
        var inside = app.Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://app:8080") });
        async Task<HttpResponseMessage> TellAsync(object body, string? credential = FakeCoreIntel.ChatToken, string? through = null)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/authz/embeddings", UriKind.Relative)) { Content = System.Net.Http.Json.JsonContent.Create(body) };
            if (credential is not null)
            {
                req.Headers.Authorization = new("Bearer", credential);
            }
            if (through is not null)
            {
                req.Headers.Add("X-Real-Ip", through);
            }
            return await inside.SendAsync(req);
        }
        object Lines(int n) => new { model = name, address = "http://embed:8080", lines = Enumerable.Range(0, n).Select(i => new { at = DateTimeOffset.UtcNow.AddSeconds(-30), ms = 250, tokens = 40, estimated = false, http = i == 0 ? 200 : 0 }) };

        await StatusAssert.Is(HttpStatusCode.Unauthorized, await TellAsync(Lines(2), null));
        await StatusAssert.Is(HttpStatusCode.Unauthorized, await TellAsync(Lines(2), "wrong"));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await TellAsync(Lines(2), through: "10.0.0.9"));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await TellAsync(Lines(501)));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await TellAsync(new { model = name }));
        await StatusAssert.Is(HttpStatusCode.NoContent, await TellAsync(Lines(2)));
        await app.Factory.Services.GetRequiredService<ModelGateway>().FlushAsync(default);

        var admin = await new TestBrowser(app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);
        var rows = await RowsAsync(admin, $"/api/admin/requests/model-use?model={name}");
        Assert.Equal(["done", "failed"], rows.Select(r => Text(r, "status")).Order(StringComparer.Ordinal));
        Assert.All(rows, r => Assert.Equal(("embedding-build", "Code index", "embedding", 250, JsonValueKind.Null),
            (Text(r, "kind"), Text(r, "name"), Text(r, "call"), r.GetProperty("durationMs").GetInt32(), r.GetProperty("person").ValueKind)));
    }

    [Fact]
    public async Task Nobodys_words_no_key_and_no_secret_is_ever_in_it()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var ana = await PersonAsync(admin, f);
        const string asked = "zebrafinch-question", instructions = "quokka-instructions", failure = "axolotl-error";
        // Made here, so this file holds nothing that looks like one.
        var secret = "gh" + "p_" + string.Concat(Enumerable.Repeat("a1B2", 9));
        var agent = (await ana.Browser.JsonAsync(await ana.Browser.PostAsync("/api/assistants", new { name = "Helper", instructions }))).GetProperty("id").GetGuid();
        var chat = await ChatAsync(ana.Browser, asked, agent);
        // One the safeguards refuse, whose reason repeats it.
        await StatusAssert.Is(HttpStatusCode.BadRequest, await ana.Browser.PostAsync($"/api/chat/conversations/{chat}/messages", new { content = $"{asked} {secret}" }));
        await KeyAsync(f, ana.Key, $"{asked} {secret}");
        await ana.Browser.PatchAsync($"/api/chat/conversations/{chat}", new { title = asked + "-title" });
        var flow = (await ana.Browser.JsonAsync(await ana.Browser.PostAsync("/api/studio", new { name = "Notes", flow = Flow(asked) }))).GetProperty("workflow").GetProperty("id").GetGuid();
        var run = (await ana.Browser.JsonAsync(await ana.Browser.PostAsync($"/api/studio/{flow}/run", new { text = asked }))).GetProperty("id").GetGuid();
        await f.Services.GetRequiredService<StudioRuns>().Finished(run).WaitAsync(TimeSpan.FromSeconds(30));
        await KeyAsync(f, ana.Key, asked, ("X-Arena-Source", "agent"), ("X-Arena-Session", secret), ("X-Arena-Agent", secret), ("X-Arena-Job", secret), ("X-Arena-Memory", $"{secret},{asked}"));
        // An engine's error may repeat what it was given.
        var broken = Line(ana, SourceKind.Chat, chat.ToString());
        (broken.Status, broken.Error, broken.KeyAlias) = (GatewayRequest.Failed, $"{failure}: {asked}", "app-alias-wombat");
        await AddAsync(f, broken);
        await f.Services.GetRequiredService<ModelGateway>().FlushAsync(default);

        string hash;
        await using (var scope = f.Services.CreateAsyncScope())
        {
            hash = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().GatewayRequests.Where(r => r.KeyHash != null).Select(r => r.KeyHash).FirstAsync())!;
        }
        var read = new List<string>();
        foreach (var path in new[] { "/api/admin/requests/model-use", "/api/admin/requests/model-use/names", "/api/admin/requests/model-use?status=failed", $"/api/assistants/{agent}/history" })
        {
            read.Add(await ReadAsync(path.Contains("assistants", StringComparison.Ordinal) ? ana.Browser : admin, path));
        }
        read.Add(await ReadAsync(ana.Browser, "/api/usage/model-use"));
        read.Add(await ReadAsync(ana.Browser, $"/api/studio/{flow}/history"));
        // There is something to look through: the chat, the run, the key's and the failed one.
        Assert.Equal(["agent", "chat", "workflow"], JsonDocument.Parse(read[0]).RootElement.GetProperty("items").EnumerateArray().Select(r => Text(r, "kind")).Distinct().Order(StringComparer.Ordinal).Where(k => k is "agent" or "chat" or "workflow"));
        foreach (var body in read)
        {
            foreach (var never in new[] { asked, instructions, failure, secret, secret[..12], "wombat", hash, ana.Key })
            {
                Assert.DoesNotContain(never, body, StringComparison.OrdinalIgnoreCase);
            }
        }
        // Nor what is kept: the three columns themselves.
        await using var check = f.Services.CreateAsyncScope();
        var kept = await check.ServiceProvider.GetRequiredService<AppDbContext>().GatewayRequests.AsNoTracking().Select(r => r.SourceRef + "|" + r.SourceName).ToListAsync();
        Assert.All(kept, k => Assert.DoesNotContain(asked, k, StringComparison.Ordinal));
        Assert.All(kept, k => Assert.DoesNotContain(secret[..12], k, StringComparison.Ordinal));
        // And its fields are these: a new one is looked at here before it is shown ("memories": ids of approved company memories, never their words).
        Assert.Equal(["at", "cachedTokens", "call", "completionTokens", "cost", "durationMs", "estimated", "fallbackFrom", "firstTokenMs", "httpStatus", "id", "kind", "link", "memories", "model", "name", "person",
            "promptTokens", "ref", "refusal", "sourceSent", "status", "surface"],
            JsonDocument.Parse(read[0]).RootElement.GetProperty("items")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }
}
