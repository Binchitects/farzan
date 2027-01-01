// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Api.Settings;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Oidc;

/// <summary>
/// The network's finer controls, beside Settings → Network access's allow and block lists (<see cref="AddressFilter"/>):
/// the addresses admins and Owners may run Arena from (the admin API), the addresses API keys may be used from (the
/// gateway), and the addresses kept from signing in by themselves (too many wrong passwords) with Unblock. Admin →
/// Security → Network shows them (security.read); lifting, blocking and unblocking need settings.manage. Each change is
/// audited, and none may shut out the person making it.
/// </summary>
public static class NetworkAccess
{
    public const string AdminKey = "Access:AdminAddresses";
    public const string OwnerKey = "Access:OwnerAddresses";
    public const string KeysKey = "Access:KeyAddresses";

    /// <summary>The keys whose lists may never leave out the person saving them (their address as Traefik saw it).</summary>
    public static readonly string[] Guarded = [AddressFilter.AllowKey, AddressFilter.BlockKey, AdminKey, OwnerKey];

    /// <summary>Whether an address is on a list (an empty list: every address is).</summary>
    public static bool On(IPAddress address, string? list)
    {
        var ranges = AddressFilter.Parse(list).Ranges;
        var a = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return ranges.Count == 0 || ranges.Any(r => r.Contains(a));
    }

    /// <summary>Why the person saving would be shut out by these lists (the next values), or null.</summary>
    public static string? ShutsOut(IPAddress mine, Func<string, string?> next, bool owner)
    {
        if (AddressFilter.Refusal(mine, AddressFilter.Parse(next(AddressFilter.AllowKey)).Ranges, AddressFilter.Parse(next(AddressFilter.BlockKey)).Ranges) is { } why)
        {
            return why;
        }
        if (!On(mine, next(AdminKey)))
        {
            return $"{mine} is not on the admins' list";
        }
        return owner && !On(mine, next(OwnerKey)) ? $"{mine} is not on the Owners' list" : null;
    }

    /// <summary>
    /// The admin API only from the admins' addresses, and for an Owner only from the Owners' too: a request to /api/admin from
    /// elsewhere is refused with why (the person keeps the rest of Arena). Signing in is not refused, so a person can still
    /// reach their own account.
    /// </summary>
    public static async Task GuardAsync(HttpContext http, Func<Task> next)
    {
        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        if (!http.Request.Path.StartsWithSegments("/api/admin") || http.User.Identity?.IsAuthenticated != true || http.Connection.RemoteIpAddress is not { } from
            || (string.IsNullOrWhiteSpace(config[AdminKey]) && string.IsNullOrWhiteSpace(config[OwnerKey])))
        {
            await next();
            return;
        }
        var refused = !On(from, config[AdminKey]) ? "the admins' addresses"
            : !string.IsNullOrWhiteSpace(config[OwnerKey]) && await IsOwnerAsync(http) && !On(from, config[OwnerKey]) ? "the Owners' addresses" : null;
        if (refused is null)
        {
            await next();
            return;
        }
        http.Response.StatusCode = StatusCodes.Status403Forbidden;
        await http.Response.WriteAsJsonAsync(new { status = "address", error = $"Arena is run only from {refused} (Settings → Network access); {from} is not one of them." });
    }

    private static async Task<bool> IsOwnerAsync(HttpContext http)
    {
        var users = http.RequestServices.GetRequiredService<UserManager<AppUser>>();
        return await users.GetUserAsync(http.User) is { } me && (await http.RequestServices.GetRequiredService<AccessService>().MembershipAsync(me, http.RequestAborted)).IsOwner;
    }

    /// <summary>
    /// Why an API key may not be used from this address (Access:KeyAddresses), or null. A code review run's own key is used by
    /// the app alone, which asks itself for the run's sandbox: from this machine and nowhere else, whatever the setting.
    /// </summary>
    public static string? KeyRefusal(IConfiguration config, IPAddress? from, Gateway.KeyHolder holder) =>
        holder.ForRunOnly ? (from is null || IPAddress.IsLoopback(from) ? null : "This key is a code review run's own: it is used only from inside that run.")
        : from is null || On(from, config[KeysKey]) ? null : $"API keys are used only from the company's addresses (Settings → Network access); {(from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from)} is not one of them.";

    public sealed record BlockRequest(string? Address);

    public static void MapNetworkAccess(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/security/network").RequirePermissions(Core.Access.Permissions.SecurityRead, Core.Access.Permissions.SettingsManage);
        g.MapGet("", ViewAsync);
        g.MapPost("/bans/{id:guid}/lift", LiftAsync);
        g.MapPost("/block", BlockAsync);
        g.MapPost("/unblock", UnblockAsync);
    }

    private static async Task<IResult> ViewAsync(HttpContext http, AppDbContext db, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var bans = await db.AddressBans.AsNoTracking().Where(b => b.LiftedAt == null && b.Until > now).OrderByDescending(b => b.CreatedAt).Take(500).ToListAsync(ct);
        return Results.Ok(new
        {
            mine = http.Connection.RemoteIpAddress is { } m ? (m.IsIPv4MappedToIPv6 ? m.MapToIPv4() : m).ToString() : null,
            allow = config[AddressFilter.AllowKey] ?? "", block = config[AddressFilter.BlockKey] ?? "",
            admins = config[AdminKey] ?? "", owners = config[OwnerKey] ?? "", keys = config[KeysKey] ?? "",
            bans = bans.Select(b => new { b.Id, b.Address, b.Login, b.Reason, b.Failures, b.CreatedAt, b.Until }),
        });
    }

    private static async Task<IResult> LiftAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, LoginThrottle throttle, Audit audit, TimeProvider clock,
        CancellationToken ct)
    {
        if (await db.AddressBans.SingleOrDefaultAsync(b => b.Id == id, ct) is not { } ban)
        {
            return Results.NotFound();
        }
        ban.LiftedAt = clock.GetUtcNow();
        ban.LiftedById = (await users.GetUserAsync(p))?.Id;
        await db.SaveChangesAsync(ct);
        throttle.Forget(ban.Address, ban.Login);
        await audit.WriteAsync("network.ban.lifted", ban.Address, detail: $"{(ban.Login is null ? "every sign-in" : $"sign-ins as {ban.Login}")}; {ban.Reason}, {ban.Failures} failures");
        return Results.NoContent();
    }

    /// <summary>An address (or range) put on the block list; never the person's own.</summary>
    private static async Task<IResult> BlockAsync(BlockRequest body, HttpContext http, IConfiguration config, SettingsService settings, Audit audit, CancellationToken ct)
    {
        var line = body.Address?.Trim() ?? "";
        if (AddressFilter.Parse(line) is not { Wrong: null, Ranges.Count: 1 })
        {
            return AuthEndpoints.Problem(400, "address", "Give one address or range, as 192.168.1.20 or 10.0.0.0/8.");
        }
        var list = config[AddressFilter.BlockKey] ?? "";
        var next = string.IsNullOrWhiteSpace(list) ? line : $"{list.TrimEnd()}\n{line}";
        if (http.Connection.RemoteIpAddress is { } mine && AddressFilter.Refusal(mine, AddressFilter.Parse(config[AddressFilter.AllowKey]).Ranges, AddressFilter.Parse(next).Ranges) is not null)
        {
            return AuthEndpoints.Problem(400, "addresses", "Not blocked: your own address is in it.");
        }
        await settings.SaveAsync([new(AddressFilter.BlockKey, next)], ct);
        await audit.WriteAsync("network.blocked", line);
        return Results.NoContent();
    }

    /// <summary>The block list's lines that hold the address, taken off it (the rest kept as written).</summary>
    private static async Task<IResult> UnblockAsync(BlockRequest body, IConfiguration config, SettingsService settings, Audit audit, CancellationToken ct)
    {
        if (!IPAddress.TryParse(body.Address?.Trim(), out var address) && AddressFilter.Parse(body.Address).Ranges is not { Count: 1 })
        {
            return AuthEndpoints.Problem(400, "address", "Give the address, or the line as the list has it.");
        }
        var asked = body.Address!.Trim();
        var lines = (config[AddressFilter.BlockKey] ?? "").Split('\n');
        var kept = lines.Where(l =>
        {
            var text = (l.IndexOf('#') is var hash and >= 0 ? l[..hash] : l).Trim();
            if (text.Length == 0)
            {
                return true;
            }
            var (ranges, wrong) = AddressFilter.Parse(text);
            // The line itself, or a line of that one address: a wider range is the admin's to change.
            return wrong is not null || !(text == asked || (address is not null && ranges.Any(r => r.Contains(address) && r.PrefixLength == (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128))));
        }).ToList();
        if (kept.Count == lines.Length)
        {
            var wider = address is null ? null : lines.Select(l => (l.IndexOf('#') is var h and >= 0 ? l[..h] : l).Trim())
                .FirstOrDefault(t => t.Length > 0 && AddressFilter.Parse(t).Ranges.Any(r => r.Contains(address)));
            return wider is not null
                ? AuthEndpoints.Problem(409, "range", $"{asked} is blocked by the range {wider}: change that line in Settings → Network access.")
                : AuthEndpoints.Problem(404, "address", $"{asked} is not on the block list.");
        }
        await settings.SaveAsync([new(AddressFilter.BlockKey, string.Join('\n', kept).Trim())], ct);
        await audit.WriteAsync("network.unblocked", asked, detail: $"{lines.Length - kept.Count} line(s) taken off the block list");
        return Results.NoContent();
    }
}
