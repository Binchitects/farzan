// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Data;
using Llm.Core.Decks;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Decks;

/// <param name="DeckId">One of the person's decks: its slides become the starter's outline.</param>
/// <param name="Outline">Or an outline written by hand (Markdown).</param>
public sealed record NewStarter(string? Name, string? Description = null, Guid? DeckId = null, string? Outline = null, bool Shared = false);

public sealed record StarterChange(string? Name = null, string? Description = null, string? Outline = null, bool? Shared = null);

/// <param name="About">The deck's topic in the person's words: the model writes the deck on the starter's structure. Empty: the starter as it is.</param>
public sealed record UseStarter(string? About = null, Guid? TemplateId = null, DeckLook? Look = null);

/// <summary>
/// Starters for decks: built-in outlines for the talks people give most, and the person's own, saved from a deck or written,
/// kept to themselves or shared with everyone who makes decks. A deck begins from one as it is or written for a topic.
/// </summary>
public static class DeckStarterEndpoints
{
    public const int MostPerPerson = 100;
    public const int MostOutlineChars = 60_000;

    public static void MapDeckStarters(this RouteGroupBuilder g)
    {
        g.MapGet("/starters", ListAsync);
        g.MapPost("/starters", SaveAsync);
        g.MapPut("/starters/{id:guid}", ChangeAsync);
        g.MapDelete("/starters/{id:guid}", RemoveAsync);
        g.MapPost("/starters/{id}/use", UseAsync);
    }

    private static async Task<AppUser> Me(ClaimsPrincipal p, UserManager<AppUser> users) => (await users.GetUserAsync(p))!;

    private static object Shape(string id, string name, string category, string description, string outline, bool shared, bool mine, DateTimeOffset? updated)
    {
        var slides = DeckOutline.Parse(outline).Slides;
        return new { id, name, category, description, outline, shared, mine, builtIn = id.StartsWith("builtin:", StringComparison.Ordinal), updated, slides = slides.Count, titles = slides.Select(s => s.Title ?? "").Take(12) };
    }

    private static async Task<IResult> ListAsync(ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        var saved = await db.DeckStarters.AsNoTracking().Where(s => s.OwnerId == me.Id || s.Shared).OrderBy(s => s.Name).ToListAsync(ct);
        var owners = await db.Users.AsNoTracking().Where(u => saved.Select(s => s.OwnerId).Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName ?? u.UserName ?? "", ct);
        return Results.Ok(new
        {
            builtIn = DeckStarters.All.Select(s => Shape(s.Id, s.Name, s.Category, s.Description, DeckStarters.Clean(s.Outline), false, false, null)),
            mine = saved.Where(s => s.OwnerId == me.Id).Select(s => Shape(s.Id.ToString(), s.Name, "Mine", s.Description, s.Outline, s.Shared, true, s.UpdatedAt)),
            shared = saved.Where(s => s.OwnerId != me.Id).Select(s => Shape(s.Id.ToString(), s.Name, owners.GetValueOrDefault(s.OwnerId, ""), s.Description, s.Outline, true, false, s.UpdatedAt)),
        });
    }

    private static IResult? Check(string? name, string? description, string outline)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120)
        {
            return AuthEndpoints.Problem(400, "name", "Name the starter, in up to 120 characters.");
        }
        if ((description ?? "").Length > 500)
        {
            return AuthEndpoints.Problem(400, "description", "The description is up to 500 characters.");
        }
        if (outline.Length > MostOutlineChars)
        {
            return AuthEndpoints.Problem(400, "outline", $"The outline is up to {MostOutlineChars:N0} characters.");
        }
        return DeckOutline.Looks(outline) ? null : AuthEndpoints.Problem(400, "outline", "That is not an outline: it needs a # title and at least one ## slide.");
    }

    private static async Task<IResult> SaveAsync(NewStarter body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        string outline;
        if (body.DeckId is { } deckId)
        {
            if (await db.Decks.AsNoTracking().SingleOrDefaultAsync(d => d.Id == deckId && d.OwnerId == me.Id, ct) is not { } deck)
            {
                return Results.NotFound();
            }
            var slides = DeckModel.Read(deck.Slides);
            foreach (var s in slides)
            {
                // A starter is shared: not a deck's own files, nor where its slides came from in a file.
                s.Origin = null;
                if (s.Picture is { } pic)
                {
                    pic.FileId = null;
                }
            }
            outline = DeckOutline.Write(deck.Title, slides);
        }
        else
        {
            outline = (body.Outline ?? "").Replace("\r", "", StringComparison.Ordinal).Trim() + "\n";
        }
        if (Check(body.Name, body.Description, outline) is { } problem)
        {
            return problem;
        }
        if (await db.DeckStarters.CountAsync(s => s.OwnerId == me.Id, ct) >= MostPerPerson)
        {
            return AuthEndpoints.Problem(409, "starters", $"You have {MostPerPerson} starters, the most: remove one first.");
        }
        var name = body.Name!.Trim();
        if (await db.DeckStarters.AnyAsync(s => s.OwnerId == me.Id && s.Name == name, ct))
        {
            return AuthEndpoints.Problem(409, "name", "You have a starter of that name.");
        }
        var starter = new DeckStarter { OwnerId = me.Id, Name = name, Description = (body.Description ?? "").Trim(), Outline = outline, Shared = body.Shared };
        db.DeckStarters.Add(starter);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/decks/starters/{starter.Id}", Shape(starter.Id.ToString(), starter.Name, "Mine", starter.Description, starter.Outline, starter.Shared, true, starter.UpdatedAt));
    }

    private static async Task<IResult> ChangeAsync(Guid id, StarterChange body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await db.DeckStarters.SingleOrDefaultAsync(s => s.Id == id && s.OwnerId == me.Id, ct) is not { } starter)
        {
            return Results.NotFound();
        }
        var name = (body.Name ?? starter.Name).Trim();
        var outline = body.Outline is null ? starter.Outline : body.Outline.Replace("\r", "", StringComparison.Ordinal).Trim() + "\n";
        if (Check(name, body.Description ?? starter.Description, outline) is { } problem)
        {
            return problem;
        }
        if (name != starter.Name && await db.DeckStarters.AnyAsync(s => s.OwnerId == me.Id && s.Name == name && s.Id != id, ct))
        {
            return AuthEndpoints.Problem(409, "name", "You have a starter of that name.");
        }
        starter.Name = name;
        starter.Description = (body.Description ?? starter.Description).Trim();
        starter.Outline = outline;
        starter.Shared = body.Shared ?? starter.Shared;
        starter.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Results.Ok(Shape(starter.Id.ToString(), starter.Name, "Mine", starter.Description, starter.Outline, starter.Shared, true, starter.UpdatedAt));
    }

    private static async Task<IResult> RemoveAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        var removed = await db.DeckStarters.Where(s => s.Id == id && s.OwnerId == me.Id).ExecuteDeleteAsync(ct);
        return removed > 0 ? Results.NoContent() : Results.NotFound();
    }

    /// <summary>A deck from a starter: as it is (no model), or written for the person's topic on its structure.</summary>
    private static async Task<IResult> UseAsync(string id, UseStarter body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, DeckMaker maker, CancellationToken ct)
    {
        var me = await Me(p, users);
        string? outline;
        if (DeckStarters.Find(id) is { } builtIn)
        {
            outline = DeckStarters.Clean(builtIn.Outline);
        }
        else if (Guid.TryParse(id, out var guid))
        {
            outline = await db.DeckStarters.AsNoTracking().Where(s => s.Id == guid && (s.OwnerId == me.Id || s.Shared)).Select(s => s.Outline).SingleOrDefaultAsync(ct);
        }
        else
        {
            outline = null;
        }
        if (outline is null)
        {
            return Results.NotFound();
        }
        var words = (body.About ?? "").Trim();
        var (deck, slides, problem) = words.Length == 0
            ? await maker.CreateAsync(me, outline, body.TemplateId, ct, body.Look)
            : await maker.CreateAsync(me, words, body.TemplateId, ct, body.Look, starter: outline);
        return problem ?? Results.Created($"/api/decks/{deck!.Id}", new { deck!.Id, deck.Title, deck.TemplateId, look = DeckModel.ReadLook(deck.Look), deck.Version, deck.CreatedAt, deck.UpdatedAt, slides });
    }
}
