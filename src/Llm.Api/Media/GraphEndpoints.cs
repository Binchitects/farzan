// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using System.Text.Json;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Media;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Media;

/// <param name="Doc">The graph: <c>{ version, nodes, links }</c>; left out when only the name changes.</param>
public sealed record GraphChange(string? Name, JsonElement? Doc);

/// <summary>What a graph should make, in the person's words.</summary>
public sealed record GraphWords(string? Words);

/// <param name="Node">Run up to this node (with what it needs); left out: every node.</param>
/// <param name="Fresh">Make every node again, not keeping what was made.</param>
/// <param name="Times">How many times, one after another, each making every node with no seed of its own again (at most 20); one when left out.</param>
public sealed record GraphRunRequest(string? Node, bool Fresh = false, int Times = 1);

/// <summary>
/// The media studio's node graphs: saved per person, checked on save (kinds, links, types, no cycle), run in the background
/// (all of it or up to one node) with each node's state followed by the page, and stopped between nodes.
/// </summary>
public static class GraphEndpoints
{
    public const int MostGraphs = 200;
    public const int MostTimes = 20;
    private const int History = 30;

    public static void MapGraphs(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/media/graphs").RequireFeature("media").PersonOnly().RequirePermission(Core.Access.Permissions.Pictures);
        g.MapGet("/nodes", () => Results.Ok(GraphModel.Catalog()));
        g.MapGet("", ListAsync);
        g.MapPost("", AddAsync);
        g.MapPost("/make", MakeAsync);
        g.MapGet("/{id:guid}", GetAsync);
        g.MapPut("/{id:guid}", ChangeAsync);
        g.MapDelete("/{id:guid}", RemoveAsync);
        g.MapPost("/{id:guid}/runs", RunAsync);
        g.MapGet("/{id:guid}/runs", RunsAsync);
        g.MapGet("/{id:guid}/runs/{run:guid}", RunGetAsync);
        g.MapGet("/{id:guid}/runs/{run:guid}/graph", RunGraphAsync);
        g.MapPost("/{id:guid}/runs/{run:guid}/stop", StopAsync);
    }

    private static async Task<AppUser> Me(ClaimsPrincipal p, UserManager<AppUser> users) => (await users.GetUserAsync(p))!;

    private static object View(MediaGraph g, bool withDoc) => new
    {
        g.Id, g.Name, g.CreatedAt, g.UpdatedAt,
        doc = withDoc ? JsonSerializer.Deserialize<JsonElement>(g.Doc) : (JsonElement?)null,
    };

    private static async Task<IResult> ListAsync(ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        var rows = await db.MediaGraphs.AsNoTracking().Where(g => g.OwnerId == me.Id).OrderByDescending(g => g.UpdatedAt).Take(MostGraphs).ToListAsync(ct);
        return Results.Ok(rows.Select(g => View(g, true)));
    }

    private static async Task<IResult> AddAsync(GraphChange body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        var name = body.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 120)
        {
            return AuthEndpoints.Problem(400, "name", "Give the graph a name of at most 120 characters.");
        }
        if (await db.MediaGraphs.CountAsync(g => g.OwnerId == me.Id, ct) >= MostGraphs)
        {
            return AuthEndpoints.Problem(400, "name", $"You have {MostGraphs} graphs: remove one first.");
        }
        var doc = GraphModel.Empty;
        if (body.Doc is { } json)
        {
            try
            {
                doc = GraphModel.Write(GraphModel.Parse(json.GetRawText()));
            }
            catch (GraphException ex)
            {
                return AuthEndpoints.Problem(400, "doc", ex.Message);
            }
        }
        var graph = new MediaGraph { OwnerId = me.Id, Name = name, Doc = doc };
        db.MediaGraphs.Add(graph);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/media/graphs/{graph.Id}", View(graph, true));
    }

    /// <summary>A graph made from the person's words by their chat model, saved and ready to open.</summary>
    private static async Task<IResult> MakeAsync(GraphWords body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, Chat.OneQuestion one,
        Operations.Modules modules, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (body.Words?.Trim() is not { Length: > 0 and <= GraphMaker.MostWords } words)
        {
            return AuthEndpoints.Problem(400, "words", $"Say what the graph should make, in at most {GraphMaker.MostWords:N0} characters.");
        }
        if (await db.MediaGraphs.CountAsync(g => g.OwnerId == me.Id, ct) >= MostGraphs)
        {
            return AuthEndpoints.Problem(400, "words", $"You have {MostGraphs} graphs: remove one first.");
        }
        var here = new HashSet<string>();
        foreach (var module in GraphModel.Kinds.Select(k => k.Module).OfType<string>().Distinct())
        {
            if (await modules.HasAsync(module, ct))
            {
                here.Add(module);
            }
        }
        var (made, problem) = await GraphMaker.MakeAsync(one, me, words, GraphMaker.Offered(here.Contains), ct);
        if (made is null)
        {
            return problem!;
        }
        var graph = new MediaGraph { OwnerId = me.Id, Name = made.Name, Doc = GraphModel.Write(made.Doc) };
        db.MediaGraphs.Add(graph);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/media/graphs/{graph.Id}", View(graph, true));
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await db.MediaGraphs.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id && g.OwnerId == me.Id, ct) is not { } graph)
        {
            return Results.NotFound();
        }
        var last = await db.MediaGraphRuns.AsNoTracking().Where(r => r.GraphId == id).OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);
        return Results.Ok(new { graph = View(graph, true), run = last is null ? null : await RunViewAsync(last, db, clock.GetUtcNow(), ct) });
    }

    private static async Task<IResult> ChangeAsync(Guid id, GraphChange body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await db.MediaGraphs.SingleOrDefaultAsync(g => g.Id == id && g.OwnerId == me.Id, ct) is not { } graph)
        {
            return Results.NotFound();
        }
        if (body.Name is { } name)
        {
            if (name.Trim() is not { Length: > 0 and <= 120 } trimmed)
            {
                return AuthEndpoints.Problem(400, "name", "Give the graph a name of at most 120 characters.");
            }
            graph.Name = trimmed;
        }
        if (body.Doc is { } json)
        {
            try
            {
                graph.Doc = GraphModel.Write(GraphModel.Parse(json.GetRawText()));
            }
            catch (GraphException ex)
            {
                return AuthEndpoints.Problem(400, "doc", ex.Message);
            }
        }
        graph.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Results.Ok(View(graph, true));
    }

    private static async Task<IResult> RemoveAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        return await db.MediaGraphs.Where(g => g.Id == id && g.OwnerId == me.Id).ExecuteDeleteAsync(ct) == 0 ? Results.NotFound() : Results.NoContent();
    }

    private static async Task<object> RunViewAsync(MediaGraphRun r, AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var lost = r.Status == MediaGraphRun.Working && now - r.UpdatedAt > GraphRuns.Lost;
        var nodes = JsonSerializer.Deserialize<Dictionary<string, GraphNodeState>>(r.Nodes, GraphModel.Json) ?? [];
        // Where the job of the node going now is (its phase and how far).
        var going = nodes.Where(n => n.Value is { State: GraphRuns.Running, Job: not null }).Select(n => n.Value.Job!.Value).ToList();
        var jobs = going.Count == 0 || lost ? [] : await db.MediaJobs.AsNoTracking().Where(j => going.Contains(j.Id)).Select(j => new { j.Id, j.Phase, j.Progress }).ToListAsync(ct);
        // What was made, as the page shows it: each item's kind and file.
        var made = nodes.Values.SelectMany(n => n.Items ?? []).Distinct().ToList();
        var files = made.Count == 0 ? [] : await db.MediaItems.AsNoTracking().Where(i => i.OwnerId == r.OwnerId && made.Contains(i.Id))
            .Select(i => new { i.Id, i.Kind, i.AttachmentId, Thumb = i.Thumb != null }).ToDictionaryAsync(i => i.Id, i => new { i.Kind, i.AttachmentId, i.Thumb }, ct);
        // One of several: the one that followed it.
        var next = r.Status == MediaGraphRun.Done
            ? await db.MediaGraphRuns.AsNoTracking().Where(x => x.GraphId == r.GraphId && x.CreatedAt > r.CreatedAt).OrderByDescending(x => x.CreatedAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct) : null;
        return new
        {
            r.Id, r.GraphId, r.Target, r.Fresh, r.CreatedAt, r.FinishedAt, files, next,
            status = lost ? MediaGraphRun.Failed : r.Status,
            error = lost ? "It stopped: the app was restarted meanwhile. Run it again: what was made is kept." : r.Error,
            nodes = nodes.ToDictionary(n => n.Key, n => new
            {
                n.Value.State, n.Value.Job, n.Value.Items, n.Value.Text, n.Value.Error, n.Value.Seconds,
                phase = jobs.FirstOrDefault(j => j.Id == n.Value.Job)?.Phase,
                progress = jobs.FirstOrDefault(j => j.Id == n.Value.Job)?.Progress,
            }),
        };
    }

    private static async Task<IResult> RunAsync(Guid id, GraphRunRequest? body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, GraphRuns runs,
        TimeProvider clock, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await db.MediaGraphs.AsNoTracking().SingleOrDefaultAsync(g => g.Id == id && g.OwnerId == me.Id, ct) is not { } graph)
        {
            return Results.NotFound();
        }
        GraphDoc doc;
        try
        {
            doc = GraphModel.Parse(graph.Doc);
        }
        catch (GraphException ex)
        {
            return AuthEndpoints.Problem(400, "doc", ex.Message);
        }
        if (doc.Nodes.Count == 0)
        {
            return AuthEndpoints.Problem(400, "doc", "The graph has no nodes: add some first.");
        }
        if (body?.Node is { } node && doc.Nodes.All(n => n.Id != node))
        {
            return AuthEndpoints.Problem(400, "node", $"There is no node {node} in the graph.");
        }
        var since = clock.GetUtcNow() - GraphRuns.Lost;
        if (await db.MediaGraphRuns.AnyAsync(r => r.GraphId == id && r.Status == MediaGraphRun.Working && r.UpdatedAt > since, ct))
        {
            return AuthEndpoints.Problem(409, "run", "This graph is running: wait for it, or stop it.");
        }
        var run = new MediaGraphRun { GraphId = id, OwnerId = me.Id, Target = body?.Node, Fresh = body?.Fresh ?? false };
        db.MediaGraphRuns.Add(run);
        await db.SaveChangesAsync(ct);
        runs.Go(run.Id, Math.Clamp(body?.Times ?? 1, 1, MostTimes) - 1);
        return Results.Accepted($"/api/media/graphs/{id}/runs/{run.Id}", await RunViewAsync(run, db, clock.GetUtcNow(), ct));
    }

    /// <summary>The graph's last runs, newest first: how each went and what it made last (the end of the graph's lines).</summary>
    private static async Task<IResult> RunsAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (!await db.MediaGraphs.AnyAsync(g => g.Id == id && g.OwnerId == me.Id, ct))
        {
            return Results.NotFound();
        }
        var rows = await db.MediaGraphRuns.AsNoTracking().Where(r => r.GraphId == id && r.OwnerId == me.Id).OrderByDescending(r => r.CreatedAt).Take(History).ToListAsync(ct);
        var now = clock.GetUtcNow();
        var made = rows.ToDictionary(r => r.Id, r => Ends(r));
        var all = made.Values.SelectMany(x => x).Distinct().ToList();
        var files = await db.MediaItems.AsNoTracking().Where(i => i.OwnerId == me.Id && all.Contains(i.Id)).Select(i => new { i.Id, i.Kind, i.AttachmentId, Thumb = i.Thumb != null }).ToListAsync(ct);
        return Results.Ok(rows.Select(r => new
        {
            r.Id, r.Target, r.CreatedAt, r.FinishedAt, r.Error, graph = r.Doc != null,
            status = r.Status == MediaGraphRun.Working && now - r.UpdatedAt > GraphRuns.Lost ? MediaGraphRun.Failed : r.Status,
            made = made[r.Id].Select(i => files.FirstOrDefault(f => f.Id == i)).Where(f => f is not null),
        }));
    }

    /// <summary>What a run made that nothing in it goes on from; all it made when its graph was not kept.</summary>
    private static List<Guid> Ends(MediaGraphRun r)
    {
        var nodes = JsonSerializer.Deserialize<Dictionary<string, GraphNodeState>>(r.Nodes, GraphModel.Json) ?? [];
        HashSet<string> on = [];
        if (r.Doc is { } doc)
        {
            try
            {
                on = [.. GraphModel.Parse(doc).Links.Where(l => nodes.ContainsKey(l.To)).Select(l => l.From)];
            }
            catch (GraphException)
            {
                // A graph of kinds this release no longer has: all it made.
            }
        }
        return [.. nodes.Where(n => !on.Contains(n.Key)).SelectMany(n => n.Value.Items ?? []).Distinct().Take(8)];
    }

    /// <summary>The graph as it was when a run began, to go back to.</summary>
    private static async Task<IResult> RunGraphAsync(Guid id, Guid run, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = await Me(p, users);
        var doc = await db.MediaGraphRuns.AsNoTracking().Where(r => r.Id == run && r.GraphId == id && r.OwnerId == me.Id).Select(r => r.Doc).SingleOrDefaultAsync(ct);
        return doc is null ? Results.NotFound() : Results.Ok(JsonSerializer.Deserialize<JsonElement>(doc));
    }

    private static async Task<IResult> RunGetAsync(Guid id, Guid run, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var me = await Me(p, users);
        return await db.MediaGraphRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == run && r.GraphId == id && r.OwnerId == me.Id, ct) is { } r
            ? Results.Ok(await RunViewAsync(r, db, clock.GetUtcNow(), ct)) : Results.NotFound();
    }

    /// <summary>Stops a run after the node it is making: what was made stays, and a run again goes on from there.</summary>
    private static async Task<IResult> StopAsync(Guid id, Guid run, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var me = await Me(p, users);
        var at = clock.GetUtcNow();
        var done = await db.MediaGraphRuns.Where(r => r.Id == run && r.GraphId == id && r.OwnerId == me.Id && r.Status == MediaGraphRun.Working)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, MediaGraphRun.Stopped).SetProperty(r => r.UpdatedAt, at), ct);
        return done == 0 ? Results.NotFound() : Results.NoContent();
    }
}
