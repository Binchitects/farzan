// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoreIntel.Store;
using CoreIntel.Util;

namespace CoreIntel.Access;

/// <summary>
/// The platform app's scopes (Admin → Core Intel → Scopes): what a scope holds for a person, asked at the app beside the key
/// check (/api/authz/scope, with the chat client's credential) and kept a minute per person and scope. A scope only narrows:
/// the identity keeps only the repository rows of the scope's repositories at its refs, and the GitLab projects of them. A
/// scope that is not there and one the person may not use give the same refusal, so its name tells nothing.
/// </summary>
public sealed class ScopeRules
{
    public const double GoodSeconds = 60;
    const int MaxCached = 2000;
    public const string NoSuchScope = "No such scope.";
    public const string CannotCheck = "Cannot check the scope right now, so nothing is answered from it. Retry shortly.";
    /// <summary>The header a session names its scope by (its key or id).</summary>
    public const string Header = "Core-Intel-Scope";

    /// <summary>A scope as the app resolves it: its repositories (path, ref globs, folders) and packs.</summary>
    public sealed record Resolved(string Id, string Key, string Name, IReadOnlyList<(string Path, IReadOnlyList<string> Refs)> Repos, IReadOnlyList<string> Packs);

    public string Url { get; }
    readonly string _credential;
    readonly HttpClient _http;
    readonly Func<double> _now;
    readonly Func<IReadOnlyList<(long Id, string Path, long GitlabId, string Branch)>> _rows;
    readonly Lock _gate = new();
    readonly Dictionary<string, (double Until, Resolved? Scope)> _cache = new(StringComparer.Ordinal);

    /// <param name="rows">Every repository row: its id, path (group/project), GitLab project and branch, as the index has it now.</param>
    public ScopeRules(string url, string credential, Func<IReadOnlyList<(long Id, string Path, long GitlabId, string Branch)>> rows, HttpClient? http = null, Func<double>? now = null)
    {
        Url = url;
        _credential = credential;
        _rows = rows;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
    }

    /// <summary>Beside the key check (CORE_INTEL_KEY_CHECK_URL); null for a standalone Core Intel, which has no scopes.</summary>
    public static ScopeRules? FromEnvironment(string credentialEnv, string dbPath)
    {
        var keyUrl = (Environment.GetEnvironmentVariable(ArenaKeys.UrlEnv) ?? "").Trim();
        if (keyUrl.Length == 0 || !Uri.TryCreate(keyUrl, UriKind.Absolute, out var key)) return null;
        var credential = (Environment.GetEnvironmentVariable(credentialEnv) ?? "").Trim();
        return new ScopeRules(new Uri(key, "/api/authz/scope").ToString(), credential, () =>
        {
            using var conn = Db.Connect(dbPath);
            return Sql.Query(conn, "SELECT id, path_with_namespace, gitlab_id, branch FROM repos")
                .Select(r => (r.Long("id"), r.Str("path_with_namespace"), r.Long("gitlab_id"), r.Str("branch"))).ToList();
        });
    }

    /// <summary>A branch or tag against a name or glob (* any run, ? one character).</summary>
    public static bool Glob(string pattern, string name) =>
        pattern == name || (pattern.IndexOfAny(['*', '?']) >= 0 && Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$"));

    /// <summary>
    /// The identity inside the scope: only its repositories' rows at its refs, and of the GitLab projects only its repositories'.
    /// Throws <see cref="AclDenied"/> with <see cref="NoSuchScope"/> for a scope not there or not the person's.
    /// </summary>
    public Identity Narrow(string email, string scope, Identity identity)
    {
        var resolved = Find(email, scope) ?? throw new AclDenied(NoSuchScope);
        var rows = _rows();
        var byPath = resolved.Repos.GroupBy(r => r.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.SelectMany(r => r.Refs).ToList(), StringComparer.Ordinal);
        bool RefIn(List<string> refs, string? @ref) => refs.Count == 0 || @ref is null || refs.Any(g => Glob(g, @ref));
        var inRows = rows.Where(r => byPath.TryGetValue(r.Path, out var refs) && RefIn(refs, r.Branch)).Select(r => r.Id).ToHashSet();
        var projects = rows.Where(r => byPath.ContainsKey(r.Path)).GroupBy(r => r.GitlabId).ToDictionary(g => g.Key, g => byPath[g.First().Path]);
        var gitlab = identity.MayRead;
        return identity with
        {
            AllowedRepoIds = [.. identity.AllowedRepoIds.Where(inRows.Contains)],
            MayRead = project => projects.ContainsKey(project) && gitlab(project),
            Scope = resolved.Key,
            ScopePacks = resolved.Packs,
            InScope = (project, @ref) => projects.TryGetValue(project, out var refs) && RefIn(refs, @ref),
        };
    }

    /// <summary>The scope for the person, or null when it is not there or not theirs; kept a minute.</summary>
    public Resolved? Find(string email, string scope)
    {
        var key = email.Trim().ToLowerInvariant() + "\n" + scope.Trim();
        lock (_gate)
            if (_cache.TryGetValue(key, out var hit) && hit.Until > _now()) return hit.Scope;
        var body = Ask(Url, new JsonObject { ["email"] = email.Trim(), ["scope"] = scope.Trim() });
        Resolved? resolved = null;
        if (body?["found"]?.GetValue<bool>() == true)
        {
            var repos = (body["repos"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(r => (r["path"]?.GetValue<string>() ?? "", (IReadOnlyList<string>)[.. (r["refs"] as JsonArray ?? []).Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0)]))
                .Where(r => r.Item1.Length > 0).ToList();
            resolved = new Resolved(body["id"]?.ToString() ?? "", body["key"]?.GetValue<string>() ?? scope, body["name"]?.GetValue<string>() ?? scope,
                repos, [.. (body["packs"] as JsonArray ?? []).Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0)]);
        }
        lock (_gate)
        {
            if (_cache.Count >= MaxCached) _cache.Clear();
            _cache[key] = (_now() + GoodSeconds, resolved);
        }
        return resolved;
    }

    /// <summary>The scopes the person may use: key, name, description.</summary>
    public JsonArray Mine(string email)
    {
        var body = Ask(Url.Replace("/api/authz/scope", "/api/authz/scopes", StringComparison.Ordinal), new JsonObject { ["email"] = email.Trim() });
        return new JsonArray([.. (body?["scopes"] as JsonArray ?? []).OfType<JsonObject>().Select(s => (JsonNode)new JsonObject
        {
            ["key"] = s["key"]?.DeepClone(), ["name"] = s["name"]?.DeepClone(), ["description"] = s["description"]?.DeepClone(),
        })]);
    }

    JsonObject? Ask(string url, JsonObject payload)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json") };
        if (_credential.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _credential);
        try
        {
            using var response = _http.Send(request);
            var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                Console.Error.WriteLine($"the scope check at {url} answered {(int)response.StatusCode}");
                throw new AclDenied(CannotCheck);
            }
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (Exception exc) when (exc is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            Console.Error.WriteLine($"the scope check at {url} failed: {exc.Message}");
            throw new AclDenied(CannotCheck, exc);
        }
    }
}
