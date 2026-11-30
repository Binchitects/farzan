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

    public static string? Get(string? session) => session is { Length: > 0 } && Chosen.TryGetValue(session, out var s) ? s : null;

    public static void Set(string session, string scope)
    {
        if (Chosen.Count >= Most) Chosen.Clear();
        Chosen[session] = scope;
    }

    public static void Clear() => Chosen.Clear();
}
