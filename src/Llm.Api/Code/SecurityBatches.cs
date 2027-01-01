// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using Llm.Core.Code;

namespace Llm.Api.Code;

/// <summary>A weakness (CWE) found in more than one of the repositories: a cause they share.</summary>
public sealed record SharedWeakness(string Cwe, string Title, string Worst, int Findings, IReadOnlyList<string> Repositories);

/// <summary>A vulnerable package in more than one of the repositories: one upgrade policy for all of them.</summary>
public sealed record SharedPackage(string Package, string Advisories, string Worst, IReadOnlyList<string> Repositories);

/// <summary>What the repositories' reviews have in common, from their findings alone.</summary>
public sealed record Across(IReadOnlyList<SharedWeakness> Weaknesses, IReadOnlyList<SharedPackage> Packages, IReadOnlyList<string> WithSecrets);

/// <summary>
/// The look across several repositories' security reviews: the weaknesses and the vulnerable packages they share (from
/// their findings), and the model's report of what one's weakness means for the others and what to fix first.
/// </summary>
public static class SecurityCross
{
    /// <summary>A finding counted across: not refuted by its check, not marked wrong.</summary>
    public static bool Counts(SecurityFinding f) => f.Verified != false && f.State != SecurityFinding.Wrong;

    public static int Rank(string severity) => severity switch { "critical" => 0, "high" => 1, "medium" => 2, _ => 3 };

    private static string Name(SecurityScan s) => s.Ref is { Length: > 0 } r ? $"{s.Project}@{r}" : s.Project;

    public static Across Of(IReadOnlyList<SecurityScan> scans)
    {
        var all = scans.SelectMany(s => s.Findings.Where(Counts).Select(f => (Scan: s, Finding: f))).ToList();
        var weaknesses = all.Where(x => x.Finding.Kind != SecurityFinding.Dependency && x.Finding.Cwe.Length > 0)
            .GroupBy(x => x.Finding.Cwe)
            .Select(g => new SharedWeakness(g.Key, g.Select(x => x.Finding.CweTitle).FirstOrDefault(t => t.Length > 0) ?? g.First().Finding.Title,
                g.Select(x => x.Finding.Severity).MinBy(Rank)!, g.Count(), [.. g.Select(x => Name(x.Scan)).Distinct().Order(StringComparer.Ordinal)]))
            .Where(w => w.Repositories.Count >= 2).OrderBy(w => Rank(w.Worst)).ThenByDescending(w => w.Repositories.Count).ThenByDescending(w => w.Findings).ToList();
        var packages = all.Where(x => x.Finding.Kind == SecurityFinding.Dependency)
            // A package finding's line is "Package 1.2.3 (Ecosystem)"; its source, the advisory and its aliases.
            .GroupBy(x => x.Finding.SinkCode.Split(' ')[0])
            .Select(g => new SharedPackage(g.Key, string.Join(", ", g.Select(x => (x.Finding.Source ?? "").Split(',')[0].Trim()).Where(a => a.Length > 0).Distinct().Order(StringComparer.Ordinal).Take(6)),
                g.Select(x => x.Finding.Severity).MinBy(Rank)!, [.. g.Select(x => Name(x.Scan)).Distinct().Order(StringComparer.Ordinal)]))
            .Where(p => p.Repositories.Count >= 2).OrderBy(p => Rank(p.Worst)).ThenByDescending(p => p.Repositories.Count).ToList();
        var secrets = all.Where(x => x.Finding.Kind == SecurityFinding.Secret).Select(x => Name(x.Scan)).Distinct().Order(StringComparer.Ordinal).ToList();
        return new Across(weaknesses, packages, secrets);
    }

    public const string Prompt =
        """
        You are a security reviewer looking across several repositories of one organisation, from what each one's security review found. Write in Markdown, plainly, with these sections:
        ## Across the repositories
        Two to four sentences: how exposed they are together, and the worst of it.
        ## Paths across repositories
        Where a weakness in one repository could reach, or be reached through, another (a service that trusts another's input, a shared secret or package, a client of a vulnerable endpoint). Only what the findings support: name each repository, file and line. If nothing crosses, say so in one sentence.
        ## Shared causes
        The weaknesses and packages several repositories share, and the one cause behind each (a missing library, a pattern copied around).
        ## Fix first
        A numbered list, at most ten: the repository, the finding (file:line or package), and why it comes first.
        ## To standardise
        At most five changes for every repository at once (a shared library, a check in CI, a policy).
        Never invent a finding, a file or a line that is not in what you are given.
        """;

    /// <summary>The report of repositories reviewed each by itself: no section on paths from one to another, which nothing looked for.</summary>
    public const string CombinedPrompt =
        """
        You are a security reviewer writing one report of several repositories, each reviewed by itself. Write in Markdown, plainly, with these sections:
        ## In short
        Two to four sentences: how exposed they are, and the worst of it.
        ## Repository by repository
        One short paragraph each: what was found, and what matters most in it.
        ## Shared causes
        The weaknesses and packages several repositories share, and the one cause behind each.
        ## Fix first
        A numbered list, at most ten: the repository, the finding (file:line or package), and why it comes first.
        They were not looked at together: say nothing of how one repository reaches another. Never invent a finding, a file or a line that is not in what you are given.
        """;

    /// <summary>What the model is given: each repository's summary and findings (the worst first, at most 15 each), and what they share.</summary>
    public static string Question(IReadOnlyList<SecurityScan> scans, Across across)
    {
        var sb = new StringBuilder();
        foreach (var s in scans.OrderBy(s => s.Project, StringComparer.Ordinal))
        {
            sb.Append(CultureInfo.InvariantCulture, $"# {Name(s)}\n");
            if (s.Summary is { Length: > 0 } summary)
            {
                sb.Append(summary.Length > 800 ? summary[..800] : summary).Append('\n');
            }
            var findings = s.Findings.Where(Counts).OrderBy(f => Rank(f.Severity)).ThenByDescending(f => f.Exploited).Take(15).ToList();
            if (findings.Count == 0)
            {
                sb.Append("No findings.\n");
            }
            foreach (var f in findings)
            {
                var where = f.Kind == SecurityFinding.Dependency ? $"{f.SinkCode}, {f.Source}" : $"{f.Path}:{f.Line}";
                sb.Append(CultureInfo.InvariantCulture, $"- [{f.Severity}] {f.Cwe} {f.Title} — {where}");
                if (f.Source is { Length: > 0 } source && f.Kind == SecurityFinding.Code)
                {
                    sb.Append(CultureInfo.InvariantCulture, $" (from {Cut(source, 120)})");
                }
                if (f.Flow.Length > 0)
                {
                    sb.Append(": ").Append(Cut(f.Flow, 200));
                }
                sb.Append('\n');
            }
            sb.Append('\n');
        }
        if (across.Weaknesses.Count > 0)
        {
            sb.Append("# Weaknesses in more than one repository\n");
            foreach (var w in across.Weaknesses)
            {
                sb.Append(CultureInfo.InvariantCulture, $"- {w.Cwe} {w.Title}: {w.Findings} findings, worst {w.Worst}, in {string.Join(", ", w.Repositories)}\n");
            }
        }
        if (across.Packages.Count > 0)
        {
            sb.Append("# Vulnerable packages in more than one repository\n");
            foreach (var p in across.Packages)
            {
                sb.Append(CultureInfo.InvariantCulture, $"- {p.Package} ({p.Advisories}), worst {p.Worst}, in {string.Join(", ", p.Repositories)}\n");
            }
        }
        if (across.WithSecrets.Count > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"# Secrets in the code of {string.Join(", ", across.WithSecrets)}\n");
        }
        return sb.ToString();
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}

/// <summary>The security review of a run's repositories, taken together.</summary>
public static class SecurityBatches
{
    public const int MostRepositories = 20;

    /// <summary>The findings of these reviews as CSV, the worst first: no finding refuted or marked wrong.</summary>
    internal static string Csv(IEnumerable<SecurityScan> scans)
    {
        var csv = new StringBuilder("repository,ref,severity,kind,cwe,title,path,line,state,exploited,found_by\n");
        foreach (var (s, f) in scans.SelectMany(s => s.Findings.Where(SecurityCross.Counts).Select(f => (s, f))).OrderBy(x => SecurityCross.Rank(x.f.Severity)).ThenBy(x => x.s.Project, StringComparer.Ordinal))
        {
            csv.AppendJoin(',', new[]
            {
                Operations.OperationsEndpoints.Csv(s.Project), Operations.OperationsEndpoints.Csv(s.Ref), f.Severity, f.Kind, f.Cwe, Operations.OperationsEndpoints.Csv(f.Title),
                Operations.OperationsEndpoints.Csv(f.Kind == SecurityFinding.Dependency ? f.SinkCode : f.Path), f.Line.ToString(CultureInfo.InvariantCulture), f.State,
                f.Exploited ? "yes" : "no", Operations.OperationsEndpoints.Csv(string.Join(" ", f.FoundBy.Length == 0 ? [SecurityFinding.Model] : f.FoundBy)),
            }).Append('\n');
        }
        return csv.ToString();
    }
}
