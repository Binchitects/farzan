// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Llm.Api.CoreIntel;
using Llm.Api.Knowledge;
using Llm.Core.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Core Intel's scopes: made of its sources, used only by their people, a derived scope with its parent's sources under its
/// own, a chat locked to one by its person, Core Intel told what one holds; a scope someone may not use answers as one that
/// is not there, and every change and refusal is audited.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class ScopeTests(AppFixture app)
{
    static async Task<Guid> UploadAsync(TestBrowser admin, string name, string file, string text)
    {
        var (id, _) = await KnowledgeTests.AddAsync(admin, new { name, kind = "upload", audience = "Everyone" });
        using var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text));
        part.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
        form.Add(part, "files", file);
        await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.PostAsync(new Uri($"/api/admin/knowledge/{id}/files", UriKind.Relative), form));
        await KnowledgeTests.SyncAgainAsync(admin, id);
        return id;
    }

    static async Task<Guid> SourceIdAsync(TestBrowser admin, Guid knowledgeSource)
    {
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync("/api/core-intel/sources/sync", new { }));
        var sources = (await admin.JsonAsync(await admin.GetAsync("/api/core-intel/sources?kind=documents"))).GetProperty("sources").EnumerateArray();
        return sources.Single(s => s.GetProperty("ref").GetString() == knowledgeSource.ToString()).GetProperty("id").GetGuid();
    }

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task A_scope_is_used_only_by_its_people_derives_from_its_parent_and_never_tells_its_name_to_anyone_else()
    {
        await using var f = app.Create(app.ConnectionStringFor("scope_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>
        {
            ["Auth:DataKey"] = "a-data-key-for-scope-tests", ["Modules:embed"] = "true",
        });
        var admin = await KnowledgeTests.AdminAsync(f);
        var tag = Guid.NewGuid().ToString("N")[..4];
        var (hanna, hannaId) = await KnowledgeTests.PersonAsync(f, admin, "scopehanna" + tag);
        var (ivan, _) = await KnowledgeTests.PersonAsync(f, admin, "scopeivan" + tag);
        var v33 = await UploadAsync(admin, "Product 3.3 docs " + tag, "upgrade.md", "# Upgrade\n\n## Carrying names\n\nThe upgrade carries every index and pack forward.");
        var v4 = await UploadAsync(admin, "Product 4 docs " + tag, "upgrade.md", "# Upgrade\n\n## Carrying names\n\nThe upgrade to 4 renames the folders.");
        var (s33, s4) = (await SourceIdAsync(admin, v33), await SourceIdAsync(admin, v4));

        var made = await admin.JsonAsync(await admin.PostAsync("/api/core-intel/scopes", new { key = "Prod-v3.3-" + tag, name = "Product 3.3", items = new[] { new { sourceId = s33 } } }));
        var scope = made.GetProperty("id").GetGuid();
        Assert.Equal("prod-v3.3-" + tag, made.GetProperty("key").GetString());
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync($"/api/core-intel/scopes/{scope}/members", new[]
        {
            new { kind = "person", id = hannaId, role = "read" },
            new { kind = "person", id = (await f.Services.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(u => u.UserName == "admin")).Id, role = "admin" },
        }));

        // Hanna may use it; Ivan sees no scope at all, and the scope answers him as one that does not exist.
        Assert.Contains((await hanna.JsonAsync(await hanna.GetAsync("/api/core-intel/scopes"))).GetProperty("scopes").EnumerateArray(), s => s.GetProperty("id").GetGuid() == scope);
        Assert.Empty((await ivan.JsonAsync(await ivan.GetAsync("/api/core-intel/scopes"))).GetProperty("scopes").EnumerateArray());
        // What it holds is counted for its admins (a documents source, and its two people) and not for a reader: how much a
        // scope keeps from them is not theirs to learn.
        var counted = (await admin.JsonAsync(await admin.GetAsync("/api/core-intel/scopes"))).GetProperty("scopes").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == scope).GetProperty("counts");
        Assert.Equal(1, counted.GetProperty("documents").GetInt32());
        Assert.Equal(0, counted.GetProperty("repos").GetInt32());
        Assert.Equal(2, counted.GetProperty("people").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await hanna.JsonAsync(await hanna.GetAsync("/api/core-intel/scopes"))).GetProperty("scopes").EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == scope).GetProperty("counts").ValueKind);
        var hidden = await ivan.GetAsync($"/api/core-intel/scopes/prod-v3.3-{tag}");
        var none = await ivan.GetAsync("/api/core-intel/scopes/no-such-scope");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(await none.Content.ReadAsStringAsync(), await hidden.Content.ReadAsStringAsync());
        // Only its admins change it: Hanna may use it, not change it.
        await StatusAssert.Is(HttpStatusCode.Forbidden, await hanna.PatchAsync($"/api/core-intel/scopes/{scope}", new { name = "Mine" }));

        // Her chat, locked to it by her: its knowledge is the scope's only. Ivan cannot lock his to it.
        var chat = (await hanna.JsonAsync(await hanna.PostAsync("/api/chat/conversations", new { }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await hanna.PutAsync($"/api/core-intel/chats/{chat}/scope", new { scope = "prod-v3.3-" + tag }));
        var ivanChat = (await ivan.JsonAsync(await ivan.PostAsync("/api/chat/conversations", new { }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NotFound, await ivan.PutAsync($"/api/core-intel/chats/{ivanChat}/scope", new { scope = "prod-v3.3-" + tag }));
        Assert.Equal(scope, (await hanna.JsonAsync(await hanna.GetAsync($"/api/chat/conversations/{chat}"))).GetProperty("scopeId").GetGuid());

        await using (var sp = f.Services.CreateAsyncScope())
        {
            var db = sp.ServiceProvider.GetRequiredService<AppDbContext>();
            var scopes = sp.ServiceProvider.GetRequiredService<ScopeService>();
            var store = sp.ServiceProvider.GetRequiredService<KnowledgeStore>();
            var hannaUser = await db.Users.SingleAsync(u => u.Id == hannaId);
            var readers = await sp.ServiceProvider.GetRequiredService<KnowledgeSearch>().ReadersAsync(hannaUser, default);
            var locked = (await scopes.ForChatAsync(hannaUser, await db.Conversations.SingleAsync(c => c.Id == chat), default))!;
            var everything = await store.KeywordAsync("upgrade", readers, 20, default);
            var inside = await store.KeywordAsync("upgrade", readers, 20, default, locked.DocumentKeys);
            Assert.Contains(everything, p => p.Source == "Product 4 docs " + tag);
            Assert.NotEmpty(inside);
            Assert.All(inside, p => Assert.Equal("Product 3.3 docs " + tag, p.Source));
        }

        // The wiki within the scope: only its documents; within one she may not use, the same as none; by one source, only it.
        var inWiki = await hanna.JsonAsync(await hanna.GetAsync($"/api/wiki/search?q=upgrade&in=knowledge&scope=prod-v3.3-{tag}"));
        Assert.NotEmpty(inWiki.GetProperty("knowledge").EnumerateArray());
        Assert.All(inWiki.GetProperty("knowledge").EnumerateArray(), k => Assert.Equal("Product 3.3 docs " + tag, k.GetProperty("source").GetString()));
        Assert.Equal("prod-v3.3-" + tag, inWiki.GetProperty("scope").GetString());
        var ivanWiki = await ivan.GetAsync($"/api/wiki/search?q=upgrade&scope=prod-v3.3-{tag}");
        var noneWiki = await ivan.GetAsync("/api/wiki/search?q=upgrade&scope=no-such-scope");
        Assert.Equal(HttpStatusCode.NotFound, ivanWiki.StatusCode);
        Assert.Equal(await noneWiki.Content.ReadAsStringAsync(), await ivanWiki.Content.ReadAsStringAsync());
        var bySource = await ivan.JsonAsync(await ivan.GetAsync($"/api/wiki/search?q=upgrade&sourceKind=documents&source={v4}"));
        Assert.NotEmpty(bySource.GetProperty("knowledge").EnumerateArray());
        Assert.All(bySource.GetProperty("knowledge").EnumerateArray(), k => Assert.Equal("Product 4 docs " + tag, k.GetProperty("source").GetString()));
        Assert.Contains((await hanna.JsonAsync(await hanna.GetAsync("/api/wiki"))).GetProperty("scopes").EnumerateArray(), s => s.GetProperty("id").GetGuid() == scope);

        // A derived scope: its parent's sources and its own; its own item can take the parent's out.
        var derived = (await admin.JsonAsync(await admin.PostAsync("/api/core-intel/scopes", new { key = "prod-v4-" + tag, name = "Product 4", parent = scope, items = new[] { new { sourceId = s4 } } })))
            .GetProperty("id").GetGuid();
        var both = await admin.JsonAsync(await admin.GetAsync($"/api/core-intel/scopes/{derived}"));
        Assert.Equal(2, both.GetProperty("resolved").GetProperty("documents").GetArrayLength());
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PatchAsync($"/api/core-intel/scopes/{derived}", new { items = new object[] { new { sourceId = s4 }, new { sourceId = s33, excluded = true } } }));
        var own = await admin.JsonAsync(await admin.GetAsync($"/api/core-intel/scopes/{derived}"));
        Assert.Equal(s4.ToString(), "" + (await f.Services.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>().CoreIntelSources
            .Where(x => x.Ref == own.GetProperty("resolved").GetProperty("documents")[0].GetProperty("sourceId").GetGuid().ToString()).Select(x => x.Id).SingleAsync()));
        // Its access is its own: Hanna may use the parent, not it.
        Assert.DoesNotContain((await hanna.JsonAsync(await hanna.GetAsync("/api/core-intel/scopes"))).GetProperty("scopes").EnumerateArray(), s => s.GetProperty("id").GetGuid() == derived);
        // No cycles.
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PatchAsync($"/api/core-intel/scopes/{scope}", new { parent = derived }));
        // An admin of one scope cannot derive it from one they may not use: that would show them its sources.
        var ivans = (await admin.JsonAsync(await admin.PostAsync("/api/core-intel/scopes", new { key = "ivan-" + tag, name = "Ivan's" }))).GetProperty("id").GetGuid();
        var ivanId = (await f.Services.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(u => u.UserName == "scopeivan" + tag)).Id;
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync($"/api/core-intel/scopes/{ivans}/members", new[]
        {
            new { kind = "person", id = ivanId, role = "admin" },
            new { kind = "person", id = (await f.Services.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(u => u.UserName == "admin")).Id, role = "admin" },
        }));
        var refused = await ivan.PatchAsync($"/api/core-intel/scopes/{ivans}", new { parent = scope });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("No such scope.", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        // A repository's scope item has no paths: it is narrowed by its refs.

        // Her agent, locked to it: its runs' chats start there. Ivan cannot set another's agent's scope.
        Guid flow;
        await using (var sp = f.Services.CreateAsyncScope())
        {
            var db = sp.ServiceProvider.GetRequiredService<AppDbContext>();
            var w = new Llm.Core.Studio.Workflow { OwnerId = hannaId, Name = "Release notes " + tag, Flow = "{}" };
            db.Workflows.Add(w);
            await db.SaveChangesAsync();
            flow = w.Id;
        }
        await StatusAssert.Is(HttpStatusCode.NotFound, await ivan.PutAsync($"/api/core-intel/workflows/{flow}/scope", new { scope = "prod-v3.3-" + tag }));
        await StatusAssert.Is(HttpStatusCode.OK, await hanna.PutAsync($"/api/core-intel/workflows/{flow}/scope", new { scope = "prod-v3.3-" + tag }));
        await using (var sp = f.Services.CreateAsyncScope())
        {
            Assert.Equal(scope, (await sp.ServiceProvider.GetRequiredService<AppDbContext>().Workflows.SingleAsync(w => w.Id == flow)).ScopeId);
        }

        // Every change and the refusals, audited.
        await using (var sp = f.Services.CreateAsyncScope())
        {
            var actions = await sp.ServiceProvider.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking().Select(a => a.Action).ToListAsync();
            Assert.Contains("core-intel.scope.created", actions);
            Assert.Contains("core-intel.scope.access", actions);
            Assert.Contains("core-intel.scope.changed", actions);
            Assert.Contains("core-intel.scope.chat", actions);
            Assert.Contains("core-intel.scope.denied", actions);
            Assert.Contains("core-intel.scope.agent", actions);
        }
    }

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task A_scope_is_used_through_app_and_directory_groups_and_names_to_its_readers_only_the_sources_they_may_read()
    {
        await using var f = app.Create(app.ConnectionStringFor("scopeg_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>
        {
            ["Auth:DataKey"] = "a-data-key-for-scope-tests", ["Modules:embed"] = "true",
        });
        var admin = await KnowledgeTests.AdminAsync(f);
        var tag = Guid.NewGuid().ToString("N")[..4];
        var (gina, ginaId) = await KnowledgeTests.PersonAsync(f, admin, "scopegina" + tag);
        var (dora, doraId) = await KnowledgeTests.PersonAsync(f, admin, "scopedora" + tag);
        var (ivan, ivanId) = await KnowledgeTests.PersonAsync(f, admin, "scopeivan" + tag);
        var docs = await SourceIdAsync(admin, await UploadAsync(admin, "Shop docs " + tag, "shop.md", "# Shop\n\nThe shop sells frames."));
        Guid hidden, team, directory;
        await using (var sp = f.Services.CreateAsyncScope())
        {
            var db = sp.ServiceProvider.GetRequiredService<AppDbContext>();
            // A repository nobody here may read through Core Intel (it answers for none of them).
            var repo = new Llm.Core.CoreIntel.CoreIntelSource { Kind = Llm.Core.CoreIntel.SourceKinds.Repo, Ref = "gitlab:grp/hidden-" + tag, Name = "grp/hidden-" + tag, SeenAt = DateTimeOffset.UtcNow };
            var app1 = new Llm.Core.Access.Group { Name = "Shop team " + tag };
            var dir = new Llm.Core.Access.Group { Name = "Shop directory " + tag, Directory = "shop-" + tag };
            db.CoreIntelSources.Add(repo);
            db.Groups.AddRange(app1, dir);
            db.GroupMembers.Add(new Llm.Core.Access.GroupMember { GroupId = app1.Id, UserId = ginaId });
            (await db.Users.SingleAsync(u => u.Id == doraId)).DirectoryGroups = ["shop-" + tag];
            await db.SaveChangesAsync();
            (hidden, team, directory) = (repo.Id, app1.Id, dir.Id);
        }

        var scope = (await admin.JsonAsync(await admin.PostAsync("/api/core-intel/scopes", new
        {
            key = "shop-" + tag, name = "Shop", items = new[] { new { sourceId = docs }, new { sourceId = hidden } },
        }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync($"/api/core-intel/scopes/{scope}/members", new[]
        {
            new { kind = "group", id = team, role = "read" },
            new { kind = "group", id = directory, role = "read" },
        }));

        // Gina through her app group, Dora through her directory group: both may use it, and lock a chat to it.
        foreach (var reader in new[] { gina, dora })
        {
            Assert.Contains((await reader.JsonAsync(await reader.GetAsync("/api/core-intel/scopes"))).GetProperty("scopes").EnumerateArray(), x => x.GetProperty("id").GetGuid() == scope);
            var chat = (await reader.JsonAsync(await reader.PostAsync("/api/chat/conversations", new { }))).GetProperty("id").GetGuid();
            await StatusAssert.Is(HttpStatusCode.OK, await reader.PutAsync($"/api/core-intel/chats/{chat}/scope", new { scope = "shop-" + tag }));
            // Its page names only the sources the reader may read: the repository is counted, never named.
            var res = await reader.GetAsync($"/api/core-intel/scopes/{scope}");
            var body = await res.Content.ReadAsStringAsync();
            var page = JsonDocument.Parse(body).RootElement;
            Assert.Equal([docs], page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("source").GetGuid()));
            Assert.Equal(1, page.GetProperty("hidden").GetInt32());
            Assert.Empty(page.GetProperty("resolved").GetProperty("repos").EnumerateArray());
            Assert.DoesNotContain("grp/hidden", body, StringComparison.Ordinal);
        }
        // Ivan, in neither group, sees no scope.
        Assert.Empty((await ivan.JsonAsync(await ivan.GetAsync("/api/core-intel/scopes"))).GetProperty("scopes").EnumerateArray());
        // Who manages every scope sees all it holds.
        Assert.Equal(2, (await admin.JsonAsync(await admin.GetAsync($"/api/core-intel/scopes/{scope}"))).GetProperty("items").GetArrayLength());

        // Ivan, the admin of a scope of his own, chooses among the sources he may read: the repository is not offered, nor taken.
        var his = (await admin.JsonAsync(await admin.PostAsync("/api/core-intel/scopes", new { key = "ivan-" + tag, name = "Ivan's" }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync($"/api/core-intel/scopes/{his}/members", new[] { new { kind = "person", id = ivanId, role = "admin" } }));
        var offered = (await ivan.JsonAsync(await ivan.GetAsync("/api/core-intel/sources"))).GetProperty("sources").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(docs, offered);
        Assert.DoesNotContain(hidden, offered);
        await StatusAssert.Is(HttpStatusCode.BadRequest, await ivan.PatchAsync($"/api/core-intel/scopes/{his}", new { items = new[] { new { sourceId = hidden } } }));
        await StatusAssert.Is(HttpStatusCode.OK, await ivan.PatchAsync($"/api/core-intel/scopes/{his}", new { items = new[] { new { sourceId = docs } } }));
    }

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task CoreIntel_learns_what_a_scope_holds_for_its_people_and_the_same_nothing_for_anyone_else()
    {
        var admin = await KnowledgeTests.AdminAsync(app.Factory);
        var tag = Guid.NewGuid().ToString("N")[..6];
        var (hanna, hannaId) = await KnowledgeTests.PersonAsync(app.Factory, admin, "authzhanna" + tag);
        var (_, _) = await KnowledgeTests.PersonAsync(app.Factory, admin, "authzivan" + tag);
        Guid source;
        await using (var sp = app.Factory.Services.CreateAsyncScope())
        {
            var registry = sp.ServiceProvider.GetRequiredService<SourceRegistry>();
            await registry.ApplyAsync(new HashSet<string> { Llm.Core.CoreIntel.SourceKinds.Repo }, [new SourceRegistry.Seen("repo", $"gitlab:shop/api-{tag}", $"shop/api-{tag}", "main, v3.3")], default);
            source = await sp.ServiceProvider.GetRequiredService<AppDbContext>().CoreIntelSources.Where(s => s.Ref == $"gitlab:shop/api-{tag}").Select(s => s.Id).SingleAsync();
        }
        var scope = (await admin.JsonAsync(await admin.PostAsync("/api/core-intel/scopes", new { key = "shop-" + tag, name = "Shop", items = new[] { new { sourceId = source, refs = new[] { "v3.*" } } } })))
            .GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync($"/api/core-intel/scopes/{scope}/members", new[]
        {
            new { kind = "person", id = hannaId, role = "read" },
            new { kind = "person", id = (await app.Factory.Services.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(u => u.UserName == "admin")).Id, role = "admin" },
        }));
        var inside = app.Factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://app:8080") });

        async Task<JsonElement> AskAsync(string path, object body, string? credential = FakeCoreIntel.ChatToken)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
            if (credential is not null) req.Headers.Authorization = new("Bearer", credential);
            var res = await inside.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            return text.Length > 0 ? JsonDocument.Parse(text).RootElement.Clone() : default;
        }

        var hers = await AskAsync("/api/authz/scope", new { email = $"authzhanna{tag}@example.test", scope = "shop-" + tag });
        Assert.True(hers.GetProperty("found").GetBoolean());
        var repo = Assert.Single(hers.GetProperty("repos").EnumerateArray());
        Assert.Equal($"shop/api-{tag}", repo.GetProperty("path").GetString());
        Assert.Equal(["v3.*"], repo.GetProperty("refs").EnumerateArray().Select(r => r.GetString()));
        var his = await AskAsync("/api/authz/scope", new { email = $"authzivan{tag}@example.test", scope = "shop-" + tag });
        var nobody = await AskAsync("/api/authz/scope", new { email = $"authzivan{tag}@example.test", scope = "nope-" + tag });
        Assert.False(his.GetProperty("found").GetBoolean());
        Assert.Equal(nobody.GetRawText(), his.GetRawText());
        Assert.Contains("shop-" + tag, (await AskAsync("/api/authz/scopes", new { email = $"authzhanna{tag}@example.test" })).GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("shop-" + tag, (await AskAsync("/api/authz/scopes", new { email = $"authzivan{tag}@example.test" })).GetRawText(), StringComparison.Ordinal);
        // The wiki's code search within the scope asks Core Intel within it.
        app.CoreIntel.SearchAnswer = _ => """{"query":"x","page":1,"per_page":20,"total":0,"rows":[],"facets":{},"branches":[]}""";
        try
        {
            await StatusAssert.Is(HttpStatusCode.OK, await hanna.GetAsync($"/api/wiki/search?q=upgrade&in=code&scope=shop-{tag}"));
            Assert.Equal(scope.ToString(), app.CoreIntel.SearchScopes.Last());
        }
        finally { app.CoreIntel.SearchAnswer = null; }

        // Without Core Intel's credential: refused.
        using var bare = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/authz/scope", UriKind.Relative)) { Content = JsonContent.Create(new { email = "x", scope = "y" }) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await inside.SendAsync(bare)).StatusCode);
    }

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task A_projects_chats_and_Code_Arena_sessions_start_locked_to_its_scope_and_Code_Arena_reads_a_lock_made_on_the_web()
    {
        await using var f = app.Create(app.ConnectionStringFor("scope_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>
        {
            ["Auth:DataKey"] = "a-data-key-for-scope-tests",
        });
        var admin = await KnowledgeTests.AdminAsync(f);
        var tag = Guid.NewGuid().ToString("N")[..4];
        var name = "scopepat" + tag;
        var person = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var (patId, key) = (person.GetProperty("id").GetGuid(), person.GetProperty("apiKey").GetString()!);
        var pat = await new TestBrowser(f).SignedInAsync(name, person.GetProperty("password").GetString()!);
        var scope = (await admin.JsonAsync(await admin.PostAsync("/api/core-intel/scopes", new { key = "shop-" + tag, name = "Shop", items = Array.Empty<object>() }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync($"/api/core-intel/scopes/{scope}/members", new[] { new { kind = "person", id = patId, role = "read" } }));
        var made = await admin.PostAsync("/api/projects", new { name = "Shop " + tag });
        await StatusAssert.Is(HttpStatusCode.Created, made);
        var project = (await admin.JsonAsync(made)).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync($"/api/projects/{project}/members", new { userIds = new[] { patId }, role = "contributor" }));
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PutAsync($"/api/core-intel/projects/{project}/scope", new { scope = "shop-" + tag }));
        async Task<Guid?> ChatScopeAsync(Guid chat)
        {
            var c = await pat.JsonAsync(await pat.GetAsync($"/api/chat/conversations/{chat}"));
            return c.GetProperty("scopeId").ValueKind == JsonValueKind.Null ? null : c.GetProperty("scopeId").GetGuid();
        }

        // A chat put in the project is locked to its scope; taken out of it, the project's lock goes with it.
        var chat = (await pat.JsonAsync(await pat.PostAsync("/api/chat/conversations", new { }))).GetProperty("id").GetGuid();
        Assert.Null(await ChatScopeAsync(chat));
        await StatusAssert.Is(HttpStatusCode.OK, await pat.PutAsync($"/api/chat/conversations/{chat}/project", new { projectId = project }));
        Assert.Equal(scope, await ChatScopeAsync(chat));
        await StatusAssert.Is(HttpStatusCode.OK, await pat.PutAsync($"/api/chat/conversations/{chat}/project", new { projectId = (Guid?)null }));
        Assert.Null(await ChatScopeAsync(chat));

        // A Code Arena session started in the project is locked to it, and its reads say so.
        using var arena = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{AppFixture.Domain}"), AllowAutoRedirect = false, HandleCookies = false });
        arena.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        arena.DefaultRequestHeaders.Add("X-Requested-With", "code-arena");
        static async Task<JsonElement> Json(HttpResponseMessage res) => JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();
        var session = await Json(await arena.PostAsJsonAsync("/api/code-arena/chats", new { @ref = "20261204-1200-" + tag, place = "/w", projectId = project }));
        Assert.Equal(scope, session.GetProperty("scopeId").GetGuid());
        var id = session.GetProperty("id").GetGuid();
        var read = await Json(await arena.GetAsync($"/api/code-arena/chats/{id}"));
        Assert.Equal(scope, read.GetProperty("scopeId").GetGuid());

        // The lock taken off on the web changes no message: the short answer that nothing moved says it all the same.
        await StatusAssert.Is(HttpStatusCode.OK, await pat.PutAsync($"/api/core-intel/chats/{id}/scope", new { scope = (string?)null }));
        var again = await Json(await arena.GetAsync($"/api/code-arena/chats/{id}?stamp={Uri.EscapeDataString(read.GetProperty("stamp").GetString()!)}"));
        Assert.True(again.GetProperty("unchanged").GetBoolean());
        Assert.Equal(JsonValueKind.Null, again.GetProperty("scopeId").ValueKind);
    }
}
