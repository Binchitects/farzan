// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json.Nodes;
using CoreIntel.Indexing;
using CoreIntel.Util;

namespace CoreIntel.CodeHosts;

/// <summary>What one commit did to one file: lines added and deleted, null for a binary one.</summary>
public sealed record FileChurn(string Path, long? Added, long? Deleted);

/// <summary>
/// One commit as git's history has it. Names and addresses are the repository's own, as its .mailmap joins them; git checks
/// neither, so they say who the commit claims, not who made it.
/// </summary>
public sealed record HistoryCommit(
    string Sha, IReadOnlyList<string> Parents, string AuthorName, string AuthorEmail, DateTimeOffset AuthoredAt, DateTimeOffset CommittedAt, string Subject, string Body,
    IReadOnlyList<(string Key, string Value)> Trailers, IReadOnlyList<FileChurn> Files)
{
    public bool Merge => Parents.Count > 1;
    /// <summary>The copy's history ends here: what this commit changed is not known, so no file is counted.</summary>
    public bool Boundary { get; init; }

    public JsonObject ToJson(int mostFiles, int bodyBudget)
    {
        var o = new JsonObject
        {
            ["sha"] = Sha, ["parents"] = Strings(Parents), ["merge"] = Merge, ["author"] = AuthorName, ["email"] = AuthorEmail,
            ["authored_at"] = Iso(AuthoredAt), ["committed_at"] = Iso(CommittedAt), ["subject"] = PyStr.Prefix(Subject, 500), ["body"] = PyStr.Prefix(Body, bodyBudget),
            ["trailers"] = new JsonArray([.. Trailers.Take(50).Select(t => (JsonNode?)new JsonObject { ["key"] = PyStr.Prefix(t.Key, 100), ["value"] = PyStr.Prefix(t.Value, 300) })]),
            ["files_changed"] = Files.Count, ["additions"] = Files.Sum(f => f.Added ?? 0), ["deletions"] = Files.Sum(f => f.Deleted ?? 0),
            ["files"] = new JsonArray([.. Files.Take(mostFiles).Select(f => (JsonNode?)new JsonObject { ["path"] = f.Path, ["additions"] = f.Added, ["deletions"] = f.Deleted })]),
        };
        if (Files.Count > mostFiles) o["more_files"] = Files.Count - mostFiles;
        if (Boundary) o["boundary"] = true;
        return o;
    }

    static JsonArray Strings(IEnumerable<string> items) => new([.. items.Select(i => (JsonNode?)i)]);
    static string Iso(DateTimeOffset at) => at.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
}

/// <summary>A repository's history, read from its mirror or copy with git log: nothing is written, and nothing is fetched here.</summary>
public static class CommitHistory
{
    /// <summary>A commit's fields, each ended by a NUL: a message holds anything but one, so none can pass for another field.</summary>
    const string Format = "format:%H%x00%P%x00%aN%x00%aE%x00%aI%x00%cI%x00%s%x00%b%x00%(trailers:only,unfold)%x00";
    const int Fields = 9;

    /// <summary>The same reading whatever the machine's or the repository's settings say; the .mailmap of the commit asked about joins a person's addresses.</summary>
    static string[] Steady(string tip) =>
        ["-c", $"mailmap.blob={tip}:.mailmap", "-c", "mailmap.file=", "-c", "core.quotePath=false", "-c", "log.follow=false", "-c", "trailer.separators=:"];

    static string[] Range(string tip, string? from, DateTimeOffset? since, DateTimeOffset? until)
    {
        List<string> args = [];
        // As a filter: a commit dated wrongly in the middle of the history does not end it there.
        if (since is { } s) args.Add($"--since-as-filter={Stamp(s)}");
        if (until is { } u) args.Add($"--until={Stamp(u)}");
        args.Add(tip);
        if (from is not null) args.Add("^" + from);
        args.Add("--");
        return [.. args];
    }

    static string Stamp(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>
    /// The commits <paramref name="tip"/> reaches and <paramref name="from"/> does not, committed from <paramref name="since"/> to
    /// <paramref name="until"/>, newest first, and how many there are in all. All ids are resolved ones.
    /// </summary>
    public static (List<HistoryCommit> Commits, int Total) Read(string mirror, string tip, string? from, DateTimeOffset? since, DateTimeOffset? until, int limit)
    {
        var range = Range(tip, from, since, until);
        var total = int.Parse(Mirror.Git(mirror, ["rev-list", "--count", .. range]).Trim(), CultureInfo.InvariantCulture);
        if (total == 0) return ([], 0);
        var text = Mirror.Git(mirror,
        [
            .. Steady(tip), "log", "-z", "--use-mailmap", "--no-show-signature", "--no-color", "--numstat", "--no-renames", "--no-ext-diff", "--no-textconv",
            "--diff-merges=off", $"--max-count={limit.ToString(CultureInfo.InvariantCulture)}", "--format=" + Format, .. range,
        ]);
        return (Parse(text, Boundaries(mirror)), total);
    }

    /// <summary>One commit, by its resolved id.</summary>
    public static HistoryCommit One(string mirror, string sha) => Read(mirror, sha, null, null, null, 1).Commits[0];

    /// <summary>The commits a shallow copy ends at: git shows each as if it had added every file.</summary>
    static HashSet<string> Boundaries(string mirror)
    {
        var shallow = Path.Combine(mirror, "shallow");
        return File.Exists(shallow) ? [.. File.ReadAllLines(shallow).Select(l => l.Trim())] : [];
    }

    /// <summary>
    /// What git log -z wrote: a commit's fields by their number, then its files ("12\t3\tpath", a "-" for a binary one), the
    /// first after a newline, and an empty piece before the next commit when it had files.
    /// </summary>
    public static List<HistoryCommit> Parse(string text, IReadOnlySet<string> boundaries)
    {
        var commits = new List<HistoryCommit>();
        var pieces = text.Split('\0');
        var i = 0;
        while (i + Fields <= pieces.Length)
        {
            if (pieces[i].Length == 0) { i++; continue; }
            var f = pieces.AsSpan(i, Fields);
            var sha = f[0];
            var files = new List<FileChurn>();
            var parents = f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var commit = new HistoryCommit(sha, parents, f[2], f[3], When(f[4]), When(f[5]), f[6], f[7].TrimEnd('\n'), Trailers(f[8]), files) { Boundary = boundaries.Contains(sha) };
            i += Fields;
            // Files carry tabs; a commit's id carries none.
            for (; i < pieces.Length && pieces[i].Contains('\t'); i++)
            {
                var churn = pieces[i].TrimStart('\n').Split('\t', 3);
                if (churn.Length == 3 && !commit.Boundary) files.Add(new FileChurn(churn[2], Lines(churn[0]), Lines(churn[1])));
            }
            commits.Add(commit);
        }
        return commits;
    }

    static long? Lines(string n) => long.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : null;
    static DateTimeOffset When(string iso) => DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, out var at) ? at : DateTimeOffset.UnixEpoch;

    static List<(string, string)> Trailers(string block) =>
        [.. block.Split('\n').Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Trim().Length > 0).Select(p => (p[0].Trim(), p[1].Trim()))];

    /// <summary>The most files one commit's diff is made of, and the most lines one of them may have changed.</summary>
    public const int MostDiffFiles = 300;
    public const int MostDiffLines = 20_000;

    /// <summary>The diff a commit made to these of its files, against its first parent's side; none for a merge.</summary>
    public static List<FileDiff> Diff(string mirror, HistoryCommit commit, IEnumerable<FileChurn> files)
    {
        var asked = files.Where(f => (f.Added ?? 0) + (f.Deleted ?? 0) <= MostDiffLines).Take(MostDiffFiles).Select(f => f.Path).ToList();
        if (asked.Count == 0 || commit.Merge || commit.Boundary) return [];
        return UnifiedDiff.Parse(Mirror.Git(mirror,
        [
            "--literal-pathspecs", "-c", "core.quotePath=false", "diff-tree", "-p", "--root", "--no-commit-id", "--no-color", "--no-renames", "--no-ext-diff", "--no-textconv",
            commit.Sha, "--", .. asked,
        ]));
    }
}
