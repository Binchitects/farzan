// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Endpoints;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Decisions;

public sealed record DecisionRequest(string? Decision, string? Why);
public sealed record DraftRequest(Guid? MeetingId, Guid? RoomId);

/// <summary>
/// The Decisions page (/api/decisions): the person's decisions and the company's, one logged by hand, those drafted from a
/// meeting or a room confirmed (or forgotten in Memory), and a kept one shared with the company by someone who keeps company knowledge.
/// </summary>
public static class DecisionEndpoints
{
    public static void MapDecisions(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/decisions").PersonOnly().RequirePermission(Llm.Core.Access.Permissions.Memory);
        g.MapGet("", ListAsync);
        g.MapPost("", LogAsync);
        g.MapPost("/{id:guid}/confirm", ConfirmAsync);
        g.MapPost("/{id:guid}/share", ShareAsync);
        g.MapPost("/draft", DraftAsync);
    }

    private static async Task<AppUser> Me(ClaimsPrincipal p, UserManager<AppUser> users) => (await users.GetUserAsync(p))!;

    private static async Task<IResult> ListAsync(ClaimsPrincipal p, UserManager<AppUser> users, DecisionLog log, Memories memories, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        return Results.Ok(new
        {
            on = memories.On(me),
            keepsCompany = await access.MayAsync(me, Llm.Core.Access.Permissions.KnowledgeManage, ct),
            maxChars = Memories.MaxChars,
            decisions = await log.ListAsync(me, ct),
        });
    }

    private static async Task<IResult> LogAsync(DecisionRequest body, ClaimsPrincipal p, UserManager<AppUser> users, DecisionLog log, Memories memories, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (!memories.On(me))
        {
            return AuthEndpoints.Problem(409, "off", "Memory is off: decisions are kept as memories.");
        }
        var (made, problem) = await log.LogAsync(me, body.Decision ?? "", body.Why, Memory.Typed, null, false, ct);
        return problem is not null || made is null ? AuthEndpoints.Problem(400, "decision", problem ?? "It could not be kept.") : Results.Ok(new { made.Id, made.Text });
    }

    private static async Task<IResult> ConfirmAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, DecisionLog log, CancellationToken ct) =>
        await log.ConfirmAsync(await Me(p, users), id, ct) is { } kept ? Results.Ok(new { kept.Id, kept.Text }) : Results.NotFound();

    private static async Task<IResult> ShareAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, DecisionLog log, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (!await access.MayAsync(me, Llm.Core.Access.Permissions.KnowledgeManage, ct))
        {
            return AuthEndpoints.Problem(403, "company", "Only people who keep company knowledge may share a decision with everyone.");
        }
        return await log.ShareAsync(me, id, ct) is { } shared ? Results.Ok(new { shared.Id, shared.Scope })
            : AuthEndpoints.Problem(409, "share", "Only a decision of yours that you have confirmed can be shared, and the company's memories are limited to " + Memories.CompanyMost + ".");
    }

    /// <summary>Drafts the decisions of one of the person's meetings, or of a room they are in (asked by them): each waits for them.</summary>
    private static async Task<IResult> DraftAsync(DraftRequest body, ClaimsPrincipal p, UserManager<AppUser> users, DecisionLog log, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (body.MeetingId is { } meetingId)
        {
            return await db.Meetings.SingleOrDefaultAsync(m => m.Id == meetingId && m.UserId == me.Id && m.Status == Llm.Core.Meetings.Meeting.Ready, ct) is { } meeting
                ? Results.Ok(new { drafted = await log.DraftFromMeetingAsync(me, meeting, ct) })
                : Results.NotFound();
        }
        if (body.RoomId is { } room)
        {
            var (drafted, problem) = await log.DraftFromRoomAsync(me, room, ct);
            return problem is not null ? AuthEndpoints.Problem(409, "draft", problem) : Results.Ok(new { drafted });
        }
        return AuthEndpoints.Problem(400, "draft", "Say which meeting or room: {\"meetingId\":\"…\"} or {\"roomId\":\"…\"}.");
    }
}
