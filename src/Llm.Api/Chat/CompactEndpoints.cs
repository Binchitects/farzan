// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.ArenaMcp;
using Llm.Api.Endpoints;
using Llm.Core.Access;
using Llm.Core.Chat;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;

namespace Llm.Api.Chat;

/// <summary>
/// Compacting memories and skills (<see cref="Compactor"/>): a person's own from the web (/api/account/…/compact) and from Code
/// Arena with their key (/api/code-arena/…/compact), and the company's for the admins who keep those (/api/admin/…/compact),
/// who see of people's only how many. A preview or backup that is not there is a 410, never a 404: Code Arena reads a 404 as
/// "this Arena does not have it".
/// </summary>
public static class CompactEndpoints
{
    public static void MapCompaction(this IEndpointRouteBuilder app)
    {
        foreach (var (store, feature, company) in new[]
        {
            (Compaction.Memories, Permissions.Memory, Permissions.KnowledgeManage),
            (Compaction.Skills, Permissions.SkillsCreate, Permissions.SkillsCompany),
        })
        {
            var mine = app.MapGroup($"/api/account/{store}/compact").PersonOnly();
            mine.MapGet("", async (ClaimsPrincipal p, UserManager<AppUser> users, Compactor compactor, CancellationToken ct) =>
                await compactor.ListAsync(await Me(p, users), store, ct));
            mine.MapPost("/preview", async (CompactPreviewRequest body, ClaimsPrincipal p, UserManager<AppUser> users, Compactor compactor, CancellationToken ct) =>
                await compactor.PreviewAsync(await Me(p, users), store, body, Compactor.WebTime, ct)).RequirePermission(feature);
            mine.MapPost("/apply", async (CompactApplyRequest body, ClaimsPrincipal p, UserManager<AppUser> users, Compactor compactor, CancellationToken ct) =>
                await compactor.ApplyAsync(await Me(p, users), store, body, ct)).RequirePermission(feature);
            mine.MapPost("/undo", async (CompactUndoRequest body, ClaimsPrincipal p, UserManager<AppUser> users, Compactor compactor, CancellationToken ct) =>
                await compactor.UndoAsync(await Me(p, users), store, body, ct)).RequirePermission(feature);

            var arena = app.MapGroup($"/api/code-arena/{store}/compact").AllowAnonymous("Code Arena: the person's API key is checked on each call.");
            arena.MapPost("/preview", async (CompactPreviewRequest body, HttpContext http, McpPeople people, AccessService access, Compactor compactor) =>
                await CallerAsync(http, people, access, feature) is var (me, refusal) && me is null ? refusal! : await compactor.PreviewAsync(new(me), store, body, Compactor.CodeArenaTime, http.RequestAborted));
            arena.MapPost("/apply", async (CompactApplyRequest body, HttpContext http, McpPeople people, AccessService access, Compactor compactor) =>
                await CallerAsync(http, people, access, feature) is var (me, refusal) && me is null ? refusal! : await compactor.ApplyAsync(new(me), store, body, http.RequestAborted));
            arena.MapPost("/undo", async (CompactUndoRequest body, HttpContext http, McpPeople people, AccessService access, Compactor compactor) =>
                await CallerAsync(http, people, access, feature) is var (me, refusal) && me is null ? refusal! : await compactor.UndoAsync(new(me), store, body, http.RequestAborted));

            var admin = app.MapGroup($"/api/admin/{store}/compact").RequirePermission(company);
            admin.MapGet("", async (ClaimsPrincipal p, UserManager<AppUser> users, Compactor compactor, CancellationToken ct) =>
                await compactor.ListAsync(await Me(p, users, company: true), store, ct));
            // People's, in numbers only.
            admin.MapGet("/totals", async (Compactor compactor, CancellationToken ct) => Results.Ok(await compactor.TotalsAsync(store, ct)));
            admin.MapPost("/preview", async (CompactPreviewRequest body, ClaimsPrincipal p, UserManager<AppUser> users, Compactor compactor, CancellationToken ct) =>
                await compactor.PreviewAsync(await Me(p, users, company: true), store, body, Compactor.WebTime, ct));
            admin.MapPost("/apply", async (CompactApplyRequest body, ClaimsPrincipal p, UserManager<AppUser> users, Compactor compactor, CancellationToken ct) =>
                await compactor.ApplyAsync(await Me(p, users, company: true), store, body, ct));
            admin.MapPost("/undo", async (CompactUndoRequest body, ClaimsPrincipal p, UserManager<AppUser> users, Compactor compactor, CancellationToken ct) =>
                await compactor.UndoAsync(await Me(p, users, company: true), store, body, ct));
        }
    }

    private static async Task<CompactOwner> Me(ClaimsPrincipal p, UserManager<AppUser> users, bool company = false) => new((await users.GetUserAsync(p))!, company);

    private static async Task<(AppUser? Me, IResult? Refusal)> CallerAsync(HttpContext http, McpPeople people, AccessService access, string feature)
    {
        var (me, refusal) = await CodeArenaSync.CallerAsync(http, people);
        return me is null ? (null, refusal)
            : await access.MayAsync(me, feature, http.RequestAborted) ? (me, null)
            : (null, AuthEndpoints.Problem(403, "feature", "This is not among what you may use: ask an admin."));
    }
}
