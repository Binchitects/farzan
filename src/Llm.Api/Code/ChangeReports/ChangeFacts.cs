// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Llm.Api.Code.ChangeReports;

/// <summary>A commit in a report: enough to find it, and for the metrics to count it once however many reports have it.</summary>
public sealed record ReportCommit(string Repo, string Sha, string Subject, DateTimeOffset At, int Files, long Added, long Deleted, bool CodeArena, string? Session,
    IReadOnlyList<string> Languages, IReadOnlyList<string> Areas, bool Code, bool Tests);

/// <summary>A share of the changes: a language or a part of a repository, with some of the commits that show it.</summary>
public sealed record ChangeShare(string Name, int Commits, long Added, long Deleted, IReadOnlyList<string> Evidence);

/// <summary>What the history shows of Code Arena. <paramref name="Of"/> less <paramref name="Commits"/> is not "by hand": nothing in them says either way.</summary>
public sealed record CodeArenaUse(int Commits, int Of, IReadOnlyList<string> Evidence, int Sessions, int Linked);

/// <summary>A judgement of the model's, with the commits it rests on; one without any is never kept.</summary>
public sealed record Judgement(string Name, int Score, string Why, IReadOnlyList<string> Commits);

/// <param name="Basis">What was read for it.</param>
/// <param name="Problem">Why there is none.</param>
public sealed record Assessment(IReadOnlyList<Judgement> Quality, IReadOnlyList<Judgement> Skills, string? Basis, string? Problem);

/// <summary>A point of what changed in a repository, with its commits.</summary>
public sealed record ChangePoint(string Text, IReadOnlyList<string> Commits);

/// <summary>What one person changed, from the history alone; the assessment is the model's.</summary>
public sealed record PersonFacts
{
    public bool Bot { get; init; }
    public IReadOnlyList<string> Repos { get; init; } = [];
    public int Commits { get; init; }
    public int Merges { get; init; }
    public int Days { get; init; }
    public int Files { get; init; }
    public long Added { get; init; }
    public long Deleted { get; init; }
    /// <summary>Lines in lock files, vendored and generated ones: not in <see cref="Added"/> and <see cref="Deleted"/>.</summary>
    public long Generated { get; init; }
    /// <summary>Commits that change code other than tests, and those of them that change tests too.</summary>
    public int CodeCommits { get; init; }
    public int WithTests { get; init; }
    public IReadOnlyList<ChangeShare> Languages { get; init; } = [];
    public IReadOnlyList<ChangeShare> Areas { get; init; } = [];
    public CodeArenaUse CodeArena { get; init; } = new(0, 0, [], 0, 0);
    public TimeEstimate? Time { get; init; }
    public Assessment? Assessment { get; init; }
    public IReadOnlyList<ReportCommit> Log { get; init; } = [];
}

/// <summary>What changed in one repository.</summary>
public sealed record RepoFacts
{
    public required string Name { get; init; }
    public string? Ref { get; init; }
    public string? Commit { get; init; }
    /// <summary>What was read of it, in words: since its own tag or commit, or the report's period.</summary>
    public string Range { get; init; } = "";
    /// <summary>The commit its own boundary was; null: it had none.</summary>
    public string? FromCommit { get; init; }
    public int Commits { get; init; }
    /// <summary>Commits of the period past what one report reads: in none of its numbers.</summary>
    public int NotRead { get; init; }
    public int Merges { get; init; }
    public int Authors { get; init; }
    public int Files { get; init; }
    public long Added { get; init; }
    public long Deleted { get; init; }
    public long Generated { get; init; }
    public IReadOnlyList<ChangeShare> Languages { get; init; } = [];
    public int CodeArena { get; init; }
    public IReadOnlyList<ChangePoint> Changes { get; init; } = [];
    /// <summary>Why there is no account of what changed.</summary>
    public string? Problem { get; init; }
}

/// <summary>The part of a report that is about no person.</summary>
public sealed record ReportContent
{
    public string Period { get; init; } = "";
    public string Mode { get; init; } = "";
    public IReadOnlyList<RepoFacts> Repos { get; init; } = [];
    /// <summary>What was left out, and what the numbers do not say.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// <summary>An author and their commits, in one repository or all of the report's.</summary>
public sealed record Author(string Name, string Email, string? Repo, bool Bot, IReadOnlyList<ChangeCommit> Commits);

/// <summary>Turns the history into who changed what: counting and grouping, no model and no guess.</summary>
public static class ChangeFacts
{
    public const string PeopleRule =
        "People are told apart by the address in the commit (a repository's .mailmap joins someone's several) and matched to the people here by it. Git does not check a name or an address, so a commit says who it claims to be by. Automations ([bot]) are listed, never assessed.";
    public const string CodeArenaRule =
        "Code Arena ends the message of a commit it makes itself with two trailers (Co-Authored-By: Code Arena, and Code-Arena-Session with the session), and only those commits are counted here. " +
        "For every other commit its part is not detectable: code written with it and committed by hand, or a trailer lost in a squash, leaves nothing to see. Trailers can be written by hand.";
    public const string LinesRule =
        "Lines are git's own count, merges left out. Lock files, vendored and generated files are counted apart. Lines and commits say how much changed, not how good or how hard it was.";

    /// <summary>The commits in a report's log of one person.</summary>
    public const int MostLog = 2_000;
    private const int MostEvidence = 5;
    private const int MostShares = 12;

    /// <summary>The authors, most commits first: joined over the repositories, or each repository's by themselves. A commit in two of the repositories counts once in the joined ones.</summary>
    public static List<Author> Authors(IReadOnlyList<ChangeLog> logs, bool together) =>
        [.. logs.SelectMany(l => l.Commits).GroupBy(c => (Key: c.Email.Length > 0 ? c.Email : c.Author.ToLowerInvariant(), Repo: together ? null : c.Repo))
            .Select(g =>
            {
                var commits = g.DistinctBy(c => c.Sha).ToList();
                // The name of their newest commit: people change theirs.
                var newest = commits.MaxBy(c => c.AuthoredAt)!;
                return new Author(newest.Author, newest.Email, g.Key.Repo, commits.Any(c => ChangeHistory.IsBot(c.Author, c.Email)), commits);
            })
            .OrderBy(a => a.Repo, StringComparer.Ordinal).ThenBy(a => a.Bot).ThenByDescending(a => a.Commits.Count(c => !c.Merge)).ThenBy(a => a.Email, StringComparer.Ordinal)];

    /// <summary>One person's part. <paramref name="sessions"/>: the moments of the Code Arena sessions linked to them, by session.</summary>
    public static PersonFacts Person(Author author, IReadOnlyDictionary<string, IReadOnlyList<DateTimeOffset>> sessions, DateTimeOffset? since, DateTimeOffset? until)
    {
        var work = author.Commits.Where(c => !c.Merge).OrderByDescending(c => c.AuthoredAt).ThenBy(c => c.Sha, StringComparer.Ordinal).ToList();
        var made = work.Where(c => c.CodeArena).ToList();
        var named = made.Select(c => c.Session!).Distinct(StringComparer.Ordinal).ToList();
        var (added, deleted, generated) = Lines(work);
        return new PersonFacts
        {
            Bot = author.Bot, Repos = [.. author.Commits.Select(c => c.Repo).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            Commits = work.Count, Merges = author.Commits.Count - work.Count,
            // Their own days: the offset is where they were.
            Days = work.Select(c => c.AuthoredAt.Date).Distinct().Count(),
            Files = work.SelectMany(c => c.Files.Select(f => (c.Repo, f.Path))).Distinct().Count(), Added = added, Deleted = deleted, Generated = generated,
            CodeCommits = work.Count(HasCode), WithTests = work.Count(c => HasCode(c) && HasTests(c)),
            Languages = Shares(work, f => ChangeHistory.Language(f.Path)), Areas = Shares(work, (c, f) => ChangeHistory.Area(c.Repo, f.Path)),
            CodeArena = new(made.Count, work.Count, Evidence(made), named.Count, named.Count(sessions.ContainsKey)),
            Time = author.Bot ? null : WorkTime.Estimate(work.Select(c => c.AuthoredAt).Where(at => (since is null || at >= since) && (until is null || at <= until)), named.Where(sessions.ContainsKey).Select(s => sessions[s])),
            Log = [.. work.Take(MostLog).Select(c => new ReportCommit(c.Repo, c.Sha, c.Subject, c.AuthoredAt, c.FilesChanged, c.Added, c.Deleted, c.CodeArena, c.Session,
                [.. Written(c).Select(f => ChangeHistory.Language(f.Path)).OfType<string>().Distinct(StringComparer.Ordinal)],
                [.. Written(c).Select(f => ChangeHistory.Area(c.Repo, f.Path)).Distinct(StringComparer.Ordinal).Take(20)], HasCode(c), HasTests(c)))],
        };
    }

    public static RepoFacts Repository(ChangeLog log)
    {
        var work = log.Commits.Where(c => !c.Merge).ToList();
        var (added, deleted, generated) = Lines(work);
        return new RepoFacts
        {
            Name = log.Repo, Ref = log.Ref, Commit = log.Commit, Range = log.Range, FromCommit = log.FromCommit, Commits = work.Count, NotRead = log.More, Merges = log.Commits.Count - work.Count,
            Authors = work.Select(c => c.Email.Length > 0 ? c.Email : c.Author.ToLowerInvariant()).Distinct(StringComparer.Ordinal).Count(),
            Files = work.SelectMany(c => c.Files.Select(f => f.Path)).Distinct(StringComparer.Ordinal).Count(), Added = added, Deleted = deleted, Generated = generated,
            Languages = Shares(work, f => ChangeHistory.Language(f.Path)), CodeArena = work.Count(c => c.CodeArena),
        };
    }

    private static IEnumerable<ChangedFile> Written(ChangeCommit c) => c.Files.Where(f => !ChangeHistory.IsGenerated(f.Path));
    private static bool HasCode(ChangeCommit c) => Written(c).Any(f => ChangeHistory.Language(f.Path) is not null && !ChangeHistory.IsTest(f.Path));
    private static bool HasTests(ChangeCommit c) => Written(c).Any(f => ChangeHistory.IsTest(f.Path));

    /// <summary>The lines people wrote, and those of generated files. A commit's files past those named count as written.</summary>
    private static (long Added, long Deleted, long Generated) Lines(IEnumerable<ChangeCommit> commits)
    {
        long added = 0, deleted = 0, generated = 0;
        foreach (var c in commits)
        {
            var (a, d) = (c.Files.Where(f => ChangeHistory.IsGenerated(f.Path)).Sum(f => f.Added ?? 0), c.Files.Where(f => ChangeHistory.IsGenerated(f.Path)).Sum(f => f.Deleted ?? 0));
            (added, deleted, generated) = (added + c.Added - a, deleted + c.Deleted - d, generated + a + d);
        }
        return (added, deleted, generated);
    }

    private static List<ChangeShare> Shares(IReadOnlyList<ChangeCommit> commits, Func<ChangedFile, string?> of) => Shares(commits, (_, f) => of(f));

    private static List<ChangeShare> Shares(IReadOnlyList<ChangeCommit> commits, Func<ChangeCommit, ChangedFile, string?> of) =>
        [.. commits.SelectMany(c => Written(c).Select(f => (Commit: c, File: f, Name: of(c, f)))).Where(x => x.Name is not null).GroupBy(x => x.Name!, StringComparer.Ordinal)
            .Select(g => new ChangeShare(g.Key, g.Select(x => x.Commit.Sha).Distinct().Count(), g.Sum(x => x.File.Added ?? 0), g.Sum(x => x.File.Deleted ?? 0), Evidence(g.Select(x => x.Commit))))
            .OrderByDescending(s => s.Added + s.Deleted).ThenBy(s => s.Name, StringComparer.Ordinal).Take(MostShares)];

    /// <summary>Some of the commits, the largest first.</summary>
    private static List<string> Evidence(IEnumerable<ChangeCommit> commits) =>
        [.. commits.DistinctBy(c => c.Sha).OrderByDescending(c => c.Added + c.Deleted).ThenBy(c => c.Sha, StringComparer.Ordinal).Take(MostEvidence).Select(c => c.Sha)];
}
