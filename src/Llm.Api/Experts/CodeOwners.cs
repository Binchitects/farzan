// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;

namespace Llm.Api.Experts;

/// <summary>
/// A CODEOWNERS file as GitLab and GitHub read it, for the owners of a path: patterns as in .gitignore (a leading slash anchors to
/// the root, a trailing one means a folder, * stays in a folder, ** crosses folders), the last matching rule wins, sections
/// ([Docs]) may give default owners, and "^[Optional]" sections count. Only logins are kept: an email, and a group (@team/sub), are
/// not people the finder names.
/// </summary>
public static partial class CodeOwners
{
    public sealed record Rule(string Pattern, IReadOnlyList<string> Owners);

    public static IReadOnlyList<Rule> Parse(string text)
    {
        var rules = new List<Rule>();
        IReadOnlyList<string> sectionOwners = [];
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }
            var section = SectionLine().Match(line);
            if (section.Success)
            {
                sectionOwners = Logins(section.Groups[1].Value);
                continue;
            }
            var parts = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            var owners = parts.Length > 1 ? Logins(parts[1]) : sectionOwners;
            if (owners.Count > 0)
            {
                rules.Add(new Rule(parts[0], owners));
            }
        }
        return rules;
    }

    /// <summary>The owners of a path: those of the last rule that matches it (none when no rule does).</summary>
    public static IReadOnlyList<string> OwnersOf(IReadOnlyList<Rule> rules, string path)
    {
        var p = path.TrimStart('/');
        for (var i = rules.Count - 1; i >= 0; i--)
        {
            if (Matches(rules[i].Pattern, p))
            {
                return rules[i].Owners;
            }
        }
        return [];
    }

    private static List<string> Logins(string words) =>
        [.. words.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.StartsWith('@') && w.Length > 1 && !w.Contains('/')).Select(w => w[1..].ToLowerInvariant()).Distinct()];

    public static bool Matches(string pattern, string path)
    {
        var anchored = pattern.StartsWith('/');
        var folder = pattern.EndsWith('/');
        var body = pattern.Trim('/');
        if (body.Length == 0)
        {
            return true;
        }
        var regex = new System.Text.StringBuilder(anchored || body.Contains('/') ? "^" : "^(?:.*/)?");
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] == '*')
            {
                var twice = i + 1 < body.Length && body[i + 1] == '*';
                regex.Append(twice ? ".*" : "[^/]*");
                i += twice ? 1 : 0;
            }
            else if (body[i] == '?')
            {
                regex.Append("[^/]");
            }
            else
            {
                regex.Append(Regex.Escape(body[i].ToString()));
            }
        }
        // A folder's pattern matches everything inside it; a file's pattern also matches a folder of that name.
        regex.Append(folder ? "/.*$" : "(?:/.*)?$");
        return Regex.IsMatch(path, regex.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    }

    [GeneratedRegex(@"^\^?\[[^\]]+\](?:\[\d+\])?\s*(.*)$")]
    private static partial Regex SectionLine();
}
