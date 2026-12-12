// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Gateway;

/// <summary>
/// A person's or a group's account of money: what they have paid in (its entries) against what their requests cost (the
/// ledger's lines charged to it). A request is charged to its person's own account, else to their group's (the oldest when
/// several have one); a request made before the account was opened is charged to none, and never counts.
/// </summary>
public sealed class BillingAccount
{
    public const string Person = "person";
    public const string Group = "group";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>person or group.</summary>
    public required string Kind { get; set; }
    /// <summary>The person's or the group's id.</summary>
    public Guid SubjectId { get; set; }
    /// <summary>Prepaid: requests are refused once the balance is used up.</summary>
    public bool Prepaid { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// One entry of an account: money paid in, given back, or put right by hand. Entries are only added: a mistake is undone by a
/// reversal, the entry it reverses kept.
/// </summary>
public sealed class AccountEntry
{
    public const string Payment = "payment";
    public const string Refund = "refund";
    public const string Adjustment = "adjustment";
    public const string Reversal = "reversal";
    /// <summary>A day's charges of one model whose ledger lines retention removed: carried here, so the balance does not move.</summary>
    public const string Charges = "charges";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid AccountId { get; set; }
    /// <summary>payment, refund, adjustment or reversal.</summary>
    public required string Kind { get; set; }
    /// <summary>What it adds to the balance: a payment's is positive, a refund's negative.</summary>
    public decimal Amount { get; set; }
    /// <summary>When the money moved.</summary>
    public DateTimeOffset At { get; set; }
    /// <summary>How it was paid: bank transfer, cash, card…</summary>
    public string? Method { get; set; }
    /// <summary>An invoice's or a transfer's number.</summary>
    public string? Reference { get; set; }
    public string? Note { get; set; }
    public Guid? ById { get; set; }
    /// <summary>Who entered it, as they were named then.</summary>
    public required string ByName { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>The entry this one reverses (each at most once).</summary>
    public Guid? ReversesId { get; set; }
}
