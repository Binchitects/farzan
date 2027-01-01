// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Knowledge;
using Llm.Core.Data;
using Llm.Core.Experts;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Experts;

/// <summary>One sign that someone knows a subject: who (as a source names them), what kind, what it was, where, when, and how near it is to the subject (0 to 1).</summary>
public sealed record ExpertEvidence(string Person, string Kind, string What, string? Url, DateTimeOffset? At, double Relevance);

public sealed record ExpertLine(string Kind, string What, string? Url, DateTimeOffset? At);

/// <summary>A person the finder names: who they are here (their sign-in name, never an email), how strong the signs are, and the signs.</summary>
public sealed record Expert(Guid UserId, string Login, string Name, double Score, IReadOnlyList<ExpertLine> Evidence);

public sealed record ExpertAnswer(IReadOnlyList<Expert> Experts, IReadOnlyList<string> Notes);

/// <summary>Signs from the code side (CODEOWNERS, issue assignees and authors), read as the person who asks, so only what they may read.</summary>
public interface IExpertCodeEvidence
{
    Task<(IReadOnlyList<ExpertEvidence> Evidence, string? Note)> ForAsync(AppUser asker, string topic, CancellationToken ct);
}

/// <summary>
/// Who knows a subject: the signs found as the person who asks (the documents they may read, with their authors; the code they may
/// read, with its code owners and the people its issues are assigned to), ranked, and only people of this app who may be named.
/// What a person cannot read shows no one, and no trace of itself.
/// </summary>
public sealed class ExpertFinder(AppDbContext db, KnowledgeSearch search, IExpertCodeEvidence code, TimeProvider clock)
{
    public const int Most = 10;

    public async Task<ExpertAnswer> FindAsync(AppUser asker, string topic, int most, CancellationToken ct)
    {
        var notes = new List<string>();
        var evidence = new List<ExpertEvidence>();
        if (string.IsNullOrWhiteSpace(topic))
        {
            return new ExpertAnswer([], ["Say what the subject is."]);
        }
        evidence.AddRange(await DocumentsAsync(asker, topic, ct));
        try
        {
            var (fromCode, note) = await code.ForAsync(asker, topic, ct);
            evidence.AddRange(fromCode);
            if (note is not null)
            {
                notes.Add(note);
            }
        }
        catch (Exception ex) when (ex is Chat.McpException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            notes.Add("The code could not be asked just now, so only documents were used.");
        }
        var users = await ExpertPeople.MatchAsync(db, [.. evidence.Select(e => e.Person)], ct);
        var ranked = ExpertRanking.Rank(evidence.Where(e => users.ContainsKey(ExpertPeople.Key(e.Person))), clock.GetUtcNow());
        var people = ranked.GroupBy(r => users[ExpertPeople.Key(r.Person)].Id)
            .Select(g => (User: users[ExpertPeople.Key(g.First().Person)], Score: g.Sum(r => r.Score), Lines: g.SelectMany(r => r.Evidence).ToList()))
            .OrderByDescending(x => x.Score).ThenBy(x => x.User.UserName, StringComparer.Ordinal).Take(Math.Clamp(most, 1, Most))
            .Select(x => new Expert(x.User.Id, x.User.UserName!, x.User.DisplayName.Length > 0 ? x.User.DisplayName : x.User.UserName!, Math.Round(x.Score, 2),
                [.. x.Lines.OrderByDescending(l => Weigh(l.Kind)).ThenByDescending(l => l.At).Take(4).Select(l => new ExpertLine(l.Kind, l.What, l.Url, l.At))]))
            .ToList();
        if (people.Count == 0)
        {
            notes.Add("No one is named for that in what you may read.");
        }
        return new ExpertAnswer(people, notes);
    }

    private static double Weigh(string kind) => ExpertRanking.Weight(kind);

    /// <summary>The documents the person may read that hold the subject, with the people their sources named on them.</summary>
    private async Task<List<ExpertEvidence>> DocumentsAsync(AppUser asker, string topic, CancellationToken ct)
    {
        var passages = await search.SearchAsync(asker, topic, 30, null, ct);
        var best = passages.GroupBy(p => p.DocumentId).ToDictionary(g => g.Key, g => (Passage: g.OrderByDescending(p => p.Score).First(), Score: g.Max(p => p.Score)));
        if (best.Count == 0)
        {
            return [];
        }
        var top = best.Values.Max(b => b.Score);
        var ids = best.Keys.ToList();
        var signals = await db.ExpertSignals.AsNoTracking().Where(s => ids.Contains(s.DocumentId)).ToListAsync(ct);
        return [.. signals.Select(s =>
        {
            var (passage, score) = best[s.DocumentId];
            return new ExpertEvidence(s.Person, s.Kind, passage.Title, passage.Url, s.At, top > 0 ? Math.Clamp(score / top, 0.1, 1) : 0.5);
        })];
    }
}

/// <summary>
/// The ranking, with no I/O: each sign counts by its kind (a code owner most, then an assignee, an author, a contributor), by how near
/// it is to the subject and by how recent it is (halving each year, never below a quarter); a person's signs add with diminishing
/// returns, so one owner of the right files outranks someone who wrote many loosely related notes.
/// </summary>
public static class ExpertRanking
{
    public static double Weight(string kind) => kind switch
    {
        ExpertKinds.Owner => 3.0,
        ExpertKinds.Assignee => 2.0,
        ExpertKinds.Author => 1.5,
        _ => 1.0,
    };

    public static double Recency(DateTimeOffset? at, DateTimeOffset now) =>
        at is not { } t ? 0.6 : Math.Max(0.25, Math.Pow(0.5, Math.Max(0, (now - t).TotalDays) / 365.0));

    /// <summary>A person's total, their signs best first, each next sign counting 0.6 of the one before.</summary>
    public static List<(string Person, double Score, List<ExpertLine> Evidence)> Rank(IEnumerable<ExpertEvidence> evidence, DateTimeOffset now) =>
        [.. evidence.GroupBy(e => ExpertPeople.Key(e.Person)).Select(g =>
        {
            var signs = g.Select(e => (E: e, Value: Weight(e.Kind) * e.Relevance * Recency(e.At, now))).OrderByDescending(x => x.Value).ToList();
            var score = signs.Select((x, i) => x.Value * Math.Pow(0.6, i)).Sum();
            return (g.Key, score, signs.Select(x => new ExpertLine(x.E.Kind, x.E.What, x.E.Url, x.E.At)).ToList());
        }).OrderByDescending(x => x.score).ThenBy(x => x.Key, StringComparer.Ordinal)];
}
