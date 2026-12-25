// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.Identity;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Endpoints;

/// <summary>
/// Who is signed in: a person's own browser sessions (Account → Active sessions), and, for people who hold people.read, everyone's
/// (Admin → People → Logged-on users). Ending one is a person's own, or people.passwords's (as signing someone out is). API keys
/// and the tokens of other apps (OIDC) are not browser sessions and are not listed here.
/// </summary>
public static class SessionEndpoints
{
    public static void MapSessions(this IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/account/sessions").PersonOnly();
        me.MapGet("", OwnAsync);
        me.MapPost("/end-others", EndOthersAsync);
        me.MapDelete("/{id:guid}", EndOwnAsync);
    }

    internal static object Row(UserSession s, Guid? current)
    {
        var (browser, system) = UserAgents.Summary(s.UserAgent);
        return new
        {
            id = s.Id,
            current = s.Id == current,
            browser,
            system,
            ip = s.IpAddress,
            method = s.Method,
            createdAt = s.CreatedAt,
            lastSeenAt = s.LastSeenAt,
            expiresAt = s.ExpiresAt,
        };
    }

    private static async Task<IResult> OwnAsync(ClaimsPrincipal p, UserManager<AppUser> users, UserSessions sessions)
    {
        var me = (await users.GetUserAsync(p))!;
        var open = await sessions.Open().AsNoTracking().Where(s => s.UserId == me.Id).OrderByDescending(s => s.LastSeenAt).ToListAsync();
        var current = UserSessions.IdOf(p);
        return Results.Ok(new { sessions = open.Select(s => Row(s, current)) });
    }

    private static async Task<IResult> EndOwnAsync(Guid id, ClaimsPrincipal p, HttpContext http, UserManager<AppUser> users, UserSessions sessions, Audit audit)
    {
        var me = (await users.GetUserAsync(p))!;
        // Only among their own: another person's session id answers as an unknown one.
        if (!await sessions.EndAsync(me.Id, id, UserSession.BySelf))
        {
            return Results.NotFound();
        }
        if (id == UserSessions.IdOf(p))
        {
            await http.SignOutAsync(IdentityConstants.ApplicationScheme);
        }
        await audit.WriteAsync("session.end", me.UserName, detail: "ended by the person themself");
        return Results.NoContent();
    }

    private static async Task<IResult> EndOthersAsync(ClaimsPrincipal p, UserManager<AppUser> users, UserSessions sessions, Audit audit)
    {
        var me = (await users.GetUserAsync(p))!;
        var ended = await sessions.EndAllAsync(me.Id, UserSession.BySelf, except: UserSessions.IdOf(p));
        await audit.WriteAsync("session.end_others", me.UserName, detail: $"{ended} other sessions ended by the person themself");
        return Results.Ok(new { ended });
    }

    /// <summary>Everyone with an open session, with their sessions: the admin's list (people.read, within the groups a role is held for).</summary>
    public static async Task<IResult> LoggedOnAsync(HttpContext http, ClaimsPrincipal p, AppDbContext db, UserSessions sessions, TimeProvider clock, string? q, bool? online)
    {
        var open = await sessions.Open().AsNoTracking().OrderByDescending(s => s.LastSeenAt).ToListAsync();
        if (http.Items[Access.EndpointAccess.ReachItem] is Access.AccessService.Reach reach)
        {
            open = [.. open.Where(s => reach.People.Contains(s.UserId))];
        }
        var ids = open.Select(s => s.UserId).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
        var now = clock.GetUtcNow();
        var current = UserSessions.IdOf(p);
        var rows = open.GroupBy(s => s.UserId).Where(g => people.ContainsKey(g.Key)).Select(g =>
        {
            var u = people[g.Key];
            var last = g.Max(s => s.LastSeenAt);
            return new
            {
                userId = u.Id,
                userName = u.UserName,
                displayName = u.DisplayName,
                email = u.Email,
                source = UserSources.Name(u.Source),
                disabled = u.IsDisabled,
                online = now - last <= UserSessions.OnlineWithin,
                lastSeenAt = last,
                count = g.Count(),
                sessions = g.Select(s => Row(s, current)).ToList(),
                ips = g.Select(s => s.IpAddress ?? "").ToList(),
            };
        });
        if (!string.IsNullOrWhiteSpace(q))
        {
            var needle = q.Trim();
            rows = rows.Where(r => Has(r.userName, needle) || Has(r.displayName, needle) || Has(r.email, needle) || r.ips.Any(i => Has(i, needle)));
        }
        if (online is { } want)
        {
            rows = rows.Where(r => r.online == want);
        }
        var list = rows.OrderByDescending(r => r.online).ThenByDescending(r => r.lastSeenAt).Select(r => new
        {
            r.userId, r.userName, r.displayName, r.email, r.source, r.disabled, r.online, r.lastSeenAt, r.count, r.sessions,
        }).ToList();
        return Results.Ok(new { onlineWithinMinutes = (int)UserSessions.OnlineWithin.TotalMinutes, people = list });

        static bool Has(string? text, string needle) => text?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>An admin ends one session of one person's (audited).</summary>
    public static async Task<IResult> EndForAsync(Guid id, Guid sid, AppDbContext db, UserSessions sessions, PeopleService people, Audit audit)
    {
        var user = await people.FindAsync(id);
        var row = user is null ? null : await db.UserSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sid && s.UserId == id && s.EndedAt == null);
        if (user is null || row is null || !await sessions.EndAsync(id, sid, UserSession.ByAdmin))
        {
            return Results.NotFound();
        }
        await audit.WriteAsync("session.end", user.UserName, detail: $"ended by an admin: {UserAgents.Text(row.UserAgent)}, signed in {row.CreatedAt:u}");
        return Results.NoContent();
    }
}
