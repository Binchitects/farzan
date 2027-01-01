// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Diagnostics;
using System.Formats.Tar;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Llm.Tests;

/// <summary>
/// The code review sandbox as the app sees it: the agent's jobs taken from its folder as services/sandbox/runner.py takes them
/// (its own tests, tests/deploy/test_sandbox_agent.py, run that one), and a stand-in for Code Arena (tests/fakes/code-arena)
/// really run on the workspace, its requests carried to the app through the calls folder. No Python here: the tests' image has none.
/// </summary>
public sealed class FakeAgentSandbox : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public string Dir { get; } = Directory.CreateTempSubdirectory("llm-agent-sandbox-").FullName;
    /// <summary>What the runner says in its heartbeat it cannot run anything for.</summary>
    public string? Problem { get; set; }
    /// <summary>The jobs it was given: the job.json of the runner, and Code Arena's own; and each workspace's files.</summary>
    public List<(JsonObject Runner, JsonObject Agent, List<string> Files)> Jobs { get; } = [];
    /// <summary>The skills each job was handed, where Code Arena reads a person's own: their files' texts by path.</summary>
    public List<Dictionary<string, string>> Skills { get; } = [];
    /// <summary>Done as each job's program ended, before its result goes back.</summary>
    public Func<Task>? Ended { get; set; }

    public FakeAgentSandbox()
    {
        foreach (var d in new[] { "in", "out", "cancel", "calls" })
        {
            Directory.CreateDirectory(Path.Combine(Dir, d));
        }
        Beat();
        _loop = Task.Run(LoopAsync);
    }

    private static string Program => Path.GetFullPath(Path.Combine(AppFixture.PluginsPath, "..", "tests", "fakes", "code-arena"));

    public void Beat()
    {
        var beat = new JsonObject { ["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, ["slots"] = 1, ["busy"] = 0, ["started"] = 1.0 };
        if (Problem is { } problem)
        {
            beat["problem"] = problem;
        }
        File.WriteAllText(Path.Combine(Dir, ".heartbeat"), beat.ToJsonString());
        File.Move(Path.Combine(Dir, ".heartbeat"), Path.Combine(Dir, "heartbeat"), overwrite: true);
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            Beat();
            foreach (var job in Directory.GetDirectories(Path.Combine(Dir, "in")).Where(d => !Path.GetFileName(d).StartsWith('.')))
            {
                await RunAsync(job);
            }
            await Task.Delay(20);
        }
    }

    private async Task RunAsync(string job)
    {
        var id = Path.GetFileName(job);
        var work = Directory.CreateTempSubdirectory("llm-agent-work-").FullName;
        Directory.Move(job, Path.Combine(work, "src"));
        string At(string name) => Path.Combine(work, name);
        var said = JsonNode.Parse(await File.ReadAllTextAsync(At("src/job.json")))!.AsObject();
        foreach (var d in new[] { "workspace", "home", "code-arena", "tmp", "out" })
        {
            Directory.CreateDirectory(At(d));
        }
        await TarFile.ExtractToDirectoryAsync(At("src/files/workspace.tar"), At("workspace"), overwriteFiles: false);
        var skills = Path.Combine(At("code-arena"), "config", "skills");
        if (File.Exists(At("src/files/skills.tar")))
        {
            Directory.CreateDirectory(skills);
            await TarFile.ExtractToDirectoryAsync(At("src/files/skills.tar"), skills, overwriteFiles: false);
        }
        Skills.Add(Directory.Exists(skills) ? Directory.GetFiles(skills, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(skills, f), File.ReadAllText) : []);
        Jobs.Add((said, JsonNode.Parse(await File.ReadAllTextAsync(At("src/files/job.json")))!.AsObject(),
            [.. Directory.GetFiles(At("workspace"), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(At("workspace"), f)).Order(StringComparer.Ordinal)]));

        var key = said["agent"]!["key"]!.GetValue<string>();
        Directory.CreateDirectory(Path.Combine(Dir, "calls", id));
        using var relay = Listening(out var url);
        using var over = new CancellationTokenSource();
        var serving = Task.Run(() => ServeAsync(relay, id, key, over.Token));
        var start = new ProcessStartInfo("bash") { RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = At("home") };
        foreach (var a in new[] { Program, "-p", "", "--job-file", At("src/files/job.json"), "--result-file", At("out/result.json"), "--output", "json", "-C", At("workspace"), "--benchmark" })
        {
            start.ArgumentList.Add(a);
        }
        start.Environment.Clear();
        foreach (var (k, v) in new Dictionary<string, string>
        {
            ["PATH"] = "/usr/local/bin:/usr/bin:/bin", ["HOME"] = At("home"), ["TMPDIR"] = At("tmp"), ["CODE_ARENA_HOME"] = At("code-arena"), ["ARENA_URL"] = url, ["ARENA_GATEWAY_URL"] = url, ["ARENA_API_KEY"] = key,
        })
        {
            start.Environment[k] = v;
        }
        using var process = Process.Start(start)!;
        var (stdout, stderr) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        await process.WaitForExitAsync();
        await over.CancelAsync();
        relay.Stop();
        await serving;
        if (Ended is { } ended)
        {
            await ended();
        }

        var made = Path.Combine(Dir, "out", ".tmp-" + id);
        Directory.CreateDirectory(Path.Combine(made, "files"));
        if (File.Exists(At("out/result.json")))
        {
            File.Copy(At("out/result.json"), Path.Combine(made, "files", "result.json"));
        }
        await File.WriteAllTextAsync(Path.Combine(made, "result.json"), new JsonObject
        {
            ["exit_code"] = process.ExitCode, ["timed_out"] = false, ["cancelled"] = false, ["stdout"] = await stdout, ["stdout_cut"] = false, ["stderr"] = await stderr, ["stderr_cut"] = false,
            ["skipped_files"] = new JsonArray(), ["duration_ms"] = 1,
        }.ToJsonString());
        Directory.Delete(Path.Combine(Dir, "calls", id), recursive: true);
        Directory.Delete(work, recursive: true);
        Directory.Move(made, Path.Combine(Dir, "out", id));
    }

    private static HttpListener Listening(out string url)
    {
        for (var tries = 0; ; tries++)
        {
            var port = Random.Shared.Next(20_000, 60_000);
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
                url = $"http://127.0.0.1:{port}";
                return listener;
            }
            catch (HttpListenerException) when (tries < 20)
            {
                listener.Close();
            }
        }
    }

    /// <summary>The relay: only with the run's key, each request left for the app as a call and its answer given back.</summary>
    private async Task ServeAsync(HttpListener relay, string id, string key, CancellationToken ct)
    {
        var n = 0;
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext http;
            try
            {
                http = await relay.GetContextAsync().WaitAsync(ct);
            }
            catch (Exception ex) when (ex is OperationCanceledException or HttpListenerException or ObjectDisposedException)
            {
                return;
            }
            var (status, body) = (401, Encoding.UTF8.GetBytes("""{"error":{"message":"This relay takes only its own run's key."}}"""));
            if (http.Request.Headers["Authorization"] == $"Bearer {key}")
            {
                using var reader = new StreamReader(http.Request.InputStream, Encoding.UTF8);
                var path = Path.Combine(Dir, "calls", id, $"{++n}.json");
                var call = new JsonObject
                {
                    ["name"] = "http", ["args"] = new JsonObject
                    {
                        ["method"] = http.Request.HttpMethod, ["path"] = http.Request.RawUrl, ["body"] = await reader.ReadToEndAsync(ct),
                        ["headers"] = new JsonObject { ["x-arena-source"] = http.Request.Headers["X-Arena-Source"] },
                    },
                };
                await File.WriteAllTextAsync(path + ".tmp", call.ToJsonString(), ct);
                File.Move(path + ".tmp", path);
                var answer = Path.ChangeExtension(path, ".out.json");
                while (!File.Exists(answer))
                {
                    await Task.Delay(5, ct);
                }
                var got = JsonNode.Parse(await File.ReadAllTextAsync(answer, ct))!;
                status = got["status"]?.GetValue<int>() ?? 502;
                body = got["body64"] is { } raw ? Convert.FromBase64String(raw.GetValue<string>()) : Encoding.UTF8.GetBytes(got["body"]?.GetValue<string>() ?? "");
            }
            http.Response.StatusCode = status;
            await http.Response.OutputStream.WriteAsync(body, ct);
            http.Response.Close();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _loop;
        _stop.Dispose();
        Directory.Delete(Dir, recursive: true);
    }
}
