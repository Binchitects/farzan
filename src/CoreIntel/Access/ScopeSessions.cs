// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;

namespace CoreIntel.Access;

/// <summary>
/// The scope each MCP session chose with scope_use (as its person asked), by the session's id: it wins over the client's header
/// for the rest of the session. "" is "no scope" chosen explicitly. Kept in memory: a restart starts sessions anew, from their header.
/// </summary>
public static class ScopeSessions
{
    const int Most = 20_000;
    static readonly ConcurrentDictionary<string, string> Chosen = new(StringComparer.Ordinal);

    /// <summary>
    /// What a lock is kept on: the MCP session (legacy clients, Mcp-Session-Id), or, for a client of the stateless revision
    /// (2026-07-28: no session), the key or token it signs in with, by its hash: every connection made with it.
    /// </summary>
    public static string Key(string? session, string? authorization) =>
        session is { Length: > 0 } ? session
        : authorization is { Length: > 0 } ? "token:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(authorization)))[..32]
        : "";

    public static string? Get(string? session) => session is { Length: > 0 } && Chosen.TryGetValue(session, out var s) ? s : null;

    public static void Set(string session, string scope)
    {
        if (Chosen.Count >= Most) Chosen.Clear();
        Chosen[session] = scope;
    }

    public static void Clear() => Chosen.Clear();
}
