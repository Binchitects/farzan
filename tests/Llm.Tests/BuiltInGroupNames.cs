// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Tests;

/// <summary>The groups Arena makes for itself (the BuiltInGroups migration), as a test leaves them out of what it counts.</summary>
public static class BuiltInGroupNames
{
    public static readonly HashSet<string?> All = ["Administrators", "Windows", "Directory", "Company sign-in", "Local accounts", "API users", "Guests"];

    public static bool Contains(string? name) => All.Contains(name);
}
