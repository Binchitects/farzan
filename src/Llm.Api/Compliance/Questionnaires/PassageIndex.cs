// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;
using Llm.Api.Chat;

namespace Llm.Api.Compliance.Questionnaires;

/// <summary>What a questionnaire's answer may stand on: one of the controls Arena provides, or one section of a policy the company approved.</summary>
public sealed record Passage(string Id, string Kind, string Title, string Text, string? Link, IReadOnlyList<string> Docs);

/// <summary>
/// Finds the passages that answer a question, by the words they share weighted by how rare each word is among the passages
/// (a word only a few passages use says more than "data" or "access"). A passage is found only when it covers a fair part of what
/// the question asks and shares at least two words with it: a question nothing covers finds nothing, and a person answers it.
/// </summary>
public sealed class PassageIndex
{
    /// <summary>The least part of a question's weight the best passages must share, and the least number of shared words.</summary>
    public const double Covers = 0.3;
    public const int SharedWords = 2;

    private readonly List<(Passage Passage, HashSet<string> Words, HashSet<string> Title)> _passages;
    private readonly Dictionary<string, double> _idf = new(StringComparer.Ordinal);

    public PassageIndex(IEnumerable<Passage> passages)
    {
        _passages = [.. passages.Select(p => (p, Stems(p.Title + "\n" + p.Text), Stems(p.Title)))];
        var df = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (_, words, _) in _passages)
        {
            foreach (var w in words)
            {
                df[w] = df.GetValueOrDefault(w) + 1;
            }
        }
        foreach (var (w, n) in df)
        {
            _idf[w] = Math.Log(1 + (double)_passages.Count / n);
        }
    }

    public int Count => _passages.Count;

    /// <summary>The words that carry meaning, each cut to its stem (encrypted, encryption and encrypts are one word).</summary>
    public static HashSet<string> Stems(string text) => [.. Memories.Words(Aliased(text)).Select(Stem)];

    /// <summary>How questionnaires say what the controls say another way (multi-factor for two-factor, isolated for apart).</summary>
    private static readonly (Regex Pattern, string Becomes)[] Aliases =
    [
        (new Regex(@"multi[- ]?factor|\bmfa\b|\b2fa\b|second factor", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), "two-factor"),
        (new Regex(@"\b(alter(ed|ation|ations)?|modif(y|ied|ication|ications)|tamper(ed|ing)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), "changed"),
        (new Regex(@"\b(isolat\w*|sandbox\w*|segregat\w*)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), "apart"),
        (new Regex(@"\b(personal data|personally identifiable)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), "personal data person"),
    ];

    private static string Aliased(string text) => Aliases.Aggregate(text, (t, a) => a.Pattern.Replace(t, a.Becomes));

    public static string Stem(string w)
    {
        foreach (var suffix in new[] { "ations", "ation", "ions", "ion", "ings", "ing", "ies", "ed", "es", "s" })
        {
            if (w.EndsWith(suffix, StringComparison.Ordinal) && w.Length - suffix.Length >= 4)
            {
                return w[..^suffix.Length];
            }
        }
        return w;
    }

    /// <summary>The passages that answer the question, the nearest first (at most <paramref name="most"/>), each with how much of the question it covers (0 to 1).</summary>
    public List<(Passage Passage, double Score)> Search(string question, int most)
    {
        var words = Stems(question);
        // What the question asks that the passages know a word for; a word no passage uses cannot be covered by any.
        var known = words.Where(_idf.ContainsKey).ToList();
        var total = known.Sum(w => _idf[w]);
        if (known.Count < SharedWords || total <= 0)
        {
            return [];
        }
        return [.. _passages
            .Select(p => (p.Passage, Shared: known.Where(p.Words.Contains).ToList(), InTitle: known.Where(p.Title.Contains).ToList()))
            .Where(p => p.Shared.Count >= SharedWords)
            // What the passage's body and title share with the question, and half again for what its title says: a title names the subject.
            .Select(p => (p.Passage, Score: (p.Shared.Sum(w => _idf[w]) + 0.5 * p.InTitle.Sum(w => _idf[w])) / total))
            .Where(p => p.Score >= Covers)
            .OrderByDescending(p => p.Score).ThenBy(p => p.Passage.Id, StringComparer.Ordinal).Take(most)];
    }
}
