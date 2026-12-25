// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Llm.Api.Identity;

/// <summary>
/// The server's record of each browser sign-in. The session cookie carries the record's id ("sid"); every request with the cookie
/// asks whether that session is still open (an answer kept for a few seconds, so the database is not read per request), and
/// writes its last activity at most once a minute. Ending a session (they sign out, an admin ends it, the password changes,
/// they are disabled) marks the record, drops the answer kept here, and so the cookie stops working at once on this replica and
/// within <see cref="Remembered"/> on the others.
/// </summary>
public sealed class UserSessions(AppDbContext db, DbContextOptions<AppDbContext> options, IMemoryCache cache, TimeProvider clock, IHttpContextAccessor http, IOptions<AuthOptions> auth)
{
    public const string Claim = "sid";

    /// <summary>How long an answer ("still open") is kept before the record is read again.</summary>
    public static readonly TimeSpan Remembered = TimeSpan.FromSeconds(15);

    /// <summary>How often a session's last activity is written.</summary>
    public static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(1);

    /// <summary>A person is online when they were active within this long.</summary>
    public static readonly TimeSpan OnlineWithin = TimeSpan.FromMinutes(5);

    private sealed class Known(Guid user, DateTimeOffset expires, DateTimeOffset seen, bool ended)
    {
        public Guid User { get; } = user;
        public DateTimeOffset Expires { get; } = expires;
        public DateTimeOffset Seen { get; set; } = seen;
        public bool Ended { get; } = ended;
    }

    private static string Key(Guid id) => "session:" + id.ToString("N");

    public static Guid? IdOf(ClaimsPrincipal? principal) => Guid.TryParse(principal?.FindFirstValue(Claim), out var id) ? id : null;

    /// <summary>A new sign-in: its record, made as the cookie is. The address and browser are those of the request.</summary>
    public async Task<Guid> StartAsync(AppUser user, bool persistent)
    {
        var now = clock.GetUtcNow();
        var request = http.HttpContext?.Request;
        var agent = request?.Headers.UserAgent.ToString();
        var session = new UserSession
        {
            UserId = user.Id,
            Method = user.Source switch { UserSource.Ldap => UserSession.Ldap, UserSource.Oidc => UserSession.Sso, _ => UserSession.Local },
            IpAddress = http.HttpContext?.Connection.RemoteIpAddress?.ToString(),
            UserAgent = string.IsNullOrWhiteSpace(agent) ? null : agent.Length > 512 ? agent[..512] : agent,
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = now + (persistent ? auth.Value.RememberMe : auth.Value.SessionMax),
        };
        // A direct insert: the request's context may be holding the person's row, changed.
        await using var own = new AppDbContext(options);
        own.UserSessions.Add(session);
        await own.SaveChangesAsync();
        return session.Id;
    }

    /// <summary>Whether the cookie's session is open and theirs; when it is, its activity is noted (at most once a minute).</summary>
    public async Task<bool> OpenAsync(Guid id, Guid userId)
    {
        var now = clock.GetUtcNow();
        if (!cache.TryGetValue(Key(id), out Known? known))
        {
            var row = await db.UserSessions.AsNoTracking().Where(s => s.Id == id)
                .Select(s => new { s.UserId, s.ExpiresAt, s.LastSeenAt, Ended = s.EndedAt != null }).FirstOrDefaultAsync();
            known = row is null ? new Known(Guid.Empty, now, now, ended: true) : new Known(row.UserId, row.ExpiresAt, row.LastSeenAt, row.Ended);
            cache.Set(Key(id), known, Remembered);
        }
        if (known!.Ended || known.User != userId || known.Expires <= now)
        {
            return false;
        }
        if (now - known.Seen >= TouchEvery)
        {
            known.Seen = now;
            await db.UserSessions.Where(s => s.Id == id && s.EndedAt == null).ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now));
        }
        return true;
    }

    /// <summary>Ends one session of the person's (false: they have none such, or it was over already).</summary>
    public async Task<bool> EndAsync(Guid userId, Guid id, string by)
    {
        var now = clock.GetUtcNow();
        var ended = await db.UserSessions.Where(s => s.Id == id && s.UserId == userId && s.EndedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.EndedAt, now).SetProperty(s => s.EndedBy, by));
        cache.Remove(Key(id));
        return ended > 0;
    }

    /// <summary>Ends every open session of the person's, except one (the one they are using, when they changed a credential).</summary>
    public async Task<int> EndAllAsync(Guid userId, string by, Guid? except = null)
    {
        var now = clock.GetUtcNow();
        var open = db.UserSessions.Where(s => s.UserId == userId && s.EndedAt == null && s.Id != except);
        var ids = await open.Select(s => s.Id).ToListAsync();
        var ended = await open.ExecuteUpdateAsync(set => set.SetProperty(s => s.EndedAt, now).SetProperty(s => s.EndedBy, by));
        foreach (var id in ids)
        {
            cache.Remove(Key(id));
        }
        return ended;
    }

    /// <summary>The sessions that are open now: not ended, not past their cap, and active within the cookie's idle time.</summary>
    public IQueryable<UserSession> Open()
    {
        var now = clock.GetUtcNow();
        var idle = now - auth.Value.SessionIdle;
        return db.UserSessions.Where(s => s.EndedAt == null && s.ExpiresAt > now && s.LastSeenAt > idle);
    }
}
