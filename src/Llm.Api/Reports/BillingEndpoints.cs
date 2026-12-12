// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Claims;
using System.Text;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Gateway;
using Llm.Api.Identity;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Permissions = Llm.Core.Access.Permissions;

namespace Llm.Api.Reports;

/// <summary>An account as a list shows it: whose it is and where it stands.</summary>
public sealed record AccountSummary(Guid Id, string Kind, Guid SubjectId, string Name, bool Prepaid, DateTimeOffset CreatedAt, decimal Paid, decimal Charged, decimal Balance);

/// <summary>
/// One line of an account's ledger: an entry (payment, refund, adjustment, reversal), or a day's charges of one model, or
/// what working their costs out again changed. <paramref name="Amount"/> is what it adds to the balance.
/// </summary>
public sealed record LedgerLine(DateTimeOffset At, string Kind, string What, decimal Amount, decimal Balance, long? Requests = null, Guid? Entry = null,
    string? Method = null, string? Reference = null, string? Note = null, string? By = null, bool Reversed = false);

/// <summary>A day of an account: what was charged and what was paid in.</summary>
public sealed record AccountDay(DateOnly Day, decimal Charged, decimal Paid, decimal Balance);

public sealed record AccountLedger(AccountSummary Account, DateTimeOffset From, DateTimeOffset To, decimal Opening, decimal Closing, IReadOnlyList<LedgerLine> Lines,
    IReadOnlyList<AccountDay> Days);

public sealed record OpenAccount(string Kind, Guid SubjectId, bool Prepaid);

public sealed record NewEntry(string Kind, decimal Amount, DateTimeOffset? At = null, string? Method = null, string? Reference = null, string? Note = null);

public sealed record Reverse(string? Note = null);

/// <summary>Accounts, their entries and ledgers (Admin → Accounting → Balances), and a person's own (/api/billing/me).</summary>
public static class BillingEndpoints
{
    public static void MapBilling(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin/billing");
        admin.MapGet("", ListAsync).RequirePermission(Permissions.BillingRead);
        admin.MapGet("/accounts/{id:guid}", LedgerAsync).RequirePermission(Permissions.BillingRead);
        admin.MapGet("/subjects", SubjectsAsync).RequirePermission(Permissions.BillingWrite);
        admin.MapPut("/accounts", OpenAsync).RequirePermission(Permissions.BillingWrite);
        admin.MapPost("/accounts/{id:guid}/entries", EnterAsync).RequirePermission(Permissions.BillingWrite);
        admin.MapPost("/entries/{id:guid}/reverse", ReverseAsync).RequirePermission(Permissions.BillingWrite);
        app.MapGet("/api/billing/me", MineAsync).PersonOnly();
    }

    private static Task<AppUser?> Me(ClaimsPrincipal p, UserManager<AppUser> users) => users.GetUserAsync(p);

    /// <summary>Whether a role held for some groups reaches this account (everyone's role: all).</summary>
    private static bool Within(AccessService.Reach? reach, string kind, Guid subject) =>
        reach is null || (kind == BillingAccount.Person ? reach.People.Contains(subject) : reach.Groups.Contains(subject));

    private static async Task<List<AccountSummary>> SummariesAsync(AppDbContext db, IReadOnlyList<BillingAccount> accounts, CancellationToken ct)
    {
        var ids = accounts.Select(a => a.Id).ToList();
        var paid = await db.AccountEntries.AsNoTracking().Where(e => ids.Contains(e.AccountId) && e.Kind != AccountEntry.Charges).GroupBy(e => e.AccountId)
            .Select(g => new { g.Key, Sum = g.Sum(e => e.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct);
        // Charges of lines retention has removed, carried into the entries.
        var carried = await db.AccountEntries.AsNoTracking().Where(e => ids.Contains(e.AccountId) && e.Kind == AccountEntry.Charges).GroupBy(e => e.AccountId)
            .Select(g => new { g.Key, Sum = -g.Sum(e => e.Amount) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct);
        var charged = await db.GatewayRequests.AsNoTracking().Where(r => r.AccountId != null && ids.Contains(r.AccountId.Value)).GroupBy(r => r.AccountId!.Value)
            .Select(g => new { g.Key, Sum = g.Sum(r => r.Cost) }).ToDictionaryAsync(x => x.Key, x => x.Sum, ct);
        var peopleIds = accounts.Where(a => a.Kind == BillingAccount.Person).Select(a => a.SubjectId).ToList();
        var groupIds = accounts.Where(a => a.Kind == BillingAccount.Group).Select(a => a.SubjectId).ToList();
        var names = await db.Users.AsNoTracking().Where(u => peopleIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName ?? u.UserName ?? u.Email ?? "", ct);
        foreach (var g in await db.Groups.AsNoTracking().Where(g => groupIds.Contains(g.Id)).Select(g => new { g.Id, g.Name }).ToListAsync(ct))
        {
            names[g.Id] = g.Name;
        }
        return [.. accounts.Select(a => new AccountSummary(a.Id, a.Kind, a.SubjectId, names.GetValueOrDefault(a.SubjectId, "(gone)"), a.Prepaid, a.CreatedAt,
            paid.GetValueOrDefault(a.Id), charged.GetValueOrDefault(a.Id) + carried.GetValueOrDefault(a.Id),
            paid.GetValueOrDefault(a.Id) - charged.GetValueOrDefault(a.Id) - carried.GetValueOrDefault(a.Id)))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static async Task<IResult> ListAsync(ClaimsPrincipal p, UserManager<AppUser> users, AccessService access, AppDbContext db, CancellationToken ct)
    {
        var reach = await access.ReachAsync((await Me(p, users))!, Permissions.BillingRead, ct);
        var accounts = (await db.BillingAccounts.AsNoTracking().ToListAsync(ct)).Where(a => Within(reach, a.Kind, a.SubjectId)).ToList();
        return Results.Ok(await SummariesAsync(db, accounts, ct));
    }

    /// <summary>Whom an account may be opened for, within their reach (a billing role need not read people or groups).</summary>
    private static async Task<IResult> SubjectsAsync(ClaimsPrincipal p, UserManager<AppUser> users, AccessService access, AppDbContext db, CancellationToken ct)
    {
        var reach = await access.ReachAsync((await Me(p, users))!, Permissions.BillingWrite, ct);
        var people = await db.Users.AsNoTracking().Select(u => new { u.Id, Name = u.DisplayName ?? u.UserName ?? u.Email ?? "" }).ToListAsync(ct);
        var groups = await db.Groups.AsNoTracking().Select(g => new { g.Id, g.Name }).ToListAsync(ct);
        return Results.Ok(new
        {
            people = people.Where(x => Within(reach, BillingAccount.Person, x.Id)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
            groups = groups.Where(x => Within(reach, BillingAccount.Group, x.Id)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase),
        });
    }

    private static async Task<IResult> OpenAsync(OpenAccount body, ClaimsPrincipal p, UserManager<AppUser> users, AccessService access, AppDbContext db, Audit audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (body.Kind is not (BillingAccount.Person or BillingAccount.Group))
        {
            return AuthEndpoints.Problem(400, "kind", "An account is a person's or a group's.");
        }
        var me = (await Me(p, users))!;
        var exists = body.Kind == BillingAccount.Person ? await db.Users.AnyAsync(u => u.Id == body.SubjectId, ct) : await db.Groups.AnyAsync(g => g.Id == body.SubjectId, ct);
        if (!exists || !Within(await access.ReachAsync(me, Permissions.BillingWrite, ct), body.Kind, body.SubjectId))
        {
            return AuthEndpoints.Problem(404, "subject", "There is no such person or group.");
        }
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Kind == body.Kind && a.SubjectId == body.SubjectId, ct);
        if (account is null)
        {
            db.BillingAccounts.Add(account = new BillingAccount { Kind = body.Kind, SubjectId = body.SubjectId, Prepaid = body.Prepaid, CreatedAt = clock.GetUtcNow() });
        }
        account.Prepaid = body.Prepaid;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("billing.account", account.Id.ToString(), detail: $"{body.Kind} {body.SubjectId}; {(body.Prepaid ? "prepaid" : "not prepaid")}", actor: me);
        return Results.Ok((await SummariesAsync(db, [account], ct))[0]);
    }

    private static async Task<BillingAccount?> ReachedAsync(Guid id, string permission, AppUser me, AccessService access, AppDbContext db, CancellationToken ct) =>
        await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } account
            && Within(await access.ReachAsync(me, permission, ct), account.Kind, account.SubjectId) ? account : null;

    private static async Task<IResult> EnterAsync(Guid id, NewEntry body, ClaimsPrincipal p, UserManager<AppUser> users, AccessService access, AppDbContext db, Audit audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (body.Kind is not (AccountEntry.Payment or AccountEntry.Refund or AccountEntry.Adjustment))
        {
            return AuthEndpoints.Problem(400, "kind", "An entry is a payment, a refund or an adjustment.");
        }
        var amount = Math.Round(body.Amount, 6);
        if (amount == 0 || Math.Abs(amount) > 1_000_000_000m || (body.Kind != AccountEntry.Adjustment && amount < 0))
        {
            return AuthEndpoints.Problem(400, "amount", "Give an amount above zero (an adjustment may be below it).");
        }
        if (body.Kind == AccountEntry.Adjustment && string.IsNullOrWhiteSpace(body.Note))
        {
            return AuthEndpoints.Problem(400, "note", "Say why in the note: an adjustment has no payment behind it.");
        }
        if (body.Method?.Length > 100 || body.Reference?.Length > 200 || body.Note?.Length > 1000)
        {
            return AuthEndpoints.Problem(400, "length", "The method, reference or note is too long.");
        }
        var me = (await Me(p, users))!;
        if (await ReachedAsync(id, Permissions.BillingWrite, me, access, db, ct) is not { } account)
        {
            return Results.NotFound();
        }
        var now = clock.GetUtcNow();
        // A payment dated ahead would open the prepaid gate before the ledger shows it.
        if (body.At > now.AddDays(1))
        {
            return AuthEndpoints.Problem(400, "at", "An entry cannot be dated ahead.");
        }
        var entry = new AccountEntry
        {
            AccountId = account.Id, Kind = body.Kind, Amount = body.Kind == AccountEntry.Refund ? -amount : amount, At = body.At?.ToUniversalTime() ?? now, Method = Clean(body.Method),
            Reference = Clean(body.Reference), Note = Clean(body.Note), ById = me.Id, ByName = me.DisplayName ?? me.UserName ?? me.Email ?? "", CreatedAt = now,
        };
        db.AccountEntries.Add(entry);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("billing.entry", account.Id.ToString(), detail: $"{entry.Kind} {Billing.Money(entry.Amount)}{(entry.Reference is { } r ? $", {r}" : "")}", actor: me);
        return Results.Ok(new { entry.Id });
    }

    private static string? Clean(string? s) => s?.Trim() is { Length: > 0 } t ? t : null;

    private static async Task<IResult> ReverseAsync(Guid id, Reverse body, ClaimsPrincipal p, UserManager<AppUser> users, AccessService access, AppDbContext db, Audit audit,
        TimeProvider clock, CancellationToken ct)
    {
        var me = (await Me(p, users))!;
        if (await db.AccountEntries.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct) is not { } entry
            || await ReachedAsync(entry.AccountId, Permissions.BillingWrite, me, access, db, ct) is null)
        {
            return Results.NotFound();
        }
        if (entry.Kind is AccountEntry.Reversal or AccountEntry.Charges || await db.AccountEntries.AnyAsync(e => e.ReversesId == id, ct))
        {
            return AuthEndpoints.Problem(409, "reversed", "Only a payment, refund or adjustment can be reversed, and only once.");
        }
        var now = clock.GetUtcNow();
        db.AccountEntries.Add(new AccountEntry
        {
            AccountId = entry.AccountId, Kind = AccountEntry.Reversal, Amount = -entry.Amount, At = now, Note = Clean(body.Note) ?? $"Reverses the {entry.Kind} of {entry.At:yyyy-MM-dd}",
            ById = me.Id, ByName = me.DisplayName ?? me.UserName ?? me.Email ?? "", CreatedAt = now, ReversesId = id,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return AuthEndpoints.Problem(409, "reversed", "This entry was reversed just now.");
        }
        await audit.WriteAsync("billing.reverse", entry.AccountId.ToString(), detail: $"{entry.Kind} {Billing.Money(entry.Amount)}", actor: me);
        return Results.NoContent();
    }

    private sealed record Charged(DateTime Day, string Model, long Requests, decimal First, decimal Now);

    /// <summary>The account's ledger in a window (by default the last 90 days), oldest first, with the balance after each line.</summary>
    public static async Task<AccountLedger> ReadAsync(AppDbContext db, BillingAccount account, DateTimeOffset? from, DateTimeOffset? to, TimeProvider clock, CancellationToken ct)
    {
        var end = to?.ToUniversalTime() ?? clock.GetUtcNow();
        var start = from?.ToUniversalTime() ?? end.AddDays(-90);
        var id = account.Id;
        var opening = (await db.AccountEntries.AsNoTracking().Where(e => e.AccountId == id && e.At < start).SumAsync(e => (decimal?)e.Amount, ct) ?? 0)
            - (await db.GatewayRequests.AsNoTracking().Where(r => r.AccountId == id && r.StartedAt < start).SumAsync(r => (decimal?)r.Cost, ct) ?? 0);
        var entries = await db.AccountEntries.AsNoTracking().Where(e => e.AccountId == id && e.At >= start && e.At <= end).ToListAsync(ct);
        var reversed = (await db.AccountEntries.AsNoTracking().Where(e => e.AccountId == id && e.ReversesId != null).Select(e => e.ReversesId!.Value).ToListAsync(ct)).ToHashSet();
        var charges = (await db.GatewayRequests.AsNoTracking().Where(r => r.AccountId == id && r.StartedAt >= start && r.StartedAt <= end && (r.Cost != 0 || r.FirstCost != null))
            .GroupBy(r => new { r.StartedAt.Year, r.StartedAt.Month, r.StartedAt.Day, r.Model })
            .Select(g => new { g.Key.Year, g.Key.Month, g.Key.Day, g.Key.Model, Requests = g.LongCount(), First = g.Sum(r => r.FirstCost ?? r.Cost), Now = g.Sum(r => r.Cost) })
            .ToListAsync(ct))
            .Select(g => new Charged(new DateTime(g.Year, g.Month, g.Day, 0, 0, 0, DateTimeKind.Utc), g.Model, g.Requests, g.First, g.Now)).ToList();
        // A day's charges are shown at its end (never past the window's), after that day's entries.
        DateTimeOffset EndOf(DateTime day) => new DateTimeOffset(DateTime.SpecifyKind(day, DateTimeKind.Utc)).AddDays(1).AddSeconds(-1) is var last && last < end ? last : end;
        var lines = entries.Select(e => e.Kind == AccountEntry.Charges ? new LedgerLine(e.At, e.Kind, e.Note ?? "", e.Amount, 0)
                : new LedgerLine(e.At, e.Kind, e.Note ?? e.Method ?? e.Kind, e.Amount, 0, null, e.Id, e.Method, e.Reference, e.Note, e.ByName, reversed.Contains(e.Id)))
            .Concat(charges.Select(c => new LedgerLine(EndOf(c.Day), "charges", c.Model, -c.First, 0, c.Requests)))
            .Concat(charges.Where(c => c.Now != c.First).Select(c => new LedgerLine(EndOf(c.Day), "recalculation", c.Model, c.First - c.Now, 0, c.Requests)))
            .OrderBy(l => l.At).ThenBy(l => l.What, StringComparer.Ordinal).ToList();
        var balance = opening;
        lines = [.. lines.Select(l => l with { Balance = balance += l.Amount })];
        var days = new List<AccountDay>();
        var running = opening;
        for (var day = DateOnly.FromDateTime(start.UtcDateTime); day <= DateOnly.FromDateTime(end.UtcDateTime) && days.Count < 1100; day = day.AddDays(1))
        {
            var of = lines.Where(l => DateOnly.FromDateTime(l.At.UtcDateTime) == day).ToList();
            var charged = -of.Where(l => l.Kind is "charges" or "recalculation").Sum(l => l.Amount);
            var paid = of.Where(l => l.Kind is not ("charges" or "recalculation")).Sum(l => l.Amount);
            days.Add(new AccountDay(day, charged, paid, running += paid - charged));
        }
        var summary = (await SummariesAsync(db, [account], ct))[0];
        return new AccountLedger(summary, start, end, opening, balance, lines, days);
    }

    private static string Cell(string? value)
    {
        var s = value ?? "";
        // A cell that would be read as a formula is kept as text.
        if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@')
        {
            s = "'" + s;
        }
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : s;
    }

    public static string Csv(AccountLedger ledger)
    {
        var csv = new StringBuilder("when,kind,what,requests,amount,balance,method,reference,note,by\n");
        csv.Append(CultureInfo.InvariantCulture, $",opening,,,,{ledger.Opening},,,,\n");
        foreach (var l in ledger.Lines)
        {
            csv.Append(CultureInfo.InvariantCulture, $"{l.At:yyyy-MM-ddTHH:mm:ssZ},{l.Kind},{Cell(l.What)},{l.Requests},{l.Amount},{l.Balance},{Cell(l.Method)},{Cell(l.Reference)},{Cell(l.Note)},{Cell(l.By)}\n");
        }
        return csv.ToString();
    }

    private static async Task<IResult> LedgerAsync(Guid id, DateTimeOffset? from, DateTimeOffset? to, string? format, ClaimsPrincipal p, UserManager<AppUser> users,
        AccessService access, AppDbContext db, Audit audit, TimeProvider clock, CancellationToken ct)
    {
        var me = (await Me(p, users))!;
        if (await ReachedAsync(id, Permissions.BillingRead, me, access, db, ct) is not { } account)
        {
            return Results.NotFound();
        }
        if (from > to)
        {
            return AuthEndpoints.Problem(400, "range", "The window ends before it starts.");
        }
        var ledger = await ReadAsync(db, account, from, to, clock, ct);
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            await audit.WriteAsync("billing.export", account.Id.ToString(), detail: $"{ledger.From:yyyy-MM-dd} to {ledger.To:yyyy-MM-dd}", actor: me);
            return Results.File(Encoding.UTF8.GetBytes(Csv(ledger)), "text/csv", $"ledger-{ledger.From:yyyyMMdd}-{ledger.To:yyyyMMdd}.csv");
        }
        return Results.Ok(ledger);
    }

    /// <summary>A person's own: their account and, when another pays their requests, that one (its balance only, not others' lines).</summary>
    private static async Task<IResult> MineAsync(ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, Billing billing, TimeProvider clock, CancellationToken ct)
    {
        var me = (await Me(p, users))!;
        var payer = await billing.PayerAsync(me, ct);
        if (payer is null)
        {
            return Results.Ok(new { account = (AccountSummary?)null, ledger = (AccountLedger?)null });
        }
        var summary = (await SummariesAsync(db, [payer], ct))[0];
        return Results.Ok(new { account = summary, ledger = payer.Kind == BillingAccount.Person ? await ReadAsync(db, payer, null, null, clock, ct) : null });
    }
}
