// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Access;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Quality;

/// <summary>
/// Who and what used the models: Admin → Request log → Model use (everyone's, requests.review, each look audited as the log's
/// are), Usage (a person's own), and the History of an agent and of an automation (their own rows; everyone's for a reviewer).
/// </summary>
public static class ModelUseEndpoints
{
    /// <summary>The reviewers' part, in the request log's group (its permission and address).</summary>
    public static void MapModelUseReview(this RouteGroupBuilder requests)
    {
        requests.MapGet("/model-use", ReviewAsync);
        requests.MapGet("/model-use/names", NamesAsync);
    }

    public static void MapModelUse(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/usage/model-use", MineAsync).PersonOnly();
        app.MapGet("/api/usage/model-use/kinds", () => Results.Ok(SourceKinds.All)).PersonOnly();
    }

    private static async Task<IResult> ReviewAsync([AsParameters] ModelUse.Filter filter, string? person, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, ModelUse use,
        Audit audit, CancellationToken ct)
    {
        if (filter.Problem is { } wrong)
        {
            return AuthEndpoints.Problem(400, "filter", wrong);
        }
        IQueryable<GatewayRequest> rows = db.GatewayRequests;
        if (person?.Trim() is { Length: > 0 } named)
        {
            var (lower, upper) = (named.ToLowerInvariant(), named.ToUpperInvariant());
            if (await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserName == lower || u.NormalizedEmail == upper, ct) is not { } who)
            {
                return AuthEndpoints.Problem(404, "person", $"There is no one named {named}.");
            }
            rows = ModelUse.Of(rows, who);
        }
        var found = await use.ReadAsync(rows, filter, (await users.GetUserAsync(p))!, people: true, ct);
        await AuditAsync(audit, person, "model use", filter, found.Items.Count);
        return Results.Ok(found);
    }

    /// <summary>The names of agents, automations and features in the ledger of the last 90 days, of one kind or all, to choose from.</summary>
    private static async Task<IResult> NamesAsync(string? kind, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var since = clock.GetUtcNow().AddDays(-90);
        var of = SourceKinds.Find(kind);
        return Results.Ok(await db.GatewayRequests.AsNoTracking().Where(r => r.StartedAt >= since && r.SourceName != "" && (of == null || r.SourceKind == of))
            .GroupBy(r => r.SourceName).OrderByDescending(g => g.Count()).Take(200).Select(g => g.Key).ToListAsync(ct));
    }

    /// <summary>A person's own, and only ever theirs: there is no way to ask for another's here.</summary>
    private static async Task<IResult> MineAsync([AsParameters] ModelUse.Filter filter, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, ModelUse use, CancellationToken ct)
    {
        if (filter.Problem is { } wrong)
        {
            return AuthEndpoints.Problem(400, "filter", wrong);
        }
        var me = (await users.GetUserAsync(p))!;
        return Results.Ok(await use.ReadAsync(ModelUse.Of(db.GatewayRequests, me), filter, me, people: false, ct));
    }

    /// <summary>An agent's or an automation's history: the viewer's own rows of it; everyone's, and audited, for who holds requests.review.</summary>
    /// <param name="what">The agent or automation, as the audit names it.</param>
    internal static async Task<IResult> HistoryAsync(IQueryable<GatewayRequest> rows, string what, ModelUse.Filter filter, AppUser me, ModelUse use, AccessService access, Audit audit,
        CancellationToken ct)
    {
        if (filter.Problem is { } wrong)
        {
            return AuthEndpoints.Problem(400, "filter", wrong);
        }
        var everyone = await access.MayAsync(me, Permissions.RequestsReview, ct);
        var found = await use.ReadAsync(everyone ? rows : ModelUse.Of(rows, me), filter, me, everyone, ct);
        if (everyone)
        {
            await AuditAsync(audit, null, $"history of {what}", filter, found.Items.Count);
        }
        return Results.Ok(new { found.Items, found.Next, found.Totals, everyone });
    }

    private static Task AuditAsync(Audit audit, string? person, string what, ModelUse.Filter f, int shown) =>
        audit.WriteAsync("requests.viewed", person, detail: string.Join("; ", new[]
        {
            what, f.Kind is { Length: > 0 } ? $"source {f.Kind}" : null, f.Name is { Length: > 0 } ? $"name {ModelSource.Clean(f.Name, ModelSource.MostName)}" : null,
            f.Model is { Length: > 0 } ? $"model {ModelSource.Clean(f.Model, 200)}" : null, f.Status is { Length: > 0 } ? $"state {f.Status}" : null, person is { Length: > 0 } ? $"person {person}" : null,
            f.From is { } from ? $"from {from.ToString("O", CultureInfo.InvariantCulture)}" : null, f.To is { } to ? $"to {to.ToString("O", CultureInfo.InvariantCulture)}" : null, $"{shown} shown",
        }.OfType<string>()));
}
