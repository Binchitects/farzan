// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Llm.Api.Code.ChangeReports;

public sealed record ChangedFile(string Path, long? Added, long? Deleted);

/// <summary>A commit of a repository's history, as core-intel's commit_log gives it.</summary>
/// <param name="CodeArena">Its message ends with the trailers Code Arena writes on the commits it makes itself.</param>
/// <param name="Session">The Code Arena session those trailers name.</param>
/// <param name="MoreFiles">The files it changed that the log did not name: their lines are in the totals alone.</param>
public sealed record ChangeCommit(string Repo, string Sha, string Author, string Email, DateTimeOffset AuthoredAt, DateTimeOffset CommittedAt, string Subject, bool Merge,
    int FilesChanged, long Added, long Deleted, IReadOnlyList<ChangedFile> Files, int MoreFiles, bool CodeArena, string? Session);

/// <summary>A repository's commits over the period, and how many more there were than are read.</summary>
public sealed record ChangeLog(string Repo, string? Ref, string? Commit, IReadOnlyList<ChangeCommit> Commits, int Total)
{
    /// <summary>What was read of this repository, in words: since its own tag or commit, or the report's period.</summary>
    public string Range { get; init; } = "";
    /// <summary>The commit its own boundary was.</summary>
    public string? FromCommit { get; init; }
    /// <summary>It was read from a boundary of its own, whatever the period says.</summary>
    public bool Bounded { get; init; }
    public int More => Total - Commits.Count;
}

/// <summary>Reads a repository's history out of core-intel's answer, and tells its files apart. Nothing here is asked of a model.</summary>
public static partial class ChangeHistory
{
    /// <summary>
    /// The trailers Code Arena ends the message of a commit with when it makes the commit itself. Both, in the last paragraph:
    /// git parses the trailers, so the words elsewhere in a message do not count. Anyone can write them by hand, all the same.
    /// </summary>
    public const string CoAuthor = "Code Arena <noreply@code-arena.dev>";
    public const string SessionTrailer = "Code-Arena-Session";

    public static ChangeLog Read(string repo, JsonObject log)
    {
        var commits = (log["commits"] as JsonArray ?? []).OfType<JsonObject>().Select(c => Commit(repo, c)).ToList();
        return new(repo, log["ref"]?.ToString(), log["sha"]?.ToString(), commits, (int)Math.Max(Number(log["total"]) ?? 0, commits.Count));
    }

    private static ChangeCommit Commit(string repo, JsonObject c)
    {
        var trailers = (c["trailers"] as JsonArray ?? []).OfType<JsonObject>().Select(t => (Key: t["key"]?.ToString() ?? "", Value: t["value"]?.ToString() ?? "")).ToList();
        var session = trailers.LastOrDefault(t => t.Key.Equals(SessionTrailer, StringComparison.OrdinalIgnoreCase)).Value;
        var made = !string.IsNullOrWhiteSpace(session) && trailers.Any(t => t.Key.Equals("Co-Authored-By", StringComparison.OrdinalIgnoreCase) && t.Value.Equals(CoAuthor, StringComparison.OrdinalIgnoreCase));
        return new(repo, c["sha"]?.ToString() ?? "", c["author"]?.ToString() ?? "", (c["email"]?.ToString() ?? "").Trim().ToLowerInvariant(), When(c["authored_at"]), When(c["committed_at"]),
            c["subject"]?.ToString() ?? "", c["merge"] is JsonValue m && m.TryGetValue<bool>(out var merge) && merge,
            (int)(Number(c["files_changed"]) ?? 0), Number(c["additions"]) ?? 0, Number(c["deletions"]) ?? 0,
            [.. (c["files"] as JsonArray ?? []).OfType<JsonObject>().Select(f => new ChangedFile(f["path"]?.ToString() ?? "", Number(f["additions"]), Number(f["deletions"])))],
            (int)(Number(c["more_files"]) ?? 0), made, made ? session : null);
    }

    private static long? Number(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var x) ? x : null;
    private static DateTimeOffset When(JsonNode? n) => DateTimeOffset.TryParse(n?.ToString(), CultureInfo.InvariantCulture, out var at) ? at : DateTimeOffset.UnixEpoch;

    /// <summary>An automation's commits: no person's work, so nobody is assessed by them.</summary>
    public static bool IsBot(string name, string email) =>
        name.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase) || email.Contains("[bot]@", StringComparison.Ordinal) || Automations().IsMatch(name);

    [GeneratedRegex(@"\A(renovate|dependabot|github-actions|gitlab-bot|semantic-release-bot|greenkeeper)([ -]bot)?\z", RegexOptions.IgnoreCase)]
    private static partial Regex Automations();

    /// <summary>Files no one writes line by line: lock files, vendored, generated and built ones. Their lines are counted apart.</summary>
    public static bool IsGenerated(string path) => GeneratedPath().IsMatch(path);

    [GeneratedRegex(@"(^|/)(node_modules|vendor|third_party|dist|generated|__snapshots__)/|(^|/)(package-lock\.json|pnpm-lock\.yaml|go\.sum|npm-shrinkwrap\.json|packages\.lock\.json)$|\.lock$|\.min\.(js|css)$|\.(map|snap)$|\.g\.cs$|\.Designer\.cs$|ModelSnapshot\.cs$|\.pb\.go$|_pb2\.py$", RegexOptions.IgnoreCase)]
    private static partial Regex GeneratedPath();

    public static bool IsTest(string path) => TestPath().IsMatch(path);

    [GeneratedRegex(@"(^|/)(tests?|specs?|__tests__|e2e|testdata)/|\.(test|spec)\.[a-z]+$|_test\.[a-z]+$|Tests?\.(cs|java|kt|swift)$|(^|/)test_[^/]*\.py$|_spec\.rb$", RegexOptions.IgnoreCase)]
    private static partial Regex TestPath();

    private static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = "C#", [".fs"] = "F#", [".vb"] = "Visual Basic", [".py"] = "Python", [".js"] = "JavaScript", [".mjs"] = "JavaScript", [".cjs"] = "JavaScript", [".jsx"] = "JavaScript",
        [".ts"] = "TypeScript", [".tsx"] = "TypeScript", [".go"] = "Go", [".rs"] = "Rust", [".java"] = "Java", [".kt"] = "Kotlin", [".kts"] = "Kotlin", [".scala"] = "Scala", [".groovy"] = "Groovy",
        [".c"] = "C", [".h"] = "C and C++ headers", [".cpp"] = "C++", [".cc"] = "C++", [".cxx"] = "C++", [".hpp"] = "C++", [".m"] = "Objective-C", [".swift"] = "Swift", [".dart"] = "Dart",
        [".rb"] = "Ruby", [".php"] = "PHP", [".pl"] = "Perl", [".lua"] = "Lua", [".r"] = "R", [".jl"] = "Julia", [".ex"] = "Elixir", [".exs"] = "Elixir", [".erl"] = "Erlang", [".hs"] = "Haskell",
        [".ml"] = "OCaml", [".zig"] = "Zig", [".sh"] = "Shell", [".bash"] = "Shell", [".ps1"] = "PowerShell", [".sql"] = "SQL", [".vue"] = "Vue", [".svelte"] = "Svelte", [".css"] = "CSS",
        [".scss"] = "CSS", [".html"] = "HTML", [".cshtml"] = "Razor", [".razor"] = "Razor", [".tf"] = "Terraform", [".asm"] = "Assembly", [".s"] = "Assembly", [".qml"] = "QML",
    };

    /// <summary>The language a file is written in, by its name; null for a document, data or configuration.</summary>
    public static string? Language(string path) =>
        Languages.GetValueOrDefault(Path.GetExtension(path)) ?? (Path.GetFileName(path).StartsWith("Dockerfile", StringComparison.OrdinalIgnoreCase) ? "Dockerfile" : null);

    private static readonly HashSet<string> Holders = new(StringComparer.OrdinalIgnoreCase) { "src", "source", "lib", "libs", "packages", "apps", "crates", "services", "modules", "projects", "tests", "test" };

    /// <summary>The part of a repository a file is in: its first folder, or the two first where the first only holds the parts (src/Api).</summary>
    public static string Area(string repo, string path)
    {
        var parts = path.Split('/');
        var area = parts.Length == 1 ? "the top folder" : parts.Length > 2 && Holders.Contains(parts[0]) ? $"{parts[0]}/{parts[1]}" : parts[0];
        return $"{OwnName(repo)}: {area}";
    }

    /// <summary>A repository's own name, without its host and group.</summary>
    public static string OwnName(string repo) => repo.TrimEnd('/')[(repo.TrimEnd('/').LastIndexOf('/') + 1)..];
}
