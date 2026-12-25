// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;

namespace Llm.Api.Identity;

/// <summary>A short, readable name of a browser and system from its User-Agent header ("Firefox 133", "Linux"). Never exact: only for people to recognise their own devices.</summary>
public static partial class UserAgents
{
    public static (string Browser, string System) Summary(string? agent)
    {
        if (string.IsNullOrWhiteSpace(agent))
        {
            return ("Unknown browser", "unknown system");
        }
        return (BrowserOf(agent), SystemOf(agent));
    }

    public static string Text(string? agent)
    {
        var (browser, system) = Summary(agent);
        return $"{browser} on {system}";
    }

    private static string BrowserOf(string a)
    {
        // The order matters: Edge and Opera say Chrome, Chrome says Safari.
        foreach (var (token, name) in new[] { ("Edg/", "Edge"), ("EdgA/", "Edge"), ("OPR/", "Opera"), ("Firefox/", "Firefox"), ("FxiOS/", "Firefox"), ("CriOS/", "Chrome"), ("Chrome/", "Chrome") })
        {
            if (Version(a, token) is { } v)
            {
                return $"{name} {v}";
            }
        }
        if (a.Contains("Safari/", StringComparison.Ordinal) && Version(a, "Version/") is { } safari)
        {
            return $"Safari {safari}";
        }
        var tool = ToolPattern().Match(a);
        return tool.Success ? tool.Groups[1].Value : "Unknown browser";
    }

    private static string? Version(string a, string token)
    {
        var at = a.IndexOf(token, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }
        var rest = a[(at + token.Length)..];
        var end = rest.IndexOfAny([' ', '.', ';', ')']);
        var major = end < 0 ? rest : rest[..end];
        return major.Length is > 0 and < 6 ? major : null;
    }

    private static string SystemOf(string a) =>
        a.Contains("Windows", StringComparison.Ordinal) ? "Windows"
        : a.Contains("Android", StringComparison.Ordinal) ? "Android"
        : a.Contains("iPhone", StringComparison.Ordinal) || a.Contains("iPad", StringComparison.Ordinal) ? "iOS"
        : a.Contains("Mac OS X", StringComparison.Ordinal) || a.Contains("Macintosh", StringComparison.Ordinal) ? "macOS"
        : a.Contains("CrOS", StringComparison.Ordinal) ? "ChromeOS"
        : a.Contains("Linux", StringComparison.Ordinal) || a.Contains("X11", StringComparison.Ordinal) ? "Linux"
        : "unknown system";

    [GeneratedRegex(@"^(curl|python-requests|Go-http-client|node|okhttp|PostmanRuntime|HTTPie)", RegexOptions.IgnoreCase)]
    private static partial Regex ToolPattern();
}
