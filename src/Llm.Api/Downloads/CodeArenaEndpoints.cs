// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Access;
using Llm.Api.Identity;
using Llm.Core.Access;

namespace Llm.Api.Downloads;

/// <summary>
/// Arena as Code Arena's update server. /api/downloads/code-arena is what Code Arena asks (at start and daily) and takes
/// its new builds from: the published version, each system's size and SHA-256; 404 while none is published. Public: a build
/// holds no data and does nothing without a person's key. /api/admin/code-arena adds, publishes and removes versions.
/// </summary>
public static class CodeArenaEndpoints
{
    public static void MapCodeArenaDownloads(IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/downloads/code-arena").AllowAnonymous("Public builds of Code Arena: nothing private.");
        g.MapGet("", (CodeArenaReleases releases) => releases.Offered() is { Release: var r, Signature: var by }
            ? Results.Ok(new
            {
                // There only when signed: Code Arena then checks its build against the signed list and the CA.
                signature = by,
                version = r.Version,
                builds = r.Builds.Select(b => new
                {
                    rid = b.Rid,
                    system = CodeArenaReleases.Systems.First(s => s.Rid == b.Rid).System,
                    size = b.Size,
                    sha256 = b.Sha256,
                    ide = b.IdeSha256 is null ? null : new { size = b.IdeSize, sha256 = b.IdeSha256 },
                    package = b.Package,
                    packageSize = b.PackageSize,
                    packageSha256 = b.PackageSha256,
                }),
            })
            : NoBuilds());
        // For a page: what is offered, answered 200 even with nothing (the feed above is 404 then, which Code Arena reads as "ask GitHub").
        g.MapGet("/available", (CodeArenaReleases releases) =>
        {
            var offered = releases.Offered();
            return Results.Ok(new
            {
                version = offered?.Release.Version,
                builds = (offered?.Release.Builds ?? []).Select(b => new { rid = b.Rid, system = CodeArenaReleases.Systems.First(s => s.Rid == b.Rid).System }),
            });
        });
        g.MapGet("/SHA256SUMS", (CodeArenaReleases releases) => SendSignature(releases, "SHA256SUMS", "text/plain"));
        g.MapGet("/SHA256SUMS.sig", (CodeArenaReleases releases) => SendSignature(releases, "SHA256SUMS.sig", "application/octet-stream"));
        g.MapGet("/code-signing.crt", (CodeArenaReleases releases) => SendSignature(releases, "code-signing.crt", "application/x-pem-file"));
        g.MapGet("/{rid}", (string rid, CodeArenaReleases releases) => Send(releases, rid, "program"));
        g.MapGet("/{rid}/ide", (string rid, CodeArenaReleases releases) => Send(releases, rid, "ide"));
        g.MapGet("/{rid}/package", (string rid, CodeArenaReleases releases) => Send(releases, rid, "package"));

        var a = app.MapGroup("/api/admin/code-arena").RequirePermission(Permissions.SettingsManage);
        a.MapGet("", (CodeArenaReleases releases) =>
        {
            var signing = releases.Signing;
            return Results.Ok(new
            {
                signing,
                releases = releases.All().Select(r => new { r.Version, r.Published, r.Added, r.Builds, signed = signing ? releases.Covered(r).Builds.Select(b => b.Rid) : [] }),
                systems = CodeArenaReleases.Systems.Select(s => new { rid = s.Rid, system = s.System }),
            });
        });
        a.MapPut("/packages/{name}", UploadAsync);
        a.MapPut("/published", async (Publish body, CodeArenaReleases releases, Audit audit, CancellationToken ct) => await Tried(async () =>
        {
            await releases.PublishAsync(body.Version, ct);
            await audit.WriteAsync(body.Version is null ? "codearena.unpublish" : "codearena.publish", body.Version);
            return Results.NoContent();
        }));
        a.MapDelete("/versions/{version}", async (string version, CodeArenaReleases releases, Audit audit, CancellationToken ct) => await Tried(async () =>
        {
            await releases.DeleteAsync(version, ct);
            await audit.WriteAsync("codearena.remove", version);
            return Results.NoContent();
        }));
    }

    public sealed record Publish(string? Version);

    private static IResult NoBuilds() => Results.NotFound(new { error = "This Arena serves no Code Arena builds." });

    private static IResult Send(CodeArenaReleases releases, string rid, string what) =>
        releases.Offered() is { Release: var r } && r.Builds.Any(b => b.Rid == rid) && releases.PathOf(r.Version, rid, what) is { } path
            ? Results.File(path, "application/octet-stream", Path.GetFileName(path), enableRangeProcessing: true)
            : NoBuilds();

    private static IResult SendSignature(CodeArenaReleases releases, string name, string type) =>
        releases.Offered() is { Release: var r, Signature: not null } && releases.SignatureFile(r.Version, name) is { } path ? Results.File(path, type) : NoBuilds();

    private static async Task<IResult> UploadAsync(string name, HttpRequest request, CodeArenaReleases releases, Audit audit, CancellationToken ct)
    {
        if (request.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = CodeArenaReleases.MostPackage + 1024;
        }
        return await Tried(async () =>
        {
            var release = await releases.AddAsync(name, request.Body, ct);
            await audit.WriteAsync("codearena.upload", name);
            return Results.Ok(release);
        });
    }

    private static async Task<IResult> Tried(Func<Task<IResult>> act)
    {
        try
        {
            return await act();
        }
        catch (CodeArenaReleaseException e)
        {
            return Results.Json(new { error = e.Message }, statusCode: e.Status);
        }
    }
}
