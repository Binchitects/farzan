// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Diagnostics;
using System.Text.RegularExpressions;
using Llm.Api.Chat;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Api.Gateway;
using Llm.Api.Media;
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Models;

/// <summary>A 3D model as Admin → Models adds or changes it; on a change what is left out stays, and <see cref="Clear"/> empties fields.</summary>
public sealed record Model3dRequest(string? Name = null, string? Engine = null, string? Folder = null, int? GpuMb = null, int? Seconds = null, decimal? UnitPrice = null,
    string? Note = null, List<string>? Clear = null);

/// <summary>
/// Adding, changing, removing and testing the studio's 3D models (the library), and which one is the default. The studio server
/// loads the one asked for and gives the GPU back after (unused for a while, or when a chat model needs the room).
/// </summary>
public static partial class Models3dEndpoints
{
    public static void Map(RouteGroupBuilder g)
    {
        g.MapGet("/3d", ListAsync);
        g.MapPost("/3d", AddAsync);
        g.MapPatch("/3d/{name}", UpdateAsync);
        g.MapDelete("/3d/{name}", RemoveAsync);
        g.MapPost("/3d/{name}/default", DefaultAsync);
        g.MapPost("/3d/{name}/test", TestAsync);
    }

    [GeneratedRegex(@"^studio/[A-Za-z0-9][A-Za-z0-9._+-]*(/[A-Za-z0-9][A-Za-z0-9._+-]*)*$")]
    private static partial Regex SafeFolder();

    private static IResult Bad(string field, string message) => AuthEndpoints.Problem(400, field, message);

    /// <summary>The row from the request: null when it is good, else why not.</summary>
    internal static IResult? Apply(Model3d m, Model3dRequest r)
    {
        var clear = (r.Clear ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (r.Engine is { } engine)
        {
            if (Models3d.Engine(engine) is null)
            {
                return Bad("engine", $"The studio can run: {string.Join(", ", Models3d.Engines.Select(e => e.Id))}.");
            }
            m.Engine = engine;
        }
        if (r.Folder is { } folder)
        {
            var f = folder.Trim().Trim('/');
            if (!SafeFolder().IsMatch(f) || f.Split('/').Any(p => p is "." or ".."))
            {
                return Bad("folder", "Its folder in the model library, under studio/ (letters, digits and . _ + - /).");
            }
            m.Folder = f;
        }
        m.GpuMb = clear.Contains("gpuMb") ? null : r.GpuMb ?? m.GpuMb;
        m.Seconds = clear.Contains("seconds") ? null : r.Seconds ?? m.Seconds;
        m.UnitPrice = clear.Contains("unitPrice") ? null : r.UnitPrice ?? m.UnitPrice;
        m.Note = clear.Contains("note") ? null : r.Note is null ? m.Note : r.Note.Trim() is { Length: > 0 } n ? n : null;
        if (m.GpuMb is < 256 or > 262_144)
        {
            return Bad("gpuMb", "The GPU memory it takes: 256 to 262,144 MB.");
        }
        if (m.Seconds is < 1 or > 86_400)
        {
            return Bad("seconds", "How long it takes: 1 to 86,400 seconds.");
        }
        if (m.UnitPrice is < 0)
        {
            return Bad("unitPrice", "Prices cannot be negative.");
        }
        if (m.Note is { Length: > 500 })
        {
            return Bad("note", "At most 500 characters.");
        }
        return null;
    }

    private static object Row(Model3d m, string library, PriceOptions defaults) => new
    {
        m.Name, m.Engine, m.Folder, m.IsDefault, m.Note,
        engineTitle = Models3d.Engine(m.Engine)?.Title ?? m.Engine,
        colour = Models3d.Engine(m.Engine)?.Colour ?? false,
        refines = Models3d.Refines(m),
        gpuMb = new { amount = Models3d.NeedMb(m), own = m.GpuMb is not null },
        seconds = new { amount = m.Seconds ?? Models3d.Engine(m.Engine)?.Seconds ?? 0, own = m.Seconds is not null },
        unitPrice = new { unit = "model", amount = Models3d.PriceOf(m, defaults), own = m.UnitPrice is not null },
        missing = Models3d.Missing(m, library),
        test = m.TestedAt is null ? null : new { at = m.TestedAt, seconds = m.TestSeconds, faces = m.TestFaces, error = m.TestError },
    };

    private static async Task<IResult> ListAsync(AppDbContext db, IOptions<EngineOptions> engine, PriceBook prices, StudioServer studio, Operations.Modules modules, CancellationToken ct)
    {
        var library = engine.Value.LibraryDir;
        var rows = await db.Models3d.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct);
        var folders = new List<string>();
        var root = Path.Combine(library, "studio");
        if (Directory.Exists(root))
        {
            folders.AddRange(Directory.EnumerateDirectories(root).Select(d => "studio/" + Path.GetFileName(d)).Order(StringComparer.Ordinal));
        }
        var has = await modules.HasAsync("studio", ct) ? await studio.HealthAsync(ct) : null;
        return Results.Ok(new
        {
            studio = await modules.HasAsync("studio", ct) ? (has is null ? "not answering" : "running") : "off",
            freeMb = has?.FreeMb,
            engines = Models3d.Engines.Select(e => new { e.Id, e.Title, e.Files, e.GpuMb, e.Seconds, e.Colour, e.Refines, available = has is null || (has.Engines3d ?? []).Contains(e.Id) }),
            folders,
            models = rows.Select(m => Row(m, library, prices.Defaults)),
        });
    }

    private static async Task<IResult> AddAsync(Model3dRequest body, AppDbContext db, ChatModels gatewayModels, ModelCatalog catalog, IOptions<EngineOptions> engine, Audit audit, CancellationToken ct)
    {
        var name = (body.Name ?? "").Trim();
        if (ModelCatalog.CheckName(name) is { } bad)
        {
            return Bad("name", bad);
        }
        if (body.Engine is null || body.Folder is null)
        {
            return Bad(body.Engine is null ? "engine" : "folder", "A 3D model needs its engine and its folder in the library.");
        }
        var taken = (await gatewayModels.AllAsync(ct)).Select(m => m.Name).Concat(await db.LocalModels.Select(m => m.Name).ToListAsync(ct))
            .Concat(await db.MediaModels.Select(m => m.Name).ToListAsync(ct)).Concat(await db.Models3d.Select(m => m.Name).ToListAsync(ct))
            .Concat([StudioServer.CutoutModel, StudioServer.VoiceModel, StudioServer.MusicModel]);
        if (taken.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return AuthEndpoints.Problem(409, "exists", $"There is already a model named {name}.");
        }
        var model = new Model3d { Name = name, Engine = body.Engine, Folder = body.Folder };
        if (Apply(model, body) is { } problem)
        {
            return problem;
        }
        // The first that makes models is the default; a refiner never is.
        model.IsDefault = !Models3d.Refines(model) && !await db.Models3d.AnyAsync(m => m.IsDefault, ct);
        db.Models3d.Add(model);
        await db.SaveChangesAsync(ct);
        await catalog.SyncGatewayAsync(ct);
        await audit.WriteAsync("model.add", name, detail: "3d");
        return Results.Created($"/api/admin/models/3d/{name}", new { warning = Warning(model, engine.Value.LibraryDir) });
    }

    private static async Task<IResult> UpdateAsync(string name, Model3dRequest body, AppDbContext db, ModelCatalog catalog, IOptions<EngineOptions> engine, Audit audit, CancellationToken ct)
    {
        if (await db.Models3d.SingleOrDefaultAsync(m => m.Name == name, ct) is not { } model)
        {
            return Results.NotFound();
        }
        var refined = Models3d.Refines(model);
        if (Apply(model, body) is { } problem)
        {
            return problem;
        }
        if (Models3d.Refines(model) != refined)
        {
            return Bad("engine", "A model that makes 3D models does not become one that refines them, or the other way: add it as another one.");
        }
        // What was tested is no longer what runs.
        if (body.Engine is not null || body.Folder is not null)
        {
            model.TestedAt = null;
            model.TestSeconds = model.TestFaces = null;
            model.TestError = null;
        }
        model.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await catalog.SyncGatewayAsync(ct);
        await audit.WriteAsync("model.edit", name, detail: "3d");
        return Results.Ok(new { warning = Warning(model, engine.Value.LibraryDir) });
    }

    private static string? Warning(Model3d m, string library) =>
        Models3d.Missing(m, library) is { Count: > 0 } missing ? $"Not in the library yet: {string.Join(", ", missing)}. It cannot run until they are." : null;

    private static async Task<IResult> RemoveAsync(string name, AppDbContext db, ModelCatalog catalog, Audit audit, CancellationToken ct)
    {
        if (await db.Models3d.SingleOrDefaultAsync(m => m.Name == name, ct) is not { } model)
        {
            return Results.NotFound();
        }
        // Its files stay in the library. The default goes to the next one by name.
        db.Models3d.Remove(model);
        await db.SaveChangesAsync(ct);
        if (model.IsDefault && (await db.Models3d.OrderBy(m => m.Name).ToListAsync(ct)).FirstOrDefault(m => !Models3d.Refines(m)) is { } next)
        {
            next.IsDefault = true;
            await db.SaveChangesAsync(ct);
        }
        await catalog.SyncGatewayAsync(ct);
        await audit.WriteAsync("model.remove", name, detail: "3d");
        return Results.Ok(new { });
    }

    private static async Task<IResult> DefaultAsync(string name, AppDbContext db, ModelCatalog catalog, Audit audit, CancellationToken ct)
    {
        if (await db.Models3d.AsNoTracking().SingleOrDefaultAsync(m => m.Name == name, ct) is not { } model)
        {
            return Results.NotFound();
        }
        if (Models3d.Refines(model))
        {
            return AuthEndpoints.Problem(409, "refines", $"{name} refines 3D models already made: it cannot be the default that makes them.");
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Models3d.Where(m => m.IsDefault && m.Name != name).ExecuteUpdateAsync(s => s.SetProperty(m => m.IsDefault, false), ct);
        await db.Models3d.Where(m => m.Name == name).ExecuteUpdateAsync(s => s.SetProperty(m => m.IsDefault, true), ct);
        await tx.CommitAsync(ct);
        await catalog.SyncGatewayAsync(ct);
        await audit.WriteAsync("model.edit", name, detail: "3d default");
        return Results.Ok(new { });
    }

    /// <summary>
    /// A small model made of a plain test picture (a lit ball), with its files, the studio server and the GPU turn a real one has:
    /// how long it took, how many faces came out, or why not. The chat model leaves the GPU for it as for any studio work.
    /// </summary>
    private static async Task<IResult> TestAsync(string name, AppDbContext db, StudioServer studio, GpuShare gpu, IOptions<EngineOptions> engine, Operations.Modules modules,
        TimeProvider clock, Audit audit, CancellationToken ct)
    {
        if (await db.Models3d.SingleOrDefaultAsync(m => m.Name == name, ct) is not { } model)
        {
            return Results.NotFound();
        }
        if (!await modules.HasAsync("studio", ct))
        {
            return AuthEndpoints.Problem(409, "studio", "The studio server does not run here (the studio module).");
        }
        if (Models3d.Missing(model, engine.Value.LibraryDir) is { Count: > 0 } missing)
        {
            return AuthEndpoints.Problem(409, "files", $"Not in the library yet: {string.Join(", ", missing)}.");
        }
        var health = await studio.HealthAsync(ct);
        if (health is null)
        {
            return AuthEndpoints.Problem(503, "studio", "The studio server does not answer.");
        }
        var kind = Models3d.KindOf(model);
        var watch = Stopwatch.StartNew();
        int? faces = null;
        string? error = null;
        try
        {
            await using var hold = await gpu.HoldStudioAsync(model.Name, health.Loaded.Contains(kind) ? 0 : Models3d.NeedMb(model), async c => (await studio.HealthAsync(c))?.FreeMb, studio.UnloadAsync, ct);
            faces = (Models3d.Refines(model) ? await studio.Refine3dAsync(TestShape(), TestPicture(), model, 5_000, ct) : await studio.Model3dAsync(TestPicture(), model, 5_000, ct)).Faces;
        }
        catch (Exception ex) when (ex is SdServer.SdException or HttpRequestException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            error = ex.Message.Length > 480 ? ex.Message[..480] : ex.Message;
        }
        model.TestedAt = clock.GetUtcNow();
        model.TestSeconds = (int)Math.Ceiling(watch.Elapsed.TotalSeconds);
        model.TestFaces = faces;
        model.TestError = error;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("model.test", name, detail: "3d");
        return Results.Ok(new { ok = error is null, seconds = model.TestSeconds, faces, error });
    }

    private static readonly int[] Least = [-1, -1, -1], Most = [1, 1, 1], First = [0];

    /// <summary>The same ball as a 3D model (GLB), its sides flat: what a refiner is tested on.</summary>
    internal static byte[] TestShape()
    {
        const int around = 24, down = 12;
        using var bin = new MemoryStream();
        using var w = new BinaryWriter(bin);
        for (var y = 0; y <= down; y++)
        {
            for (var x = 0; x <= around; x++)
            {
                var (a, b) = (Math.PI * y / down, 2 * Math.PI * x / around);
                w.Write((float)(Math.Sin(a) * Math.Cos(b)));
                w.Write((float)Math.Cos(a));
                w.Write((float)(-Math.Sin(a) * Math.Sin(b)));
            }
        }
        var points = (down + 1) * (around + 1);
        for (var y = 0; y < down; y++)
        {
            for (var x = 0; x < around; x++)
            {
                var at = y * (around + 1) + x;
                foreach (var i in (ReadOnlySpan<int>)[at, at + around + 1, at + 1, at + 1, at + around + 1, at + around + 2])
                {
                    w.Write((ushort)i);
                }
            }
        }
        w.Flush();
        var corners = down * around * 6;
        var json = System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new
        {
            asset = new { version = "2.0" }, scene = 0, scenes = new[] { new { nodes = First } }, nodes = new[] { new { mesh = 0 } },
            meshes = new[] { new { primitives = new[] { new { attributes = new { POSITION = 0 }, indices = 1 } } } },
            accessors = new object[]
            {
                new { bufferView = 0, componentType = 5126, count = points, type = "VEC3", min = Least, max = Most },
                new { bufferView = 1, componentType = 5123, count = corners, type = "SCALAR" },
            },
            bufferViews = new[] { new { buffer = 0, byteOffset = 0, byteLength = points * 12 }, new { buffer = 0, byteOffset = points * 12, byteLength = corners * 2 } },
            buffers = new[] { new { byteLength = bin.Length } },
        }));
        // Each of a GLB's two parts ends at a multiple of four bytes: the words with spaces, the numbers with zeros.
        var (words, numbers) = ((json.Length + 3) / 4 * 4, ((int)bin.Length + 3) / 4 * 4);
        using var glb = new MemoryStream();
        using var g = new BinaryWriter(glb);
        g.Write("glTF"u8);
        g.Write(2);
        g.Write(12 + 8 + words + 8 + numbers);
        g.Write(words);
        g.Write("JSON"u8);
        g.Write(json);
        g.Write(Enumerable.Repeat((byte)' ', words - json.Length).ToArray());
        g.Write(numbers);
        g.Write("BIN\0"u8);
        g.Write(bin.ToArray());
        g.Write(new byte[numbers - (int)bin.Length]);
        g.Flush();
        return glb.ToArray();
    }

    /// <summary>A ball lit from above and the left, on a transparent ground: one plain object for any engine.</summary>
    internal static byte[] TestPicture()
    {
        const int side = 256;
        var rgba = new byte[side * side * 4];
        for (var y = 0; y < side; y++)
        {
            for (var x = 0; x < side; x++)
            {
                double dx = (x - side / 2.0) / 96, dy = (y - side / 2.0) / 96, r2 = dx * dx + dy * dy;
                if (r2 > 1)
                {
                    continue;
                }
                var lit = Math.Clamp(0.25 + 0.75 * Math.Max(0, -0.5 * dx - 0.5 * dy + 0.7 * Math.Sqrt(1 - r2)), 0, 1);
                var at = (y * side + x) * 4;
                (rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]) = ((byte)(210 * lit), (byte)(60 * lit), (byte)(50 * lit), 255);
            }
        }
        return Png.Encode(new Png.Image(side, side, rgba));
    }
}
