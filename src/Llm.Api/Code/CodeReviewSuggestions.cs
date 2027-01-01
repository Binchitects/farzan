// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Endpoints;
using Llm.Api.Oidc;
using Llm.Core.Code;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;

using Branding;
namespace Llm.Api.Code;

/// <summary>
/// What the repositories page of a code review task suggests as a person types: the repositories they may read (core-intel's
/// repo_search), and the branches, tags and commits of one (repo_refs). Both are asked of core-intel as the person, and the
/// app's own repository rules (Admin → Access) hold here too. What a task may name is still checked when it is saved and run.
/// </summary>
public static partial class CodeReviewTasks
{
    /// <summary>The most suggestions one answer has, and how many when none is said.</summary>
    public const int MostSuggestions = 50;
    private const int Suggestions = 20;
    private const int LongestSearch = 200;
    /// <summary>A suggestion later than this is of no use to who is typing.</summary>
    private static readonly TimeSpan SuggestionTime = TimeSpan.FromSeconds(20);

    private static void MapSuggestions(RouteGroupBuilder g)
    {
        g.MapGet("/repo-search", RepoSearchAsync).RequirePermission(Core.Access.Permissions.ReviewRun);
        g.MapGet("/repo-refs", RepoRefsAsync).RequirePermission(Core.Access.Permissions.ReviewRun);
    }

    /// <summary>What was typed, trimmed, or why it is not asked: an address may carry a token, and belongs in no log.</summary>
    private static (string Q, IResult? Problem) Typed(string? q)
    {
        var text = (q ?? "").Trim();
        return text.Length > LongestSearch ? ("", AuthEndpoints.Problem(400, "q", $"Search in {LongestSearch} characters at most."))
            : text.Contains("://", StringComparison.Ordinal) || text.Any(char.IsControl) ? ("", AuthEndpoints.Problem(400, "q", "Search for words, not an address."))
            : (text, null);
    }

    private static int Most(int? limit) => Math.Clamp(limit ?? Suggestions, 1, MostSuggestions);

    private static async Task<(JsonObject? Answer, IResult? Problem)> SuggestAsync(CoreIntelMcp coreIntel, AppUser me, string tool, JsonObject args, CancellationToken ct)
    {
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
        soon.CancelAfter(SuggestionTime);
        try
        {
            var (answer, problem) = await CodeEndpoints.CoreIntelAsync(coreIntel, me, tool, args, soon.Token);
            return (answer as JsonObject, problem);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, AuthEndpoints.Problem(503, "core-intel", $"{Brand.CoreIntel} did not answer in time: type the name."));
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool Yes(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static async Task<IResult> RepoSearchAsync(string? q, int? limit, ClaimsPrincipal p, UserManager<AppUser> users, CoreIntelMcp coreIntel, AccessService access, CancellationToken ct)
    {
        var (typed, wrong) = Typed(q);
        if (wrong is not null)
        {
            return wrong;
        }
        var me = await Me(p, users);
        var (answer, problem) = await SuggestAsync(coreIntel, me, "repo_search", new JsonObject { ["q"] = typed, ["limit"] = Most(limit) }, ct);
        if (problem is not null)
        {
            return problem;
        }
        var rules = await access.MembershipAsync(me, ct);
        return Results.Ok(new
        {
            repos = (answer?["repos"] as JsonArray ?? []).OfType<JsonObject>().Where(r => Text(r["project"]) is { } path && PathShape().IsMatch(path) && KeyCheck.MayReadRepo(rules, path)).Take(Most(limit))
                .Select(r => new { path = Text(r["project"]), description = Text(r["description"]), defaultBranch = Text(r["default_branch"]), indexed = Yes(r["indexed"]) }),
            more = Yes(answer?["more"]),
        });
    }

    /// <param name="ref">Of commits: the branch, tag or commit whose history is searched (the default branch when none).</param>
    private static async Task<IResult> RepoRefsAsync(string? project, string? kind, string? q, string? @ref, int? limit, ClaimsPrincipal p, UserManager<AppUser> users, CoreIntelMcp coreIntel, AccessService access,
        CancellationToken ct)
    {
        var path = (project ?? "").Trim().Trim('/');
        if (path.Length > 480 || !PathShape().IsMatch(path))
        {
            return AuthEndpoints.Problem(400, "project", $"{Shown(path)} is not a repository's path, as group/project.");
        }
        if (kind is not (ReviewRepo.Branch or ReviewRepo.Tag or ReviewRepo.CommitId))
        {
            return AuthEndpoints.Problem(400, "kind", "The kind is branch, tag or commit.");
        }
        var at = kind == ReviewRepo.CommitId && !string.IsNullOrWhiteSpace(@ref) ? @ref.Trim() : null;
        if (at is not null && RefProblem(null, at) is { } noRef)
        {
            return AuthEndpoints.Problem(400, "ref", noRef);
        }
        var (typed, wrong) = Typed(q);
        if (wrong is not null)
        {
            return wrong;
        }
        var me = await Me(p, users);
        if (!KeyCheck.MayReadRepo(await access.MembershipAsync(me, ct), path))
        {
            return AuthEndpoints.Problem(404, "project", "No repository by that path that you may read.");
        }
        var args = new JsonObject { ["project"] = path, ["kind"] = kind, ["q"] = typed, ["limit"] = Most(limit) };
        if (at is not null)
        {
            args["ref"] = at;
        }
        var (answer, problem) = await SuggestAsync(coreIntel, me, "repo_refs", args, ct);
        return problem ?? Results.Ok(new
        {
            // What the task would refuse is not suggested.
            refs = (answer?["refs"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(r => Text(r["name"]) is { } name && RefProblem(kind, kind == ReviewRepo.CommitId ? Text(r["sha"]) ?? "" : name) is null).Take(Most(limit))
                .Select(r => new { name = Text(r["name"]), sha = Text(r["sha"]), title = Text(r["title"]), at = Text(r["at"]), isDefault = Yes(r["default"]) }),
            more = Yes(answer?["more"]),
        });
    }
}
