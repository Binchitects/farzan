// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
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
    [InlineData("mmlu-1.2.zip", "mmlu", "regex", 2)]
    public void A_converted_set_is_a_bundle_arena_loads(string file, string key, string scorer, int tasks)
    {
        var read = BenchmarkBundle.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "publicbenchmarks", file)));
        Assert.Equal(key, read.Benchmark);
        Assert.False(string.IsNullOrEmpty(read.License));
        Assert.Equal(tasks, read.Tasks.Count);
        Assert.All(read.Tasks, t => Assert.Equal(scorer, t.Scorer.Type));
    }

    static BenchmarkContent Load(string file) => BenchmarkBundle.Read(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "publicbenchmarks", file)));

    [Theory]
    [InlineData("2000", true)]
    [InlineData("Two boxes hold 2,000 pins.", true)]
    [InlineData("The answer is 2000.0", true)]
    [InlineData("$2,000.", true)]
    [InlineData("1000 a box, so 200", false)]
    public void Gsm8k_answers_are_graded_by_their_last_number(string answer, bool passes) =>
        Assert.Equal(passes, BenchmarkScorers.Exact(answer, Load("gsm8k-1.1.zip").Tasks.Single().Scorer).Passed);

    [Theory]
    [InlineData("B", true)]
    [InlineData("B. 2", true)]
    [InlineData("**B**", true)]
    [InlineData("Answer: B", true)]
    [InlineData("The correct answer is B.", true)]
    [InlineData("<think>A?</think>B", true)]
    [InlineData("A", false)]
    [InlineData("b is not said as a letter", false)]
    [InlineData("Because of that, D", false)]
    public void Mmlu_answers_are_graded_by_the_letter_they_give(string answer, bool passes) =>
        Assert.Equal(passes, BenchmarkScorers.Pattern(answer, Load("mmlu-1.2.zip").Tasks.Single(t => t.Prompt.StartsWith("What is 1+1", StringComparison.Ordinal)).Scorer).Passed);

    [Fact]
    public void A_code_answers_block_is_run_with_the_datasets_own_tests()
    {
        var program = BenchmarkScorers.Program("Here:\n```python\ndef double(x):\n    return 2 * x\n```\n", Load("humaneval-1.1.zip").Tasks.Single().Scorer);
        Assert.StartsWith("def double(x):", program);
        Assert.Contains("def check(candidate):", program);
        Assert.EndsWith("check(double)\n", program);
    }

    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "publicbenchmarks");

    /// <summary>Each set tools/public-benchmarks.py makes (from stand-in rows), with the answer a stand-in model that knows it gives.</summary>
    public static TheoryData<string> Sets() => [.. Directory.GetFiles(Dir, "*.reference.json").Select(f => Path.GetFileName(f).Replace(".reference.json", "", StringComparison.Ordinal)).Order()];

    [Theory]
    [MemberData(nameof(Sets))]
    public void A_stand_in_model_that_knows_the_answers_passes_every_task_Arena_grades_by_rule_and_one_that_does_not_fails(string key)
    {
        var bundle = Directory.GetFiles(Dir, $"{key}-*.zip").Single(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), $"^{System.Text.RegularExpressions.Regex.Escape(key)}-[0-9.]+\\.zip$"));
        var content = BenchmarkBundle.Read(File.ReadAllBytes(bundle));
        var right = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Dir, $"{key}.reference.json")))!;
        Assert.Equal(key, content.Benchmark);
        foreach (var t in content.Tasks)
        {
            switch (t.Scorer.Type)
            {
                case "exact":
                    Assert.True(BenchmarkScorers.Exact(right[t.Id], t.Scorer).Passed, $"{t.Id}: the right answer fails");
                    Assert.False(BenchmarkScorers.Exact("No idea.", t.Scorer).Passed, $"{t.Id}: a wrong answer passes");
                    break;
                case "regex":
                    Assert.True(BenchmarkScorers.Pattern(right[t.Id], t.Scorer).Passed, $"{t.Id}: the right answer fails");
                    Assert.False(BenchmarkScorers.Pattern("No idea.", t.Scorer).Passed, $"{t.Id}: a wrong answer passes");
                    break;
                case "judge":
                    Assert.False(string.IsNullOrWhiteSpace(t.Scorer.Rubric), $"{t.Id}: the judge has no rubric");  // a set with an answer to match says "reference"; a behaviour set (refusals, grounding) says what is wanted
                    break;
                default:
                    Assert.Equal("code", t.Scorer.Type); // run in the sandbox: BenchmarkRunTests
                    break;
            }
        }
    }
}
