// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.ArenaMcp;
using Llm.Api.Chat;
using Llm.Api.Endpoints;
using Llm.Api.Gateway;
using Llm.Api.Identity;
using Llm.Api.Projects;
using Llm.Core.Access;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Company;

/// <summary>A person's own switches; what is not said stays as it is.</summary>
public sealed record CompanyMemorySwitches(bool? Read = null, bool? Share = null, bool? AgentShare = null);

public sealed record CompanyMemoryEdit(string? Text = null, List<string>? Tags = null);

/// <param name="Version">The one that was read.</param>
public sealed record CompanyMemoryDecision(int Version, string? Reason = null);

public sealed record CompanyPolicyRequest(string? Mode, List<string>? Scopes = null, List<Guid>? Groups = null, List<Guid>? Projects = null, List<string>? Repositories = null, List<string>? Tags = null,
    List<string>? AgentsOff = null, int? MaxChars = null, int? KeepDays = null, int? UndecidedDays = null);

/// <summary>
/// The company's memory (<see cref="CompanyMemories"/>) from Code Arena with the person's key (/api/code-arena/company-memory),
/// from the web (/api/account/company-memory), and the admins' queue and policy (/api/admin/company-memory). Code Arena reads a
/// 404, 405 or 501 as "this Arena does not have it", so nothing but a DELETE of an id that is not there answers one.
/// </summary>
public static class CompanyMemoryEndpoints
{
    public static void MapCompanyMemory(this IEndpointRouteBuilder app)
    {
        var arena = app.MapGroup("/api/code-arena/company-memory").AllowAnonymous("Code Arena: the person's API key is checked on each call.");
        arena.MapGet("/policy", ArenaPolicyAsync);
        arena.MapGet("", ArenaListAsync);
        arena.MapPost("", ArenaShareAsync);
        arena.MapDelete("/{id}", async (string id, HttpContext http, McpPeople people, CompanyMemories memories) =>
            await CodeArenaSync.CallerAsync(http, people) is var (me, refusal) && me is null ? refusal! : Gone(await memories.DeleteOwnAsync(me, id, http.RequestAborted)));

        // Their own stays theirs to see, take back and delete, whatever they may do with the company's.
        var mine = app.MapGroup("/api/account/company-memory").PersonOnly();
        mine.MapGet("", ViewAsync);
        mine.MapGet("/items", SearchAsync);
        mine.MapPut("/switches", SwitchAsync);
        mine.MapPost("", async (CompanyShare body, ClaimsPrincipal p, UserManager<AppUser> users, CompanyMemories memories, CancellationToken ct) =>
            Said(await memories.ShareAsync(await Me(p, users), body with { Agent = null }, CompanyMemory.FromWeb, ct)));
        mine.MapPut("/{id}", async (string id, CompanyMemoryEdit body, ClaimsPrincipal p, UserManager<AppUser> users, CompanyMemories memories, CancellationToken ct) =>
            await memories.EditAsync(await Me(p, users), id, body.Text, body.Tags, ct) is { } said ? Said(said, 200) : Missing());
        mine.MapPost("/{id}/withdraw", async (string id, ClaimsPrincipal p, UserManager<AppUser> users, CompanyMemories memories, CancellationToken ct) =>
            Gone(await memories.WithdrawAsync(await Me(p, users), id, ct)));
        mine.MapDelete("/{id}", async (string id, ClaimsPrincipal p, UserManager<AppUser> users, CompanyMemories memories, CancellationToken ct) =>
            Gone(await memories.DeleteOwnAsync(await Me(p, users), id, ct)));

        var admin = app.MapGroup("/api/admin/company-memory").RequirePermissions(Permissions.CompanyMemoryReview, Permissions.CompanyMemoryManage, new Dictionary<string, string>
        {
            ["POST /api/admin/company-memory/{id}/approve"] = Permissions.CompanyMemoryReview,
            ["POST /api/admin/company-memory/{id}/reject"] = Permissions.CompanyMemoryReview,
        });
        admin.MapGet("", QueueAsync);
        admin.MapPost("/{id}/approve", (string id, CompanyMemoryDecision body, ClaimsPrincipal p, UserManager<AppUser> users, CompanyMemories memories, CancellationToken ct) => DecideAsync(id, true, body, p, users, memories, ct));
        admin.MapPost("/{id}/reject", (string id, CompanyMemoryDecision body, ClaimsPrincipal p, UserManager<AppUser> users, CompanyMemories memories, CancellationToken ct) => DecideAsync(id, false, body, p, users, memories, ct));
        admin.MapDelete("/{id}", async (string id, ClaimsPrincipal p, UserManager<AppUser> users, CompanyMemories memories, CancellationToken ct) =>
            Gone(await memories.RemoveAsync(await Me(p, users), id, ct)));
        admin.MapGet("/policy", async (CompanyMemories memories, AppDbContext db, CancellationToken ct) => Results.Ok(await PolicyViewAsync(await memories.PolicyAsync(ct), db, ct)));
        admin.MapPut("/policy", SetPolicyAsync);
    }

    // ── Code Arena ───────────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<IResult> ArenaPolicyAsync(HttpContext http, McpPeople people, CompanyMemories memories, AccessService access)
    {
        var (me, refusal) = await CodeArenaSync.CallerAsync(http, people);
        return me is null ? refusal! : Results.Ok(await PolicyForAsync(me, memories, access, http.RequestAborted));
    }

    /// <summary>The policy as one person meets it: off when they may neither read nor share.</summary>
    private static async Task<object> PolicyForAsync(AppUser me, CompanyMemories memories, AccessService access, CancellationToken ct)
    {
        var policy = await memories.PolicyAsync(ct);
        var (share, agentShare) = await memories.MayShareAsync(me, policy, ct);
        var reads = !me.CompanyMemoryOff && await access.MayAsync(me, Permissions.CompanyMemoryRead, ct);
        // The words Code Arena compares a memory's own scope with: it has no teams.
        string[] scopes = [CompanyMemory.Person, CompanyMemory.Project];
        var limited = policy.Mode == CompanyMemoryPolicy.Limited;
        return new
        {
            mode = reads || share ? policy.Mode : CompanyMemoryPolicy.Off, scopes = policy.Mode == CompanyMemoryPolicy.Off ? [] : limited ? scopes.Intersect(policy.Scopes) : scopes,
            tags = limited ? policy.Tags : [], you = new { share, agentShare }, maxChars = policy.MaxChars,
        };
    }

    private static async Task<IResult> ArenaListAsync(string? project, string? since, string? cursor, string? mine, HttpContext http, McpPeople people, CompanyMemories memories, CancellationToken ct)
    {
        var (me, refusal) = await CodeArenaSync.CallerAsync(http, people);
        if (me is null)
        {
            return refusal!;
        }
        if (mine is "1" or "true")
        {
            return Results.Ok(new { items = (await memories.MineAsync(me, ct)).Select(MineView), next = (string?)null });
        }
        DateTimeOffset? from = null;
        if (since is { Length: > 0 })
        {
            if (!DateTimeOffset.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at))
            {
                return AuthEndpoints.Problem(400, "since", "since is a time, like 2027-01-01T10:00:00Z.");
            }
            from = at;
        }
        (DateTimeOffset, string)? left = null;
        if (cursor is { Length: > 0 } && (left = CompanyMemories.Cursor(cursor)) is null)
        {
            return AuthEndpoints.Problem(400, "cursor", "The next page's mark is not one this gave.");
        }
        var (items, next) = await memories.PageAsync(me, project, from, left, http.Request.Headers[KeySource.AgentHeader], CompanyMemories.Page, ct);
        return Results.Ok(new { items = items.Select(i => View(i, me)), next });
    }

    private static async Task<IResult> ArenaShareAsync(CompanyShare body, HttpContext http, McpPeople people, CompanyMemories memories)
    {
        var (me, refusal) = await CodeArenaSync.CallerAsync(http, people);
        return me is null ? refusal! : Said(await memories.ShareAsync(me, body, CompanyMemory.FromCodeArena, http.RequestAborted));
    }

    // ── A person's own ───────────────────────────────────────────────────────────────────────────────────────────────

    private static async Task<IResult> ViewAsync(ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CompanyMemories memories, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        var policy = await memories.PolicyAsync(ct);
        var member = await access.MembershipAsync(me, ct);
        var groups = member.Groups.ToList();
        var limited = policy.Mode == CompanyMemoryPolicy.Limited;
        var own = await memories.MineAsync(me, ct);
        return Results.Ok(new
        {
            policy.Mode, policy.MaxChars, tags = limited ? policy.Tags : [],
            scopes = policy.Mode == CompanyMemoryPolicy.Off ? [] : CompanyMemory.Scopes.Where(s => !limited || policy.Scopes.Contains(s)),
            mayRead = member.Has(Permissions.CompanyMemoryRead), mayShare = member.Has(Permissions.CompanyMemoryShare), restricted = me.ProcessingRestrictedAt is not null,
            read = !me.CompanyMemoryOff, share = me.CompanyMemoryShare, agentShare = me.CompanyMemoryAgents,
            groups = await db.Groups.AsNoTracking().Where(g => groups.Contains(g.Id) && (!limited || policy.Groups.Length == 0 || policy.Groups.Contains(g.Id))).OrderBy(g => g.Name).Select(g => new { g.Id, g.Name }).ToListAsync(ct),
            projects = await ProjectAccess.Visible(db, me.Id, member).AsNoTracking().Where(x => !limited || policy.Projects.Length + policy.Repositories.Length == 0 || policy.Projects.Contains(x.Id))
                .OrderBy(x => x.Name).Take(500).Select(x => new { x.Id, x.Name }).ToListAsync(ct),
            mine = own.Select(MineView),
        });
    }

    private static async Task<IResult> SearchAsync(string? q, ClaimsPrincipal p, UserManager<AppUser> users, CompanyMemories memories, CancellationToken ct)
    {
        var me = await Me(p, users);
        return Results.Ok(new { items = (await memories.SearchAsync(me, q, null, null, 50, ct)).Select(i => View(i, me)) });
    }

    private static async Task<IResult> SwitchAsync(CompanyMemorySwitches body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        (me.CompanyMemoryOff, me.CompanyMemoryShare, me.CompanyMemoryAgents) = (!(body.Read ?? !me.CompanyMemoryOff), body.Share ?? me.CompanyMemoryShare, body.AgentShare ?? me.CompanyMemoryAgents);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("company-memory.switches", me.UserName, detail: $"read {On(!me.CompanyMemoryOff)}, share {On(me.CompanyMemoryShare)}, agents {On(me.CompanyMemoryAgents)}", actor: me);
        return Results.Ok(new { read = !me.CompanyMemoryOff, share = me.CompanyMemoryShare, agentShare = me.CompanyMemoryAgents });
        static string On(bool on) => on ? "on" : "off";
    }

    // ── The admins ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>One state's, the longest waiting first (the decided: the newest first); never what its author took back.</summary>
    private static async Task<IResult> QueueAsync(string? state, int? skip, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CompanyMemories memories, CancellationToken ct)
    {
        state = string.IsNullOrEmpty(state) ? CompanyMemory.Proposed : state;
        if (state is not (CompanyMemory.Proposed or CompanyMemory.Approved or CompanyMemory.Rejected))
        {
            return AuthEndpoints.Problem(400, "state", "A state is proposed, approved or rejected.");
        }
        var all = (await memories.ReviewableAsync(await Me(p, users), Permissions.CompanyMemoryReview, ct)).AsNoTracking();
        var counts = await all.GroupBy(m => m.State).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        var some = all.Where(m => m.State == state);
        const int page = 50;
        var items = await (state == CompanyMemory.Proposed ? some.OrderBy(m => m.ProposedAt).ThenBy(m => m.Id) : some.OrderByDescending(m => m.DecidedAt).ThenBy(m => m.Id)).Skip(Math.Max(0, skip ?? 0)).Take(page).ToListAsync(ct);
        var policy = await memories.PolicyAsync(ct);
        var ids = items.Select(m => m.Id).ToList();
        var served = await CompanyMemories.Within(db.CompanyMemories.AsNoTracking().Where(m => ids.Contains(m.Id)), policy).Select(m => m.Id).ToListAsync(ct);
        var (groups, projects) = (items.Select(m => m.GroupId).OfType<Guid>().ToList(), items.Select(m => m.ProjectId).OfType<Guid>().ToList());
        var groupNames = await db.Groups.AsNoTracking().Where(g => groups.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        var projectNames = await db.Projects.AsNoTracking().Where(x => projects.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return Results.Ok(new
        {
            counts = new { proposed = counts.GetValueOrDefault(CompanyMemory.Proposed), approved = counts.GetValueOrDefault(CompanyMemory.Approved), rejected = counts.GetValueOrDefault(CompanyMemory.Rejected) },
            policy.Mode,
            items = (await memories.NamedAsync(items, ct)).Select(i => new
            {
                i.Item.Id, i.Item.Text, i.Item.Tags, i.Item.Scope, i.Item.State, i.Item.Version, i.Author, i.Item.Agent, i.Item.From, i.Item.ProposedAt, i.Item.DecidedAt, decidedBy = i.ApprovedBy, i.Item.Reason,
                of = i.Item.GroupId is { } g ? groupNames.GetValueOrDefault(g, "") : i.Item.ProjectId is { } x ? projectNames.GetValueOrDefault(x, "") : i.Item.Repository,
                // Approved or not, the limits of today keep it from being read.
                outside = !served.Contains(i.Item.Id),
            }),
        });
    }

    private static async Task<IResult> DecideAsync(string id, bool approve, CompanyMemoryDecision body, ClaimsPrincipal p, UserManager<AppUser> users, CompanyMemories memories, CancellationToken ct) =>
        await memories.DecideAsync(await Me(p, users), id, body.Version, approve, body.Reason, ct) switch
        {
            null => Missing(),
            (null, CompanyMemories.Secret, var why) => Blocked(CompanyMemories.Secret, why!),
            (null, var code, var why) => AuthEndpoints.Problem(409, code!, why!),
            ({ } item, _, _) => Results.Ok(new { item.Id, item.State }),
        };

    private static async Task<object> PolicyViewAsync(CompanyMemoryPolicy policy, AppDbContext db, CancellationToken ct) => new
    {
        policy.Mode, policy.Scopes, policy.Groups, policy.Projects, policy.Repositories, policy.Tags, policy.AgentsOff, policy.MaxChars, policy.KeepDays, policy.UndecidedDays,
        mostChars = CompanyMemoryPolicy.MostChars,
        allGroups = await db.Groups.AsNoTracking().OrderBy(g => g.Name).Select(g => new { g.Id, g.Name }).ToListAsync(ct),
        allProjects = await db.Projects.AsNoTracking().OrderBy(x => x.Name).Take(1000).Select(x => new { x.Id, x.Name }).ToListAsync(ct),
    };

    /// <summary>The whole policy, as the page sends it. Turned off or limited, it holds from the next read.</summary>
    private static async Task<IResult> SetPolicyAsync(CompanyPolicyRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CompanyMemories memories, AccessService access, Audit audit, TimeProvider clock, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await access.ReachAsync(me, Permissions.CompanyMemoryManage, ct) is not null)
        {
            return AuthEndpoints.Problem(403, "scope", "The company's policy is for those who manage it for everyone.");
        }
        if (!CompanyMemoryPolicy.Modes.Contains(body.Mode))
        {
            return AuthEndpoints.Problem(400, "mode", $"The mode is {string.Join(", ", CompanyMemoryPolicy.Modes)}.");
        }
        if ((body.Scopes ?? []).Except(CompanyMemory.Scopes).Any())
        {
            return AuthEndpoints.Problem(400, "scopes", $"A scope is {string.Join(", ", CompanyMemory.Scopes)}.");
        }
        var tags = CompanyMemories.Tags(body.Tags);
        var agents = (body.AgentsOff ?? []).Select(a => ModelSource.Clean(a, ModelSource.MostName)).Where(a => a.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (tags.Length > 200 || tags.Any(t => t.Length > CompanyMemory.MostTag) || agents.Length > 200 || body.Groups?.Count > 500 || body.Projects?.Count > 500 || body.Repositories?.Count > 500)
        {
            return AuthEndpoints.Problem(400, "lists", $"At most 200 tags of {CompanyMemory.MostTag} characters, 200 agents, and 500 groups, projects or repositories.");
        }
        var repositories = (body.Repositories ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => (Said: r, Key: memories.Repository(r))).ToList();
        if (repositories.FirstOrDefault(r => r.Key is null) is { Said: { } wrong })
        {
            return AuthEndpoints.Problem(400, "repositories", $"{ModelSource.Clean(wrong, 200)} is not a repository of the company's code host: write it as host/group/name.");
        }
        if (body.MaxChars is < 50 or > CompanyMemoryPolicy.MostChars || body.KeepDays is < 0 or > 3650 || body.UndecidedDays is < 0 or > 3650)
        {
            return AuthEndpoints.Problem(400, "numbers", $"The longest item is 50 to {CompanyMemoryPolicy.MostChars} characters; the days are 0 to 3650.");
        }
        var policy = await db.CompanyMemoryPolicies.SingleOrDefaultAsync(x => x.Id == CompanyMemoryPolicy.TheOne, ct);
        if (policy is null)
        {
            db.CompanyMemoryPolicies.Add(policy = new CompanyMemoryPolicy());
        }
        var was = policy.Mode;
        (policy.Mode, policy.Scopes, policy.Groups, policy.Projects, policy.Repositories, policy.Tags, policy.AgentsOff) =
            (body.Mode!, [.. (body.Scopes ?? []).Distinct()], [.. (body.Groups ?? []).Distinct()], [.. (body.Projects ?? []).Distinct()], [.. repositories.Select(r => r.Key!).Distinct()], tags, agents);
        (policy.MaxChars, policy.KeepDays, policy.UndecidedDays, policy.UpdatedAt) = (body.MaxChars ?? policy.MaxChars, body.KeepDays ?? policy.KeepDays, body.UndecidedDays ?? policy.UndecidedDays, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("company-memory.policy", detail: $"{was} to {policy.Mode}; scopes {List(policy.Scopes)}; {policy.Groups.Length} groups, {policy.Projects.Length} projects, {policy.Repositories.Length} repositories; "
            + $"tags {List(policy.Tags)}; agents off {List(policy.AgentsOff)}; at most {policy.MaxChars} characters; kept {policy.KeepDays} days, undecided {policy.UndecidedDays}", actor: me);
        return Results.Ok(await PolicyViewAsync(policy, db, ct));
        static string List(string[] words) => words.Length == 0 ? "none named" : string.Join(", ", words.Take(20)) + (words.Length > 20 ? "…" : "");
    }

    // ── Answers ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>An approved item as its readers see it. Its source's id is its author's alone: it names one of their private memories.</summary>
    private static object View(CompanyRead i, AppUser reader) => new
    {
        i.Item.Id, i.Item.Text, i.Item.Tags, i.Item.Scope, project = i.Item.ProjectId?.ToString() ?? i.Item.Repository, i.Author, i.ApprovedBy, approvedAt = i.Item.DecidedAt,
        sourceId = i.Item.AuthorId == reader.Id ? i.Item.SourceId : "", sources = i.Item.Agent.Length > 0 ? new[] { i.Item.From, $"agent {i.Item.Agent}" } : [i.Item.From],
    };

    private static object MineView(CompanyMemory m) => new
    {
        m.Id, m.Text, m.Tags, m.Scope, project = m.ProjectId?.ToString() ?? m.Repository, team = m.GroupId?.ToString() ?? "", m.State, m.Reason, m.SourceId, m.From, m.Agent, m.ProposedAt, m.DecidedAt,
    };

    private static IResult Said(CompanyShared said, int made = 201) => said.Item is { } item ? Results.Json(new { item.Id, item.State }, statusCode: made) : Blocked(said.Blocked!, said.Why!);

    private static IResult Blocked(string blocked, string why) => Results.Json(new { status = blocked, error = why, blocked, why }, statusCode: 422);

    private static IResult Missing() => AuthEndpoints.Problem(404, "item", "There is no such memory.");

    private static IResult Gone(bool was) => was ? Results.NoContent() : Missing();

    private static async Task<AppUser> Me(ClaimsPrincipal p, UserManager<AppUser> users) => (await users.GetUserAsync(p))!;
}
