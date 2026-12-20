// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Api.Studio;
using Llm.Core.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>Skills and memories in automations and pipelines: given to steps and reports, and learnt from a run that went wrong.</summary>
[Collection(nameof(AppCollection))]
public sealed class AutomationMemoryTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp() =>
        app.Create(app.ConnectionStringFor("automem_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>());

    private static async Task<JsonElement> RunAsync(TestBrowser b, WebApplicationFactory<Program> f, Guid workflow)
    {
        var started = (await b.JsonAsync(await b.PostAsync($"/api/studio/{workflow}/run", new { text = "" }))).GetProperty("id").GetGuid();
        await f.Services.GetRequiredService<StudioRuns>().Finished(started).WaitAsync(TimeSpan.FromSeconds(30));
        return await b.JsonAsync(await b.GetAsync($"/api/studio/runs/{started}"));
    }

    /// <summary>What the model was sent in the requests that hold <paramref name="marker"/>.</summary>
    private List<string> SentWith(string marker) =>
        [.. app.Model.Requests.Select(r => r.Body["messages"]?.ToJsonString() ?? "").Where(m => m.Contains(marker, StringComparison.Ordinal))];

    private static async Task<Guid> WorkflowAsync(TestBrowser b, string name, params object[] steps)
    {
        var made = await b.PostAsync("/api/studio", new { name, flow = new { trigger = new { kind = "manual" }, steps } });
        await StatusAssert.Is(HttpStatusCode.Created, made);
        return (await b.JsonAsync(made)).GetProperty("workflow").GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_step_follows_its_skills_and_is_given_memories_unless_it_asks_for_none()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await StatusAssert.Is(HttpStatusCode.Created, await admin.PostAsync("/api/skills", new { name = "terse-report", title = "Terse report", description = "How to report", instructions = "Answer in one line. SKILLMARK" }));
        var remembered = await admin.PostAsync("/api/account/memories", new { text = "The nightly backup runs as root. MEMMARK" });
        Assert.True(remembered.IsSuccessStatusCode, await remembered.Content.ReadAsStringAsync());

        var with = await WorkflowAsync(admin, "With", new { id = "a", kind = "ask", prompt = "Judge this WITHMARK", skills = new[] { "terse-report" } });
        Assert.Equal("done", (await RunAsync(admin, f, with)).GetProperty("status").GetString());
        var sent = Assert.Single(SentWith("WITHMARK"));
        Assert.Contains("SKILLMARK", sent, StringComparison.Ordinal);
        Assert.Contains("MEMMARK", sent, StringComparison.Ordinal);

        var without = await WorkflowAsync(admin, "Without", new { id = "a", kind = "ask", prompt = "Judge this NOMARK", memory = false });
        await RunAsync(admin, f, without);
        Assert.DoesNotContain("MEMMARK", Assert.Single(SentWith("NOMARK")), StringComparison.Ordinal);

        var missing = await WorkflowAsync(admin, "Missing", new { id = "a", kind = "ask", prompt = "x", skills = new[] { "not-there" } });
        Assert.Contains("not-there", (await RunAsync(admin, f, missing)).GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_that_fails_proposes_a_lesson_and_a_kept_one_is_given_to_the_next_run()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var id = await WorkflowAsync(admin, "Breaks",
            new { id = "a", kind = "ask", prompt = """Sum it LESSONRUN [json:{"lesson":"Check the sum before using it. LESSONMARK","improve":[]}]""" },
            new { id = "b", kind = "tool", tool = "calculator", function = "calculate", arguments = new Dictionary<string, string> { ["expression"] = "1/" } });
        Assert.Equal("failed", (await RunAsync(admin, f, id)).GetProperty("status").GetString());

        Guid lesson;
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var made = await db.Memories.SingleAsync(m => m.ProjectKey == AutomationMemory.Workflow(id));
            // Proposed only: what a run read cannot write itself into memory.
            Assert.True(made.Proposed);
            lesson = made.Id;
        }
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync($"/api/account/memories/{lesson}/keep"));
        var next = await WorkflowAsync(admin, "Other", new { id = "a", kind = "ask", prompt = "OTHERRUN" });
        await RunAsync(admin, f, next);
        // Another automation is not given this one's lesson; this one is.
        Assert.DoesNotContain("LESSONMARK", Assert.Single(SentWith("OTHERRUN")), StringComparison.Ordinal);
        await RunAsync(admin, f, id);
        Assert.Contains(SentWith("LESSONRUN"), m => m.Contains("Sum it", StringComparison.Ordinal) && m.Contains("Check the sum before using it", StringComparison.Ordinal) && m.Contains("(lesson", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_pipelines_notes_and_skills_go_with_its_report()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await StatusAssert.Is(HttpStatusCode.Created, await admin.PostAsync("/api/skills", new { name = "auth-logs", title = "Auth logs", description = "Reading sign-in logs", instructions = "Group by user. AUTHSKILL" }));
        var id = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new
        {
            name = "Noted", spec = new { rules = new[] { new { name = "shadow", contains = "shadow" } }, skills = new[] { "auth-logs" } },
        }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync($"/api/admin/pipelines/{id}/notes", new { text = "web1 reads shadow at night: expected. NOTEMARK" }));
        await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.PostAsync(new Uri($"/api/admin/pipelines/{id}/upload", UriKind.Relative), new StringContent("cat /etc/shadow REPORTEVENT\n")));
        for (var i = 0; (await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{id}"))).GetProperty("queued").GetInt64() > 0; i++)
        {
            Assert.True(i < 300, "The queue did not empty.");
            await Task.Delay(100);
        }
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync($"/api/admin/pipelines/{id}/report", new { hours = 0 }));
        var sent = Assert.Single(SentWith("REPORTEVENT"));
        Assert.Contains("NOTEMARK", sent, StringComparison.Ordinal);
        Assert.Contains("AUTHSKILL", sent, StringComparison.Ordinal);
        var note = Assert.Single((await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{id}/notes"))).EnumerateArray().ToList());
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"/api/admin/pipelines/{id}/notes/{note.GetProperty("id").GetGuid()}", UriKind.Relative)));
    }
}
