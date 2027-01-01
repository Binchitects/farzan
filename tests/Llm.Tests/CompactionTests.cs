// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Llm.Api.Chat;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Compacting memories and skills: a preview that changes nothing, applied once and only to what is still as it was, undone from
/// its backup; only ever one person's own (never a pinned one, another's, the company's), from the web and from Code Arena.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class CompactionTests(AppFixture app)
{
    private sealed record Who(TestBrowser Web, string Key, Guid Id);

    private (WebApplicationFactory<Program> App, MovableClock Clock) NewApp()
    {
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        return (app.Create(app.ConnectionStringFor("compact_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), null, s => s.AddSingleton<TimeProvider>(clock)), clock);
    }

    private static async Task<(TestBrowser Admin, Who Person)> PersonAsync(WebApplicationFactory<Program> f)
    {
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "cm" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        return (admin, new Who(await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!), made.GetProperty("apiKey").GetString()!, made.GetProperty("id").GetGuid()));
    }

    private static HttpClient CodeArena(WebApplicationFactory<Program> f, string key)
    {
        var http = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{AppFixture.Domain}"), AllowAutoRedirect = false, HandleCookies = false });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        http.DefaultRequestHeaders.Add("X-Requested-With", "code-arena");
        return http;
    }

    private static async Task AddAsync(WebApplicationFactory<Program> f, params object[] rows)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    private static async Task<T> DbAsync<T>(WebApplicationFactory<Program> f, Func<AppDbContext, Task<T>> read)
    {
        using var scope = f.Services.CreateScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static Task<Dictionary<Guid, string>> TextsAsync(WebApplicationFactory<Program> f, Guid who) =>
        DbAsync(f, db => db.Memories.AsNoTracking().Where(m => m.UserId == who).ToDictionaryAsync(m => m.Id, m => m.Text));

    private static List<JsonElement> Changes(JsonElement preview) => [.. preview.GetProperty("changes").EnumerateArray()];

    private static List<Guid> Ids(JsonElement change) => [.. change.GetProperty("ids").EnumerateArray().Select(i => i.GetGuid()).Order()];

    private static List<Guid> Both(params Guid[] ids) => [.. ids.Order()];

    private static Memory M(Guid user, MovableClock clock, string text, Action<Memory>? more = null)
    {
        var m = new Memory { UserId = user, Text = text, CreatedAt = clock.Now.AddDays(-10), UpdatedAt = clock.Now.AddDays(-10), Uses = 1, UsedAt = clock.Now.AddDays(-2) };
        more?.Invoke(m);
        return m;
    }

    [Fact]
    public async Task A_persons_memories_are_previewed_applied_and_put_back_as_they_were()
    {
        var (f, clock) = NewApp();
        await using var _f = f;
        var (admin, ana) = await PersonAsync(f);
        var (_, ben) = await PersonAsync(f);
        var first = M(ana.Id, clock, "Deploys the payment service with Podman on the build server.", m => m.Uses = 5);
        var second = M(ana.Id, clock, "Deploys payment service with Podman on build server.", m => m.CreatedAt = clock.Now.AddDays(-5));
        var elsewhere = M(ana.Id, clock, "Deploys payment service with Podman on build server.", m => (m.Scope, m.ProjectKey) = (Memory.Project, "git.test/a/b"));
        var pinned = M(ana.Id, clock, "Deploys the payment service with Podman on our build server.", m => m.Pinned = true);
        var stale = M(ana.Id, clock, "Likes the office plants watered on Fridays.", m => (m.Uses, m.UsedAt, m.CreatedAt) = (0, null, clock.Now.AddDays(-200)));
        var longOne = M(ana.Id, clock, "Prefers answers that start with the conclusion " + new string('x', 320) + ".");
        var proposed = M(ana.Id, clock, "Deploys payment service with Podman on build servers.", m => m.Proposed = true);
        var bens = M(ben.Id, clock, "Deploys payment service with Podman on build server.");
        var company = M(ana.Id, clock, "Deploys payment service with Podman on build server.", m => m.Scope = Memory.Company);
        await AddAsync(f, first, second, elsewhere, pinned, stale, longOne, proposed, bens, company);
        var before = await TextsAsync(f, ana.Id);

        var preview = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/memories/compact/preview", new { scope = "all", mode = "both" }));
        var changes = Changes(preview);
        Assert.Equal(["drop", "merge", "summarise"], changes.Select(c => c.GetProperty("kind").GetString()));
        Assert.Equal([stale.Id], Ids(changes[0]));
        Assert.False(changes[0].TryGetProperty("into", out _));
        Assert.Equal(Both(first.Id, second.Id), Ids(changes[1]));
        Assert.Equal("Deploys payment service with Podman on build server. (merged)", changes[1].GetProperty("into").GetProperty("text").GetString());
        Assert.Equal([longOne.Id], Ids(changes[2]));
        var totals = preview.GetProperty("totals");
        Assert.Equal(totals.GetProperty("before").GetInt32() - changes.Sum(c => c.GetProperty("saves").GetProperty("tokens").GetInt32()), totals.GetProperty("after").GetInt32());
        // A preview changes nothing.
        Assert.Equal(before, await TextsAsync(f, ana.Id));

        var id = preview.GetProperty("previewId").GetGuid();
        // Another person, an admin among them, cannot apply it; nor learn that it is there.
        foreach (var other in new[] { ben.Web, admin })
        {
            await StatusAssert.Is(HttpStatusCode.Gone, await other.PostAsync("/api/account/memories/compact/apply", new { previewId = id }));
        }
        await StatusAssert.Is(HttpStatusCode.BadRequest, await ana.Web.PostAsync("/api/account/memories/compact/apply", new { previewId = id, only = new[] { 3 } }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await ana.Web.PostAsync("/api/account/memories/compact/apply", new { previewId = id, only = Array.Empty<int>() }));
        var applied = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/memories/compact/apply", new { previewId = id, only = new[] { 0, 1 } }));
        Assert.Equal(2, applied.GetProperty("applied").GetInt32());
        var after = await TextsAsync(f, ana.Id);
        Assert.Equal("Deploys payment service with Podman on build server. (merged)", after[first.Id]);
        Assert.Equal(before.Keys.Except([second.Id, stale.Id]).Order(), after.Keys.Order());
        Assert.Equal(before[longOne.Id], after[longOne.Id]);
        Assert.Equal(6, await DbAsync(f, db => db.Memories.Where(m => m.Id == first.Id).Select(m => m.Uses).SingleAsync()));
        Assert.Equal(bens.Text, (await TextsAsync(f, ben.Id))[bens.Id]);
        // Once.
        await StatusAssert.Is(HttpStatusCode.Conflict, await ana.Web.PostAsync("/api/account/memories/compact/apply", new { previewId = id }));

        var done = (await ana.Web.JsonAsync(await ana.Web.GetAsync("/api/account/memories/compact"))).GetProperty("compactions").EnumerateArray().Single();
        Assert.True(done.GetProperty("canUndo").GetBoolean());
        Assert.Equal(Both(first.Id, second.Id), Ids(done.GetProperty("changes")[1]));
        Assert.Equal(2, done.GetProperty("changes")[1].GetProperty("before").GetArrayLength());

        var backup = applied.GetProperty("backupId").GetGuid();
        await StatusAssert.Is(HttpStatusCode.Gone, await ben.Web.PostAsync("/api/account/memories/compact/undo", new { backupId = backup }));
        var undone = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/memories/compact/undo", new { backupId = backup }));
        Assert.Equal(3, undone.GetProperty("restored").GetInt32());
        Assert.Equal(before, await TextsAsync(f, ana.Id));
        Assert.Equal(5, await DbAsync(f, db => db.Memories.Where(m => m.Id == first.Id).Select(m => m.Uses).SingleAsync()));
        await StatusAssert.Is(HttpStatusCode.Conflict, await ana.Web.PostAsync("/api/account/memories/compact/undo", new { backupId = backup }));

        // The audit log says that it was done, and not one word of what.
        var audit = await DbAsync(f, db => db.AuditEvents.AsNoTracking().Where(e => e.Action.StartsWith("memories.compact")).ToListAsync());
        Assert.Equal(["memories.compact", "memories.compact.undo"], audit.Select(e => e.Action).Order());
        Assert.DoesNotContain(audit, e => $"{e.Target} {e.Detail}".Contains("Podman", StringComparison.Ordinal));
    }

    [Fact]
    public async Task What_changed_since_the_preview_is_skipped_and_what_was_edited_or_forgotten_since_is_not_undone()
    {
        var (f, clock) = NewApp();
        await using var _f = f;
        var (_, ana) = await PersonAsync(f);
        string[] pairs = ["Builds the billing tool with Bazel on Linux machines.", "Writes the weekly report in Markdown every Monday.", "Reviews merge requests before lunch with two people."];
        var all = pairs.Select(t => (Keep: M(ana.Id, clock, t, m => m.Uses = 9), Gone: M(ana.Id, clock, t.TrimEnd('.'), m => m.CreatedAt = clock.Now.AddDays(-4)))).ToList();
        await AddAsync(f, [.. all.SelectMany(p => new object[] { p.Keep, p.Gone })]);

        async Task<JsonElement> PreviewAsync() => await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/memories/compact/preview", new { scope = "all", mode = "merge" }));
        var preview = await PreviewAsync();
        Assert.Equal(3, Changes(preview).Count);
        // The same words need no model.
        Assert.All(Changes(preview), c => Assert.DoesNotContain("(merged)", c.GetProperty("into").GetProperty("text").GetString(), StringComparison.Ordinal));
        // One is pinned after the preview: its change is skipped.
        var place = Changes(preview).FindIndex(c => Ids(c).Contains(all[0].Gone.Id));
        await StatusAssert.Is(HttpStatusCode.OK, await ana.Web.PutAsync($"/api/account/memories/{all[0].Gone.Id}", new { pinned = true }));
        var applied = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/memories/compact/apply", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        Assert.Equal((2, place), (applied.GetProperty("applied").GetInt32(), applied.GetProperty("skipped")[0].GetInt32()));
        Assert.Contains(all[0].Gone.Id, (await TextsAsync(f, ana.Id)).Keys);

        // The second's is edited, the third's forgotten: the edit stays (its twin comes back), the forgotten one stays forgotten.
        await StatusAssert.Is(HttpStatusCode.OK, await ana.Web.PutAsync($"/api/account/memories/{all[1].Keep.Id}", new { text = "Writes the report on Tuesdays now." }));
        await StatusAssert.Is(HttpStatusCode.NoContent, await ana.Web.Http.DeleteAsync(new Uri($"/api/account/memories/{all[2].Keep.Id}", UriKind.Relative)));
        var undone = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/memories/compact/undo", new { backupId = applied.GetProperty("backupId").GetGuid() }));
        Assert.Equal(1, undone.GetProperty("restored").GetInt32());
        var texts = await TextsAsync(f, ana.Id);
        Assert.Equal("Writes the report on Tuesdays now.", texts[all[1].Keep.Id]);
        Assert.Equal(all[1].Gone.Text, texts[all[1].Gone.Id]);
        Assert.DoesNotContain(all[2].Keep.Id, texts.Keys);
        Assert.DoesNotContain(all[2].Gone.Id, texts.Keys);

        // All of a preview changed since: a conflict, and the preview is not used up; past its time, it is gone.
        var twins = new[] { M(ana.Id, clock, "Keeps the office keys in the top drawer"), M(ana.Id, clock, "Keeps the office keys in the top drawer.") };
        await AddAsync(f, twins[0], twins[1]);
        preview = await PreviewAsync();
        var only = new[] { Changes(preview).FindIndex(c => Ids(c).Contains(twins[0].Id)) };
        await StatusAssert.Is(HttpStatusCode.NoContent, await ana.Web.Http.DeleteAsync(new Uri($"/api/account/memories/{twins[0].Id}", UriKind.Relative)));
        for (var i = 0; i < 2; i++)
        {
            var refused = await ana.Web.PostAsync("/api/account/memories/compact/apply", new { previewId = preview.GetProperty("previewId").GetGuid(), only });
            Assert.Equal("changed", JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("status").GetString());
        }
        clock.Now += Compactor.PreviewFor + TimeSpan.FromMinutes(1);
        await StatusAssert.Is(HttpStatusCode.Gone, await ana.Web.PostAsync("/api/account/memories/compact/apply", new { previewId = preview.GetProperty("previewId").GetGuid() }));
    }

    [Fact]
    public async Task A_backup_past_its_time_lets_go_of_the_words_and_keeps_which_became_which()
    {
        var (f, clock) = NewApp();
        await using var _f = f;
        var (_, ana) = await PersonAsync(f);
        var twins = new[] { M(ana.Id, clock, "Takes the train on Mondays"), M(ana.Id, clock, "Takes the train on Mondays.") };
        await AddAsync(f, twins[0], twins[1]);
        var preview = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/memories/compact/preview", new { scope = "all", mode = "merge" }));
        var applied = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/memories/compact/apply", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        // One never applied goes altogether.
        await ana.Web.PostAsync("/api/account/memories/compact/preview", new { scope = "all", mode = "merge" });
        clock.Now += Compactor.BackupFor + TimeSpan.FromMinutes(1);
        await f.Services.GetRequiredService<MemoryUpkeep>().RunAsync(CancellationToken.None);
        var row = await DbAsync(f, db => db.Compactions.AsNoTracking().SingleAsync());
        Assert.Null(row.Backup);
        Assert.DoesNotContain("train", row.Changes, StringComparison.Ordinal);
        Assert.All(twins, t => Assert.Contains(t.Id.ToString(), row.Changes, StringComparison.Ordinal));
        using var scope = f.Services.CreateScope();
        var me = await DbAsync(f, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == ana.Id));
        var late = await scope.ServiceProvider.GetRequiredService<Compactor>().UndoAsync(new CompactOwner(me), Compaction.Memories, new CompactUndoRequest(applied.GetProperty("backupId").GetString()), default);
        Assert.Equal(410, Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(late).StatusCode);
    }

    [Fact]
    public async Task Code_Arena_compacts_with_the_persons_key_as_its_client_reads_it()
    {
        var (f, clock) = NewApp();
        await using var _f = f;
        var (admin, ana) = await PersonAsync(f);
        var (_, ben) = await PersonAsync(f);
        var arena = CodeArena(f, ana.Key);
        var inProject = M(ana.Id, clock, "Runs the tests with nextest in this repository", m => (m.Scope, m.ProjectKey, m.Kind) = (Memory.Project, "git.test/a/b", Memory.HowTo));
        var twin = M(ana.Id, clock, "Runs the tests with nextest in this repository.", m => (m.Scope, m.ProjectKey, m.Kind) = (Memory.Project, "git.test/a/b", Memory.HowTo));
        var mine = M(ana.Id, clock, "Likes short answers");
        var mineToo = M(ana.Id, clock, "Likes short answers.");
        var bens = M(ben.Id, clock, "Ben's secret is the blue door.");
        await AddAsync(f, inProject, twin, mine, mineToo, bens);

        async Task<JsonElement> AskAsync(object scope, HttpStatusCode status = HttpStatusCode.OK, string store = "memories", string mode = "both")
        {
            var res = await arena.PostAsJsonAsync($"/api/code-arena/{store}/compact/preview", new { scope, mode, maxItems = 50 });
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.StatusCode == status, $"{res.StatusCode}: {text}");
            return JsonDocument.Parse(text).RootElement.Clone();
        }
        Assert.Equal(Both(inProject.Id, twin.Id), Ids(Changes(await AskAsync("project:git.test/a/b")).Single()));
        Assert.Equal(Both(inProject.Id, twin.Id), Ids(Changes(await AskAsync("tag:howto")).Single()));
        Assert.Equal(Both(mine.Id, mineToo.Id), Ids(Changes(await AskAsync(new { ids = new[] { mine.Id, mineToo.Id, bens.Id } })).Single()));
        Assert.Empty(Changes(await AskAsync(new { ids = new[] { bens.Id } })));
        foreach (var bad in new object[] { "tag:rust", "everything", "tag:", new { ids = new[] { "L:1a2b3c4d" } }, new { ids = Array.Empty<string>() }, 7 })
        {
            Assert.Equal("scope", (await AskAsync(bad, HttpStatusCode.BadRequest)).GetProperty("status").GetString());
        }
        await AskAsync("all", HttpStatusCode.BadRequest, mode: "squash");
        await AskAsync("project:git.test/a/b", HttpStatusCode.BadRequest, store: "skills");

        // What is not there is never a 404: its client would read that as "this Arena does not have it".
        foreach (var id in new[] { Guid.NewGuid().ToString(), "nonsense", "" })
        {
            await StatusAssert.Is(HttpStatusCode.Gone, await arena.PostAsJsonAsync("/api/code-arena/memories/compact/apply", new { previewId = id }));
            await StatusAssert.Is(HttpStatusCode.Gone, await arena.PostAsJsonAsync("/api/code-arena/skills/compact/undo", new { backupId = id }));
        }
        var preview = await AskAsync("all");
        Assert.Equal(JsonValueKind.String, preview.GetProperty("expiresAt").ValueKind);
        // A memories' preview is no skills' preview.
        await StatusAssert.Is(HttpStatusCode.Gone, await arena.PostAsJsonAsync("/api/code-arena/skills/compact/apply", new { previewId = preview.GetProperty("previewId").GetString() }));
        var applied = JsonDocument.Parse(await (await arena.PostAsJsonAsync("/api/code-arena/memories/compact/apply", new { previewId = preview.GetProperty("previewId").GetString() })).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(2, applied.GetProperty("applied").GetInt32());
        // And it is undone on the web: one backup for both.
        await StatusAssert.Is(HttpStatusCode.OK, await ana.Web.PostAsync("/api/account/memories/compact/undo", new { backupId = applied.GetProperty("backupId").GetString() }));

        await StatusAssert.Is(HttpStatusCode.Unauthorized, await CodeArena(f, "sk-nobody").PostAsJsonAsync("/api/code-arena/memories/compact/preview", new { scope = "all", mode = "both" }));
        // Memory off: nothing is compacted.
        await ana.Web.PutAsync("/api/account/memories/settings", new { on = false });
        Assert.Equal("off", (await AskAsync("all", HttpStatusCode.Conflict)).GetProperty("status").GetString());

        // Admins see how many, never whose nor a word; and a person does not see the admins' page.
        var totals = await (await admin.GetAsync("/api/admin/memories/compact/totals")).Content.ReadAsStringAsync();
        Assert.Contains("\"applied\":1", totals, StringComparison.Ordinal);
        Assert.DoesNotContain("nextest", totals, StringComparison.Ordinal);
        Assert.DoesNotContain("nextest", await (await admin.GetAsync("/api/admin/memories/compact")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.Web.GetAsync("/api/admin/memories/compact/totals"));

        // Forget all: the words in the backups too.
        Assert.True(await DbAsync(f, db => db.Compactions.AnyAsync(c => c.UserId == ana.Id)));
        await StatusAssert.Is(HttpStatusCode.NoContent, await ana.Web.Http.DeleteAsync(new Uri("/api/account/memories", UriKind.Relative)));
        Assert.False(await DbAsync(f, db => db.Compactions.AnyAsync(c => c.UserId == ana.Id)));
    }

    [Fact]
    public async Task Skills_alike_are_merged_long_ones_summarised_and_come_back_with_their_histories()
    {
        var (f, clock) = NewApp();
        await using var _f = f;
        var (admin, ana) = await PersonAsync(f);
        var (_, ben) = await PersonAsync(f);
        Skill S(string name, string text, Action<Skill>? more = null)
        {
            var s = new Skill { UserId = ana.Id, Name = name, Title = name, Description = $"For {name}.", Instructions = text, CreatedAt = clock.Now.AddDays(-9), UpdatedAt = clock.Now.AddDays(-9) };
            more?.Invoke(s);
            return s;
        }
        var notes = "Write the release notes of {{version}} from the merged changes, grouped by what they change for people, newest first.";
        var older = S("notes", notes);
        var newer = S("notes-two", notes + " One line each.", s => s.UpdatedAt = clock.Now.AddDays(-1));
        var otherParameter = S("notes-three", notes.Replace("version", "tag", StringComparison.Ordinal));
        var shared = S("notes-shared", notes, s => (s.Sharing, s.Groups) = (SkillSharing.Groups, [Guid.NewGuid()]));
        var unsafeOne = S("notes-unsafe", notes, s => s.ScanRecommendation = Skill.UnsafeScan);
        var filler = string.Join('\n', Enumerable.Repeat("Filler that says nothing new at all.", 60));
        var wordy = S("triage", $"Triage the issue {{{{issue}}}} with $ARGUMENTS.\n{filler}\nLabel it.");
        var lossy = S("lossy", $"Review {{{{file}}}} [lossy].\n{filler}");
        var bens = S("notes", notes, s => s.UserId = ben.Id);
        await AddAsync(f, older, newer, otherParameter, shared, unsafeOne, wordy, lossy, bens);
        await AddAsync(f, new SkillChange { SkillId = older.Id, UserId = ana.Id, Action = SkillChange.LearnedAction, Reason = "From a chat", After = "{}" });

        var preview = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/skills/compact/preview", new { scope = "all", mode = "both" }));
        var changes = Changes(preview);
        // The one whose summary lost its parameter is left out, as are those shared, held as unsafe, of other parameters, and another's.
        Assert.Equal(["merge", "summarise"], changes.Select(c => c.GetProperty("kind").GetString()));
        Assert.Equal(Both(older.Id, newer.Id), Ids(changes[0]));
        Assert.EndsWith("(merged)", changes[0].GetProperty("into").GetProperty("body").GetString(), StringComparison.Ordinal);
        Assert.Equal("Triage the issue {{issue}} with $ARGUMENTS.\nLabel it.", changes[1].GetProperty("into").GetProperty("body").GetString());

        var applied = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/skills/compact/apply", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        Assert.Equal(2, applied.GetProperty("applied").GetInt32());
        var left = await DbAsync(f, db => db.Skills.AsNoTracking().Where(s => s.UserId == ana.Id).ToDictionaryAsync(s => s.Name));
        Assert.DoesNotContain("notes", left.Keys);
        Assert.Equal(("For notes-two.\nFor notes.", 2), (left["notes-two"].Description, left["notes-two"].Version));

        // The name was given to another meanwhile: the one that comes back takes the next, with its history.
        await StatusAssert.Is(HttpStatusCode.Created, await ana.Web.PostAsync("/api/skills", new { name = "notes", title = "Other", instructions = "Something else." }));
        var undone = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/skills/compact/undo", new { backupId = applied.GetProperty("backupId").GetGuid() }));
        Assert.Equal(3, undone.GetProperty("restored").GetInt32());
        left = await DbAsync(f, db => db.Skills.AsNoTracking().Where(s => s.UserId == ana.Id).ToDictionaryAsync(s => s.Name));
        Assert.Equal((older.Id, older.Instructions), (left["notes-2"].Id, left["notes-2"].Instructions));
        Assert.Equal((newer.Instructions, "For notes-two."), (left["notes-two"].Instructions, left["notes-two"].Description));
        Assert.Equal(wordy.Instructions, left["triage"].Instructions);
        Assert.Equal(1, await DbAsync(f, db => db.SkillChanges.CountAsync(c => c.SkillId == older.Id)));
        Assert.Equal(1, await DbAsync(f, db => db.Skills.CountAsync(s => s.UserId == ben.Id)));

        // The company's: the admins who keep them, and no person's skill among them.
        await AddAsync(f, S("house", notes, s => (s.UserId, s.Sharing) = (null, SkillSharing.Company)), S("house-two", notes, s => (s.UserId, s.Sharing) = (null, SkillSharing.Company)));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await ana.Web.PostAsync("/api/admin/skills/compact/preview", new { scope = "all", mode = "merge" }));
        var company = await admin.JsonAsync(await admin.PostAsync("/api/admin/skills/compact/preview", new { scope = "all", mode = "merge" }));
        Assert.Equal("/house, /house-two do nearly the same", Changes(company).Single().GetProperty("reason").GetString());
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync("/api/admin/skills/compact/apply", new { previewId = company.GetProperty("previewId").GetGuid() }));
        Assert.Equal(1, await DbAsync(f, db => db.Skills.CountAsync(s => s.UserId == null && s.Name.StartsWith("house"))));
    }

    [Fact]
    public async Task Nothing_is_compacted_while_a_persons_processing_is_restricted_and_it_goes_with_them()
    {
        var (f, clock) = NewApp();
        await using var _f = f;
        var (_, ana) = await PersonAsync(f);
        await AddAsync(f, M(ana.Id, clock, "Likes tea in the morning"), M(ana.Id, clock, "Likes tea in the morning."));
        var preview = await ana.Web.JsonAsync(await ana.Web.PostAsync("/api/account/memories/compact/preview", new { scope = "all", mode = "merge" }));
        await DbAsync(f, db => db.Users.Where(u => u.Id == ana.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.ProcessingRestrictedAt, clock.Now)));
        await StatusAssert.Is(HttpStatusCode.Conflict, await ana.Web.PostAsync("/api/account/memories/compact/apply", new { previewId = preview.GetProperty("previewId").GetGuid() }));
        await StatusAssert.Is(HttpStatusCode.Conflict, await ana.Web.PostAsync("/api/account/skills/compact/preview", new { scope = "all", mode = "merge" }));
        Assert.Equal(2, (await TextsAsync(f, ana.Id)).Count);
        await DbAsync(f, db => db.Users.Where(u => u.Id == ana.Id).ExecuteDeleteAsync());
        Assert.False(await DbAsync(f, db => db.Compactions.AnyAsync(c => c.UserId == ana.Id)));
    }
}
