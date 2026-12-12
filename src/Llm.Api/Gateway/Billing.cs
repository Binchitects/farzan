// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using Llm.Api.Access;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Llm.Api.Gateway;

/// <summary>An account's money: what was paid in, what its requests cost, and what is left.</summary>
public sealed record Balance(decimal Paid, decimal Charged)
{
    public decimal Left => Paid - Charged;
}

/// <summary>
/// Which account pays for a person's request (their own, else their group's), and where an account stands: its entries
/// less the cost of the ledger's lines charged to it. A prepaid account used up refuses the next request.
/// </summary>
public sealed partial class Billing(AppDbContext db, AccessService access, UserLookup users, ILogger<Billing> logger)
{
    /// <summary>The account that pays for this person's requests: their own, else the oldest of their groups'; null: none is open.</summary>
    public async Task<BillingAccount?> PayerAsync(AppUser user, CancellationToken ct)
    {
        var own = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Kind == BillingAccount.Person && a.SubjectId == user.Id, ct);
        if (own is not null)
        {
            return own;
        }
        if (!await db.BillingAccounts.AsNoTracking().AnyAsync(a => a.Kind == BillingAccount.Group, ct))
        {
            return null;
        }
        var groups = (await access.MembershipAsync(user, ct)).Groups;
        return await db.BillingAccounts.AsNoTracking().Where(a => a.Kind == BillingAccount.Group && groups.Contains(a.SubjectId))
            .OrderBy(a => a.CreatedAt).FirstOrDefaultAsync(ct);
    }

    /// <summary>Lines about to be written to the ledger, each charged to its person's account (none open: none).</summary>
    public async Task ChargeAsync(IReadOnlyList<GatewayRequest> rows, CancellationToken ct)
    {
        if (!rows.Any(r => r.UserId is not null) || !await db.BillingAccounts.AsNoTracking().AnyAsync(ct))
        {
            return;
        }
        foreach (var person in rows.Where(r => r.UserId is not null).GroupBy(r => r.UserId!.Value))
        {
            try
            {
                if (await users.FindAsync(person.Key, ct) is { } user && await PayerAsync(user, ct) is { } account)
                {
                    foreach (var row in person.Where(r => r.StartedAt >= account.CreatedAt))
                    {
                        row.AccountId = account.Id;
                    }
                }
            }
            // A passing fault of the database is the caller's to try again; any other still books the lines, on no account.
            catch (Exception e) when (e is not OperationCanceledException && e is not NpgsqlException { IsTransient: true }
                && e.InnerException is not NpgsqlException { IsTransient: true })
            {
                LogUncharged(logger, e, person.Key, person.Count());
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "No account was found to charge for {Person}: {Lines} ledger lines are booked uncharged.")]
    private static partial void LogUncharged(ILogger logger, Exception error, Guid person, int lines);

    public async Task<Balance> BalanceAsync(Guid account, CancellationToken ct) => new(
        await db.AccountEntries.AsNoTracking().Where(e => e.AccountId == account).SumAsync(e => (decimal?)e.Amount, ct) ?? 0,
        await db.GatewayRequests.AsNoTracking().Where(r => r.AccountId == account).SumAsync(r => (decimal?)r.Cost, ct) ?? 0);

    /// <summary>Why this person may ask nothing more: their paying account is prepaid and used up; else null.</summary>
    public async Task<string?> RefusalAsync(AppUser user, CancellationToken ct)
    {
        if (await PayerAsync(user, ct) is not { Prepaid: true } account || (await BalanceAsync(account.Id, ct)).Left is var left && left > 0)
        {
            return null;
        }
        var whose = account.Kind == BillingAccount.Person ? "Your prepaid balance"
            : $"The prepaid balance of {await db.Groups.AsNoTracking().Where(g => g.Id == account.SubjectId).Select(g => g.Name).FirstOrDefaultAsync(ct)}";
        return $"{whose} is used up ({Money(left)}). Ask an admin to record a payment.";
    }

    public static string Money(decimal value) => value.ToString(value is > -0.01m and < 0.01m and not 0 ? "$0.0000;-$0.0000" : "$0.00;-$0.00", CultureInfo.InvariantCulture);
}

/// <summary>A person by id, for the services that have no UserManager (the ledger's writer's own scope has both).</summary>
public sealed class UserLookup(AppDbContext db)
{
    public Task<AppUser?> FindAsync(Guid id, CancellationToken ct) => db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
}
