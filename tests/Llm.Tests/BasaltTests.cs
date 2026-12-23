// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Models;
using Llm.Core.Models;
using Microsoft.Extensions.Options;

namespace Llm.Tests;

/// <summary>
/// The Basalt engine (experimental, never run by this project: its GPUs are Blackwell of compute capability 12.x and this
/// project's host has none): its kind and capabilities, its arguments, its `.basalt` packs of the library, the gate that refuses
/// any GPU of another generation, and its metrics.
/// </summary>
public sealed class BasaltTests : IDisposable
{
    private const long GiB = 1L << 30;
    private readonly string _dir = Directory.CreateTempSubdirectory("llm-basalt-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static Hardware Machine(params (string Name, string? Compute)[] gpus)
    {
        var devices = gpus.Select((g, i) => new GpuDevice(i, g.Name, 32 * GiB, 0, Compute: g.Compute)).ToList();
        return new Hardware(devices[0].Name, devices.Count, devices.Sum(d => d.Total), 0, 128 * GiB, 8 * GiB, Devices: devices);
    }

    private static LocalModel Model(string? devices = "0") =>
        new() { Name = "qwen4", EngineKind = EngineKinds.Basalt, File = "basalt/Qwen4-35B-A3B-NVFP4.basalt", Context = 16384, Parallel = 4, Devices = devices, Sleep = false, KvType = "fp8" };

    private ModelLibrary Library() => new(Options.Create(new EngineOptions { LibraryDir = _dir }));

    private void Pack(string relative, int bytes = 4096)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
    }

    [Fact]
    public void Basalt_is_one_server_a_model_with_its_capabilities_its_own_pack_format_and_no_parsers_or_added_flags()
    {
        Assert.True(EngineKinds.ServerPerModel(EngineKinds.Basalt) && EngineKinds.ServerKinds.Contains(EngineKinds.Basalt));
        Assert.True(EngineKinds.BasaltCapabilities is
        {
            Managed: true, TensorParallel: false, Sleep: false, SpillToRam: true, Replicas: false, PrefixCache: false,
            Backends: ["cuda"], Formats: ["basalt"],
        });
        Assert.Same(EngineKinds.BasaltCapabilities, EngineKinds.Of("basalt"));
        Assert.True(EngineParsers.BuiltIn(EngineKinds.Basalt) && !EngineParsers.Sets(EngineKinds.Basalt));
        Assert.NotNull(EngineFlags.Check(EngineKinds.Basalt, "--anything 1"));
        Assert.Equal(["/library/basalt/Qwen4-35B-A3B-NVFP4.basalt", "--max-context", "16384", "--max-running", "4"], ModelCatalog.ServerArgs(Model(), "/library", 1));
        Assert.Equal("64", ModelCatalog.ServerArgs(new LocalModel { Name = "x", File = "a.basalt", EngineKind = EngineKinds.Basalt, Parallel = 500 }, "/library", 1)[4]);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3090", "8.6")]
    [InlineData("NVIDIA GeForce RTX 3090", null)]
    [InlineData("NVIDIA RTX 6000 Ada Generation", "8.9")]
    [InlineData("NVIDIA H200 NVL", "9.0")]
    [InlineData("NVIDIA B200", "10.0")]
    [InlineData("Some GPU nobody knows", null)]
    [InlineData("NVIDIA RTX 5000 Ada Generation", null)]
    [InlineData("Quadro RTX 5000", null)]
    [InlineData("NVIDIA RTX A5000", null)]
    public void A_GPU_that_is_not_a_Blackwell_of_compute_capability_12_is_refused_before_anything_starts(string name, string? compute)
    {
        var advice = BasaltAdvisor.Advise(Model(), new LibraryPack("basalt/Qwen4-35B-A3B-NVFP4.basalt", 20 * GiB, 1), Machine((name, compute)));
        var refused = Assert.Single(advice.Problems, p => p is { Field: "devices", Error: true });
        Assert.Contains("compute capability 12.x", refused.Message, StringComparison.Ordinal);
        Assert.NotNull(advice.FirstError);
        Assert.Null(advice.Recommended!.Devices);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 5090", "12.0")]
    [InlineData("NVIDIA GeForce RTX 5090", null)]
    [InlineData("NVIDIA RTX PRO 6000 Blackwell Workstation Edition", "12.0")]
    [InlineData("NVIDIA GB10", "12.1")]
    [InlineData("NVIDIA GB10", null)]
    [InlineData("NVIDIA GeForce RTX 5070 Ti", null)]
    public void A_Blackwell_of_compute_capability_12_passes_the_gate_and_is_the_GPU_proposed(string name, string? compute)
    {
        var hw = Machine(("NVIDIA GeForce RTX 3090", "8.6"), (name, compute));
        // With no GPU named: the first one Basalt runs on is proposed, the 3090 before it left alone.
        var proposed = BasaltAdvisor.Advise(Model(devices: null), new LibraryPack("p.basalt", GiB, 1), hw);
        Assert.Null(proposed.FirstError);
        Assert.Equal("1", proposed.Recommended!.Devices);
        Assert.Null(BasaltAdvisor.Advise(Model("1"), new LibraryPack("p.basalt", GiB, 1), hw).FirstError);
        // Named, the 3090 is refused though a Blackwell is beside it.
        Assert.Contains(BasaltAdvisor.Advise(Model("0"), new LibraryPack("p.basalt", GiB, 1), hw).Problems, p => p is { Field: "devices", Error: true });
    }

    [Fact]
    public void A_machine_with_no_Blackwell_names_every_GPU_it_has_and_one_with_no_GPU_is_refused()
    {
        var hw = Machine(("NVIDIA GeForce RTX 3090", "8.6"), ("NVIDIA H200 NVL", "9.0"));
        var none = Assert.Single(BasaltAdvisor.Advise(Model(devices: null), new LibraryPack("p.basalt", GiB, 1), hw).Problems, p => p.Error);
        Assert.Contains("GPU 0 is NVIDIA GeForce RTX 3090, GPU 1 is NVIDIA H200 NVL", none.Message, StringComparison.Ordinal);
        Assert.Contains(BasaltAdvisor.Problems(Model(devices: null), new LibraryPack("p.basalt", GiB, 1), Hardware.CpuOnly(64 * GiB, 8 * GiB)), p => p.Error);
    }

    [Fact]
    public void A_machine_not_known_is_a_warning_and_one_known_by_its_name_alone_is_gated_as_one_GPU()
    {
        var unknown = BasaltAdvisor.Advise(Model(devices: null), new LibraryPack("p.basalt", GiB, 1), null);
        Assert.Null(unknown.FirstError);
        Assert.Contains(unknown.Problems, p => p is { Field: "devices", Error: false });
        // A probe that lists no devices but names its GPU.
        var named = (string Name) => new Hardware(Name, 1, 24 * GiB, 0, 64 * GiB, 8 * GiB);
        var old = BasaltAdvisor.Advise(Model(devices: null), new LibraryPack("p.basalt", GiB, 1), named("NVIDIA GeForce RTX 3090"));
        Assert.Contains(old.Problems, p => p is { Field: "devices", Error: true });
        var fresh = BasaltAdvisor.Advise(Model(devices: null), new LibraryPack("p.basalt", GiB, 1), named("NVIDIA GeForce RTX 5090"));
        Assert.Null(fresh.FirstError);
        Assert.Equal("0", fresh.Recommended!.Devices);
    }

    [Fact]
    public void Basalt_runs_a_model_on_one_GPU_a_pack_of_the_library_and_1_to_64_answers_at_once()
    {
        var hw = Machine(("NVIDIA GeForce RTX 5090", "12.0"), ("NVIDIA GeForce RTX 5090", "12.0"));
        Assert.Contains(BasaltAdvisor.Advise(Model("0,1"), new LibraryPack("p.basalt", GiB, 1), hw).Problems, p => p is { Field: "devices", Error: true });
        Assert.Contains(BasaltAdvisor.Advise(Model(), null, hw).Problems, p => p is { Field: "file", Error: true });
        var many = Model();
        many.Parallel = 65;
        Assert.Contains(BasaltAdvisor.Advise(many, new LibraryPack("p.basalt", GiB, 1), hw).Problems, p => p is { Field: "parallel", Error: true });
        Assert.Null(BasaltAdvisor.Advise(Model(), new LibraryPack("p.basalt", GiB, 1), hw).FirstError);
    }

    [Fact]
    public void The_library_lists_a_pack_by_its_first_part_with_all_its_parts_size_and_never_a_part_without_its_first()
    {
        Pack("basalt/Qwen4-35B-A3B-NVFP4.basalt", 100);
        Pack("basalt/Big-01.basalt", 10);
        Pack("basalt/Big-02.basalt", 20);
        Pack("basalt/Big-03.basalt", 30);
        Pack("basalt/Lone-02.basalt", 5);
        Pack("other/Model-Q4_K_M.gguf", 7);
        var library = Library();
        Assert.Equal([("basalt/Big-01.basalt", 60L, 3), ("basalt/Qwen4-35B-A3B-NVFP4.basalt", 100L, 1)], library.Packs().Select(p => (p.Path, p.Size, p.Parts)));
        Assert.Equal(60, library.Pack("basalt/Big-01.basalt")!.Size);
        Assert.Null(library.Pack("basalt/Big-02.basalt"));
        Assert.Null(library.Pack("other/Model-Q4_K_M.gguf"));
        Assert.Null(library.Pack("../escape.basalt"));
        Assert.Equal(60, VllmAdvisor.WeightsOf(library, "basalt/Big-01.basalt"));
        // The GGUF listing is what it was.
        Assert.Equal(["other/Model-Q4_K_M.gguf"], library.List().Select(e => e.File.Path));
    }

    [Fact]
    public void Basalts_figures_are_its_own_basalt_names_running_waiting_and_the_cache_used_over_its_capacity()
    {
        var text = """
            # TYPE basalt_requests_running gauge
            basalt_requests_running{model_name="qwen4"} 3
            basalt_requests_waiting{model_name="qwen4"} 2
            basalt_kv_cache_used_tokens{model_name="qwen4"} 1000
            basalt_kv_cache_capacity_tokens{model_name="qwen4"} 4000
            """;
        var m = VllmBackend.Metrics(text);
        Assert.Equal(3, m["basalt_requests_running"]);
        Assert.Equal(2, m["basalt_requests_waiting"]);
        Assert.Equal(0.25, m["basalt_kv_cache_used_tokens"] / m["basalt_kv_cache_capacity_tokens"]);
    }
}
