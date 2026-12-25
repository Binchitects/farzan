// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;

namespace Llm.Api.Load;

/// <summary>What the process may open (its file descriptors: every connection is one) and has open. Read from /proc, not guessed; null off Linux.</summary>
public sealed record FileLimits(long? Soft, long? Hard, int? Open)
{
    /// <summary>What the app and the runtime keep open besides a test's connections.</summary>
    public const int Headroom = 128;

    public static FileLimits Read(string limits = "/proc/self/limits", string fds = "/proc/self/fd")
    {
        long? soft = null, hard = null;
        int? open = null;
        try
        {
            foreach (var line in File.ReadLines(limits))
            {
                if (!line.StartsWith("Max open files", StringComparison.Ordinal))
                {
                    continue;
                }
                var parts = line["Max open files".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                soft = Parse(parts.ElementAtOrDefault(0));
                hard = Parse(parts.ElementAtOrDefault(1));
            }
            open = Directory.EnumerateFileSystemEntries(fds).Count();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not Linux, or not readable: the limit is not known.
        }
        return new FileLimits(soft, hard, open);
    }

    /// <summary>"unlimited" is as many as there are.</summary>
    private static long? Parse(string? text) =>
        text is null ? null : text == "unlimited" ? long.MaxValue : long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The descriptors a test of this many users needs on top of what is open now.</summary>
    public static long Needed(int users, int open) => open + users + Headroom;

    /// <summary>Null when the limit holds the users (or is not known); else the sentence that says what to raise.</summary>
    public string? Problem(int users)
    {
        if (Soft is not { } soft)
        {
            return null;
        }
        var needed = Needed(users, Open ?? 64);
        return needed <= soft ? null
            : $"{users} users need about {needed:N0} open files (a connection each), and this service may open {soft:N0}. Raise its open-files limit (ulimit nofile) to at least {needed:N0}, or use fewer users.";
    }
}
