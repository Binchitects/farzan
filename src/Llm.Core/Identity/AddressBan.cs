// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Identity;

/// <summary>
/// An address kept from signing in for a while: by itself (too many wrong passwords from it, or for one account from it) or
/// by an admin. Kept in the database so every replica refuses it and an admin lifts it once (Admin → Security → Network).
/// </summary>
public sealed class AddressBan
{
    public const string Guessing = "guessing", AccountGuessing = "account-guessing", ByAdmin = "admin";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The address as the app saw it (IPv4 or IPv6, a mapped IPv4 as IPv4).</summary>
    public required string Address { get; set; }
    /// <summary>For one account from the address (lower case); null: every sign-in from it.</summary>
    public string? Login { get; set; }
    public required string Reason { get; set; }
    public int Failures { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset Until { get; set; }
    public DateTimeOffset? LiftedAt { get; set; }
    public Guid? LiftedById { get; set; }
}
