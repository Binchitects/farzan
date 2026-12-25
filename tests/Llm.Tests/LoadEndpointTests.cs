// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Api.Load;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>Admin → Benchmarks → Load test: the estimate, the confirm a big test needs, a run through the gateway, stop, and what is kept.</summary>
[Collection(nameof(AppCollection))]
public sealed class LoadEndpointTests(AppFixture app)
{
    private const string Model = "Qwen3.8-Flash-Next";

    private static object Body(int start, int step, int max, int seconds, double think = 0.05, bool confirm = false, string target = "gateway", bool stream = true, string model = Model) => new
    {
        model, target, confirm, parameters = new { startUsers = start, stepUsers = step, maxUsers = max, stepSeconds = seconds, thinkSeconds = think, promptTokens = 16, maxTokens = 16, stream, requestTimeoutSeconds = 20 },
    };

    [Fact]
    public async Task A_big_test_is_refused_without_a_confirm_and_what_cannot_run_is_said_before_it_starts()
    {
        var admin = await new TestBrowser(app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);
        var estimate = await admin.JsonAsync(await admin.PostAsync("/api/admin/benchmarks/load/estimate", Body(64, 64, 1024, 30)));
        Assert.True(estimate.GetProperty("needsConfirm").GetBoolean());
        Assert.Equal(1024, estimate.GetProperty("peakUsers").GetInt32());
        Assert.Equal(16, estimate.GetProperty("steps").GetArrayLength());
        Assert.Equal(480, estimate.GetProperty("seconds").GetInt32());
        Assert.True(estimate.GetProperty("filesNeeded").GetInt64() > 1024);

        var refused = await admin.PostAsync("/api/admin/benchmarks/load/runs", Body(64, 64, 1024, 30));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("confirm", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/benchmarks/load/runs", Body(1, 1, 2000, 30)));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/benchmarks/load/runs", Body(1, 1, 2, 5, model: "no-such-model")));
        // The gateway always streams: asking without streaming is asking an engine straight.
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/benchmarks/load/runs", Body(1, 1, 2, 5, stream: false)));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/benchmarks/load/runs", Body(1, 1, 2, 5, target: "elsewhere")));
    }

    [Fact]
    public async Task A_test_through_the_gateway_is_kept_step_by_step_with_its_knee_and_one_runs_at_a_time_and_stop_ends_it_at_once()
    {
        var admin = await new TestBrowser(app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);
        var runner = app.Factory.Services.GetRequiredService<LoadRunner>();

        var id = (await admin.JsonAsync(await admin.PostAsync("/api/admin/benchmarks/load/runs", Body(1, 1, 2, 1)))).GetProperty("id").GetGuid();
        // One at a time.
        await StatusAssert.Is(HttpStatusCode.Conflict, await admin.PostAsync("/api/admin/benchmarks/load/runs", Body(1, 1, 2, 1)));
        await runner.Finished(id).WaitAsync(TimeSpan.FromSeconds(60));
        var run = await admin.JsonAsync(await admin.GetAsync($"/api/admin/benchmarks/load/runs/{id}"));
        Assert.Equal("done", run.GetProperty("status").GetString());
        Assert.Equal(2, run.GetProperty("stepsDone").GetInt32());
        var steps = run.GetProperty("steps").EnumerateArray().ToList();
        Assert.Equal([1, 2], steps.Select(s => s.GetProperty("users").GetInt32()));
        Assert.All(steps, s => Assert.True(s.GetProperty("requests").GetInt32() > 0));
        Assert.Equal(2, run.GetProperty("kneeUsers").GetInt32());
        Assert.True(run.GetProperty("peakTokensPerSecond").GetDouble() > 0);
        Assert.Equal("gateway", run.GetProperty("target").GetString());
        Assert.Equal(1, run.GetProperty("parameters").GetProperty("startUsers").GetInt32());
        // Dashboards' capacity of the model is what the test found.
        var capacity = await new Llm.Api.Models.ModelCapacity(app.Factory.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System).GetAsync();
        Assert.Equal(run.GetProperty("peakTokensPerSecond").GetDouble(), capacity[Model].TokensPerSecond);
        Assert.Equal(run.GetProperty("peakUsers").GetInt32(), capacity[Model].AtOnce);
        // The list leaves the steps out, and has the run.
        var listed = (await admin.JsonAsync(await admin.GetAsync("/api/admin/benchmarks/load/runs"))).EnumerateArray().First(r => r.GetProperty("id").GetGuid() == id);
        Assert.False(listed.TryGetProperty("steps", out var inList) && inList.ValueKind != JsonValueKind.Null);

        // A long one, stopped: it ends within seconds, not at the end of its step.
        var long1 = (await admin.JsonAsync(await admin.PostAsync("/api/admin/benchmarks/load/runs", Body(1, 1, 3, 300, think: 1, confirm: true)))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync($"/api/admin/benchmarks/load/runs/{long1}/stop", new { }));
        await runner.Finished(long1).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("stopped", (await admin.JsonAsync(await admin.GetAsync($"/api/admin/benchmarks/load/runs/{long1}"))).GetProperty("status").GetString());
        await StatusAssert.Is(HttpStatusCode.Conflict, await admin.PostAsync($"/api/admin/benchmarks/load/runs/{long1}/stop", new { }));

        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"/api/admin/benchmarks/load/runs/{long1}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.GetAsync($"/api/admin/benchmarks/load/runs/{long1}"));
    }

    [Fact]
    public async Task Only_those_who_manage_models_may_load_test()
    {
        var anonymous = new TestBrowser(app.Factory);
        Assert.True((await anonymous.PostAsync("/api/admin/benchmarks/load/estimate", Body(1, 1, 2, 5))).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
    }
}
