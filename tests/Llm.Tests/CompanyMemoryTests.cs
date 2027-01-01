// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Llm.Api.Chat;
using Llm.Api.Company;
using Llm.Api.Gateway;
using Llm.Core.Access;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Llm.Tests;

/// <summary>
/// The company's memory: nothing is served that an admin did not approve, nor to anyone outside its scope, nor while it is off;
/// a secret is never kept; and a person's own memories, and what they took back, are seen by nobody else anywhere.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class CompanyMemoryTests(AppFixture app)
{
    private const string Arena = "/api/code-arena/company-memory", Mine = "/api/account/company-memory", Admin = "/api/admin/company-memory";

    private sealed record Who(TestBrowser Web, HttpClient Key, string ApiKey, Guid Id, string Name);

    private sealed record World(WebApplicationFactory<Program> App, MovableClock Clock, TestBrowser Admin) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private async Task<World> NewAsync(string mode = "approval")
    {
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        var f = app.Create(app.ConnectionStringFor("cmem_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["CoreIntel:GitlabUrl"] = "https://gitlab.test" }, s => s.AddSingleton<TimeProvider>(clock));
        var w = new World(f, clock, await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword));
        await PolicyAsync(w, new { mode });
        return w;
    }

    private static async Task<JsonElement> PolicyAsync(World w, object policy) => await w.Admin.JsonAsync(await PutAsync(w.Admin, $"{Admin}/policy", policy));

    private static async Task<HttpResponseMessage> PutAsync(TestBrowser b, string path, object body)
    {
        var res = await b.Http.PutAsJsonAsync(new Uri(path, UriKind.Relative), body);
        return res;
    }

    private static Task<HttpResponseMessage> DeleteAsync(TestBrowser b, string path) => b.Http.DeleteAsync(new Uri(path, UriKind.Relative));

    /// <param name="shares">They turned sharing on, for themselves and their agents.</param>
    private static async Task<Who> PersonAsync(World w, bool shares = true)
    {
        var name = "cy" + Guid.NewGuid().ToString("N")[..8];
        var made = await w.Admin.JsonAsync(await w.Admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var key = made.GetProperty("apiKey").GetString()!;
        var http = w.App.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{AppFixture.Domain}"), AllowAutoRedirect = false, HandleCookies = false });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        http.DefaultRequestHeaders.Add("X-Requested-With", "code-arena");
        var who = new Who(await new TestBrowser(w.App).SignedInAsync(name, made.GetProperty("password").GetString()!), http, key, made.GetProperty("id").GetGuid(), name);
        if (shares)
        {
            await StatusAssert.Is(HttpStatusCode.OK, await PutAsync(who.Web, $"{Mine}/switches", new { share = true, agentShare = true }));
        }
        return who;
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage res) => JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement;

    private static Task<HttpResponseMessage> ShareAsync(Who who, string text, string scope = "person", string project = "", string sourceId = "", string[]? tags = null, string? agent = null, string? team = null) =>
        who.Key.PostAsJsonAsync(new Uri(Arena, UriKind.Relative), new { text, tags = tags ?? [], scope, project, sourceId, agent, team });

    private static async Task<string> SharedAsync(Who who, string text, string scope = "person", string project = "", string sourceId = "", string[]? tags = null, string? agent = null, string? team = null)
    {
        var res = await ShareAsync(who, text, scope, project, sourceId, tags, agent, team);
        await StatusAssert.Is(HttpStatusCode.Created, res);
        var made = await ReadAsync(res);
        Assert.Equal("proposed", made.GetProperty("state").GetString());
        return made.GetProperty("id").GetString()!;
    }

    private static async Task ApproveAsync(World w, string id, int version = 1)
    {
        // One after another: the list goes in the order of their approval.
        w.Clock.Now = w.Clock.Now.AddSeconds(1);
        await StatusAssert.Is(HttpStatusCode.OK, await w.Admin.PostAsync($"{Admin}/{id}/approve", new { version }));
    }

    private static async Task<string> ApprovedAsync(World w, Who who, string text, string scope = "person", string project = "", string[]? tags = null, string? team = null)
    {
        var id = await SharedAsync(who, text, scope, project, tags: tags, team: team);
        await ApproveAsync(w, id);
        return id;
    }

    private static async Task<JsonElement> ListAsync(Who who, string query = "") => await ReadAsync(await who.Key.GetAsync(new Uri(Arena + query, UriKind.Relative)));

    private static async Task<List<string>> TextsAsync(Who who, string query = "") => [.. (await ListAsync(who, query)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("text").GetString()!)];

    /// <summary>What stands in the place of what memory said, for anyone but its person.</summary>
    private const string PrivateMark = "s memory: not shown to others";

    private static async Task<string> OkAsync(HttpResponseMessage res)
    {
        await StatusAssert.Is(HttpStatusCode.OK, res);
        return await res.Content.ReadAsStringAsync();
    }

    private static async Task RefusedAsync(string blocked, HttpResponseMessage res)
    {
        await StatusAssert.Is(HttpStatusCode.UnprocessableEntity, res);
        var said = await ReadAsync(res);
        Assert.Equal(blocked, said.GetProperty("blocked").GetString());
        Assert.NotEqual("", said.GetProperty("why").GetString());
    }

    private static async Task<T> DbAsync<T>(World w, Func<AppDbContext, Task<T>> read)
    {
        using var scope = w.App.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static Task<int> AddAsync(World w, params object[] rows) => DbAsync(w, async db =>
    {
        db.AddRange(rows);
        return await db.SaveChangesAsync();
    });

    private static async Task<Guid> GroupAsync(World w, string name, params Guid[] members)
    {
        var id = (await w.Admin.JsonAsync(await w.Admin.PostAsync("/api/admin/groups", new { name }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await w.Admin.PostAsync($"/api/admin/groups/{id}/members", new { userIds = members }));
        return id;
    }

    private static async Task<List<string>> AskAsync(Who who, string words, Guid? chat = null)
    {
        var id = chat ?? (await who.Web.JsonAsync(await who.Web.PostAsync("/api/chat/conversations", new { }))).GetProperty("id").GetGuid();
        var res = await who.Web.PostAsync($"/api/chat/conversations/{id}/messages", new { content = words });
        var said = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, said);
        return [id.ToString(), said];
    }

    private static Task<HttpResponseMessage> GatewayAsync(World w, Who who, string words, string memories)
    {
        var client = w.App.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
        var req = new HttpRequestMessage(HttpMethod.Post, new Uri("/v1/chat/completions", UriKind.Relative))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { model = "Qwen3.8-Flash-Next", messages = new[] { new { role = "user", content = words } } }), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new("Bearer", who.ApiKey);
        req.Headers.Add(KeySource.MemoryHeader, memories);
        return client.SendAsync(req);
    }

    private static async Task<string> ZipAsync(HttpResponseMessage res)
    {
        await StatusAssert.Is(HttpStatusCode.OK, res);
        await using var zip = new ZipArchive(new MemoryStream(await res.Content.ReadAsByteArrayAsync()), ZipArchiveMode.Read);
        var all = new StringBuilder();
        foreach (var e in zip.Entries)
        {
            using var reader = new StreamReader(await e.OpenAsync());
            all.Append(await reader.ReadToEndAsync());
        }
        return all.ToString();
    }

    [Fact]
    public async Task It_is_off_until_an_admin_turns_it_on_and_nobody_shares_before_they_turn_that_on()
    {
        await using var w = await NewAsync("off");
        var ana = await PersonAsync(w, shares: false);
        var policy = await ReadAsync(await ana.Key.GetAsync(new Uri($"{Arena}/policy", UriKind.Relative)));
        Assert.Equal("""{"mode":"off","scopes":[],"tags":[],"you":{"share":false,"agentShare":false},"maxChars":1000}""", policy.GetRawText());
        await RefusedAsync("policy", await ShareAsync(ana, "Builds use make ci."));

        await PolicyAsync(w, new { mode = "approval", maxChars = 200 });
        // On for the company; still off for her, then on for her and not for her agents.
        await RefusedAsync("policy", await ShareAsync(ana, "Builds use make ci."));
        await PutAsync(ana.Web, $"{Mine}/switches", new { share = true });
        Assert.Equal("""{"mode":"approval","scopes":["person","project"],"tags":[],"you":{"share":true,"agentShare":false},"maxChars":200}""",
            (await ReadAsync(await ana.Key.GetAsync(new Uri($"{Arena}/policy", UriKind.Relative)))).GetRawText());
        await SharedAsync(ana, "Builds use make ci.");
        await RefusedAsync("policy", await ShareAsync(ana, "Tests use make check.", agent: "reviewer"));
        await PutAsync(ana.Web, $"{Mine}/switches", new { agentShare = true });
        await SharedAsync(ana, "Tests use make check.", agent: "reviewer");
        await RefusedAsync("policy", await ShareAsync(ana, new string('x', 201)));
        await RefusedAsync("policy", await ShareAsync(ana, " \u200B\u0007 "));

        // Her data's processing restricted, or the feature taken from her: nothing of hers goes out.
        await DbAsync(w, db => db.Users.Where(u => u.Id == ana.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.ProcessingRestrictedAt, w.Clock.Now)));
        await RefusedAsync("policy", await ShareAsync(ana, "Something else."));
        // No key, no answer.
        ana.Key.DefaultRequestHeaders.Authorization = null;
        await StatusAssert.Is(HttpStatusCode.Unauthorized, await ana.Key.GetAsync(new Uri($"{Arena}/policy", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.Unauthorized, await ana.Key.GetAsync(new Uri(Arena, UriKind.Relative)));
    }

    [Fact]
    public async Task A_proposal_is_read_by_nobody_until_approved_as_it_is_and_never_once_rejected()
    {
        await using var w = await NewAsync();
        var (ana, ben) = (await PersonAsync(w), await PersonAsync(w));
        var id = await SharedAsync(ana, "Deploys go out on Tuesdays.", sourceId: "L:1a2b3c4d#2", tags: ["Release", " release ", "ops"]);
        Assert.Matches("^[a-z0-9]{12}$", id);
        Assert.Empty(await TextsAsync(ben));
        Assert.Empty(await TextsAsync(ana));
        // The same memory shared again is the same item.
        Assert.Equal(id, await SharedAsync(ana, "Deploys go out on Tuesdays.", sourceId: "L:1a2b3c4d#2", tags: ["release", "ops"]));

        // Its words change while the admin reads: what is approved is what was read.
        Assert.Equal(id, await SharedAsync(ana, "Deploys go out on Wednesdays.", sourceId: "L:1a2b3c4d#2"));
        await StatusAssert.Is(HttpStatusCode.Conflict, await w.Admin.PostAsync($"{Admin}/{id}/approve", new { version = 1 }));
        Assert.Empty(await TextsAsync(ben));
        var waiting = Assert.Single((await w.Admin.JsonAsync(await w.Admin.GetAsync(Admin))).GetProperty("items").EnumerateArray());
        Assert.Equal(("Deploys go out on Wednesdays.", 2, ana.Name), (waiting.GetProperty("text").GetString(), waiting.GetProperty("version").GetInt32(), waiting.GetProperty("author").GetString()));
        await ApproveAsync(w, id, 2);

        // Served whole to a colleague; the id of her own memory is told to her alone.
        var item = Assert.Single((await ListAsync(ben)).GetProperty("items").EnumerateArray());
        Assert.Equal((id, "Deploys go out on Wednesdays.", "person", ana.Name, "Administrator", "", "code-arena"), (item.GetProperty("id").GetString(), item.GetProperty("text").GetString(), item.GetProperty("scope").GetString(),
            item.GetProperty("author").GetString(), item.GetProperty("approvedBy").GetString(), item.GetProperty("sourceId").GetString(), item.GetProperty("sources")[0].GetString()));
        Assert.Equal(w.Clock.Now, item.GetProperty("approvedAt").GetDateTimeOffset(), TimeSpan.FromSeconds(1));
        Assert.Equal("L:1a2b3c4d#2", Assert.Single((await ListAsync(ana)).GetProperty("items").EnumerateArray()).GetProperty("sourceId").GetString());
        var mine = Assert.Single((await ListAsync(ana, "?mine=1")).GetProperty("items").EnumerateArray());
        Assert.Equal(("approved", "L:1a2b3c4d#2"), (mine.GetProperty("state").GetString(), mine.GetProperty("sourceId").GetString()));
        Assert.Empty((await ListAsync(ben, "?mine=1")).GetProperty("items").EnumerateArray());

        // Changed by its author, it is a proposal again, and gone from the others until then.
        await StatusAssert.Is(HttpStatusCode.OK, await PutAsync(ana.Web, $"{Mine}/{id}", new { text = "Deploys go out on Thursdays." }));
        Assert.Empty(await TextsAsync(ben));
        // Rejected, with the reason, which its author reads; said again in the same words it stays rejected.
        await StatusAssert.Is(HttpStatusCode.OK, await w.Admin.PostAsync($"{Admin}/{id}/reject", new { version = 3, reason = "Out of date" }));
        Assert.Empty(await TextsAsync(ben));
        mine = Assert.Single((await ListAsync(ana, "?mine=1")).GetProperty("items").EnumerateArray());
        Assert.Equal(("rejected", "Out of date"), (mine.GetProperty("state").GetString(), mine.GetProperty("reason").GetString()));
        Assert.Equal("rejected", (await ReadAsync(await ShareAsync(ana, "Deploys go out on Thursdays.", sourceId: "L:1a2b3c4d#2"))).GetProperty("state").GetString());

        // Only their own can be taken back or changed: for the others it is not there.
        foreach (var (who, status) in new[] { (ben, HttpStatusCode.NotFound), (ana, HttpStatusCode.NoContent), (ana, HttpStatusCode.NotFound) })
        {
            var gone = await who.Key.DeleteAsync(new Uri($"{Arena}/{id}", UriKind.Relative));
            await StatusAssert.Is(status, gone);
            if (status == HttpStatusCode.NotFound)
            {
                Assert.Equal("item", (await ReadAsync(gone)).GetProperty("status").GetString());
            }
        }
        await StatusAssert.Is(HttpStatusCode.NotFound, await PutAsync(ben.Web, $"{Mine}/{id}", new { text = "Mine now." }));
    }

    [Fact]
    public async Task What_changes_while_it_is_approved_is_not_approved_unseen()
    {
        await using var w = await NewAsync();
        var ana = await PersonAsync(w);
        var id = await SharedAsync(ana, "First words.");
        using var scope = w.App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Her edit has read the item; the approval lands before it is saved.
        var held = await db.CompanyMemories.SingleAsync(m => m.Id == id);
        await ApproveAsync(w, id);
        (held.Text, held.Version) = ("Words nobody read.", held.Version + 1);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
        Assert.Equal(["First words."], await TextsAsync(ana));
    }

    [Fact]
    public async Task A_secret_is_refused_wherever_it_is_put_and_nothing_of_it_is_kept()
    {
        await using var w = await NewAsync();
        var ana = await PersonAsync(w);
        // Made here, so this file holds nothing that looks like one.
        var secret = "gh" + "p_" + string.Concat(Enumerable.Repeat("a1B2", 9));
        await RefusedAsync("secret", await ShareAsync(ana, $"The deploy token is {secret}."));
        // Broken up by a character nobody sees, too.
        await RefusedAsync("secret", await ShareAsync(ana, $"The deploy token is {secret[..12]}\u200B{secret[12..]}."));
        await RefusedAsync("secret", await ShareAsync(ana, "The deploy token.", tags: [secret]));
        await RefusedAsync("secret", await ShareAsync(ana, "The deploy token.", sourceId: secret));
        await RefusedAsync("secret", await ShareAsync(ana, "The deploy token.", agent: secret));
        await RefusedAsync("secret", await ShareAsync(ana, "The deploy token.", scope: "project", project: secret));
        await RefusedAsync("secret", await ana.Web.PostAsync(Mine, new { text = secret }));
        var id = await SharedAsync(ana, "The deploy token is in the vault.");
        await RefusedAsync("secret", await PutAsync(ana.Web, $"{Mine}/{id}", new { text = secret }));
        // One the scanner did not know when it was shared is stopped at its approval.
        await DbAsync(w, db => db.CompanyMemories.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Text, $"It is {secret}.")));
        await RefusedAsync("secret", await w.Admin.PostAsync($"{Admin}/{id}/approve", new { version = 1 }));
        Assert.Empty(await TextsAsync(ana));
        await DbAsync(w, db => db.CompanyMemories.Where(m => m.Id == id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Text, "In the vault.")));
        Assert.Equal(1, await DbAsync(w, db => db.CompanyMemories.CountAsync()));
        var audited = await DbAsync(w, db => db.AuditEvents.Where(e => e.Action.StartsWith("company-memory")).Select(e => e.Action + " " + e.Target + " " + e.Detail).ToListAsync());
        Assert.Contains(audited, a => a.StartsWith("company-memory.blocked", StringComparison.Ordinal) && a.Contains("a GitHub token", StringComparison.Ordinal));
        Assert.DoesNotContain(audited, a => a.Contains(secret[..12], StringComparison.Ordinal));
    }

    [Fact]
    public async Task Each_scope_is_read_by_its_own_people_only_and_what_the_caller_says_does_not_widen_it()
    {
        app.CoreIntel.Answers["issue_list"] = """{"result": []}""";
        await using var w = await NewAsync();
        var (ana, ben, cleo) = (await PersonAsync(w), await PersonAsync(w), await PersonAsync(w));
        var team = await GroupAsync(w, "Payments", ana.Id, ben.Id);
        var project = (await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/projects", new { name = "Ledger" }))).GetProperty("id").GetGuid().ToString();
        // A project of hers that lists a repository says nothing of who may read the repository.
        var repo = "group/vault-" + Guid.NewGuid().ToString("N")[..6];
        var key = $"gitlab.test/{repo}";

        await ApprovedAsync(w, ana, "For everyone.");
        await ApprovedAsync(w, ana, "For the team.", "team", team: "payments");
        await ApprovedAsync(w, ana, "For the project.", "project", project);
        await ApprovedAsync(w, ana, "For the repository.", "project", key.ToUpperInvariant() + ".git");

        Assert.Equal(["For everyone.", "For the team.", "For the project."], await TextsAsync(ana));
        Assert.Equal(["For everyone.", "For the team.", "For the repository."], await TextsAsync(ana, $"?project={key}"));
        Assert.Equal(["For everyone.", "For the team.", "For the project."], await TextsAsync(ana, $"?project={project}"));
        Assert.Equal(["For everyone.", "For the team."], await TextsAsync(ben, $"?project={project}"));
        Assert.Equal(["For everyone."], await TextsAsync(cleo));
        Assert.Equal(["For everyone."], await TextsAsync(cleo, $"?project={project}"));

        app.CoreIntel.Unreadable[repo] = true;
        try
        {
            // Dora may not read it: saying its name shows her nothing, nor may she share for it.
            var dora = await PersonAsync(w);
            Assert.Equal(["For everyone."], await TextsAsync(dora, $"?project={key}"));
            await RefusedAsync("policy", await ShareAsync(dora, "About it.", "project", key));
            Assert.DoesNotContain("For the", (await AskAsync(dora, $$"""Look. [call search_company_memory {"query":"for the repository project team","repository":"{{key}}"}]"""))[1], StringComparison.Ordinal);
        }
        finally
        {
            app.CoreIntel.Unreadable.TryRemove(repo, out _);
        }
        foreach (var (scope, where, which) in new[] { ("project", project, null), ("project", "github.com/acme/app", null), ("project", "local/app", null), ("project", "", null), ("project", "gitlab.test/../x/y", null), ("team", "", "Payments"), ("team", "", null), ("company", "", (string?)null) })
        {
            await RefusedAsync("policy", await ShareAsync(cleo, "About it.", scope, where, team: which));
        }

        // Out of the group, out of its memory.
        await StatusAssert.Is(HttpStatusCode.NoContent, await DeleteAsync(w.Admin, $"/api/admin/groups/{team}/members/{ben.Id}"));
        Assert.Equal(["For everyone."], await TextsAsync(ben));
        // The group gone, what was for it goes: it is not left to everyone.
        await StatusAssert.Is(HttpStatusCode.NoContent, await DeleteAsync(w.Admin, $"/api/admin/groups/{team}"));
        Assert.DoesNotContain("For the team.", await TextsAsync(ana));
    }

    [Fact]
    public async Task Limits_hold_for_what_is_taken_and_what_is_served_and_off_stops_both_at_once()
    {
        await using var w = await NewAsync();
        var (ana, ben) = (await PersonAsync(w), await PersonAsync(w));
        var (pay, web) = (await GroupAsync(w, "Pay", ana.Id, ben.Id), await GroupAsync(w, "Web", ana.Id, ben.Id));
        await ApprovedAsync(w, ana, "Tagged build.", tags: ["build"]);
        await ApprovedAsync(w, ana, "Tagged both.", tags: ["build", "gossip"]);
        await ApprovedAsync(w, ana, "No tag.");
        await ApprovedAsync(w, ana, "Pay builds.", "team", tags: ["build"], team: pay.ToString());
        await ApprovedAsync(w, ana, "Web builds.", "team", tags: ["build"], team: web.ToString());
        Assert.Equal(5, (await TextsAsync(ben)).Count);

        await PolicyAsync(w, new { mode = "limited", scopes = new[] { "person", "team" }, groups = new[] { pay }, tags = new[] { "Build" } });
        Assert.Equal(["Tagged build.", "Pay builds."], await TextsAsync(ben));
        var policy = await ReadAsync(await ben.Key.GetAsync(new Uri($"{Arena}/policy", UriKind.Relative)));
        Assert.Equal(("limited", "person", "build"), (policy.GetProperty("mode").GetString(), policy.GetProperty("scopes").EnumerateArray().Single().GetString(), policy.GetProperty("tags").EnumerateArray().Single().GetString()));
        await RefusedAsync("policy", await ShareAsync(ana, "Without a tag."));
        await RefusedAsync("policy", await ShareAsync(ana, "With another.", tags: ["build", "gossip"]));
        await RefusedAsync("policy", await ShareAsync(ana, "For the web team.", "team", tags: ["build"], team: "Web"));
        // In limited too, an admin approves each.
        var id = await SharedAsync(ana, "One more about builds.", tags: ["build"]);
        Assert.Equal(2, (await TextsAsync(ben)).Count);
        await ApproveAsync(w, id);
        Assert.Equal(3, (await TextsAsync(ben)).Count);
        await PolicyAsync(w, new { mode = "limited" });
        Assert.Empty(await TextsAsync(ben));

        // An agent the admins turned off neither reads nor shares.
        await PolicyAsync(w, new { mode = "approval", agentsOff = new[] { "Scout" } });
        await RefusedAsync("policy", await ShareAsync(ana, "From the scout.", agent: "scout"));
        ben.Key.DefaultRequestHeaders.Add(KeySource.AgentHeader, "scout");
        Assert.Empty(await TextsAsync(ben));
        ben.Key.DefaultRequestHeaders.Remove(KeySource.AgentHeader);
        Assert.NotEmpty(await TextsAsync(ben));

        // Ben's own switch is his reading; the company's is everyone's reading and sharing.
        await PutAsync(ben.Web, $"{Mine}/switches", new { read = false });
        Assert.Empty(await TextsAsync(ben));
        Assert.Empty((await ben.Web.JsonAsync(await ben.Web.GetAsync($"{Mine}/items?q=build"))).GetProperty("items").EnumerateArray());
        await PolicyAsync(w, new { mode = "off" });
        Assert.Empty(await TextsAsync(ana));
        Assert.Empty((await ana.Web.JsonAsync(await ana.Web.GetAsync($"{Mine}/items"))).GetProperty("items").EnumerateArray());
        await RefusedAsync("policy", await ShareAsync(ana, "While off."));
        await RefusedAsync("policy", await PutAsync(ana.Web, $"{Mine}/{id}", new { text = "While off." }));
        Assert.DoesNotContain("about builds", (await AskAsync(ana, """Look. [call search_company_memory {"query":"builds"}]"""))[1], StringComparison.Ordinal);
        // Her own stay hers to see and to delete.
        Assert.NotEmpty((await ListAsync(ana, "?mine=1")).GetProperty("items").EnumerateArray());
        await StatusAssert.Is(HttpStatusCode.NoContent, await ana.Key.DeleteAsync(new Uri($"{Arena}/{id}", UriKind.Relative)));
    }

    [Fact]
    public async Task The_list_goes_page_by_page_to_its_end_and_since_loses_none()
    {
        await using var w = await NewAsync();
        var (ana, ben) = (await PersonAsync(w), await PersonAsync(w));
        // More than a page, many of them approved in one moment.
        var at = w.Clock.Now.AddDays(-1);
        var moment = new DateTimeOffset(at.Ticks - (at.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
        await AddAsync(w, [.. Enumerable.Range(0, CompanyMemories.Page + 50).Select(i => new CompanyMemory
        {
            Id = $"item{i:00000000}", AuthorId = ana.Id, Text = $"Note {i}.", State = CompanyMemory.Approved, ProposedAt = moment, UpdatedAt = moment, DecidedAt = moment.AddSeconds(i / 100),
        })]);
        var seen = new List<string>();
        var (pages, cursor) = (0, "");
        do
        {
            var page = await ListAsync(ben, cursor.Length > 0 ? $"?cursor={cursor}" : "");
            seen.AddRange(page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!));
            cursor = page.GetProperty("next").GetString() ?? "";
            pages++;
        }
        while (cursor.Length > 0 && pages < 10);
        Assert.Equal((2, CompanyMemories.Page + 50, CompanyMemories.Page + 50), (pages, seen.Count, seen.Distinct().Count()));
        Assert.Equal(50, (await TextsAsync(ben, $"?since={Uri.EscapeDataString(moment.AddSeconds(2).ToString("O"))}")).Count);
        // A mark or a time that is none is a mistake, never "this Arena has no company memory".
        foreach (var wrong in new[] { "?cursor=abc", "?cursor=12_x", "?since=yesterday" })
        {
            await StatusAssert.Is(HttpStatusCode.BadRequest, await ben.Key.GetAsync(new Uri(Arena + wrong, UriKind.Relative)));
        }
    }

    [Fact]
    [Trait("Control", "PRIV-01")]
    public async Task What_is_private_to_a_person_is_seen_by_nobody_else_anywhere()
    {
        await using var w = await NewAsync();
        var (ana, ben) = (await PersonAsync(w), await PersonAsync(w));
        // Hers: a memory of her own; one she took back after its approval; one nobody decided; one rejected.
        await AddAsync(w, new Memory { UserId = ana.Id, Text = "Zebrafinch is my own memory of builds.", CreatedAt = w.Clock.Now, UpdatedAt = w.Clock.Now, Pinned = true });
        var back = await ApprovedAsync(w, ana, "Quokka builds, taken back.", tags: ["wombat"]);
        await StatusAssert.Is(HttpStatusCode.NoContent, await ana.Web.PostAsync($"{Mine}/{back}/withdraw", new { }));
        await SharedAsync(ana, "Axolotl builds, undecided.", sourceId: "secret-source-pangolin");
        var no = await SharedAsync(ana, "Narwhal builds, rejected.");
        await w.Admin.PostAsync($"{Admin}/{no}/reject", new { version = 1 });
        await ApprovedAsync(w, ana, "Everyone reads of builds here.");
        var (chat, told) = await AskAsync(ana, """What of builds? [call search_company_memory {"query":"builds"}]""") is [var c, var e] ? (c, e) : default;
        // What her own memory said is in the chat too: looked up by the model, and read by an answer.
        told += (await AskAsync(ana, """And of mine? [call recall {"query":"my own memory of builds"}]""", Guid.Parse(chat)))[1];
        Assert.Contains("Zebrafinch", told, StringComparison.Ordinal);
        await DbAsync(w, db => db.ChatMessages.Where(m => m.ConversationId == Guid.Parse(chat) && m.Role == "assistant" && m.DetailsJson == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.DetailsJson, """{"memories":[{"id":"1","text":"Zebrafinch, as an answer read it","kind":"fact","scope":"person"}]}""")));
        await StatusAssert.Is(HttpStatusCode.OK, await GatewayAsync(w, ana, "hello", back));
        await w.App.Services.GetRequiredService<ModelGateway>().FlushAsync(default);

        // She sees them all.
        var own = (await ListAsync(ana, "?mine=1")).GetRawText();
        Assert.All(new[] { "Quokka", "Axolotl", "Narwhal" }, x => Assert.Contains(x, own, StringComparison.Ordinal));
        var hers = await ZipAsync(await ana.Web.GetAsync("/api/account/export"));
        Assert.All(new[] { "Quokka", "Zebrafinch" }, x => Assert.Contains(x, hers, StringComparison.Ordinal));

        string[] allHers = ["Zebrafinch", "Quokka", "wombat", "Axolotl", "Narwhal", "pangolin"];
        // Ben, by every way there is.
        var bens = new List<string>();
        foreach (var path in new[] { Arena, $"{Arena}?mine=1", $"{Arena}?project={ana.Id}", $"{Arena}?since=2020-01-01", $"{Arena}/policy", "/api/code-arena/memories" })
        {
            bens.Add(await OkAsync(await ben.Key.GetAsync(new Uri(path, UriKind.Relative))));
        }
        foreach (var path in new[] { Mine, $"{Mine}/items", $"{Mine}/items?q=builds", $"{Mine}/items?q=quokka", $"{Mine}/items?q=wombat", "/api/account/memories", "/api/usage/model-use" })
        {
            bens.Add(await OkAsync(await ben.Web.GetAsync(path)));
        }
        foreach (var path in new[] { Admin, $"{Admin}?state=approved", $"{Admin}/policy" })
        {
            await StatusAssert.Is(HttpStatusCode.Forbidden, await ben.Web.GetAsync(path));
        }
        bens.Add((await AskAsync(ben, """Look. [call search_company_memory {"query":"builds taken back undecided rejected"}]"""))[1]);
        bens.Add(await ZipAsync(await ben.Web.GetAsync("/api/account/export")));
        var got = string.Join('\n', bens);
        Assert.Contains("Everyone reads of builds here.", got, StringComparison.Ordinal);
        Assert.All(allHers, x => Assert.DoesNotContain(x, got, StringComparison.OrdinalIgnoreCase));

        // The admins: what she took back and her own memories nowhere; what is undecided only in the queue.
        var admins = new List<string>();
        foreach (var path in new[] { Admin, $"{Admin}?state=approved", $"{Admin}?state=rejected" })
        {
            admins.Add(await OkAsync(await w.Admin.GetAsync(path)));
        }
        Assert.Contains("Axolotl", admins[0], StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.BadRequest, await w.Admin.GetAsync($"{Admin}?state=private"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await w.Admin.PostAsync($"{Admin}/{back}/approve", new { version = 2 }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await DeleteAsync(w.Admin, $"{Admin}/{back}"));
        admins.Add(await ZipAsync(await w.Admin.GetAsync($"/api/admin/people/{ana.Id}/export")));
        // Her chats are in it, and what she proposed; not what memory said in them.
        Assert.All(new[] { "Axolotl", "And of mine?", PrivateMark }, x => Assert.Contains(x, admins[^1], StringComparison.Ordinal));
        var questions = await DbAsync(w, db => db.ChatMessages.Where(m => m.ConversationId == Guid.Parse(chat) && m.Role == "user").OrderBy(m => m.Sequence).Select(m => m.Id).ToListAsync());
        var logs = new List<string>();
        foreach (var path in new[] { "/api/admin/requests/model-use", $"/api/admin/requests/chat/{questions[1]}/detail", "/api/admin/audit?take=200", "/api/notifications", $"/api/admin/requests/runs/{chat}", $"/api/admin/requests/chat/{questions[0]}/detail" })
        {
            logs.Add(await OkAsync(await w.Admin.GetAsync(path)));
        }
        // Each has what it is for, so there was something to look through.
        Assert.Contains(ana.Name, logs[0], StringComparison.Ordinal);
        Assert.All(new[] { "And of mine?", PrivateMark }, x => Assert.Contains(x, logs[1], StringComparison.Ordinal));
        Assert.Contains("And of mine?", logs[4], StringComparison.Ordinal);
        Assert.All(new[] { "What of builds?", PrivateMark }, x => Assert.Contains(x, logs[5], StringComparison.Ordinal));
        Assert.Contains("company-memory.withdraw", logs[2], StringComparison.Ordinal);
        Assert.All(new[] { "Zebrafinch", "Quokka", "wombat", "pangolin" }, x => Assert.DoesNotContain(x, string.Join('\n', [.. admins, .. logs]), StringComparison.OrdinalIgnoreCase));
        Assert.All(allHers, x => Assert.DoesNotContain(x, string.Join('\n', logs), StringComparison.OrdinalIgnoreCase));
        // The id of what she took back is not kept with the request that named it.
        Assert.DoesNotContain(back, logs[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_an_answer_read_is_listed_with_it_and_by_id_in_the_ledger_and_not_shown_to_who_opens_the_chat()
    {
        await using var w = await NewAsync();
        var (ana, ben) = (await PersonAsync(w), await PersonAsync(w));
        var team = await GroupAsync(w, "Pay", ana.Id);
        await AddAsync(w, new Memory { UserId = ana.Id, Text = "Zebrafinch ledgers are my own.", CreatedAt = w.Clock.Now, UpdatedAt = w.Clock.Now });
        var id = await ApprovedAsync(w, ana, "The ledger closes on the quokka day.", "team", team: team.ToString());
        var open = await ApprovedAsync(w, ana, "Ledgers are kept ten years.");
        var (chat, events) = await AskAsync(ana, """How are ledgers kept? [call search_company_memory {"query":"ledger"}]""") is [var c, var e] ? (c, e) : default;
        Assert.Contains("companyMemories", events, StringComparison.Ordinal);
        Assert.Contains($"id {id}", events, StringComparison.Ordinal);

        // Code Arena names what it gave: ids only, whole ones, of approved items.
        var waits = await SharedAsync(ana, "Not decided.");
        await StatusAssert.Is(HttpStatusCode.OK, await GatewayAsync(w, ben, "hello", $"{open}, {waits},madeupmadeup,<b>x</b>"));
        // More than fit in 128 characters: the whole ids within them, never a piece of one.
        var many = Enumerable.Range(0, 11).Select(i => $"many{i:00000000}").ToList();
        await AddAsync(w, [.. many.Select(i => new CompanyMemory { Id = i, AuthorId = ana.Id, Text = i, State = CompanyMemory.Approved, ProposedAt = w.Clock.Now, UpdatedAt = w.Clock.Now, DecidedAt = w.Clock.Now })]);
        await StatusAssert.Is(HttpStatusCode.OK, await GatewayAsync(w, ana, "hello", string.Join(',', many)));
        await w.App.Services.GetRequiredService<ModelGateway>().FlushAsync(default);
        var rows = await DbAsync(w, db => db.GatewayRequests.AsNoTracking().OrderBy(r => r.StartedAt).ToListAsync());
        Assert.Equal([open], rows.Single(r => r.KeyHash != null && r.UserId == ben.Id).SourceMemories);
        Assert.Equal(many.Take(9), rows.Single(r => r.KeyHash != null && r.UserId == ana.Id).SourceMemories.Order());
        var answer = rows.Where(r => r.ConversationId == Guid.Parse(chat) && r.Tag is null).ToList();
        Assert.Empty(answer[0].SourceMemories);
        Assert.Equal([.. new[] { id, open }.Order()], answer[^1].SourceMemories.Order());
        var shown = (await ana.Web.JsonAsync(await ana.Web.GetAsync("/api/usage/model-use"))).GetProperty("items").EnumerateArray().Where(r => r.GetProperty("memories").GetArrayLength() > 0).ToList();
        Assert.NotEmpty(shown);
        Assert.DoesNotContain(shown, r => r.GetRawText().Contains("quokka", StringComparison.Ordinal));

        // Her own memory in it too: looked up by the model, and listed as read by an answer, as when more match than the prompt's block holds.
        await AskAsync(ana, """And mine? [call recall {"query":"ledgers of my own"}]""", Guid.Parse(chat));
        await DbAsync(w, db => db.ChatMessages.Where(m => m.ConversationId == Guid.Parse(chat) && m.Role == "assistant" && m.DetailsJson == null)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.DetailsJson, """{"memories":[{"id":"1","text":"Zebrafinch, as an answer read it","kind":"fact","scope":"person"}]}""")));
        // She shares the chat with the company: her question and the answer, not what her team's memory or her own said.
        var link = (await ana.Web.JsonAsync(await PutAsync(ana.Web, $"/api/chat/conversations/{chat}/share", new { reach = "Company" }))).GetProperty("id").GetGuid();
        var seen = await (await ben.Web.GetAsync($"/api/shared/{link}")).Content.ReadAsStringAsync();
        Assert.Contains("How are ledgers kept?", seen, StringComparison.Ordinal);
        var fork = (await ben.Web.JsonAsync(await ben.Web.PostAsync($"/api/shared/{link}/fork", new { }))).GetProperty("id").GetGuid();
        var copy = await (await ben.Web.GetAsync($"/api/chat/conversations/{fork}")).Content.ReadAsStringAsync();
        Assert.Contains("from the person's memory: not shown to others", System.Text.RegularExpressions.Regex.Unescape(copy), StringComparison.Ordinal);
        foreach (var text in new[] { seen, copy })
        {
            Assert.DoesNotContain("quokka day", StepsOf(text), StringComparison.Ordinal);
            Assert.DoesNotContain("Zebrafinch", StepsOf(text), StringComparison.Ordinal);
        }
        // She herself sees both, so there was something to leave out.
        var hers = StepsOf(await (await ana.Web.GetAsync($"/api/shared/{link}")).Content.ReadAsStringAsync());
        Assert.Contains("quokka day", hers, StringComparison.Ordinal);
        Assert.Contains("Zebrafinch ledgers are my own.", hers, StringComparison.Ordinal);
        Assert.Contains("Zebrafinch, as an answer read it", hers, StringComparison.Ordinal);

        // All but the answer's own words, which are what she shared.
        static string StepsOf(string json) => string.Join('\n', JsonDocument.Parse(json).RootElement.GetProperty("messages").EnumerateArray()
            .Select(m => m.GetProperty("role").GetString() == "assistant" ? m.GetProperty("details").GetRawText() + m.GetProperty("toolCalls").GetRawText() : m.GetRawText()));
    }

    [Fact]
    public async Task An_agent_proposes_only_where_its_person_lets_it_and_an_agent_turned_off_has_no_tool()
    {
        await using var w = await NewAsync();
        var ana = await PersonAsync(w, shares: false);
        const string propose = """Work. [call propose_company_memory {"text":"Migrations run before the deploy.","tags":["deploy"]}]""";
        await AskAsync(ana, propose);
        Assert.Equal(0, await DbAsync(w, db => db.CompanyMemories.CountAsync()));
        await PutAsync(ana.Web, $"{Mine}/switches", new { share = true, agentShare = true });
        await AskAsync(ana, propose);
        var made = await DbAsync(w, db => db.CompanyMemories.AsNoTracking().SingleAsync());
        Assert.Equal((CompanyMemory.Proposed, CompanyMemory.FromChat, "Chat", ana.Id), (made.State, made.From, made.Agent, made.AuthorId));
        await ApproveAsync(w, made.Id);

        var agent = (await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/assistants", new { name = "Scout", instructions = "Help." }))).GetProperty("id").GetGuid();
        async Task<string> AskScoutAsync()
        {
            var chat = (await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/chat/conversations", new { assistantId = agent }))).GetProperty("id").GetGuid();
            return (await AskAsync(ana, """Look. [call search_company_memory {"query":"migrations"}]""", chat))[1];
        }
        Assert.Contains("Migrations run before the deploy.", await AskScoutAsync(), StringComparison.Ordinal);
        await PolicyAsync(w, new { mode = "approval", agentsOff = new[] { "scout" } });
        Assert.DoesNotContain("Migrations run before the deploy.", await AskScoutAsync(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task Each_part_needs_its_permission_and_a_role_held_for_a_group_reaches_only_what_is_for_it()
    {
        await using var w = await NewAsync();
        var (ana, rita, max, nora) = (await PersonAsync(w), await PersonAsync(w), await PersonAsync(w), await PersonAsync(w));
        var (pay, web) = (await GroupAsync(w, "Pay", ana.Id), await GroupAsync(w, "Web", ana.Id));
        async Task RoleAsync(Who who, string permission, Guid? group)
        {
            var role = (await w.Admin.JsonAsync(await w.Admin.PostAsync("/api/admin/access/roles", new { name = $"{permission} {who.Name}", permissions = new[] { permission } }))).GetProperty("id").GetGuid();
            var res = await w.Admin.PostAsync("/api/admin/access/assignments", new { roleId = role, subjectKind = "Person", subjectId = who.Id, scope = group is { } g ? new { groups = new[] { g } } : null });
            Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        }
        await RoleAsync(rita, Permissions.CompanyMemoryReview, null);
        await RoleAsync(max, Permissions.CompanyMemoryManage, null);
        await RoleAsync(nora, Permissions.CompanyMemoryReview, pay);
        var (all, forPay, forWeb) = (await SharedAsync(ana, "For all."), await SharedAsync(ana, "For pay.", "team", team: "Pay"), await SharedAsync(ana, "For web.", "team", team: "Web"));

        static async Task<List<string>> QueueAsync(Who who) => [.. (await who.Web.JsonAsync(await who.Web.GetAsync(Admin))).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("text").GetString()!)];
        Assert.Equal(3, (await QueueAsync(rita)).Count);
        Assert.Equal(3, (await QueueAsync(max)).Count);
        Assert.Equal(["For pay."], await QueueAsync(nora));
        // What she would approve for everyone, or for another team, is not hers to approve.
        await StatusAssert.Is(HttpStatusCode.NotFound, await nora.Web.PostAsync($"{Admin}/{all}/approve", new { version = 1 }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await nora.Web.PostAsync($"{Admin}/{forWeb}/approve", new { version = 1 }));
        await StatusAssert.Is(HttpStatusCode.OK, await nora.Web.PostAsync($"{Admin}/{forPay}/approve", new { version = 1 }));

        await StatusAssert.Is(HttpStatusCode.Forbidden, await PutAsync(rita.Web, $"{Admin}/policy", new { mode = "off" }));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await DeleteAsync(rita.Web, $"{Admin}/{all}"));
        await StatusAssert.Is(HttpStatusCode.OK, await PutAsync(max.Web, $"{Admin}/policy", new { mode = "approval" }));
        await StatusAssert.Is(HttpStatusCode.NoContent, await DeleteAsync(max.Web, $"{Admin}/{all}"));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.Web.PostAsync($"{Admin}/{forWeb}/approve", new { version = 1 }));
        // The Auditor reads what admins see, not what people propose.
        Assert.DoesNotContain(Permissions.CompanyMemoryReview, BuiltInRoles.Find(BuiltInRoles.Auditor)!.Permissions);

        foreach (var wrong in new object[] { new { mode = "open" }, new { mode = "limited", scopes = new[] { "galaxy" } }, new { mode = "limited", repositories = new[] { "github.com/a/b" } }, new { mode = "approval", maxChars = 9 }, new { mode = "approval", keepDays = -1 } })
        {
            await StatusAssert.Is(HttpStatusCode.BadRequest, await PutAsync(w.Admin, $"{Admin}/policy", wrong));
        }
    }

    [Fact]
    public async Task They_are_kept_for_their_time_and_a_person_who_leaves_takes_what_was_not_approved_with_them()
    {
        await using var w = await NewAsync();
        var (ana, ben, held) = (await PersonAsync(w), await PersonAsync(w), await PersonAsync(w));
        await PolicyAsync(w, new { mode = "approval", keepDays = 100, undecidedDays = 30 });
        await StatusAssert.Is(HttpStatusCode.OK, await PutAsync(w.Admin, $"/api/admin/people/{held.Id}/legal-hold", new { hold = true, reason = "Matter 7" }));
        foreach (var who in new[] { ana, held })
        {
            await ApprovedAsync(w, who, $"Approved {who.Name}.");
            await SharedAsync(who, $"Undecided {who.Name}.");
        }
        Task<List<string>> LeftAsync() => DbAsync(w, db => db.CompanyMemories.OrderBy(m => m.Text).Select(m => m.Text).ToListAsync());
        async Task SweepAsync(double days) => await DbAsync(w, db => CompanyMemories.SweepAsync(db, w.Clock.Now.AddDays(days), default));
        await SweepAsync(29);
        Assert.Equal(4, (await LeftAsync()).Count);
        await SweepAsync(31);
        Assert.Equal(new[] { $"Approved {ana.Name}.", $"Approved {held.Name}.", $"Undecided {held.Name}." }.Order(), await LeftAsync());
        await SweepAsync(101);
        Assert.Equal(new[] { $"Approved {held.Name}.", $"Undecided {held.Name}." }.Order(), await LeftAsync());

        // Ana's data is erased, Ben's account deleted: the approved stay, and nothing says whose they were.
        var name = ana.Name;
        foreach (var who in new[] { ana, ben })
        {
            await ApprovedAsync(w, who, $"Company's by {(who == ana ? "one" : "two")}.");
            await SharedAsync(who, $"Undecided {who.Name}.", sourceId: "mine");
        }
        var request = (await w.Admin.JsonAsync(await w.Admin.PostAsync("/api/admin/compliance/data-requests", new { userId = ana.Id, kind = "erasure", details = "Asked" }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await w.Admin.PostAsync($"/api/admin/compliance/data-requests/{request}/erase"));
        var certificate = await (await w.Admin.GetAsync($"/api/admin/compliance/data-requests/{request}/certificate")).Content.ReadAsStringAsync();
        Assert.Contains("1 memories they shared with the company that were not approved", certificate, StringComparison.Ordinal);
        Assert.Contains("memories of theirs the company approved: kept, no longer theirs", certificate, StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.NoContent, await DeleteAsync(w.Admin, $"/api/admin/people/{ben.Id}"));
        var left = (await ListAsync(held)).GetProperty("items").EnumerateArray().Where(i => i.GetProperty("text").GetString()!.StartsWith("Company's", StringComparison.Ordinal)).ToList();
        Assert.Equal(["", ""], left.Select(i => i.GetProperty("author").GetString()));
        Assert.DoesNotContain(await LeftAsync(), t => t.Contains(name, StringComparison.Ordinal) || t.Contains(ben.Name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_upgrade_gives_requests_made_before_no_memories_and_leaves_sharing_off()
    {
        var cs = app.ConnectionStringFor("cmemup_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_CompanyMemory", StringComparison.Ordinal)) - 1]);
        var (user, request) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = user, ["UserName"] = "ana", ["Email"] = "ana@corp.test" });
            await using var insert = new NpgsqlCommand("""
                insert into gateway.requests (id, started_at, ended_at, duration_ms, surface, call, protocol, credit_kind, model, attempts, prompt_tokens, cached_tokens, completion_tokens, usage_estimated, cost, status, http_status)
                values (@id, now(), now(), 5, 'chat', 'chat', 'openai', 'chat', 'm', 1, 1, 0, 1, false, 0, 'done', 200)
                """, conn);
            insert.Parameters.AddWithValue("id", request);
            await insert.ExecuteNonQueryAsync();
        }
        await db.Database.MigrateAsync();
        Assert.Empty((await db.GatewayRequests.AsNoTracking().SingleAsync(r => r.Id == request)).SourceMemories);
        var ana = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user);
        Assert.Equal((false, false, false), (ana.CompanyMemoryOff, ana.CompanyMemoryShare, ana.CompanyMemoryAgents));
        Assert.Empty(await db.CompanyMemoryPolicies.ToListAsync());
    }
}
