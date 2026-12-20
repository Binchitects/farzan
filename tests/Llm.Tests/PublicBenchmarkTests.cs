// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Benchmarks;

namespace Llm.Tests;

/// <summary>
/// The bundles tools/public-benchmarks.py writes for HumanEval, MBPP, GSM8K and MMLU are ones Arena loads: made from
/// stand-ins in the datasets' own shapes (tests/fixtures/public-benchmarks), none of the datasets' tasks.
/// </summary>
public class PublicBenchmarkTests
{
    [Theory]
    [InlineData("humaneval-1.1.zip", "humaneval", "code", 1)]
    [InlineData("mbpp-1.1.zip", "mbpp", "code", 1)]
    [InlineData("gsm8k-1.1.zip", "gsm8k", "exact", 1)]
    [InlineData("mmlu-1.2.zip", "mmlu", "exact", 2)]
    public void A_converted_set_is_a_bundle_arena_loads(string file, string key, string scorer, int tasks)
    {
        var read = BenchmarkBundle.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "publicbenchmarks", file)));
        Assert.Equal(key, read.Benchmark);
        Assert.False(string.IsNullOrEmpty(read.License));
        Assert.Equal(tasks, read.Tasks.Count);
        Assert.All(read.Tasks, t => Assert.Equal(scorer, t.Scorer.Type));
    }
}
