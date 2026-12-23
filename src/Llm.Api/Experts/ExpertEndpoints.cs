// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Data;
using Llm.Core.Experts;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Experts;

public sealed record ExpertSwitch(bool Findable);

/// <summary>
/// Wiki → People (/api/experts): who knows a subject, and the person's own control over being found: opting out (nothing about them
/// is kept for the finder and they are never named), and seeing what the finder holds about them.
/// </summary>
public static class ExpertEndpoints
{
    public static void MapExperts(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/experts").PersonOnly().RequirePermission(Llm.Core.Access.Permissions.Wiki);
        g.MapGet("", FindAsync);
        g.MapGet("/me", MineAsync);
        g.MapPut("/me", SwitchAsync);
    }

    private static async Task<AppUser> Me(ClaimsPrincipal p, UserManager<AppUser> users) => (await users.GetUserAsync(p))!;

    private static async Task<IResult> FindAsync(string? q, ClaimsPrincipal p, UserManager<AppUser> users, ExpertFinder finder, CancellationToken ct)
    {
        var me = await Me(p, users);
        var answer = await finder.FindAsync(me, q ?? "", ExpertFinder.Most, ct);
        return Results.Ok(new { experts = answer.Experts, notes = answer.Notes });
    }

    /// <summary>Whether they can be found, and everything the finder holds about them (the documents that name them, as their sources wrote it).</summary>
    private static async Task<IResult> MineAsync(ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        var keys = ExpertPeople.Keys(me).ToList();
        var held = await (from s in db.ExpertSignals.AsNoTracking()
                          join d in db.KnowledgeDocuments.AsNoTracking() on s.DocumentId equals d.Id
                          where keys.Contains(s.Person)
                          orderby s.At descending
                          select new { s.Kind, s.Person, d.Title, d.Url, s.At }).Take(200).ToListAsync(ct);
        return Results.Ok(new
        {
            findable = !await db.ExpertOptOuts.AnyAsync(o => o.UserId == me.Id, ct) && me.ProcessingRestrictedAt is null,
            restricted = me.ProcessingRestrictedAt is not null,
            knownBy = keys.Where(k => k != ExpertPeople.Key(me.Email ?? "")),
            held,
        });
    }

    /// <summary>Opting out forgets what the finder holds about them at once; opting back in takes effect at the next sync of a source.</summary>
    private static async Task<IResult> SwitchAsync(ExpertSwitch body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        var out_ = await db.ExpertOptOuts.SingleOrDefaultAsync(o => o.UserId == me.Id, ct);
        var forgotten = 0;
        if (!body.Findable && out_ is null)
        {
            db.ExpertOptOuts.Add(new ExpertOptOut { UserId = me.Id });
            await db.SaveChangesAsync(ct);
            forgotten = await ExpertPeople.ForgetAsync(db, me, ct);
            await audit.WriteAsync("experts.opt_out", me.UserName ?? "", detail: $"{forgotten} signs forgotten");
        }
        else if (body.Findable && out_ is not null)
        {
            db.ExpertOptOuts.Remove(out_);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("experts.opt_in", me.UserName ?? "");
        }
        return Results.Ok(new { findable = body.Findable, forgotten });
    }
}
