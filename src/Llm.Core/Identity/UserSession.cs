// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Identity;

/// <summary>
/// One browser sign-in of a person, kept on the server: the session cookie carries its id (claim "sid"), and a cookie whose
/// session is ended, expired or unknown is refused. The address and the browser are personal data: rows are deleted a set
/// time after they end (Settings → Data retention). API keys and OIDC tokens of other apps are not sessions here.
/// </summary>
public sealed class UserSession
{
    public const string Local = "local", Ldap = "ldap", Sso = "sso";
    public const string BySelf = "self", ByAdmin = "admin", ByPassword = "password", ByAccount = "account", ByDisabled = "disabled", ByRoles = "roles", ByDeleted = "deleted";

    /// <summary>In the session cookie's claim "sid".</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    /// <summary>How they signed in: local, ldap or sso.</summary>
    public required string Method { get; set; }
    public string? IpAddress { get; set; }
    /// <summary>The browser's User-Agent header as sent (cut at 512 characters).</summary>
    public string? UserAgent { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>Their last request, written at most about once a minute.</summary>
    public DateTimeOffset LastSeenAt { get; set; }
    /// <summary>The longest this session lives (the cap of its kind: 12 hours, or 30 days when they asked to stay signed in).</summary>
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    /// <summary>Why it ended: self, admin, password, account, disabled, roles, deleted.</summary>
    public string? EndedBy { get; set; }
}
