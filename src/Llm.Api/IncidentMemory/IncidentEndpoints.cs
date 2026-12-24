// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Identity;
using Llm.Core.IncidentMemory;
using Microsoft.AspNetCore.Identity;

namespace Llm.Api.IncidentMemory;

public sealed record IncidentRequest(string? Title, string? Severity, string? Status, string? Services, string? Symptoms, string? Cause, string? Fix,
    string? Timeline, string? Source, string? SourceRef, DateTimeOffset? StartedAt, DateTimeOffset? ResolvedAt)
{
    public IncidentFacts Facts() => new(Title, Severity, Status, Services, Symptoms, Cause, Fix, Timeline, Source, SourceRef, StartedAt, ResolvedAt);
}
public sealed record SimilarRequest(string? Text, Guid? Except, string? Link = null);
public sealed record PostmortemRequest(string? Text);

/// <summary>
/// The Incidents page (/api/incidents): the person's incidents and the company's, similar ones found from an alert's or a ticket's
/// words, a postmortem drafted from the facts for the person to edit and sign, and a signed one shared with everyone by someone who
/// keeps company knowledge.
/// </summary>
public static class IncidentEndpoints
{
    public static void MapIncidents(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/incidents").PersonOnly().RequirePermission(Llm.Core.Access.Permissions.Wiki);
        g.MapGet("", ListAsync);
        g.MapPost("", LogAsync);
        g.MapGet("/{id:guid}", GetAsync);
        g.MapPut("/{id:guid}", ChangeAsync);
        g.MapDelete("/{id:guid}", DeleteAsync);
        g.MapPost("/similar", SimilarAsync);
        g.MapPost("/{id:guid}/postmortem/draft", DraftAsync);
        g.MapPut("/{id:guid}/postmortem", EditAsync);
        g.MapPost("/{id:guid}/postmortem/sign", SignAsync);
        g.MapPost("/{id:guid}/postmortem/reopen", ReopenAsync);
        g.MapPost("/{id:guid}/share", ShareAsync);
        g.MapPost("/{id:guid}/unshare", UnshareAsync);
    }

    private static async Task<AppUser> Me(ClaimsPrincipal p, UserManager<AppUser> users) => (await users.GetUserAsync(p))!;

    private static IResult Answer((IncidentRow? Made, string? Problem) r, string code) =>
        r.Made is { } made ? Results.Ok(made) : r.Problem is { } problem ? AuthEndpoints.Problem(409, code, problem) : Results.NotFound();

    private static async Task<IResult> ListAsync(ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        return Results.Ok(new
        {
            keepsCompany = await access.MayAsync(me, Llm.Core.Access.Permissions.KnowledgeManage, ct),
            severities = OpsIncident.Severities,
            statuses = OpsIncident.Statuses,
            incidents = await log.ListAsync(me, ct),
        });
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, CancellationToken ct) =>
        await log.GetAsync(await Me(p, users), id, ct) is { } row ? Results.Ok(row) : Results.NotFound();

    private static async Task<IResult> LogAsync(IncidentRequest body, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, CancellationToken ct)
    {
        var (made, problem) = await log.LogAsync(await Me(p, users), body.Facts(), ct);
        return made is not null ? Results.Ok(made) : AuthEndpoints.Problem(400, "incident", problem ?? "It could not be kept.");
    }

    private static async Task<IResult> ChangeAsync(Guid id, IncidentRequest body, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, CancellationToken ct) =>
        Answer(await log.ChangeAsync(await Me(p, users), id, body.Facts(), ct), "incident");

    private static async Task<IResult> DeleteAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, CancellationToken ct) =>
        await log.DeleteAsync(await Me(p, users), id, ct) ? Results.NoContent() : Results.NotFound();

    /// <summary>Similar incidents from the words pasted, and/or from a ticket's link (read from the knowledge the person may read).</summary>
    private static async Task<IResult> SimilarAsync(SimilarRequest body, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, TicketReader tickets, CancellationToken ct)
    {
        var me = await Me(p, users);
        var text = body.Text ?? "";
        string? ticket = null;
        if (!string.IsNullOrWhiteSpace(body.Link))
        {
            var (title, words, problem) = await tickets.ReadAsync(me, body.Link, ct);
            if (words is null)
            {
                return AuthEndpoints.Problem(404, "link", problem ?? TicketReader.NotFound);
            }
            (ticket, text) = (title, (text + "\n" + words).Trim());
        }
        return string.IsNullOrWhiteSpace(text)
            ? AuthEndpoints.Problem(400, "text", "Paste the alert's or the ticket's words, or the ticket's link.")
            : Results.Ok(new { ticket, similar = await log.SimilarAsync(me, text, 8, body.Except, ct) });
    }

    private static async Task<IResult> DraftAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, CancellationToken ct) =>
        Answer(await log.DraftAsync(await Me(p, users), id, ct), "postmortem");

    private static async Task<IResult> EditAsync(Guid id, PostmortemRequest body, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, CancellationToken ct) =>
        Answer(await log.EditPostmortemAsync(await Me(p, users), id, body.Text ?? "", ct), "postmortem");

    private static async Task<IResult> SignAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        var result = await log.SignAsync(me, id, ct);
        if (result.Made is { } made)
        {
            await audit.WriteAsync("incident.postmortem_signed", me.UserName ?? "", detail: made.Title);
        }
        return Answer(result, "postmortem");
    }

    private static async Task<IResult> ReopenAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await log.ReopenAsync(me, id, ct) is not { } row)
        {
            return Results.NotFound();
        }
        await audit.WriteAsync("incident.postmortem_reopened", me.UserName ?? "", detail: row.Title);
        return Results.Ok(row);
    }

    private static async Task<IResult> ShareAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, AccessService access, Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (!await access.MayAsync(me, Llm.Core.Access.Permissions.KnowledgeManage, ct))
        {
            return AuthEndpoints.Problem(403, "company", "Only people who keep company knowledge may share an incident with everyone.");
        }
        var result = await log.ShareAsync(me, id, true, ct);
        if (result.Made is { } made)
        {
            await audit.WriteAsync("incident.shared", me.UserName ?? "", detail: made.Title);
        }
        return Answer(result, "share");
    }

    private static async Task<IResult> UnshareAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, IncidentLog log, CancellationToken ct) =>
        Answer(await log.ShareAsync(await Me(p, users), id, false, ct), "share");
}
