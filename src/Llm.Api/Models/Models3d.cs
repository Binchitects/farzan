// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Models;

/// <summary>An engine of the studio server that makes a 3D model from a picture: its files in a model's folder, what it takes of the GPU and of time.</summary>
/// <param name="Files">What a folder must hold (a path in it); a ".part" is not one yet.</param>
/// <param name="GpuMb">The GPU memory it takes as it works, in MB (as the studio server reckons).</param>
/// <param name="Seconds">How long one model usually takes on an RTX 3090.</param>
/// <param name="Colour">Whether the model comes with the picture's colours.</param>
/// <param name="Mark">What says a repository is this engine's: a settings file and words in it (two engines may have files of the same names).</param>
/// <param name="Refines">It makes a finer model of one already made, from a picture of it; the others make one from a picture alone.</param>
/// <param name="Own">Where its files are fetched from, when they are none of the studio's default models.</param>
public sealed record Engine3d(string Id, string Title, IReadOnlyList<string> Files, int GpuMb, int Seconds, bool Colour, (string File, string Says) Mark, bool Refines = false,
    IReadOnlyList<MediaModels.ServerFile>? Own = null);

/// <summary>A 3D model's files as they are fetched: from the repository chosen, and from others its engine reads a settings file of; into one folder.</summary>
public sealed record Plan3d(Engine3d Engine, string Folder, IReadOnlyList<(string Repo, string Revision, IReadOnlyList<DownloadFile> Files)> Parts)
{
    public long Size => Parts.Sum(p => p.Files.Sum(f => f.Size));
}

/// <summary>The 3D models of the library (rows of models_3d): the engines they run on, which one is the default, what a model costs and needs.</summary>
public static class Models3d
{
    private static readonly string[] DetailGenFiles =
    [
        "model_index.json", "transformer/config.json", "transformer/diffusion_pytorch_model.safetensors", "vae/config.json", "vae/diffusion_pytorch_model.safetensors",
        "image_encoder_1/config.json", "image_encoder_1/model.safetensors", "feature_extractor_1/preprocessor_config.json",
    ];

    /// <summary>What the studio's image has code for; a model of the library names one.</summary>
    public static readonly IReadOnlyList<Engine3d> Engines =
    [
        new("triposr", "TripoSR (quick, in colour)", ["config.yaml", "model.ckpt", "dino/config.json"], 3500, 12, true, ("config.yaml", "tsr.models.")),
        new("triposg", "TripoSG (fine shape)", ["model_index.json", "transformer/diffusion_pytorch_model.safetensors", "vae/diffusion_pytorch_model.safetensors",
            "image_encoder_dinov2/model.safetensors", "feature_extractor_dinov2/preprocessor_config.json", "scheduler/scheduler_config.json"], 6500, 180, false,
            ("model_index.json", "\"TripoSGPipeline\"")),
        // Not among the default models: fetched when an admin asks for it (3.7 GB).
        new("detailgen3d", "DetailGen3D (finer shape)", DetailGenFiles, 6000, 120, false, ("model_index.json", "\"DetailGen3DPipeline\""), Refines: true,
            Own: [.. DetailGenFiles.Select(f => new MediaModels.ServerFile("VAST-AI/DetailGen3D", f, "studio/detailgen3d", f))]),
    ];

    /// <summary>The engines that make a model from a picture.</summary>
    public static IEnumerable<Engine3d> Makers => Engines.Where(e => !e.Refines);

    public static bool Refines(Model3d m) => Engine(m.Engine)?.Refines == true;

    public static Engine3d? Engine(string id) => Engines.FirstOrDefault(e => e.Id == id);

    /// <summary>What an engine's model is fetched as (the studio's default models' list): each file's repository, path there and path in the folder.</summary>
    private static (string Repo, string Dir, IReadOnlyList<(string Repo, string Path, string Target)> Files) Recipe(Engine3d e)
    {
        var dir = $"studio/{e.Id}";
        var files = (e.Own ?? MediaModels.Servers.Single(s => s.Server == "studio").Files).Where(f => f.Dir == dir || f.Dir.StartsWith(dir + "/", StringComparison.Ordinal))
            .Select(f => (f.Repo, f.Path, Target: $"{f.Dir}/{f.Name}"[(dir.Length + 1)..])).ToList();
        return (files[0].Repo, dir, files);
    }

    /// <summary>
    /// Where a repository's 3D model goes in the library: the default ones to their own folders, another to one named by its
    /// owner and name, which no other model of the studio has.
    /// </summary>
    public static string FolderOf(Engine3d e, string repo) => Recipe(e) is var r && r.Repo == repo ? r.Dir : "studio/3d--" + repo.Replace("/", "--", StringComparison.Ordinal);

    /// <summary>
    /// How a repository is fetched as a 3D model: the engine its settings say it is made for, with every file that engine needs.
    /// Null when the studio has no engine for it (another model, or the same one in a format the engine does not read).
    /// </summary>
    public static async Task<Plan3d?> PlanAsync(HfRepo repo, HuggingFace hf, CancellationToken ct)
    {
        var files = (repo.Files ?? []).ToDictionary(f => f.Path, StringComparer.Ordinal);
        foreach (var e in Engines)
        {
            var (main, _, recipe) = Recipe(e);
            if (recipe.Any(f => f.Repo == main && !files.ContainsKey(f.Path)) || !files.TryGetValue(e.Mark.File, out var mark)
                || await hf.TextAsync(repo.Id, repo.Sha, mark, ct) is not { } text || !text.Contains(e.Mark.Says, StringComparison.Ordinal))
            {
                continue;
            }
            static DownloadFile Take(HfFile f, string target) => new() { Path = f.Path, Target = target == f.Path ? null : target, Size = f.Size, Sha256 = f.Sha256 };
            var parts = new List<(string, string, IReadOnlyList<DownloadFile>)> { (repo.Id, repo.Sha, [.. recipe.Where(f => f.Repo == main).Select(f => Take(files[f.Path], f.Target))]) };
            foreach (var other in recipe.Where(f => f.Repo != main).GroupBy(f => f.Repo))
            {
                var (_, sha, theirs) = await hf.TreeAsync(other.Key, ct);
                parts.Add((other.Key, sha, [.. other.Select(f => Take(theirs.FirstOrDefault(x => x.Path == f.Path)
                    ?? throw new HuggingFaceException($"{other.Key} has no {f.Path} any more, which {e.Title} needs."), f.Target))]));
            }
            return new Plan3d(e, FolderOf(e, repo.Id), parts);
        }
        return null;
    }

    /// <summary>The engine a download's files are for, when it is a 3D model's (its main part, not a settings file from another repository).</summary>
    public static Engine3d? EngineOf(ModelDownload d) => !d.Dir.StartsWith("studio/", StringComparison.Ordinal) ? null
        : Engines.FirstOrDefault(e => d.Files.Any(f => (f.Target ?? f.Path) == e.Mark.File) && FolderOf(e, d.Repo) == d.Dir
            && e.Files.Count(x => d.Files.Any(f => (f.Target ?? f.Path) == x)) >= 2);

    /// <summary>The GPU memory a model takes: its own, else its engine's.</summary>
    public static int NeedMb(Model3d m) => m.GpuMb ?? Engine(m.Engine)?.GpuMb ?? 6500;

    /// <summary>The model's price: its own, else Settings → Prices.</summary>
    public static decimal PriceOf(Model3d m, Gateway.PriceOptions defaults) => m.UnitPrice ?? defaults.Per3dModel;

    /// <summary>The name the studio server keeps it loaded under (its folder: two models of one folder are one set of weights).</summary>
    public static string KindOf(Model3d m) => "3d:" + m.Folder;

    /// <summary>The files of its engine not in its folder yet; empty when it can run.</summary>
    public static IReadOnlyList<string> Missing(Model3d m, string library) =>
        Engine(m.Engine) is not { } e ? [] : [.. e.Files.Where(f => !File.Exists(Path.Combine(library, m.Folder, f))).Select(f => $"{m.Folder}/{f}")];

    /// <summary>
    /// The model named, or the default when none is (or null when there is none of either): of those that make one from a
    /// picture, or of the refiners, which have no default: the first by name.
    /// </summary>
    public static async Task<Model3d?> FindAsync(AppDbContext db, string? name, CancellationToken ct, bool refines = false)
    {
        var all = (await db.Models3d.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct)).Where(m => Refines(m) == refines).ToList();
        return name is { Length: > 0 } ? all.FirstOrDefault(m => m.Name == name) : all.FirstOrDefault(m => m.IsDefault) ?? all.FirstOrDefault();
    }

    /// <summary>The models that can run (their files are in the library): those that make one from a picture, or the refiners.</summary>
    public static async Task<IReadOnlyList<Model3d>> ReadyAsync(AppDbContext db, string library, CancellationToken ct, bool refines = false) =>
        [.. (await db.Models3d.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct)).Where(m => Refines(m) == refines && Missing(m, library).Count == 0).OrderByDescending(m => m.IsDefault).ThenBy(m => m.Name, StringComparer.Ordinal)];
}
