// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Net;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Identity;

/// <summary>Configuration section "Throttle": the brakes on password guessing (Settings page, applies at once).</summary>
public sealed class ThrottleOptions
{
    public int MaxFailuresPerAccount { get; set; } = 5;
    public int MaxFailuresPerAddress { get; set; } = 50;
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(10);
    public TimeSpan AccountBan { get; set; } = TimeSpan.FromHours(12);
    public TimeSpan AddressBan { get; set; } = TimeSpan.FromHours(1);
}

/// <summary>
/// Brakes on password guessing, in two layers (defaults; see <see cref="ThrottleOptions"/>):
///   one account from one address: 5 failures in 10 minutes bans that pair for 12 hours;
///   one address across accounts:  50 failures in 10 minutes (spraying) bans the address for 1 hour.
/// Keyed per account as well as per address because an office behind one NAT
/// shares an address: one person's typos must not lock out their colleagues.
/// Per-account lockout (Identity) additionally stops guessing spread across addresses.
/// Failures are counted here; a ban is kept in the database (<see cref="AddressBan"/>), so every replica refuses it and
/// an admin sees and lifts it once (Admin → Security → Network).
/// </summary>
public sealed class LoginThrottle(TimeProvider clock, IOptionsMonitor<ThrottleOptions> options, IServiceScopeFactory scopes)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset[]> _failures = new();

    private ThrottleOptions O => options.CurrentValue;

    /// <summary>An address as bans keep it: a mapped IPv4 as IPv4.</summary>
    public static string Normal(string ip) => IPAddress.TryParse(ip, out var a) ? (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString() : ip;

    public async Task<bool> IsBannedAsync(string? ip, string login)
    {
        if (ip is null)
        {
            return false;
        }
        var address = Normal(ip);
        var who = login.Trim().ToLowerInvariant();
        var now = clock.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().AddressBans.AsNoTracking()
            .AnyAsync(b => b.Address == address && b.LiftedAt == null && b.Until > now && (b.Login == null || b.Login == who));
    }

    public async Task FailureAsync(string? ip, string login)
    {
        if (ip is null)
        {
            return;
        }
        var o = O;
        var address = Normal(ip);
        var who = login.Trim().ToLowerInvariant();
        if (Record(address, o.MaxFailuresPerAddress, o.Window) is { } many)
        {
            await BanAsync(address, null, AddressBan.Guessing, many, o.AddressBan);
        }
        if (Record(Pair(address, who), o.MaxFailuresPerAccount, o.Window) is { } some)
        {
            await BanAsync(address, who, AddressBan.AccountGuessing, some, o.AccountBan);
        }
        Prune();
    }

    public void Success(string? ip, string login)
    {
        if (ip is not null)
        {
            _failures.TryRemove(Pair(Normal(ip), login.Trim().ToLowerInvariant()), out _);
        }
    }

    /// <summary>A ban lifted (by an admin): the address's failures here forgotten too, so it is not banned again at its next try.</summary>
    public void Forget(string address, string? login) => _failures.TryRemove(login is null ? address : Pair(address, login), out _);

    private static string Pair(string ip, string login) => ip + "|" + login;

    /// <summary>A failure counted; the failures within the window when they reach the most there may be (counting starts again), else null.</summary>
    private int? Record(string key, int max, TimeSpan window)
    {
        var now = clock.GetUtcNow();
        var recent = _failures.AddOrUpdate(key, _ => [now], (_, e) => [.. e.Where(t => now - t < window), now]);
        if (recent.Length < max)
        {
            return null;
        }
        _failures.TryRemove(key, out _);
        return recent.Length;
    }

    private async Task BanAsync(string address, string? login, string reason, int failures, TimeSpan length)
    {
        var now = clock.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddressBans.Add(new AddressBan { Address = address, Login = login, Reason = reason, Failures = failures, CreatedAt = now, Until = now + length });
        await db.SaveChangesAsync();
    }

    private void Prune()
    {
        if (_failures.Count <= 10_000)
        {
            return;
        }
        var now = clock.GetUtcNow();
        var window = O.Window;
        foreach (var (key, e) in _failures)
        {
            if (e.All(t => now - t >= window))
            {
                _failures.TryRemove(key, out _);
            }
        }
    }
}
