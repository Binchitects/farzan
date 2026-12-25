// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Llm.Api.Retention;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Active sessions: each sign-in is a server-side record the cookie points to. A person lists and ends their own; whoever holds
/// people.read sees who is signed in, and people.passwords ends them (audited); nobody lists or ends another person's without
/// that; an ended, expired or unknown session is refused at once; the record of ended ones goes after the retention time.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class ActiveSessionsTests(AppFixture app)
{
    private const string Firefox = "Mozilla/5.0 (X11; Linux x86_64; rv:133.0) Gecko/20100101 Firefox/133.0";
    private const string Edge = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.2903.51";

    private Task<TestBrowser> AdminAsync() => new TestBrowser(app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);

    private async Task<(Guid Id, string Name, string Password)> MakeAsync(TestBrowser admin)
    {
        var name = "ses" + Guid.NewGuid().ToString("N")[..10];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        return (made.GetProperty("id").GetGuid(), name, made.GetProperty("password").GetString()!);
    }

    private async Task<TestBrowser> BrowserAsync(string name, string password, string agent)
    {
        var b = new TestBrowser(app.Factory);
        b.Http.DefaultRequestHeaders.UserAgent.ParseAdd(agent);
        return await b.SignedInAsync(name, password);
    }

    private static async Task<List<JsonElement>> OwnAsync(TestBrowser b)
    {
        var res = await b.GetAsync("/api/account/sessions");
        await StatusAssert.Is(HttpStatusCode.OK, res);
        return [.. (await b.JsonAsync(res)).GetProperty("sessions").EnumerateArray()];
    }

    private static async Task<HttpStatusCode> PingAsync(TestBrowser b) => (await b.GetAsync("/api/account/sessions")).StatusCode;

    private async Task<List<AuditEvent>> AuditAsync(string action, string target)
    {
        await using var scope = app.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEvents.AsNoTracking().Where(e => e.Action == action && e.Target == target).ToListAsync();
    }

    [Fact]
    public async Task A_person_lists_their_sessions_with_browser_address_and_method_and_which_one_is_this()
    {
        var admin = await AdminAsync();
        var (_, name, password) = await MakeAsync(admin);
        var firefox = await BrowserAsync(name, password, Firefox);
        var edge = await BrowserAsync(name, password, Edge);

        var seen = await OwnAsync(firefox);
        Assert.Equal(2, seen.Count);
        var mine = Assert.Single(seen, s => s.GetProperty("current").GetBoolean());
        Assert.Equal("Firefox 133", mine.GetProperty("browser").GetString());
        Assert.Equal("Linux", mine.GetProperty("system").GetString());
        Assert.Equal(firefox.Ip, mine.GetProperty("ip").GetString());
        Assert.Equal("local", mine.GetProperty("method").GetString());
        var other = Assert.Single(seen, s => !s.GetProperty("current").GetBoolean());
        Assert.Equal("Edge 131", other.GetProperty("browser").GetString());
        Assert.Equal("Windows", other.GetProperty("system").GetString());
        Assert.Equal(edge.Ip, other.GetProperty("ip").GetString());
    }

    [Fact]
    [Trait("Control", "IAM-02")]
    public async Task Ending_another_session_stops_that_browser_at_once_and_keeps_this_one()
    {
        var admin = await AdminAsync();
        var (_, name, password) = await MakeAsync(admin);
        var first = await BrowserAsync(name, password, Firefox);
        var second = await BrowserAsync(name, password, Edge);
        Assert.Equal(HttpStatusCode.OK, await PingAsync(second));

        var target = Assert.Single(await OwnAsync(first), s => !s.GetProperty("current").GetBoolean()).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await first.Http.DeleteAsync(new Uri($"/api/account/sessions/{target}", UriKind.Relative)));

        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(second));
        Assert.Equal(HttpStatusCode.OK, await PingAsync(first));
        Assert.Single(await OwnAsync(first));
        Assert.Single(await AuditAsync("session.end", name));
    }

    [Fact]
    public async Task Sign_out_all_other_sessions_keeps_only_this_one()
    {
        var admin = await AdminAsync();
        var (_, name, password) = await MakeAsync(admin);
        var here = await BrowserAsync(name, password, Firefox);
        var a = await BrowserAsync(name, password, Edge);
        var b = await BrowserAsync(name, password, Edge);

        var res = await here.PostAsync("/api/account/sessions/end-others");
        await StatusAssert.Is(HttpStatusCode.OK, res);
        Assert.Equal(2, (await here.JsonAsync(res)).GetProperty("ended").GetInt32());
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(a));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(b));
        Assert.Single(await OwnAsync(here));
    }

    [Fact]
    public async Task Ending_this_session_signs_this_browser_out()
    {
        var admin = await AdminAsync();
        var (_, name, password) = await MakeAsync(admin);
        var here = await BrowserAsync(name, password, Firefox);
        var id = Assert.Single(await OwnAsync(here)).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await here.Http.DeleteAsync(new Uri($"/api/account/sessions/{id}", UriKind.Relative)));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(here));
    }

    [Fact]
    public async Task Signing_out_ends_the_record_and_the_old_cookie_is_refused()
    {
        var admin = await AdminAsync();
        var (id, name, password) = await MakeAsync(admin);
        var b = await BrowserAsync(name, password, Firefox);
        var cookie = string.Join("; ", b.Cookies());
        await StatusAssert.Is(HttpStatusCode.NoContent, await b.PostAsync("/api/auth/logout"));

        await using var scope = app.Factory.Services.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().UserSessions.AsNoTracking().SingleAsync(s => s.UserId == id);
        Assert.Equal(UserSession.BySelf, row.EndedBy);
        // The cookie as it was, sent by a browser that kept it: still refused.
        var replay = new TestBrowser(app.Factory);
        replay.Http.DefaultRequestHeaders.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(replay));
    }

    [Fact]
    [Trait("Control", "IAM-02")]
    public async Task Nobody_lists_or_ends_another_persons_sessions()
    {
        var admin = await AdminAsync();
        var (_, aName, aPassword) = await MakeAsync(admin);
        var (bId, bName, bPassword) = await MakeAsync(admin);
        var a = await BrowserAsync(aName, aPassword, Firefox);
        var b = await BrowserAsync(bName, bPassword, Edge);
        var bSession = Assert.Single(await OwnAsync(b)).GetProperty("id").GetGuid();

        // Their own list holds only their own.
        Assert.DoesNotContain(await OwnAsync(a), s => s.GetProperty("id").GetGuid() == bSession);
        // B's id among A's own: unknown; and B stays signed in.
        await StatusAssert.Is(HttpStatusCode.NotFound, await a.Http.DeleteAsync(new Uri($"/api/account/sessions/{bSession}", UriKind.Relative)));
        // The admin's routes are people.read / people.passwords's.
        await StatusAssert.Is(HttpStatusCode.Forbidden, await a.GetAsync("/api/admin/sessions"));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await a.Http.DeleteAsync(new Uri($"/api/admin/people/{bId}/sessions/{bSession}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await a.PostAsync($"/api/admin/people/{bId}/sign-out"));
        Assert.Equal(HttpStatusCode.OK, await PingAsync(b));
        Assert.Single(await OwnAsync(b));
    }

    [Fact]
    public async Task A_reader_of_people_sees_who_is_signed_in_but_cannot_end_a_session()
    {
        var admin = await AdminAsync();
        var (_, readerName, readerPassword) = await MakeAsync(admin);
        var (_, subjectName, subjectPassword) = await MakeAsync(admin);
        var role = await admin.JsonAsync(await admin.PostAsync("/api/admin/access/roles", new { name = "Sess " + Guid.NewGuid().ToString("N")[..8], permissions = new[] { "people.read" } }));
        var reader = await MakeAsync(admin);
        await StatusAssert.Is(HttpStatusCode.Created, await admin.PostAsync("/api/admin/access/assignments", new { roleId = role.GetProperty("id").GetGuid(), subjectKind = "Person", subjectId = reader.Id }));
        var readerBrowser = await BrowserAsync(reader.Name, reader.Password, Firefox);
        _ = (readerName, readerPassword);
        var subject = await BrowserAsync(subjectName, subjectPassword, Edge);

        var res = await readerBrowser.GetAsync($"/api/admin/sessions?q={subjectName}");
        await StatusAssert.Is(HttpStatusCode.OK, res);
        var person = Assert.Single((await readerBrowser.JsonAsync(res)).GetProperty("people").EnumerateArray());
        var sid = Assert.Single(person.GetProperty("sessions").EnumerateArray()).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.Forbidden, await readerBrowser.Http.DeleteAsync(new Uri($"/api/admin/people/{person.GetProperty("userId").GetGuid()}/sessions/{sid}", UriKind.Relative)));
        Assert.Equal(HttpStatusCode.OK, await PingAsync(subject));
    }

    [Fact]
    [Trait("Control", "IAM-02")]
    public async Task An_admin_sees_who_is_online_filters_and_ends_one_session_or_all_of_a_persons_with_an_audit_entry()
    {
        var admin = await AdminAsync();
        var (id, name, password) = await MakeAsync(admin);
        var first = await BrowserAsync(name, password, Firefox);
        var second = await BrowserAsync(name, password, Edge);

        var res = await admin.GetAsync($"/api/admin/sessions?q={name}");
        await StatusAssert.Is(HttpStatusCode.OK, res);
        var body = await admin.JsonAsync(res);
        var person = Assert.Single(body.GetProperty("people").EnumerateArray());
        Assert.Equal(name, person.GetProperty("userName").GetString());
        Assert.True(person.GetProperty("online").GetBoolean());
        Assert.Equal(2, person.GetProperty("count").GetInt32());
        // The filters: by the address, by online.
        var byIp = await admin.JsonAsync(await admin.GetAsync($"/api/admin/sessions?q={first.Ip}"));
        Assert.Contains(byIp.GetProperty("people").EnumerateArray(), p => p.GetProperty("userName").GetString() == name);
        var offline = await admin.JsonAsync(await admin.GetAsync($"/api/admin/sessions?q={name}&online=false"));
        Assert.Empty(offline.GetProperty("people").EnumerateArray());
        var nobody = await admin.JsonAsync(await admin.GetAsync($"/api/admin/sessions?q=nobody-{Guid.NewGuid():N}"));
        Assert.Empty(nobody.GetProperty("people").EnumerateArray());

        var firstId = Assert.Single(await OwnAsync(first), x => x.GetProperty("current").GetBoolean()).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"/api/admin/people/{id}/sessions/{firstId}", UriKind.Relative)));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(first));
        Assert.Equal(HttpStatusCode.OK, await PingAsync(second));
        // Ending the same one again, or one that is not theirs: unknown.
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.Http.DeleteAsync(new Uri($"/api/admin/people/{id}/sessions/{firstId}", UriKind.Relative)));
        var ended = Assert.Single(await AuditAsync("session.end", name));
        Assert.Contains("ended by an admin", ended.Detail);

        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync($"/api/admin/people/{id}/sign-out"));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(second));
        Assert.Single(await AuditAsync("person.sign_out", name));
        var gone = await admin.JsonAsync(await admin.GetAsync($"/api/admin/sessions?q={name}"));
        Assert.Empty(gone.GetProperty("people").EnumerateArray());
    }

    [Fact]
    public async Task Changing_the_password_ends_the_other_sessions_and_keeps_this_one()
    {
        var admin = await AdminAsync();
        var (_, name, password) = await MakeAsync(admin);
        var here = await BrowserAsync(name, password, Firefox);
        var other = await BrowserAsync(name, password, Edge);
        await StatusAssert.Is(HttpStatusCode.NoContent, await here.PostAsync("/api/account/password", new { current = password, next = "a long unlikely passphrase 7391 for tests" }));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(other));
        Assert.Equal(HttpStatusCode.OK, await PingAsync(here));
        Assert.Single(await OwnAsync(here));
    }

    [Fact]
    public async Task Disabling_a_person_ends_their_sessions_and_a_deleted_person_leaves_no_record()
    {
        var admin = await AdminAsync();
        var (id, name, password) = await MakeAsync(admin);
        var b = await BrowserAsync(name, password, Firefox);
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PatchAsync($"/api/admin/people/{id}", new { disabled = true }));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(b));
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<AppDbContext>().UserSessions.AsNoTracking().SingleAsync(s => s.UserId == id);
            Assert.Equal(UserSession.ByDisabled, row.EndedBy);
        }
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"/api/admin/people/{id}", UriKind.Relative)));
        await using var after = app.Factory.Services.CreateAsyncScope();
        Assert.False(await after.ServiceProvider.GetRequiredService<AppDbContext>().UserSessions.AnyAsync(s => s.UserId == id));
    }

    [Fact]
    public async Task A_session_past_its_cap_is_refused_and_activity_is_written_once_a_minute_not_per_request()
    {
        var admin = await AdminAsync();
        var (id, name, password) = await MakeAsync(admin);
        var expired = await BrowserAsync(name, password, Firefox);
        var live = await BrowserAsync(name, password, Edge);
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // The first sign-in of the two (nothing has used either yet, so no answer is kept).
            var oldest = await db.UserSessions.Where(s => s.UserId == id).OrderBy(s => s.CreatedAt).Select(s => s.Id).FirstAsync();
            await db.UserSessions.Where(s => s.Id == oldest).ExecuteUpdateAsync(set => set.SetProperty(s => s.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(expired));

        Assert.Equal(HttpStatusCode.OK, await PingAsync(live));
        async Task<DateTimeOffset> SeenAsync()
        {
            await using var scope = app.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().UserSessions.AsNoTracking().Where(s => s.UserId == id && s.EndedAt == null && s.ExpiresAt > DateTimeOffset.UtcNow).Select(s => s.LastSeenAt).SingleAsync();
        }
        var before = await SeenAsync();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(HttpStatusCode.OK, await PingAsync(live));
        }
        Assert.Equal(before, await SeenAsync());
    }

    [Fact]
    public async Task A_cookie_without_a_session_record_is_refused()
    {
        var admin = await AdminAsync();
        var (id, name, password) = await MakeAsync(admin);
        var b = await BrowserAsync(name, password, Firefox);
        await using (var scope = app.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().UserSessions.Where(s => s.UserId == id).ExecuteDeleteAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(b));
    }

    [Fact]
    [Trait("Control", "IAM-02")]
    public async Task The_sweep_deletes_ended_and_expired_records_after_the_retention_time_and_keeps_open_ones()
    {
        var admin = await AdminAsync();
        var (id, name, password) = await MakeAsync(admin);
        var open = await BrowserAsync(name, password, Firefox);
        await using var scope = app.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        UserSession Row(DateTimeOffset created, DateTimeOffset expires, DateTimeOffset? ended) =>
            new() { UserId = id, Method = UserSession.Local, CreatedAt = created, LastSeenAt = created, ExpiresAt = expires, EndedAt = ended, EndedBy = ended is null ? null : UserSession.BySelf };
        var longEnded = Row(now.AddDays(-200), now.AddDays(-199), now.AddDays(-100));
        var recentEnded = Row(now.AddDays(-20), now.AddDays(-19), now.AddDays(-10));
        var longExpired = Row(now.AddDays(-200), now.AddDays(-150), null);
        var stillOpenLongAgo = Row(now.AddDays(-100), now.AddDays(30), null);
        db.UserSessions.AddRange(longEnded, recentEnded, longExpired, stillOpenLongAgo);
        await db.SaveChangesAsync();

        var swept = await scope.ServiceProvider.GetRequiredService<RecordRetention>().SweepAsync(CancellationToken.None);
        Assert.True(swept.Sessions >= 2);
        var left = await db.UserSessions.AsNoTracking().Where(s => s.UserId == id).Select(s => s.Id).ToListAsync();
        Assert.DoesNotContain(longEnded.Id, left);
        Assert.DoesNotContain(longExpired.Id, left);
        Assert.Contains(recentEnded.Id, left);
        Assert.Contains(stillOpenLongAgo.Id, left);
        Assert.Equal(HttpStatusCode.OK, await PingAsync(open));
    }
}
