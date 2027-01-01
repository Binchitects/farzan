// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Formats.Tar;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Llm.Api.Chat;
using Llm.Api.Chat.Tools;
using Llm.Core.Code;
using Microsoft.Extensions.Options;

using Branding;
namespace Llm.Api.Code;

/// <summary>Configuration section "CodeReviewAgent": the sandbox of agentic code reviews, and what Code Arena may do in it.</summary>
public sealed class AgentReviewOptions
{
    /// <summary>Code Arena's tools that read, plan and report.</summary>
    public const string ReadOnlyTools = "read_file, list_dir, glob, grep, code_outline, code_search, code_symbol, read_result, plan, checklist_check, report_finding, skill";

    /// <summary>The sandbox's jobs volume, as the app mounts it.</summary>
    public string Dir { get; set; } = "/agent-sandbox";

    /// <summary>Where the app asks itself for a run's sandbox; empty: its own port on this machine.</summary>
    public string AppUrl { get; set; } = "";

    /// <summary>The tools a run may use, by Code Arena's names.</summary>
    public string OnlyTools { get; set; } = ReadOnlyTools;

    /// <summary>The public sites a run may read from through the app; empty: none.</summary>
    public string FetchHosts { get; set; } = "";

    public static string[] List(string said) => said.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// The sandbox agentic code reviews run in: Code Arena's program in a container of its own, with no network
/// (services/sandbox/runner.py, SANDBOX_RUN=code-arena). Not the chat's Python sandbox: that one runs Python alone, for
/// minutes at most, in the places every chat waits for.
/// </summary>
public sealed class AgentSandbox(IOptionsMonitor<AgentReviewOptions> options, TimeProvider clock)
    : JobRunner(() => options.CurrentValue.Dir, "The code review sandbox", "An admin sets it up, with Code Arena's program in it (docs/design/code-review-tasks.md).", clock);

/// <summary>
/// An agentic run's only way out of its sandbox: each HTTP request its program makes comes here, and is made by the app when
/// it is one a run may make. To the app's own model API, with the run's own key whatever the sandbox sent; and, when an admin
/// named sites, a page of one of those. Everything else is refused, and counted.
/// </summary>
public sealed partial class AgentRelay(IHttpClientFactory http, WebFetcher web, IOptionsMonitor<AgentReviewOptions> options, IConfiguration config, ILogger<AgentRelay> logger)
{
    public const string Client = "code-review-agent";
    public const string FetchPath = "/fetch/";
    private const int MaxAnswer = 32 * 1024 * 1024;

    /// <summary>What a run may ask of the app: the models it may use, and answers from one.</summary>
    private static readonly HashSet<string> Asks = new(StringComparer.Ordinal)
    {
        "GET /v1/models", "GET /v1/model/info", "POST /v1/chat/completions", "POST /v1/completions", "POST /v1/messages", "POST /v1/messages/count_tokens", "POST /v1/responses",
    };

    /// <summary>One run's requests: its key, and what came of them.</summary>
    public sealed class Run(string key)
    {
        private int _asked, _refused, _spent;

        public string Key { get; } = key;
        /// <summary>The requests made for it so far, and those that are not a run's to make.</summary>
        public int Asked => Volatile.Read(ref _asked);
        public int Refused => Volatile.Read(ref _refused);
        /// <summary>A request of it was turned away because its budget is used up.</summary>
        public bool OutOfBudget => Volatile.Read(ref _spent) > 0;

        internal void Ask() => Interlocked.Increment(ref _asked);
        internal void Refuse() => Interlocked.Increment(ref _refused);
        internal void Spend() => Interlocked.Increment(ref _spent);
    }

    private Uri App => new(options.CurrentValue.AppUrl is { Length: > 0 } said ? said : $"http://127.0.0.1:{(config["HTTP_PORTS"] ?? "8080").Split(';')[0]}");

    /// <summary>One request of a run's program ("http": method, path, headers, body), answered: status, headers and body.</summary>
    public async Task<JsonObject> AnswerAsync(Run run, string call, JsonObject args, CancellationToken ct)
    {
        string Said(string name) => args[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        var (method, path) = (Said("method").ToUpperInvariant(), Said("path"));
        if (call != "http" || !path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal))
        {
            return Refuse(run, method, path, "This sandbox reaches nothing but its run's model.");
        }
        // The address as it will be asked, dots and escapes resolved: what is checked is what is sent.
        var at = new Uri(App.GetLeftPart(UriPartial.Authority) + path);
        if (at.AbsolutePath.StartsWith(FetchPath, StringComparison.Ordinal))
        {
            return method == "GET" ? await FetchAsync(run, at, ct) : Refuse(run, method, path, "Only GET fetches a page.");
        }
        if (!Asks.Contains($"{method} {at.AbsolutePath}"))
        {
            return Refuse(run, method, path, "This sandbox reaches nothing but its run's model.");
        }
        run.Ask();
        using var request = new HttpRequestMessage(new HttpMethod(method), at);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", run.Key);
        if (method == "POST")
        {
            request.Content = new StringContent(Said("body"), Encoding.UTF8, "application/json");
        }
        foreach (var (name, value) in args["headers"] as JsonObject ?? [])
        {
            if (name == "anthropic-version" || name.StartsWith("x-arena-", StringComparison.Ordinal))
            {
                request.Headers.TryAddWithoutValidation(name, value?.ToString());
            }
        }
        try
        {
            using var answer = await http.CreateClient(Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (await ReadAsync(answer.Content, ct) is not { } body)
            {
                return Answer(502, "The answer is larger than a sandbox takes.");
            }
            if (!answer.IsSuccessStatusCode && body.Contains("\"budget_exceeded\"", StringComparison.Ordinal))
            {
                run.Spend();
            }
            var headers = new JsonObject { ["Content-Type"] = answer.Content.Headers.ContentType?.ToString() ?? "application/json" };
            if (answer.Headers.RetryAfter?.ToString() is { Length: > 0 } after)
            {
                headers["Retry-After"] = after;
            }
            return new JsonObject { ["status"] = (int)answer.StatusCode, ["headers"] = headers, ["body"] = body };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            LogUnreached(logger, ex);
            return Answer(502, "Arena could not be reached from the sandbox.");
        }
    }

    private static async Task<string?> ReadAsync(HttpContent content, CancellationToken ct)
    {
        await using var from = await content.ReadAsStreamAsync(ct);
        using var kept = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await from.ReadAsync(buffer, ct)) > 0)
        {
            if (kept.Length + n > MaxAnswer)
            {
                return null;
            }
            kept.Write(buffer, 0, n);
        }
        return Encoding.UTF8.GetString(kept.GetBuffer(), 0, (int)kept.Length);
    }

    /// <summary>/fetch/HOST/PATH: that https page, when an admin named the site and it is a public one, redirects and all.</summary>
    private async Task<JsonObject> FetchAsync(Run run, Uri at, CancellationToken ct)
    {
        var hosts = options.CurrentValue.FetchHosts;
        var wanted = at.PathAndQuery[FetchPath.Length..];
        if (string.IsNullOrWhiteSpace(hosts) || !Uri.TryCreate("https://" + wanted, UriKind.Absolute, out var page) || !WebGuard.Allowed(page.Host, hosts))
        {
            return Refuse(run, "GET", at.AbsolutePath, "This sandbox has no way to that site.");
        }
        try
        {
            var got = await web.FetchAsync(page, ct, hosts);
            return got.Cut ? Answer(502, "That file is larger than a sandbox may fetch.")
                : new JsonObject { ["status"] = 200, ["headers"] = new JsonObject { ["Content-Type"] = got.ContentType is { Length: > 0 } t ? t : "application/octet-stream" }, ["body64"] = Convert.ToBase64String(got.Body) };
        }
        catch (WebAccessException ex)
        {
            return Answer(ex.Status ?? 502, ex.Message);
        }
    }

    private JsonObject Refuse(Run run, string method, string path, string why)
    {
        run.Refuse();
        LogRefused(logger, method, path.Length > 200 ? path[..200] : path);
        return Answer(403, why);
    }

    private static JsonObject Answer(int status, string why) => new()
    {
        ["status"] = status, ["headers"] = new JsonObject { ["Content-Type"] = "application/json" },
        ["body"] = new JsonObject { ["error"] = new JsonObject { ["message"] = why, ["type"] = "sandbox" } }.ToJsonString(),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "A code review's sandbox asked for {Method} {Path}, which is not a run's to ask: refused")]
    private static partial void LogRefused(ILogger logger, string method, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "The app could not reach itself for a code review's sandbox (CodeReviewAgent:AppUrl)")]
    private static partial void LogUnreached(ILogger logger, Exception ex);
}

/// <summary>A finding as the agent handed it over, its path the repository's own.</summary>
public sealed record AgentFinding(string Path, int Line, string? Cwe, string Severity, string Title, string Evidence, string? Fix);

/// <summary>A step of the agent's checklist.</summary>
public sealed record AgentStep(string Id, string Text, string Status);

/// <summary>What Code Arena wrote as its result (--result-file): its answer, why it ended, and what it handed over.</summary>
public sealed record AgentResult(string Text, string ExitReason, IReadOnlyList<string> NeedsDecision, IReadOnlyList<AgentFinding> Findings, IReadOnlyList<AgentStep> Checklist, JsonArray Transcript)
{
    /// <summary>The result file read, every text of it without the run's key; null when it is not one.</summary>
    public static AgentResult? Read(byte[] file, string key)
    {
        string Clean(string s) => s.Replace(key, "[the run's key]", StringComparison.Ordinal).Replace("\0", "", StringComparison.Ordinal);
        JsonObject? said;
        try
        {
            said = JsonNode.Parse(Clean(Encoding.UTF8.GetString(file))) as JsonObject;
            if (said?["exit_reason"] is not JsonValue why || !why.TryGetValue<string>(out var reason) || reason.Length is 0 or > 64 || said["findings"] is not JsonArray found)
            {
                return null;
            }
            string S(JsonObject o, string name, int most) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? Clean(s) is var c && c.Length > most ? c[..most] : Clean(s) : "";
            List<JsonObject> Rows(string name) => [.. (said[name] as JsonArray ?? []).OfType<JsonObject>()];
            return new AgentResult(S(said, "result", 200_000), reason,
                [.. (said["needs_decision"] as JsonArray ?? []).Select(d => d is JsonValue v && v.TryGetValue<string>(out var s) ? s : d?.ToJsonString() ?? "").Where(s => s.Length > 0).Select(Clean).Take(20)],
                [.. found.OfType<JsonObject>().Take(500).Select(f => new AgentFinding(S(f, "path", 1_000), f["line"] is JsonValue l && l.TryGetValue<int>(out var line) ? line : 0,
                    S(f, "cwe", 40) is { Length: > 0 } cwe ? cwe : null, S(f, "severity", 20), S(f, "title", 300), S(f, "evidence", 4_000), S(f, "fix", 4_000) is { Length: > 0 } fix ? fix : null))],
                [.. Rows("checklist").Take(200).Select((c, i) => new AgentStep(c["id"]?.ToString() is { Length: > 0 and <= 64 } id ? Clean(id) : $"{i + 1}", S(c, "text", 1_000), S(c, "status", 20)))],
                said["transcript"]?.DeepClone() as JsonArray ?? []);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>How an agent's run ended: done, stopped (before its work was, what it found kept) or failed, and why in words for people.</summary>
public sealed record AgentEnd(string Status, string? ExitReason, string? Why)
{
    /// <param name="outOfBudget">The gateway turned a request of it away because its budget is used up.</param>
    public static AgentEnd Of(SandboxResult ran, AgentResult? result, AgentLimits limits, string key, bool outOfBudget)
    {
        AgentEnd Stopped(string why) => new(CodeReviewRun.Stopped, result!.ExitReason, why);
        AgentEnd Failed(string why) => new(CodeReviewRun.Failed, result?.ExitReason, why);
        if (ran.Error is { } could)
        {
            return Failed($"The code review sandbox could not run it: {could}");
        }
        if (ran.Killed is { } killed)
        {
            return result is null ? Failed(killed) : Stopped(killed);
        }
        if (ran.TimedOut)
        {
            var clock = $"The sandbox's clock ended it after {limits.WallSeconds} seconds";
            return result is null ? Failed($"{clock}, and it left no result.") : Stopped($"{clock}.");
        }
        if (outOfBudget && ran.ExitCode != 0)
        {
            return result is null ? Failed("Its budget is used up, and it left no result.") : Stopped("Its budget is used up.");
        }
        if (ran.ExitCode is 0 or 3 or 4 or 5 or 6 && result is null)
        {
            return Failed($"Code Arena ended (exit {ran.ExitCode}), but its result is missing or cannot be read.");
        }
        return ran.ExitCode switch
        {
            0 => new(CodeReviewRun.Done, result!.ExitReason, null),
            3 => Stopped(result!.NeedsDecision.Count == 0 ? "It needs a decision only a person can make." : $"It needs a decision only a person can make: {string.Join(" ", result.NeedsDecision)}"),
            4 => Stopped(result!.ExitReason switch
            {
                "max_turns" => $"It reached its limit of {limits.MaxTurns} turns.",
                "max_seconds" => $"It reached its limit of {limits.MaxSeconds} seconds.",
                "max_cost" => "It reached its limit of cost.",
                "max_tokens" => $"It reached its limit of {limits.MaxTokens.ToString("N0", CultureInfo.InvariantCulture)} tokens.",
                var other => $"It reached a limit ({other}).",
            }),
            5 => Stopped("It ended before its work did: it could do nothing more by itself."),
            6 => Stopped("It ended without saving its session."),
            _ => Failed($"Code Arena ended with an error (exit {ran.ExitCode}): {Last(ran.Stderr, key)}"),
        };
    }

    /// <summary>What it said last on stderr, short, without the run's key.</summary>
    private static string Last(string stderr, string key)
    {
        var said = stderr.Replace(key, "[the run's key]", StringComparison.Ordinal).Replace("\0", "", StringComparison.Ordinal).Trim();
        return said.Length == 0 ? "it said nothing." : said.Length > 600 ? "…" + said[^600..] : said;
    }
}

/// <summary>A copy of repositories' code for a sandbox: each file at its commit as Core Intel gives it to the person, in one archive.</summary>
public sealed partial class AgentWorkspace
{
    /// <summary>The most of the code in all, and the largest file; past them a file is left out, and the run says how many were.</summary>
    public const int MostBytes = 64 * 1024 * 1024;
    public const int MostOfFile = 1024 * 1024;
    private const int AtOnce = 8;

    public required byte[] Archive { get; init; }
    /// <summary>The folder of each repository in it, in their order; empty when it has the one repository at its root.</summary>
    public required IReadOnlyList<(ReviewRepo Repo, string Folder)> Repos { get; init; }
    public int Files { get; init; }
    public int LeftOut { get; init; }

    /// <summary>Whose a path of the workspace is, and its path there; null: none of theirs.</summary>
    public (ReviewRepo Repo, string Path)? Of(string path)
    {
        var at = path.Replace('\\', '/');
        at = at.StartsWith("./", StringComparison.Ordinal) ? at[2..] : at;
        foreach (var (repo, folder) in Repos)
        {
            if (folder.Length == 0)
            {
                return (repo, at);
            }
            if (at.StartsWith(folder + "/", StringComparison.Ordinal))
            {
                return (repo, at[(folder.Length + 1)..]);
            }
        }
        return null;
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotInAName();

    /// <summary>A path of a repository that is safe to write: none that climbs out, or that a file system would read as another.</summary>
    private static bool Plain(string path) => path.Length is > 0 and <= 1_000 && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal) && !path.Any(char.IsControl)
        && path.Split('/').All(part => part is not ("" or "." or "..") && Encoding.UTF8.GetByteCount(part) <= 250);

    public static async Task<AgentWorkspace> MakeAsync(McpSession session, IReadOnlyList<ReviewRepo> repos, CancellationToken ct)
    {
        var folders = new List<(ReviewRepo, string)>();
        foreach (var r in repos)
        {
            var name = repos.Count == 1 ? "" : NotInAName().Replace(CodeReviewRuns.Name(r), "_").Trim('_', '.');
            folders.Add((r, repos.Count > 1 && folders.Any(f => f.Item2.Equals(name, StringComparison.OrdinalIgnoreCase)) ? $"{name}-{folders.Count + 1}" : name));
        }
        using var archive = new MemoryStream();
        var (files, leftOut, bytes) = (0, 0, 0L);
        await using (var tar = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (repo, folder) in folders)
            {
                var project = CodeReviewRuns.ProjectOf(repo);
                var listing = await SecurityReview.CallAsync(session, "files_at", new JsonObject { ["project"] = project, ["ref"] = repo.Commit, ["limit"] = 5000 }, ct);
                leftOut += listing["more"] is JsonValue m && m.TryGetValue<int>(out var more) ? more : 0;
                // Code first, so that what does not fit is what a review needs least.
                var there = (listing["files"] as JsonArray ?? []).OfType<JsonObject>()
                    .Select(f => (Path: f["path"]?.ToString() ?? "", Size: f["size"] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0, Code: f["language"] is not null)).OrderBy(f => f.Code ? 0 : 1).ToList();
                var wanted = new List<string>();
                foreach (var f in there)
                {
                    if (!Plain(f.Path) || f.Size > MostOfFile || bytes + f.Size > MostBytes)
                    {
                        leftOut++;
                        continue;
                    }
                    bytes += f.Size;
                    wanted.Add(f.Path);
                }
                foreach (var some in wanted.Chunk(AtOnce))
                {
                    var read = await Task.WhenAll(some.Select(async path => (Path: path, Text: await FileAsync(session, project, repo.Commit, path, ct))));
                    foreach (var (path, text) in read)
                    {
                        if (text is null)
                        {
                            leftOut++;
                            continue;
                        }
                        await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, folder.Length == 0 ? path : $"{folder}/{path}")
                        {
                            DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)), Mode = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                        }, ct);
                        files++;
                    }
                }
            }
        }
        return files == 0 ? throw new ReviewException("There is no code in it to review.") : new AgentWorkspace { Archive = archive.ToArray(), Repos = folders, Files = files, LeftOut = leftOut };
    }

    /// <summary>A whole file's text, as many reads as it takes; null for one that is no text (or has a line longer than a read gives).</summary>
    private static async Task<string?> FileAsync(McpSession session, string project, string? commit, string path, CancellationToken ct)
    {
        var text = new StringBuilder();
        var from = 1;
        while (true)
        {
            JsonObject part;
            try
            {
                part = await SecurityReview.CallAsync(session, "file_at", new JsonObject { ["project"] = project, ["ref"] = commit, ["path"] = path, ["start_line"] = from }, ct);
            }
            catch (ReviewException) when (from == 1)
            {
                return null;
            }
            if (part["content"] is not JsonValue v || !v.TryGetValue<string>(out var content))
            {
                return null;
            }
            if (part["truncated"] is not JsonValue cut || !cut.TryGetValue<bool>(out var more) || !more)
            {
                return text.Append(content).ToString();
            }
            // Cut inside a line: that line is read again, whole, in the next part.
            var whole = content.LastIndexOf('\n') + 1;
            if (whole == 0)
            {
                return null;
            }
            text.Append(content, 0, whole);
            from += content.AsSpan(0, whole).Count('\n');
        }
    }
}
