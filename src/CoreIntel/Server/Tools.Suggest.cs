// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using CoreIntel.Access;
using CoreIntel.CodeHosts;
using CoreIntel.Store;
using CoreIntel.Util;

using Branding;
namespace CoreIntel.Server;

/// <summary>
/// What a picker suggests while a person types: the repositories they may read (repo_search), and the branches, tags and
/// commits of one of them (repo_refs). The repositories are those GitLab listed to core-intel, which are all a review can
/// read; the refs are asked of GitLab's API, never of a mirror: the first fetch of a repository takes far longer than a
/// person waits for a suggestion.
/// </summary>
public sealed partial class Tools
{
    /// <summary>The most suggestions one answer carries.</summary>
    public const int MostSuggested = 50;
    /// <summary>The most projects outside the index whose members one search asks GitLab for (each kept ten minutes).</summary>
    public const int MostAccessChecks = 100;
    const int MostSought = 200;
    /// <summary>GitLab's search of commit messages wants this much of a word.</summary>
    const int ShortestMessageSearch = 3;

    /// <summary>What was typed, before it is logged or asked anywhere: words, never an address (which may carry a token).</summary>
    static string Sought(string? q)
    {
        var text = PyStr.Strip(q ?? "");
        if (text.Length > MostSought) throw new ToolError($"q is {MostSought} characters at most.");
        if (text.Contains("://", StringComparison.Ordinal) || text.Any(char.IsControl)) throw new ToolError("q is words of a name, a path or a message, not an address.");
        return text;
    }

    sealed record Candidate(long GitlabId, string Path, string DefaultBranch, string? Description, bool Indexed, int Rank);

    /// <summary>How well a repository answers what was typed, best first (0: its path exactly); null: not at all. Every word must be in its path or description.</summary>
    static int? RankOf(string path, string? description, string q, string[] words)
    {
        if (words.Length == 0) return 0;
        var name = path[(path.LastIndexOf('/') + 1)..];
        const StringComparison any = StringComparison.OrdinalIgnoreCase;
        return path.Equals(q, any) ? 0 : name.Equals(q, any) ? 1 : name.StartsWith(q, any) ? 2 : path.StartsWith(q, any) ? 3
            : words.All(w => path.Contains(w, any)) ? 4
            : words.All(w => path.Contains(w, any) || description?.Contains(w, any) == true) ? 5 : null;
    }

    public JsonNode RepoSearch(Identity who, string q, long limit)
    {
        var most = (int)Math.Clamp(limit, 1, MostSuggested);
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var (found, mine) = RunReadonly(conn =>
        {
            var rows = Sql.Query(conn, """
                SELECT gitlab_id, path_with_namespace, default_branch, description, EXISTS (SELECT 1 FROM repos r WHERE r.gitlab_id = c.gitlab_id) AS indexed
                  FROM repo_choices c WHERE gitlab_id > 0
                UNION ALL
                SELECT gitlab_id, path_with_namespace, default_branch, NULL, 1 FROM repos
                 WHERE gitlab_id > 0 AND gitlab_id NOT IN (SELECT gitlab_id FROM repo_choices) GROUP BY gitlab_id
                """);
            var ranked = new List<Candidate>();
            foreach (var r in rows)
                if (RankOf(r.Str("path_with_namespace"), r.StrOrNull("description"), q, words) is { } rank)
                    ranked.Add(new Candidate(r.Long("gitlab_id"), r.Str("path_with_namespace"), r.Str("default_branch"), r.StrOrNull("description"), r.Long("indexed") != 0, rank));
            var allowed = who.AllowedRepoIds.ToHashSet();
            return (ranked, Sql.Query(conn, "SELECT id, gitlab_id FROM repos").Where(r => allowed.Contains(r.Long("id"))).Select(r => r.Long("gitlab_id")).ToHashSet());
        });
        var hits = new List<Candidate>();
        var checks = MostAccessChecks;
        // Best first, a few at a time, until there are enough: asking who may read a project left out of the index costs a call to GitLab.
        foreach (var some in found.OrderBy(c => c.Rank).ThenBy(c => mine.Contains(c.GitlabId) ? 0 : 1).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase).Chunk(2 * MemberDirectory.Parallel))
        {
            var unknown = some.Where(c => !mine.Contains(c.GitlabId)).Take(checks).ToList();
            checks -= unknown.Count;
            var theirs = MayReadOf(who, unknown.Select(c => c.GitlabId));
            hits.AddRange(some.Where(c => (mine.Contains(c.GitlabId) || theirs.Contains(c.GitlabId)) && who.InScope?.Invoke(c.GitlabId, null) != false));
            if (hits.Count > most) break;
        }
        var o = new JsonObject
        {
            ["repos"] = new JsonArray([.. hits.Take(most).Select(c => (JsonNode)new JsonObject
            {
                ["project"] = c.Path, ["description"] = c.Description, ["default_branch"] = c.DefaultBranch, ["indexed"] = c.Indexed,
            })]),
        };
        // Said only of what they may read: how many others match is not theirs to learn.
        if (hits.Count > most) o["more"] = true;
        return o;
    }

    /// <summary>Those of these projects the person may read, asked <see cref="MemberDirectory.Parallel"/> at a time; GitLab not answering for one fails the whole, as for the other tools.</summary>
    static HashSet<long> MayReadOf(Identity who, IEnumerable<long> projects)
    {
        try { return [.. projects.AsParallel().WithDegreeOfParallelism(MemberDirectory.Parallel).Where(who.MayRead)]; }
        catch (AggregateException exc) when (exc.Flatten().InnerExceptions.OfType<AclDenied>().FirstOrDefault() is { } denied)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(denied);
            throw;
        }
    }

    public JsonNode RepoRefs(Identity who, string project, string kind, string q, string? rev, long limit)
    {
        var p = Readable(who, project);
        if (p.Foreign) throw new ToolError($"{p.Path} is on {p.HostTitle}: {Brand.CoreIntel} lists the branches, tags and commits of GitLab's projects only.");
        var most = (int)Math.Clamp(limit, 1, MostSuggested);
        var o = new JsonObject { ["project"] = p.Path, ["kind"] = kind, ["default_branch"] = p.DefaultBranch };
        bool more;
        switch (kind)
        {
            case "branch" or "tag":
                (o["refs"], more) = Names(who, p, kind == "tag", q, most);
                break;
            case "commit":
                var at = CheckRev("ref", rev ?? p.DefaultBranch);
                o["ref"] = at;
                (o["refs"], more) = CommitsAt(p, at, q, most);
                break;
            default:
                throw new ToolError($"kind {PyStr.Repr(PyStr.Prefix(kind, 40))} is not branch, tag or commit.");
        }
        if (more) o["more"] = true;
        return o;
    }

    (JsonArray Refs, bool More) Names(Identity who, KnownProject p, bool tags, string q, int most)
    {
        // No branch or tag a tool takes is named so: nothing to ask GitLab, whose search would read a ^ or a * as its own.
        if (q.Length > 0 && !q.All(c => char.IsAsciiLetterOrDigit(c) || "_./+-".Contains(c))) return ([], false);
        var (listed, full) = Hosted(p, $"{(tags ? "tags" : "branches")} of {p.Path}", () => Host.ListRefs(p.GitlabId, tags, q));
        bool Fits(string name) => name.Contains(q, StringComparison.OrdinalIgnoreCase) && CodeAt.ValidRev(name) && who.InScope?.Invoke(p.GitlabId, name) != false;
        var refs = listed.Where(r => Fits(r.Name)).OrderByDescending(r => When(r.At)).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
        var shown = refs.Take(most).ToList();
        // The default branch is always among those it matches, however long ago it last changed.
        if (!tags && Fits(p.DefaultBranch) && !shown.Any(r => r.Name == p.DefaultBranch))
        {
            var main = refs.Find(r => r.Name == p.DefaultBranch) ?? (full ? new RefSummary(p.DefaultBranch, null, null, null) : null);
            if (main is not null) shown = [.. shown.Take(most - 1), main];
        }
        return (new JsonArray([.. shown.Select(r =>
        {
            var row = new JsonObject { ["name"] = r.Name, ["sha"] = r.Sha, ["title"] = r.Title is null ? null : PyStr.Prefix(r.Title, 200), ["at"] = r.At };
            if (!tags && r.Name == p.DefaultBranch) row["default"] = true;
            return (JsonNode)row;
        })]), full || refs.Count > shown.Count);
    }

    /// <summary>Commits of a ref, newest first: the one whose id begins as typed (on any branch), and those whose message holds the words.</summary>
    (JsonArray Refs, bool More) CommitsAt(KnownProject p, string at, string q, int most)
    {
        var what = $"commits of {at} in {p.Path}";
        var found = new Dictionary<string, CommitSummary>(StringComparer.Ordinal);
        if (q.Length is >= 4 and <= 64 && q.All(char.IsAsciiHexDigit)
            && Hosted(p, $"commit {q} in {p.Path}", () => Host.GetCommit(p.GitlabId, q)) is { } one
            && one.Sha.StartsWith(q, StringComparison.OrdinalIgnoreCase)) // A branch may be named like an id.
            found[one.Sha] = one;
        var recent = Hosted(p, what, () => Host.ListCommits(p.GitlabId, at, null));
        foreach (var c in recent.Where(c => c.Message.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Sha.StartsWith(q, StringComparison.OrdinalIgnoreCase))) found.TryAdd(c.Sha, c);
        // Older ones by their message: GitLab looks through the whole history.
        if (q.Length >= ShortestMessageSearch && found.Count <= most && recent.Count >= GitLabHost.PerPage)
        {
            try { foreach (var c in Host.ListCommits(p.GitlabId, at, q)) found.TryAdd(c.Sha, c); }
            // A GitLab with its search turned off still has the recent ones.
            catch (CodeHostError exc) when (exc.Status is >= 400 and < 500) { Console.Error.WriteLine($"GitLab answered {exc.Status} to a search of the commits of {p.Path}: only its recent ones are suggested"); }
        }
        var rows = found.Values.OrderByDescending(c => When(c.CommittedAt)).ToList();
        return (new JsonArray([.. rows.Take(most).Select(c => (JsonNode)new JsonObject
        {
            ["name"] = PyStr.Prefix(c.Sha, 8), ["sha"] = c.Sha, ["title"] = PyStr.Prefix(c.Title, 200), ["at"] = c.CommittedAt,
        })]), rows.Count > most || (q.Length == 0 && recent.Count >= GitLabHost.PerPage));
    }

    static DateTimeOffset When(string? iso) =>
        DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.MinValue;
}
