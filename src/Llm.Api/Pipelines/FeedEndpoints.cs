// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Api.Insights;
using Llm.Core.Access;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Pipelines;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Pipelines;

/// <summary>Admin → Feeds: the streams a person defines (an address, a database, a push address, syslog) and the pipelines that run on them.</summary>
public static class FeedEndpoints
{
    public sealed record SaveRequest(string? Name, string? Kind, JsonObject? Spec, string? Secret, List<Guid>? Targets, bool? Enabled);

    public static void MapFeeds(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/feeds").PersonOnly().RequirePermission(Permissions.ToolsManage);
        g.MapGet("", ListAsync);
        g.MapPost("", CreateAsync);
        g.MapGet("/{id:guid}", GetAsync);
        g.MapPut("/{id:guid}", UpdateAsync);
        g.MapDelete("/{id:guid}", DeleteAsync);
        g.MapPost("/{id:guid}/token", TokenAsync);
        g.MapPost("/{id:guid}/read", ReadAsync);
        g.MapPost("/{id:guid}/test", TestAsync);
        app.MapPost("/api/feeds/{id:guid}/events", PushAsync).AllowAnonymous("Events pushed to a feed: its token is checked.").DisableAntiforgery();
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static IResult Missing() => Results.NotFound(new { error = "no such feed" });

    private static object View(Feed f) => new
    {
        id = f.Id, name = f.Name, kind = f.Kind, enabled = f.Enabled, spec = JsonNode.Parse(f.Spec), targets = FeedFanout.TargetsOf(f),
        hasSecret = f.SecretProtected is not null, hasToken = f.TokenHash is not null, cursor = f.Cursor?.StartsWith("h:", StringComparison.Ordinal) == true ? "(the last line read)" : f.Cursor,
        nextRunAt = f.NextRunAt, lastRunAt = f.LastRunAt, lastError = f.LastError, lastLines = f.LastLines, totalLines = f.TotalLines, createdAt = f.CreatedAt,
    };

    private static async Task<IResult> ListAsync(AppDbContext db, CancellationToken ct) =>
        Results.Ok((await db.Feeds.AsNoTracking().OrderBy(f => f.Name).ToListAsync(ct)).Select(View));

    private static async Task<IResult> GetAsync(Guid id, AppDbContext db, CancellationToken ct) =>
        await db.Feeds.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, ct) is { } f ? Results.Ok(View(f)) : Missing();

    /// <summary>The settings and targets asked for, checked.</summary>
    private static async Task<(FeedSpec? Spec, List<Guid>? Targets, IResult? Problem)> CheckAsync(string kind, JsonObject? json, List<Guid>? targets, AppUser me, AppDbContext db, DataQuestions data, CancellationToken ct)
    {
        FeedSpec spec;
        try
        {
            spec = FeedSpec.Read(json?.ToJsonString() ?? "{}");
        }
        catch (JsonException)
        {
            return (null, null, AuthEndpoints.Problem(400, "spec", "The settings are not ones a feed has."));
        }
        if (spec.Problem(kind) is { } problem)
        {
            return (null, null, AuthEndpoints.Problem(400, "spec", problem));
        }
        if (kind == Feed.Database && (spec.SourceId is not { } sid || await data.SourceForAsync(sid, me, ct) is null))
        {
            return (null, null, AuthEndpoints.Problem(400, "source", "Choose a data source you may use."));
        }
        var ids = (targets ?? []).Distinct().ToList();
        if (ids.Count > FeedSpec.MostTargets || await db.Pipelines.CountAsync(p => ids.Contains(p.Id), ct) != ids.Count)
        {
            return (null, null, AuthEndpoints.Problem(400, "targets", $"Choose up to {FeedSpec.MostTargets} pipelines that exist."));
        }
        return (spec, ids, null);
    }

    private static async Task<IResult> CreateAsync(SaveRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, DataQuestions data, FeedPuller puller, TimeProvider clock, Audit audit, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        var name = body.Name?.Trim();
        if (name is not { Length: > 0 and <= 100 })
        {
            return AuthEndpoints.Problem(400, "name", "A feed needs a name (at most 100 characters).");
        }
        if (await db.Feeds.AnyAsync(x => x.Name == name, ct))
        {
            return AuthEndpoints.Problem(409, "name", "A feed has that name.");
        }
        var kind = body.Kind ?? "";
        var (spec, targets, problem) = await CheckAsync(kind, body.Spec, body.Targets, me, db, data, ct);
        if (problem is not null)
        {
            return problem;
        }
        var feed = new Feed
        {
            Name = name, Kind = kind, OwnerId = me.Id, Spec = spec!.Write(), Targets = JsonSerializer.Serialize(targets), Enabled = body.Enabled ?? true,
            SecretProtected = body.Secret is { Length: > 0 } s ? puller.Protect(s) : null, CreatedAt = clock.GetUtcNow(),
            NextRunAt = kind is Feed.Http or Feed.Database ? clock.GetUtcNow() : null,
        };
        db.Feeds.Add(feed);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("feed.create", name, detail: kind);
        return Results.Ok(View(feed));
    }

    private static async Task<IResult> UpdateAsync(Guid id, SaveRequest body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, DataQuestions data, FeedPuller puller, Audit audit, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        if (await db.Feeds.SingleOrDefaultAsync(x => x.Id == id, ct) is not { } feed)
        {
            return Missing();
        }
        var name = body.Name?.Trim() ?? feed.Name;
        if (name is not { Length: > 0 and <= 100 } || await db.Feeds.AnyAsync(x => x.Name == name && x.Id != id, ct))
        {
            return AuthEndpoints.Problem(400, "name", "A feed needs a name of its own (at most 100 characters).");
        }
        var (spec, targets, problem) = await CheckAsync(feed.Kind, body.Spec ?? JsonNode.Parse(feed.Spec)!.AsObject(), body.Targets ?? FeedFanout.TargetsOf(feed), me, db, data, ct);
        if (problem is not null)
        {
            return problem;
        }
        // Another place or query: it starts again (the cursor was of the old one).
        if (body.Spec is not null && body.Spec.ToJsonString() != JsonNode.Parse(feed.Spec)!.ToJsonString())
        {
            feed.Cursor = null;
        }
        (feed.Name, feed.Spec, feed.Targets, feed.Enabled, feed.OwnerId) = (name, spec!.Write(), JsonSerializer.Serialize(targets), body.Enabled ?? feed.Enabled, me.Id);
        if (body.Secret is { } secret)
        {
            feed.SecretProtected = secret.Length == 0 ? null : puller.Protect(secret);
        }
        feed.NextRunAt = feed.Kind is Feed.Http or Feed.Database ? DateTimeOffset.UtcNow : null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("feed.update", name);
        return Results.Ok(View(feed));
    }

    private static async Task<IResult> DeleteAsync(Guid id, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (await db.Feeds.SingleOrDefaultAsync(x => x.Id == id, ct) is not { } feed)
        {
            return Missing();
        }
        db.Feeds.Remove(feed);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("feed.delete", feed.Name);
        return Results.NoContent();
    }

    private static async Task<IResult> TokenAsync(Guid id, AppDbContext db, Audit audit, CancellationToken ct)
    {
        if (await db.Feeds.SingleOrDefaultAsync(x => x.Id == id, ct) is not { } feed)
        {
            return Missing();
        }
        if (feed.Kind != Feed.Push)
        {
            return AuthEndpoints.Problem(400, "kind", "Only a feed that is pushed to has a token.");
        }
        var token = "fdt-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        feed.TokenHash = Hash(token);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("feed.token", feed.Name);
        return Results.Ok(new { token });
    }

    private static async Task<IResult> ReadAsync(Guid id, FeedWorker worker, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Feeds.AnyAsync(f => f.Id == id, ct))
        {
            return Missing();
        }
        var (lines, error) = await worker.ReadNowAsync(id, ct);
        return Results.Ok(new { lines, error });
    }

    /// <summary>A read that sends nothing and moves nothing: the first events it would bring, to see that the address, query and format are right.</summary>
    private static async Task<IResult> TestAsync(Guid id, FeedPuller puller, AppDbContext db, CancellationToken ct)
    {
        if (await db.Feeds.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, ct) is not { } feed)
        {
            return Missing();
        }
        try
        {
            var batch = await puller.PullAsync(feed, ct);
            return Results.Ok(new { lines = batch.Lines.Count, sample = batch.Lines.Take(5).Select(l => l.Length > 400 ? l[..400] + "…" : l), error = (string?)null });
        }
        catch (FeedException ex)
        {
            return Results.Ok(new { lines = 0, sample = Array.Empty<string>(), error = ex.Message });
        }
    }

    private static async Task<IResult> PushAsync(Guid id, HttpRequest request, AppDbContext db, FeedFanout fanout, CancellationToken ct)
    {
        var supplied = request.Headers["X-Feed-Token"].FirstOrDefault() ?? "";
        var feed = await db.Feeds.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (feed?.TokenHash is not { } expected || feed.Kind != Feed.Push || supplied.Length == 0
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(supplied)), Encoding.ASCII.GetBytes(expected)))
        {
            return Results.Json(new { error = "unknown feed or wrong token" }, statusCode: 401);
        }
        if (!feed.Enabled)
        {
            return Results.Json(new { error = "the feed is off" }, statusCode: 409);
        }
        if (request.ContentLength is null or > PipelineEndpoints.MostPushed)
        {
            return Results.Json(new { error = "send at most 16 MiB a call, with its length" }, statusCode: 413);
        }
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = PipelineEndpoints.MostPushed;
        }
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(ct);
        var spec = FeedSpec.Read(feed.Spec);
        if (request.ContentType?.StartsWith("text/csv", StringComparison.OrdinalIgnoreCase) == true)
        {
            spec.Format = "csv";
        }
        var (lines, note) = await fanout.SendAsync(feed, FeedReader.Parse(text, spec, null).Lines, ct);
        await db.Feeds.Where(f => f.Id == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.LastRunAt, DateTimeOffset.UtcNow)
            .SetProperty(f => f.LastLines, lines).SetProperty(f => f.TotalLines, f => f.TotalLines + lines).SetProperty(f => f.LastError, note), ct);
        return Results.Accepted(value: new { queued = lines, note });
    }
}
