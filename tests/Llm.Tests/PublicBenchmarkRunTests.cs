// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Benchmarks;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Each bundle tools/public-benchmarks.py makes (from stand-in rows), loaded through the API and run to its end through the
/// runner and the gateway, on a stand-in model that knows the answers ([say X] in each prompt) and on one that does not:
/// every task is graded, the first scores 100 and the second 0. Judged sets are graded by a stand-in judge.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class PublicBenchmarkRunTests(AppFixture app)
{
    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "publicbenchmarks");

    public static TheoryData<string> Sets() => PublicBenchmarkTests.Sets();

    private static string BundleOf(string key) => Directory.GetFiles(Dir, $"{key}-*.zip")
        .Single(f => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), $"^{System.Text.RegularExpressions.Regex.Escape(key)}-[0-9.]+\\.zip$"));

    /// <summary>The bundle as the converter wrote it, with each prompt asking the stand-in model for one answer, under a key of its own.</summary>
    private static byte[] Asking(string key, string suffix, Func<BenchmarkTask, string> answer, out int tasks)
    {
        var path = BundleOf(key);
        using var zip = new ZipArchive(new MemoryStream(File.ReadAllBytes(path)), ZipArchiveMode.Read);
        var manifest = JsonNode.Parse(new StreamReader(zip.GetEntry("benchmark.yaml")!.Open()).ReadToEnd())!.AsObject();
        manifest["benchmark"] = $"{key}-{suffix}";
        var read = BenchmarkBundle.Read(File.ReadAllBytes(path)).Tasks;
        tasks = read.Count;
        var lines = new StringBuilder();
        foreach (var line in new StreamReader(zip.GetEntry("tasks.jsonl")!.Open()).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var t = JsonNode.Parse(line)!.AsObject();
            var task = read.Single(x => x.Id == t["id"]!.GetValue<string>());
            t["prompt"] = t["prompt"]!.GetValue<string>() + $" [say {answer(task)}]";
            lines.AppendLine(t.ToJsonString());
        }
        var output = new MemoryStream();
        using (var z = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            using (var w = new StreamWriter(z.CreateEntry("benchmark.yaml").Open()))
            {
                w.Write(manifest.ToJsonString());
            }
            using (var w = new StreamWriter(z.CreateEntry("tasks.jsonl").Open()))
            {
                w.Write(lines.ToString());
            }
        }
        return output.ToArray();
    }

    private async Task<JsonElement> RunAsync(TestBrowser admin, byte[] zip, bool judged)
    {
        var part = new ByteArrayContent(zip);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        var id = (await admin.JsonAsync(await admin.Http.PostAsync(new Uri("/api/admin/benchmarks", UriKind.Relative), new MultipartFormDataContent { { part, "file", "bundle.zip" } }))).GetProperty("id").GetGuid();
        var run = (await admin.JsonAsync(await admin.PostAsync("/api/admin/benchmarks/runs", new { benchmark = id, models = new[] { "Qwen3.8-Flash-Next" }, judge = judged ? "Qwen3.8-Flash-Next" : null, concurrency = 8 })))[0]
            .GetProperty("id").GetGuid();
        var runner = app.Factory.Services.GetRequiredService<BenchmarkRunner>();
        while (true)
        {
            var finished = runner.Finished(run);
            var read = await admin.JsonAsync(await admin.GetAsync($"/api/admin/benchmarks/runs/{run}"));
            if (read.GetProperty("run").GetProperty("status").GetString() is not ("queued" or "running"))
            {
                return read;
            }
            await finished.WaitAsync(TimeSpan.FromSeconds(120));
        }
    }

    [Theory]
    [MemberData(nameof(Sets))]
    public async Task A_converted_set_runs_to_its_end_and_scores_a_model_that_knows_it_100_and_one_that_does_not_0(string key)
    {
        var content = BenchmarkBundle.Read(File.ReadAllBytes(BundleOf(key)));
        if (content.Tasks.Any(t => t.Scorer.Type == "code"))
        {
            return; // run in the sandbox: BenchmarkRunTests
        }
        var right = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Dir, $"{key}.reference.json")))!;
        var judged = content.Tasks.Any(t => t.Scorer.Type == "judge");
        var admin = await new TestBrowser(app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);

        var knows = await RunAsync(admin, Asking(key, "knows", t => right.GetValueOrDefault(t.Id, "Some answer."), out var n), judged);
        var run = knows.GetProperty("run");
        Assert.True(run.GetProperty("status").GetString() == "done", run.GetProperty("error").GetString());
        Assert.Equal(n, run.GetProperty("scored").GetInt32());
        Assert.Equal(n, run.GetProperty("passed").GetInt32());
        Assert.Equal(100, run.GetProperty("score").GetDouble());

        var ignorant = (await RunAsync(admin, Asking(key, "ignorant", _ => "No idea.", out _), judged)).GetProperty("run");
        Assert.True(ignorant.GetProperty("status").GetString() == "done", ignorant.GetProperty("error").GetString());
        Assert.Equal(n, ignorant.GetProperty("scored").GetInt32());
        Assert.Equal(0, ignorant.GetProperty("passed").GetInt32());
        Assert.Equal(0, ignorant.GetProperty("score").GetDouble());
    }
}
