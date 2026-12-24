// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net.Http.Json;
using Llm.Api.Access;
using System.Security.Claims;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Models;

/// <param name="Models">The repository's models to download, by name (a split model's parts come together; a vision projector is a model too).</param>
/// <param name="Files">Or its files by path: a picture or video model's diffusion model, text encoders and decoder.</param>
/// <param name="Snapshot">Or its snapshot for vLLM: the safetensors, config and tokenizer, into hf/ORG/REPO@REVISION.</param>
/// <param name="As">
/// Or the repository as what it is: "3d" (a 3D model with every file its engine needs, into its own folder under studio/), "whole"
/// (its weights and settings kept in the library, for what nothing here runs yet); or <paramref name="Files"/> as "upscaler" or "lora".
/// </param>
public sealed record HfDownloadRequest(string Repo, string[]? Models = null, string[]? Files = null, bool Snapshot = false,
    string? As = null);

/// <summary>A speech model for the speech server to fetch: its id there (a Hugging Face repository).</summary>
public sealed record SpeechDownloadRequest(string Id);

/// <summary>Admin → Models → Hugging Face: find a model of any type, see its files, what can be done with it here and whether it fits, download them into the library.</summary>
public static class HuggingFaceEndpoints
{
    public static void MapHuggingFace(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/models/hf").RequirePermissions(Llm.Core.Access.Permissions.ModelsRead, Llm.Core.Access.Permissions.ModelsManage, new Dictionary<string, string>
        {
            ["POST /api/admin/models/hf/downloads"] = Llm.Core.Access.Permissions.ModelsDownload,
            ["POST /api/admin/models/hf/downloads/{id:guid}/pause"] = Llm.Core.Access.Permissions.ModelsDownload,
            ["POST /api/admin/models/hf/downloads/{id:guid}/resume"] = Llm.Core.Access.Permissions.ModelsDownload,
            ["DELETE /api/admin/models/hf/downloads/{id:guid}"] = Llm.Core.Access.Permissions.ModelsDownload,
            ["POST /api/admin/models/hf/speech"] = Llm.Core.Access.Permissions.ModelsDownload,
        });
        g.MapGet("/kinds", () => Results.Ok(HfKinds.All.Select(k => new { k.Id, k.Group, k.Label, k.About, k.Examples })));
        g.MapGet("/search", SearchAsync);
        g.MapGet("/repo", RepoAsync);
        g.MapGet("/downloads", ListAsync);
        g.MapPost("/downloads", StartAsync);
        g.MapPost("/downloads/{id:guid}/pause", PauseAsync);
        g.MapPost("/downloads/{id:guid}/resume", ResumeAsync);
        g.MapDelete("/downloads/{id:guid}", RemoveAsync);
        g.MapGet("/speech", SpeechRegistryAsync);
        g.MapPost("/speech", SpeechDownloadAsync);
    }

    private static async Task<IResult> Try(Func<Task<IResult>> call)
    {
        try
        {
            return await call();
        }
        catch (HuggingFaceException ex)
        {
            return AuthEndpoints.Problem(ex.Status, "huggingface", ex.Message);
        }
    }

    /// <param name="kind">A type of <see cref="HfKinds"/>; everything when none is named.</param>
    /// <param name="q">Words, or none for the type's first ones.</param>
    private static Task<IResult> SearchAsync(string? q, string? kind, string? order, int? limit, HuggingFace hf, CancellationToken ct) => Try(async () =>
    {
        if (HfKinds.Find(kind ?? "any") is not { } of)
        {
            return AuthEndpoints.Problem(400, "kind", $"The type is one of: {string.Join(", ", HfKinds.All.Select(k => k.Id))}.");
        }
        if (order is not null && !HuggingFace.Orders.Contains(order))
        {
            return AuthEndpoints.Problem(400, "order", $"The order is one of: {string.Join(", ", HuggingFace.Orders)}.");
        }
        return (q ?? "").Trim() is { Length: not 1 and <= 200 } words
            ? Results.Ok(await hf.SearchAsync(of, words, ct, order ?? "downloads", Math.Clamp(limit ?? 30, 10, 100)))
            : AuthEndpoints.Problem(400, "query", "Search for two letters or more, e.g. qwen3 or triposg; or for nothing, to see the first ones.");
    });

    /// <summary>What can be done here with a repository that is not a chat, picture or video model, in a sentence; null when its files say it.</summary>
    private static (string State, string Text)? Here(HfRepo repo, Plan3d? plan)
    {
        var uses = ModelUses.Of(repo.Id, repo.PipelineTag, repo.Tags ?? []).Select(u => u.Id).ToHashSet();
        var engines = string.Join(" and ", Models3d.Makers.Select(e => e.Title.Split(' ')[0]));
        return plan is not null ? ("runs", $"The studio runs it with its {plan.Engine.Title.Split(' ')[0]} engine: download it, then add it under 3D models.")
            : uses.Contains("make3d") ? ("none", $"The studio has no engine for this 3D model: it runs models in the format of {engines}. Its files can be kept in the library.")
            : uses.Contains("refine3d") ? ("none", $"The studio has no engine for this refiner: it refines with {string.Join(" and ", Models3d.Engines.Where(e => e.Refines).Select(e => e.Title.Split(' ')[0]))}, and paints with none yet. Its files can be kept in the library.")
            : uses.Contains("upscaler") ? ("part", "The picture server enlarges with upscalers of the ESRGAN family. Download one as an upscaler to put it with the others.")
            : uses.Contains("lora") ? ("part", "An addition to a picture or video model, for the model it was made for. Download it as a LoRA to use it in the Media Builder Graph.")
            : uses.Contains("controlnet") ? ("none", "The picture server does not load ControlNets here. Its files can be kept in the library.")
            : uses.Contains("cutout") ? ("none", "The studio cuts out and finds things with its own models (BiRefNet, CLIPSeg); this one is not one it runs. Its files can be kept in the library.")
            : uses.Contains("music") ? ("none", "The studio makes music with ACE-Step 1; this one is not one it runs. Its files can be kept in the library.")
            : uses.Contains("speech") || uses.Contains("transcription") ? ("part", "The speech server runs the models of its own list: look for it under Speech server. Its files can be kept in the library.")
            : null;
    }

    /// <summary>A repository's GGUF models, each with whether it is in the library already, and the machine's room for models to judge the fit by.</summary>
    private static Task<IResult> RepoAsync(string? id, HuggingFace hf, ModelDownloads downloads, HardwareProbe hardware, CancellationToken ct) => Try(async () =>
    {
        var repo = await hf.RepoAsync((id ?? "").Trim(), ct);
        var hw = await hardware.GetAsync(ct);
        var probe = new ModelDownload { Repo = repo.Id, Revision = repo.Sha, Dir = repo.Id, CreatedBy = "" };
        var plan = await Models3d.PlanAsync(repo, hf, ct);
        var here = Here(repo, plan);
        var whole = HuggingFace.WholeOf(repo.Files ?? []);
        bool There(ModelDownload d, string path, long size) => downloads.PathOf(d, path) is { } p && File.Exists(p) && new FileInfo(p).Length == size;
        var snapshotProbe = new ModelDownload { Repo = repo.Id, Revision = repo.Sha, Dir = HuggingFace.SnapshotDir(repo.Id, repo.Sha), CreatedBy = "" };
        return Results.Ok(new
        {
            repo.Id, repo.Sha, repo.Gated, repo.License, repo.Architecture, repo.Parameters, repo.Context, repo.Downloads, repo.Likes, repo.LastModified,
            gpuForModels = hw?.GpuForModels, ramForModels = hw?.RamForModels, repo.PipelineTag,
            uses = ModelUses.Of(repo.Id, repo.PipelineTag, repo.Tags ?? []),
            here = here is { } h ? new { state = h.State, text = h.Text } : null,
            // As a 3D model: its engine, every file that needs (from other repositories too), and its folder.
            model3d = plan is null ? null : new
            {
                engine = plan.Engine.Id, title = plan.Engine.Title, plan.Folder, plan.Size, files = plan.Parts.Sum(p => p.Files.Count), plan.Engine.GpuMb, plan.Engine.Seconds,
                from = plan.Parts.Select(p => p.Repo),
                inLibrary = plan.Parts.All(p => p.Files.All(f => There(new ModelDownload { Repo = p.Repo, Revision = p.Revision, Dir = plan.Folder, CreatedBy = "" }, f.Target ?? f.Path, f.Size))),
            },
            // Taken whole, for what nothing here runs yet: its weights and settings, no code.
            whole = whole.Count == 0 ? null : new { size = whole.Sum(f => f.Size), files = whole.Count, path = repo.Id, inLibrary = whole.All(f => There(probe, f.Path, f.Size)) },
            models = repo.Models.Select(m => new
            {
                m.Name, m.Quant, m.Size, m.Projector, parts = m.Files.Count,
                inLibrary = m.Files.All(f => downloads.PathOf(probe, f.Path) is { } p && File.Exists(p) && new FileInfo(p).Length == f.Size),
                path = $"{repo.Id}/{m.Files[0].Path}",
            }),
            // Its snapshot for vLLM, with its size before anything is downloaded (what it leaves out, too), and whether the library has it.
            snapshot = repo.Snapshot is { } snap ? new
            {
                snap.Size, snap.Skipped, files = snap.Files.Count, path = HuggingFace.SnapshotDir(repo.Id, repo.Sha),
                inLibrary = snap.Files.All(f => downloads.PathOf(snapshotProbe, f.Path) is { } p && File.Exists(p) && new FileInfo(p).Length == f.Size),
            } : null,
            // Every file a picture or video model may be made of, with the role its name suggests.
            files = repo.Weights.Select(f => new
            {
                f.Path, f.Size, role = MediaModelEndpoints.RoleOf(f.Path), library = $"{repo.Id}/{f.Path}",
                inLibrary = downloads.PathOf(probe, f.Path) is { } p && File.Exists(p) && new FileInfo(p).Length == f.Size,
            }),
        });
    });

    private static async Task<IResult> ListAsync(AppDbContext db, ModelDownloads downloads, CancellationToken ct)
    {
        var rows = await db.ModelDownloads.AsNoTracking().OrderByDescending(d => d.CreatedAt).Take(50).ToListAsync(ct);
        return Results.Ok(rows.Select(d => View(d, downloads)));
    }

    private static object View(ModelDownload d, ModelDownloads downloads)
    {
        var live = downloads.Now(d.Id);
        return new
        {
            d.Id, d.Kind, d.Repo, d.Revision, d.State, bytes = live?.Bytes ?? d.Bytes, d.Total, speed = live?.Speed, d.Error, d.CreatedBy, d.CreatedAt, d.FinishedAt,
            // A snapshot for vLLM and SGLang is added as a model by its folder, not one of its files.
            snapshot = d.Dir.StartsWith("hf/", StringComparison.Ordinal) ? d.Dir : null,
            // A 3D model is added by its engine and folder; a file for another part of the studio (or an upscaler) is not added at all.
            model3d = Models3d.EngineOf(d) is { } e ? new { engine = e.Id, folder = d.Dir, name = d.Repo.Split('/')[^1] } : null,
            part = d.Dir is MediaModels.UpscalerDir or MediaModels.LoraDir || d.Dir.StartsWith("studio/", StringComparison.Ordinal),
            files = d.Files.Select(f => new { f.Path, f.Size, library = $"{d.Dir}/{f.Target ?? f.Path}" }),
        };
    }

    private static Task<IResult> StartAsync(HfDownloadRequest body, ClaimsPrincipal p, AppDbContext db, HuggingFace hf, ModelDownloads downloads, Audit audit,
        CancellationToken ct) => Try(async () =>
    {
        var repo = await hf.RepoAsync((body.Repo ?? "").Trim(), ct);
        var chosen = repo.Models.Where(m => (body.Models ?? []).Contains(m.Name)).ToList();
        var files = repo.Weights.Where(f => (body.Files ?? []).Contains(f.Path)).ToList();
        var by = p.Identity?.Name ?? "admin";
        ModelDownload New(string dir, IEnumerable<HfFile> of, Func<HfFile, string?>? target = null) => new()
        {
            Repo = repo.Id, Revision = repo.Sha, Dir = dir, CreatedBy = by,
            Files = [.. of.Select(f => new DownloadFile { Path = f.Path, Target = target?.Invoke(f), Size = f.Size, Sha256 = f.Sha256 })],
        };
        var named = chosen.Count == (body.Models ?? []).Distinct().Count() && files.Count == (body.Files ?? []).Distinct().Count();
        List<ModelDownload> rows;
        string detail;
        if (body.Snapshot)
        {
            // A snapshot for vLLM: its own folder at this revision, never mixed with the GGUF files of the same repository.
            if (repo.Snapshot is not { } snap || chosen.Count + files.Count > 0)
            {
                return AuthEndpoints.Problem(400, "snapshot", repo.Snapshot is null
                    ? "This repository has no safetensors weights with a config.json: vLLM cannot load it. Choose its GGUF files for llama.cpp instead."
                    : "Download a snapshot alone, without models or files.");
            }
            rows = [New(HuggingFace.SnapshotDir(repo.Id, repo.Sha), snap.Files)];
            detail = $"snapshot {rows[0].Dir}";
        }
        else if (body.As is "3d" or "whole")
        {
            if (chosen.Count + files.Count > 0)
            {
                return AuthEndpoints.Problem(400, "files", "It is downloaded as a whole: name no files.");
            }
            if (body.As == "whole")
            {
                if (HuggingFace.WholeOf(repo.Files ?? []) is not { Count: > 0 } whole)
                {
                    return AuthEndpoints.Problem(400, "files", "This repository has no weights or settings to keep.");
                }
                rows = [New(repo.Id, whole)];
                detail = $"whole, {whole.Count} files";
            }
            else
            {
                if (await Models3d.PlanAsync(repo, hf, ct) is not { } plan)
                {
                    return AuthEndpoints.Problem(400, "as", $"The studio has no engine for this repository: it runs 3D models in the format of {string.Join(" and ", Models3d.Engines.Select(e => e.Title.Split(' ')[0]))}.");
                }
                rows = [.. plan.Parts.Select(x => new ModelDownload { Repo = x.Repo, Revision = x.Revision, Dir = plan.Folder, Files = [.. x.Files], CreatedBy = by })];
                detail = $"3D model {plan.Folder} ({plan.Engine.Id})";
            }
        }
        else if (body.As is "upscaler" or "lora")
        {
            var (kept, called) = body.As == "lora" ? (MediaModels.LoraDir, "LoRA") : (MediaModels.UpscalerDir, "upscaler");
            if (!named || files.Count == 0 || chosen.Count > 0)
            {
                return AuthEndpoints.Problem(400, "files", $"Choose the {called}'s file (by path).");
            }
            rows = [New(kept, files, f => Path.GetFileName(f.Path))];
            // They share one folder: another repository's file of the same name is not written over.
            if (rows[0].Files.FirstOrDefault(f => downloads.PathOf(rows[0], f) is { } at && File.Exists(at) && new FileInfo(at).Length != f.Size) is { } taken)
            {
                return AuthEndpoints.Problem(409, "exists", $"There is another {called} named {taken.Target} in the library.");
            }
            detail = $"{called} {string.Join(", ", files.Select(f => f.Path))}";
        }
        else if (body.As is not null)
        {
            return AuthEndpoints.Problem(400, "as", "It is downloaded as 3d, whole, lora or upscaler; or name its models or files.");
        }
        else
        {
            if (chosen.Count + files.Count == 0 || !named)
            {
                return AuthEndpoints.Problem(400, "models", "Choose models or files this repository has (by name or path).");
            }
            rows = [New(repo.Id, chosen.SelectMany(m => m.Files).Concat(files).DistinctBy(f => f.Path))];
            detail = string.Join(", ", chosen.Select(m => m.Name).Concat(files.Select(f => f.Path)));
        }
        if (rows.Any(d => d.Files.Any(f => downloads.PathOf(d, f) is null)))
        {
            return AuthEndpoints.Problem(400, "path", "A file of this repository would land outside the model library.");
        }
        foreach (var d in rows)
        {
            d.Total = d.Files.Sum(f => f.Size);
            var open = await db.ModelDownloads.Where(x => x.Repo == d.Repo && x.Dir == d.Dir && x.State != "done").ToListAsync(ct);
            if (open.Any(x => x.Files.Select(f => f.Path).Intersect(d.Files.Select(f => f.Path)).Any()))
            {
                return AuthEndpoints.Problem(409, "exists", "These files have a download already: let it run, resume it, or remove it first.");
            }
        }
        // Whole files present already are not counted; the disk must keep room to spare.
        var needed = rows.Sum(d => d.Files.Sum(f => downloads.PathOf(d, f) is { } path && File.Exists(path) && new FileInfo(path).Length == f.Size ? 0 : f.Size));
        Directory.CreateDirectory(downloads.Root);
        var free = new DriveInfo(Path.GetFullPath(downloads.Root)).AvailableFreeSpace;
        if (needed + ModelDownloads.SpareBytes > free)
        {
            return AuthEndpoints.Problem(409, "space", $"The library's disk has {Gb(free)} free, and this needs {Gb(needed)} (and {Gb(ModelDownloads.SpareBytes)} to spare).");
        }
        db.ModelDownloads.AddRange(rows);
        await db.SaveChangesAsync(ct);
        downloads.Wake();
        await audit.WriteAsync("model.download", repo.Id, detail: $"{detail} ({Gb(rows.Sum(d => d.Total))})");
        return Results.Created($"/api/admin/models/hf/downloads/{rows[0].Id}", View(rows[0], downloads));
    });

    private static async Task<IResult> PauseAsync(Guid id, AppDbContext db, ModelDownloads downloads, CancellationToken ct)
    {
        if (await db.ModelDownloads.SingleOrDefaultAsync(d => d.Id == id, ct) is not { } d)
        {
            return Results.NotFound();
        }
        if (d.State is not ("queued" or "running"))
        {
            return AuthEndpoints.Problem(409, "state", "Only a download waiting or running can be paused.");
        }
        d.State = "paused";
        await db.SaveChangesAsync(ct);
        downloads.Stop(id);
        return Results.NoContent();
    }

    private static async Task<IResult> ResumeAsync(Guid id, AppDbContext db, ModelDownloads downloads, CancellationToken ct)
    {
        if (await db.ModelDownloads.SingleOrDefaultAsync(d => d.Id == id, ct) is not { } d)
        {
            return Results.NotFound();
        }
        if (d.State is not ("paused" or "failed"))
        {
            return AuthEndpoints.Problem(409, "state", "Only a paused or failed download goes on.");
        }
        d.State = "queued";
        d.Error = null;
        await db.SaveChangesAsync(ct);
        downloads.Wake();
        return Results.NoContent();
    }

    /// <summary>Forgets a download; what it left half done goes, the files it finished stay in the library.</summary>
    private static async Task<IResult> RemoveAsync(Guid id, AppDbContext db, ModelDownloads downloads, Audit audit, CancellationToken ct)
    {
        if (await db.ModelDownloads.SingleOrDefaultAsync(d => d.Id == id, ct) is not { } d)
        {
            return Results.NotFound();
        }
        db.ModelDownloads.Remove(d);
        await db.SaveChangesAsync(ct);
        downloads.Stop(id);
        // The run lets go of its files once stopped.
        await Task.Delay(200, ct);
        downloads.Discard(d);
        await audit.WriteAsync("model.download_remove", d.Repo, detail: d.State);
        return Results.NoContent();
    }

    /// <summary>The models the speech server can fetch (its registry), of a task: text-to-speech or automatic-speech-recognition.</summary>
    private static async Task<IResult> SpeechRegistryAsync(string? task, IHttpClientFactory http, CancellationToken ct)
    {
        try
        {
            var url = $"{MediaModels.AudioUrl}/v1/registry" + (task is { Length: > 0 } t ? $"?task={Uri.EscapeDataString(t)}" : "");
            var list = await http.CreateClient(MediaControl.Client).GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>(url, ct);
            var have = await http.CreateClient(MediaControl.Client).GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>($"{MediaModels.AudioUrl}/v1/models", ct);
            var present = (have?["data"] as System.Text.Json.Nodes.JsonArray ?? []).Select(m => m?["id"]?.ToString()).OfType<string>().ToHashSet(StringComparer.Ordinal);
            return Results.Ok((list?["data"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>().Select(m => new
            {
                id = m["id"]?.ToString(), task = m["task"]?.ToString(),
                language = (m["language"] as System.Text.Json.Nodes.JsonArray)?.Select(x => x?.ToString()).OfType<string>().ToList(),
                downloaded = present.Contains(m["id"]?.ToString() ?? ""),
            }).Where(m => m.id is not null));
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            return AuthEndpoints.Problem(503, "speech", "The speech server did not answer: its registry cannot be listed now.");
        }
    }

    /// <summary>Asks the speech server to fetch a model: a download like the others (Admin -> Models -> Downloads), one at a time.</summary>
    private static async Task<IResult> SpeechDownloadAsync(SpeechDownloadRequest body, ClaimsPrincipal p, AppDbContext db, ModelDownloads downloads, Audit audit, CancellationToken ct)
    {
        var id = (body.Id ?? "").Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, @"^[A-Za-z0-9][\w.-]*/[\w.-]+$"))
        {
            return AuthEndpoints.Problem(400, "id", "A speech model's id is owner/name, as the speech server's registry lists it.");
        }
        if (await db.ModelDownloads.AnyAsync(d => d.Kind == "speech" && d.Repo == id && d.State != "done" && d.State != "failed", ct))
        {
            return AuthEndpoints.Problem(409, "exists", "This model has a download already.");
        }
        var d = new ModelDownload { Kind = "speech", Repo = id, Revision = "", Dir = "", CreatedBy = p.Identity?.Name ?? "admin" };
        db.ModelDownloads.Add(d);
        await db.SaveChangesAsync(ct);
        downloads.Wake();
        await audit.WriteAsync("model.download", id, detail: "speech server");
        return Results.Created($"/api/admin/models/hf/downloads/{d.Id}", View(d, downloads));
    }

    private static string Gb(long bytes) => $"{bytes / 1073741824.0:0.#} GB";
}
