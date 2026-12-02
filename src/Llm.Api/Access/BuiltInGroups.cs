// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Access;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Access;

/// <summary>
/// The groups Arena keeps (made by the BuiltInGroups migration): Administrators (the Owners), Windows (an Active Directory
/// account: directory sign-in whose entry is AD's, CN=…, or company sign-in from Entra ID or AD FS), Directory (LDAP),
/// Company sign-in (OIDC, SAML or SCIM), Local accounts, API users (an API key of their own in use), each with the members
/// their accounts say, kept here every few minutes and when a person is made; and Guests, where new people go unless the
/// admin chose other default groups, whose members are chosen by people. None can be removed; the kept ones' members are
/// not changed by hand. They give nothing by themselves: an admin gives each what it may use.
/// </summary>
public sealed partial class BuiltInGroups(IServiceScopeFactory scopes, Operations.Replicas replicas, TimeProvider clock, ILogger<BuiltInGroups> logger) : BackgroundService
{
    public const string Administrators = "administrators", Windows = "windows", Directory = "directory", CompanySignIn = "company-sign-in", Local = "local",
        ApiUsers = "api-users", Guests = "guests";

    /// <summary>The groups whose members Arena keeps.</summary>
    public static readonly string[] Kept = [Administrators, Windows, Directory, CompanySignIn, Local, ApiUsers];

    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    /// <summary>Whether a group's members are Arena's to keep (not changed by hand).</summary>
    public static bool IsKept(Group g) => g.BuiltIn is { } key && Kept.Contains(key);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        do
        {
            if (!replicas.IsLeader)
            {
                continue;
            }
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await SyncAsync(scope.ServiceProvider, null, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Whether an issuer is Microsoft's (Entra ID) or an AD FS.</summary>
    public static bool IsMicrosoft(string? issuer) =>
        issuer is { Length: > 0 } && (issuer.Contains("login.microsoftonline.com", StringComparison.OrdinalIgnoreCase) || issuer.Contains("sts.windows.net", StringComparison.OrdinalIgnoreCase)
            || issuer.Contains("/adfs", StringComparison.OrdinalIgnoreCase));

    /// <summary>The kept groups a person belongs in, by their account.</summary>
    public static IEnumerable<string> Of(AppUser u, bool owner, bool hasKey, bool microsoftSignIn)
    {
        if (owner)
        {
            yield return Administrators;
        }
        if (u.Source == UserSource.Ldap)
        {
            yield return Directory;
        }
        if (u.Source == UserSource.Oidc)
        {
            yield return CompanySignIn;
        }
        if (u.Source == UserSource.Local)
        {
            yield return Local;
        }
        if ((u.Source == UserSource.Ldap && u.LdapDn?.TrimStart().StartsWith("CN=", StringComparison.OrdinalIgnoreCase) == true) || (u.Source == UserSource.Oidc && microsoftSignIn))
        {
            yield return Windows;
        }
        if (hasKey)
        {
            yield return ApiUsers;
        }
    }

    /// <summary>Every kept group's members made what the accounts say (one person's, or everyone's): added and taken out, audited. Returns how many changed.</summary>
    public static async Task<int> SyncAsync(IServiceProvider services, Guid? only, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var clock = services.GetRequiredService<TimeProvider>();
        var groups = await db.Groups.AsNoTracking().Where(g => g.BuiltIn != null).ToDictionaryAsync(g => g.BuiltIn!, ct);
        if (groups.Count == 0)
        {
            return 0;
        }
        var access = services.GetRequiredService<AccessService>();
        var config = services.GetRequiredService<IConfiguration>();
        var microsoft = IsMicrosoft(config["CompanySignIn:Issuer"]) || IsMicrosoft(config["CompanySignIn:SamlIdpEntityId"]);
        var people = await db.Users.AsNoTracking().Where(u => only == null || u.Id == only).ToListAsync(ct);
        // An API key in use: a request with one of their keys in the last 90 days (everyone is given a key; not everyone uses it).
        var since = clock.GetUtcNow().AddDays(-90);
        var keyed = (await db.GatewayRequests.AsNoTracking().Where(r => r.StartedAt >= since && r.KeyHash != null && r.UserId != null && (r.Surface == "api" || r.Surface == "studio"))
            .Select(r => r.UserId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        var keptIds = Kept.Where(groups.ContainsKey).ToDictionary(k => groups[k].Id, k => k);
        var ids = people.Select(p => p.Id).ToList();
        var now = (await db.GroupMembers.Where(m => keptIds.Keys.Contains(m.GroupId) && ids.Contains(m.UserId)).ToListAsync(ct))
            .Select(m => (m.GroupId, m.UserId)).ToHashSet();
        var audit = services.GetRequiredService<Identity.Audit>();
        var changed = 0;
        foreach (var u in people)
        {
            var owner = !u.IsDisabled && (await access.MembershipAsync(u, ct)).IsOwner;
            var should = Of(u, owner, keyed.Contains(u.Id), microsoft).Where(groups.ContainsKey).Select(k => groups[k].Id).ToHashSet();
            foreach (var g in should.Where(g => !now.Contains((g, u.Id))))
            {
                db.GroupMembers.Add(new GroupMember { GroupId = g, UserId = u.Id });
                await audit.WriteAsync("group.add_member", u.UserName, detail: $"{groups[keptIds[g]].Name} (kept by Arena)");
                changed++;
            }
            foreach (var g in keptIds.Keys.Where(g => now.Contains((g, u.Id)) && !should.Contains(g)))
            {
                await db.GroupMembers.Where(m => m.GroupId == g && m.UserId == u.Id).ExecuteDeleteAsync(ct);
                await audit.WriteAsync("group.remove_member", u.UserName, detail: $"{groups[keptIds[g]].Name} (kept by Arena)");
                changed++;
            }
        }
        await db.SaveChangesAsync(ct);
        if (changed > 0)
        {
            services.GetRequiredService<Models.KeyAccessWatcher>().Wake();
        }
        return changed;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Keeping the built-in groups' members failed")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
