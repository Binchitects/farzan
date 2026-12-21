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
public sealed record Engine3d(string Id, string Title, IReadOnlyList<string> Files, int GpuMb, int Seconds, bool Colour);

/// <summary>The 3D models of the library (rows of models_3d): the engines they run on, which one is the default, what a model costs and needs.</summary>
public static class Models3d
{
    /// <summary>What the studio's image has code for; a model of the library names one.</summary>
    public static readonly IReadOnlyList<Engine3d> Engines =
    [
        new("triposr", "TripoSR (quick, in colour)", ["config.yaml", "model.ckpt", "dino/config.json"], 3500, 12, true),
        new("triposg", "TripoSG (fine shape)", ["model_index.json", "transformer/diffusion_pytorch_model.safetensors", "vae/diffusion_pytorch_model.safetensors",
            "image_encoder_dinov2/model.safetensors", "feature_extractor_dinov2/preprocessor_config.json", "scheduler/scheduler_config.json"], 6500, 180, false),
    ];

    public static Engine3d? Engine(string id) => Engines.FirstOrDefault(e => e.Id == id);

    /// <summary>The GPU memory a model takes: its own, else its engine's.</summary>
    public static int NeedMb(Model3d m) => m.GpuMb ?? Engine(m.Engine)?.GpuMb ?? 6500;

    /// <summary>The model's price: its own, else Settings → Prices.</summary>
    public static decimal PriceOf(Model3d m, Gateway.PriceOptions defaults) => m.UnitPrice ?? defaults.Per3dModel;

    /// <summary>The name the studio server keeps it loaded under (its folder: two models of one folder are one set of weights).</summary>
    public static string KindOf(Model3d m) => "3d:" + m.Folder;

    /// <summary>The files of its engine not in its folder yet; empty when it can run.</summary>
    public static IReadOnlyList<string> Missing(Model3d m, string library) =>
        Engine(m.Engine) is not { } e ? [] : [.. e.Files.Where(f => !File.Exists(Path.Combine(library, m.Folder, f))).Select(f => $"{m.Folder}/{f}")];

    /// <summary>The model named, or the default when none is (or null when there is none of either).</summary>
    public static async Task<Model3d?> FindAsync(AppDbContext db, string? name, CancellationToken ct)
    {
        var all = await db.Models3d.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct);
        return name is { Length: > 0 } ? all.FirstOrDefault(m => m.Name == name) : all.FirstOrDefault(m => m.IsDefault) ?? all.FirstOrDefault();
    }

    /// <summary>The models that can run: their files are in the library.</summary>
    public static async Task<IReadOnlyList<Model3d>> ReadyAsync(AppDbContext db, string library, CancellationToken ct) =>
        [.. (await db.Models3d.AsNoTracking().OrderBy(m => m.Name).ToListAsync(ct)).Where(m => Missing(m, library).Count == 0).OrderByDescending(m => m.IsDefault).ThenBy(m => m.Name, StringComparer.Ordinal)];
}
