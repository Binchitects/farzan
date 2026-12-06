// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Models;
using Llm.Core.Models;

namespace Llm.Tests;

/// <summary>
/// The Advanced box of the model form: every flag of an engine, from the engine's own help, set on a model as lines. The
/// ones the app sets itself are locked, the others are checked before they can stop an engine, and they reach its arguments.
/// </summary>
public sealed class EngineFlagsTests
{
    [Theory]
    [InlineData("llamacpp", 150)]
    [InlineData("vllm", 250)]
    [InlineData("sglang", 100)]
    [InlineData("lmdeploy", 50)]
    [InlineData("strata", 40)]
    [InlineData("freetoken", 40)]
    [InlineData("sdcpp", 100)]
    [InlineData("ollama", 10)]
    public void Every_engine_has_its_flags_from_its_own_help(string kind, int atLeast)
    {
        var catalog = EngineFlags.Of(kind);
        Assert.NotNull(catalog);
        Assert.True(catalog.Flags.Count >= atLeast, $"{kind}: {catalog.Flags.Count}");
        Assert.All(catalog.Flags, f =>
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Help), $"{kind} {f.Name} says nothing");
            Assert.True(kind == "ollama" ? f.Name.All(c => char.IsUpper(c) || char.IsDigit(c) || c == '_') : f.Name.StartsWith('-'), f.Name);
        });
    }

    private static IReadOnlyList<string> Ok(string kind, string lines)
    {
        var (args, error) = EngineFlags.Parse(kind, lines);
        Assert.Null(error);
        return args;
    }

    [Fact]
    public void A_flag_of_the_engine_becomes_its_arguments()
    {
        Assert.Equal(["--max-num-batched-tokens", "8192", "--enable-chunked-prefill"], Ok("vllm", "--max-num-batched-tokens 8192\n# a comment\n--enable-chunked-prefill\n"));
        // The other ways to write a line.
        Assert.Equal(["--max-num-batched-tokens", "8192"], Ok("vllm", "max-num-batched-tokens = 8192"));
        Assert.Equal(["--max-num-batched-tokens", "8192"], Ok("vllm", "--max-num-batched-tokens=8192"));
        // A value with spaces and braces (JSON) is one value.
        Assert.Equal(["--compilation-config", """{"level": 3}"""], Ok("vllm", """--compilation-config {"level": 3}"""));
    }

    [Theory]
    [InlineData("vllm", "--no-such-flag 1", "is not an option of vllm")]
    [InlineData("vllm", "--max-model-len 4096", "set by Context per person")]
    [InlineData("vllm", "--port 9000", "set by the engine")]
    [InlineData("vllm", "--max-num-batched-tokens", "needs a value")]
    [InlineData("lmdeploy", "--max-log-len many", "whole number")]
    [InlineData("vllm", "--enable-chunked-prefill yes", "is a switch")]
    [InlineData("vllm", "--max-num-batched-tokens 1\n--max-num-batched-tokens 2", "twice")]
    [InlineData("sglang", "--api-key x", "set by the engine")]
    [InlineData("sglang", "--admin-api-key x", "set by the engine")]
    [InlineData("strata", "--context 4096", "set by Context per person")]
    [InlineData("strata", "--stop", "set by the engine")]
    [InlineData("ollama", "OLLAMA_NUM_PARALLEL = 4", "set by People at once")]
    [InlineData("ollama", "OLLAMA_NOT_A_THING = 1", "is not an option of ollama")]
    public void What_would_stop_the_engine_or_be_overruled_is_refused_with_why(string kind, string lines, string why)
    {
        var (args, error) = EngineFlags.Parse(kind, lines);
        Assert.NotNull(error);
        Assert.Contains(why, error, StringComparison.Ordinal);
        Assert.Equal(error, EngineFlags.Check(kind, lines));
        Assert.Empty(EngineFlags.Extra(kind, lines));
        _ = args;
    }

    [Fact]
    public void A_wrong_name_offers_the_nearest()
    {
        Assert.Contains("--max-num-batched-tokens", EngineFlags.Parse("vllm", "--max-batched-tokens 1").Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Choices_and_numbers_are_checked()
    {
        var choice = EngineFlags.Of("vllm")!.Flags.First(f => f.Choices.Length > 0 && f.LockedFree("vllm"));
        Assert.NotNull(EngineFlags.Parse("vllm", $"{choice.Name} not-a-choice").Error);
        Assert.Null(EngineFlags.Parse("vllm", $"{choice.Name} {choice.Choices[0]}").Error);
    }

    [Fact]
    public void Options_come_after_the_apps_own_arguments_and_for_ollama_as_environment()
    {
        var vllm = new LocalModel { Name = "m", File = "hf/a/b@c", EngineKind = EngineKinds.Vllm, ExtraPreset = "--max-num-batched-tokens 8192" };
        var args = ModelCatalog.ServerArgs(vllm, "/library", 2);
        Assert.Equal(["--max-num-batched-tokens", "8192"], args.TakeLast(2));
        Assert.Equal("--tensor-parallel-size", args[1]);
        var ollama = new LocalModel { Name = "m", File = "x.gguf", EngineKind = EngineKinds.Ollama, ExtraPreset = "OLLAMA_DEBUG = 1" };
        Assert.Equal(["--env", "OLLAMA_DEBUG=1"], ModelCatalog.ServerArgs(ollama, "/library", 1).TakeLast(2));
        // Lines that no longer parse (the engine moved on) add nothing: the engine still starts.
        var stale = new LocalModel { Name = "m", File = "hf/a/b@c", EngineKind = EngineKinds.Vllm, ExtraPreset = "--removed-in-the-new-release 1" };
        Assert.Equal(ModelCatalog.ServerArgs(new LocalModel { Name = "m", File = "hf/a/b@c", EngineKind = EngineKinds.Vllm }, "/library", 2), ModelCatalog.ServerArgs(stale, "/library", 2));
    }

    [Theory]
    [InlineData(EngineKinds.Vllm)]
    [InlineData(EngineKinds.Sglang)]
    [InlineData(EngineKinds.Lmdeploy)]
    [InlineData(EngineKinds.Strata)]
    [InlineData(EngineKinds.FreeToken)]
    public void Every_flag_the_app_sets_itself_is_locked_for_the_admin(string kind)
    {
        var m = new LocalModel
        {
            Name = "m", File = "hf/a/b@c", EngineKind = kind, Context = 65536, Parallel = 4, Quantization = "fp8", Sleep = true, SpecDecode = "mtp", DraftMax = 2,
            KvCpuGb = 8, KvType = "fp8", Yarn = true, Temperature = 0.5, TopP = 0.9, TopK = 20, MinP = 0.05, PresencePenalty = 0.1,
            ToolParser = "hermes", ReasoningParser = "deepseek_r1", GpuMemoryUtilization = 0.8,
        };
        var flags = ModelCatalog.ServerArgs(m, "/library", 2, trained: 16384).Where(a => a.StartsWith("--", StringComparison.Ordinal)).Distinct().ToList();
        Assert.NotEmpty(flags);
        foreach (var flag in flags)
        {
            Assert.NotNull(EngineFlags.LockedByField(kind, flag));
        }
    }

    [Fact]
    public void Ollamas_settings_the_launcher_makes_itself_are_locked()
    {
        foreach (var name in new[] { "OLLAMA_NUM_PARALLEL", "OLLAMA_CONTEXT_LENGTH", "OLLAMA_KV_CACHE_TYPE", "OLLAMA_FLASH_ATTENTION", "OLLAMA_MODELS", "OLLAMA_NO_CLOUD", "OLLAMA_HOST" })
        {
            Assert.NotNull(EngineFlags.LockedByField("ollama", name));
        }
    }

    [Fact]
    public void The_picture_servers_flags_are_listed_for_the_form()
    {
        Assert.Contains(EngineFlags.Listing("sdcpp"), x => x.Flag.Name == "--flash-attn");
        // What the app's media list allows exists in the engine's help.
        Assert.All(MediaModelEndpointsOptions(), name => Assert.Contains(EngineFlags.Of("sdcpp")!.Flags, f => f.Name == name || f.Aliases.Contains(name)));
    }

    private static IEnumerable<string> MediaModelEndpointsOptions() => MediaModelEndpoints.ExtraOptions;
}

internal static class EngineFlagExtensions
{
    /// <summary>Whether an admin may set it (nothing locks it or its aliases).</summary>
    public static bool LockedFree(this EngineFlag flag, string kind) =>
        new[] { flag.Name }.Concat(flag.Aliases).All(n => EngineFlags.LockedByField(kind, n) is null);
}
