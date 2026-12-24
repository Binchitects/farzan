// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using Llm.Core.Models;

namespace Llm.Api.Models;

/// <summary>
/// What Arena checks of a Basalt model (github.com/jesdga95/basalt, experimental here): a `.basalt` pack of the library on one
/// NVIDIA Blackwell GPU of compute capability 12.x (RTX 50, RTX PRO 6000 Blackwell, DGX Spark's GB10). Basalt's release says it
/// runs there and nowhere else: a Hopper (9.x), an Ada, an Ampere, and the data centre Blackwell (10.x) are refused here, before
/// a container starts and fails in its own words. The pack's own header (its model, memory and context) is not read: Basalt
/// says its fit as it loads, and a pack that does not fit is its failure to report.
/// </summary>
public static class BasaltAdvisor
{
    /// <summary>The compute capability's major number Basalt runs on (sm_120 and the Spark's sm_121).</summary>
    public const int Major = 12;

    /// <summary>Whether a GPU is one Basalt runs on: an NVIDIA GPU of compute capability 12.x, known from its probe or its name.</summary>
    public static bool Runs(GpuDevice d) => d.Vendor == "nvidia" && Precision.ComputeOf(d) is { Major: Major };

    /// <summary>The refusal of a GPU Basalt does not run on, or null.</summary>
    public static ModelProblem? Gate(GpuDevice d)
    {
        if (Runs(d))
        {
            return null;
        }
        var cc = d.Vendor == "nvidia" ? Precision.ComputeOf(d) : null;
        var is_ = cc is { } c ? $"{d.Name} is compute capability {c.Major}.{c.Minor}" : $"{d.Name}'s compute capability is not known";
        return new("devices", $"Basalt runs on NVIDIA Blackwell GPUs of compute capability 12.x (RTX 50, RTX PRO 6000 Blackwell, DGX Spark): GPU {d.Index}, {is_}. "
            + "Run this model on another engine.", true);
    }

    /// <summary>The machine's GPUs as probed; a probe that lists none but says there is one (its name) is that one; null: not known.</summary>
    private static IReadOnlyList<GpuDevice>? Known(Hardware? hw) =>
        hw?.Devices is { Count: > 0 } listed ? listed
        : hw is { Gpus: > 0 } ? new[] { new GpuDevice(0, hw.GpuName ?? "GPU", hw.GpuTotal, hw.GpuReserved) }
        : null;

    /// <summary>What is wrong with a Basalt model's settings beyond its kind's (<see cref="ModelAdvisor.KindProblems"/>): its file, its one GPU and the GPU's generation.</summary>
    public static IReadOnlyList<ModelProblem> Problems(LocalModel m, LibraryPack? pack, Hardware? hw)
    {
        var problems = new List<ModelProblem>();
        if (pack is null)
        {
            problems.Add(new("file", "Basalt runs its own packs: choose a .basalt file (a pack in parts: its first, NAME-01.basalt) from the model library.", true));
        }
        var chosen = Hardware.ParseDevices(m.Devices);
        if (chosen is { Count: > 1 })
        {
            problems.Add(new("devices", "Basalt runs a model on one GPU here (the experts that do not fit there in RAM): choose one.", true));
        }
        var known = Known(hw);
        if (hw is null)
        {
            problems.Add(new("devices", "This machine's GPUs are not known here, so Basalt's need (an NVIDIA Blackwell of compute capability 12.x) is not checked: Basalt refuses to start on any other.", false));
        }
        if (known is { Count: > 0 } devices)
        {
            var group = chosen is { Count: > 0 } ? devices.Where(d => chosen.Contains(d.Index)).ToList() : devices.ToList();
            if (chosen is { Count: > 0 } && group.Count != chosen.Count)
            {
                problems.Add(new("devices", $"This machine has GPUs {string.Join(", ", devices.Select(d => d.Index))}.", true));
            }
            else if (chosen is { Count: > 0 })
            {
                problems.AddRange(group.Select(Gate).OfType<ModelProblem>());
            }
            else if (!group.Any(Runs))
            {
                // No GPU named: one that Basalt runs on is proposed; none on this machine is the same refusal, once.
                problems.Add(Gate(group[0])! with { Message = $"No GPU of this machine is an NVIDIA Blackwell of compute capability 12.x (RTX 50, RTX PRO 6000 Blackwell, DGX Spark): "
                    + string.Join(", ", group.Select(d => $"GPU {d.Index} is {d.Name}")) + ". Run this model on another engine." });
            }
        }
        else if (hw is { Gpus: 0 })
        {
            problems.Add(new("devices", "This machine's engine has no GPU: Basalt needs an NVIDIA Blackwell GPU.", true));
        }
        return problems;
    }

    /// <summary>The form's advice: the limits Basalt's settings have, the GPU proposed (the first it runs on), and what is wrong.</summary>
    public static ModelAdvice Advise(LocalModel m, LibraryPack? pack, Hardware? hw)
    {
        var problems = ModelAdvisor.KindProblems(m).Concat(Problems(m, pack, hw)).ToList();
        var inv = CultureInfo.InvariantCulture;
        if (m.Context is < 2048 or > ModelAdvisor.MaxContext)
        {
            problems.Add(new("context", string.Create(inv, $"The context is 2,048 to {ModelAdvisor.MaxContext:N0} tokens."), true));
        }
        if (pack is not null)
        {
            problems.Add(new("memory", "Its fit on the GPU is not worked out here: Basalt reads it from the pack as it loads, and says in its log when it does not fit.", false));
        }
        var limits = new ModelLimits(new Bounds(2048, ModelAdvisor.MaxContext), new Bounds(ModelAdvisor.MinOutput, Math.Max(ModelAdvisor.MinOutput, m.Context - ModelAdvisor.PromptRoom)),
            new Bounds(1, 64), new Bounds(0, 0), null, new Bounds(0, 0), [], [], false, false, [], []);
        var proposed = Known(hw)?.FirstOrDefault(Runs)?.Index;
        var recommended = new ModelRecommendation(Math.Clamp(m.Context, 2048, 32768), m.MaxOutput ?? 4096, Math.Clamp(m.Parallel, 1, 64), m.KvType, null, false, null, 0, null, m.Thinking, m.Tools)
        {
            Devices = proposed?.ToString(inv),
        };
        return new ModelAdvice(Unread(pack), limits, recommended, null, problems, hw);
    }

    private static ModelProfile Unread(LibraryPack? pack) =>
        ModelProfiler.Unreadable() with { Why = pack is null ? "Not a Basalt pack." : "A Basalt pack: its header is read by Basalt as it loads." };
}
