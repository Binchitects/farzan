// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Llm.Tests;

/// <summary>
/// Runs that go on to their final answer: a task of 45 rounds of tool calls is answered after its last round, with no
/// round cap cutting it short; a model that calls the same tool with the same arguments a third time is told to answer
/// then, and the answer says why and that it can go on; the admin's ceiling still holds.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class LongRunTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp(Dictionary<string, string?>? settings = null) =>
        app.Create(app.ConnectionStringFor("long_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), settings);

    private static async Task<(TestBrowser B, string Email)> PersonAsync(WebApplicationFactory<Program> f)
    {
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "lr" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        return (await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!), $"{name}@example.test");
    }

    private static async Task<List<JsonElement>> AskAsync(TestBrowser b, string text)
    {
        var made = await b.PostAsync("/api/chat/conversations", new { tools = new[] { "calculator", "time" } });
        await StatusAssert.Is(HttpStatusCode.Created, made);
        var id = (await b.JsonAsync(made)).GetProperty("id").GetGuid();
        var res = await b.PostAsync($"/api/chat/conversations/{id}/messages", new { content = text });
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}");
        return [.. (await res.Content.ReadAsStringAsync()).Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Where(l => l.StartsWith("data: ", StringComparison.Ordinal)).Select(l => JsonDocument.Parse(l[6..]).RootElement)];
    }

    private static string Script(IEnumerable<object[]> rounds) => "[script " + JsonSerializer.Serialize(rounds) + "]";

    [Fact]
    public async Task A_task_of_45_rounds_of_tool_calls_runs_to_its_answer()
    {
        await using var f = NewApp();
        var (b, _) = await PersonAsync(f);
        var rounds = Enumerable.Range(1, 45).Select(i => new object[] { new { name = "calculate", arguments = new { expression = $"{i}*2" } } });
        var events = await AskAsync(b, "Work it out step by step " + Script(rounds));
        Assert.Equal(45, events.Count(e => e.GetProperty("type").GetString() == "tool_result"));
        Assert.Contains(events, e => e.GetProperty("type").GetString() == "done");
        Assert.DoesNotContain(events, e => e.GetProperty("type").GetString() == "notice" && e.GetProperty("kind").GetString() == "rounds_ended");
        Assert.Contains(events, e => e.GetProperty("type").GetString() == "content" && e.GetProperty("text").GetString()!.Contains("Found it", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_same_call_a_third_time_ends_the_rounds_and_the_answer_says_why_and_can_go_on()
    {
        await using var f = NewApp();
        var (b, email) = await PersonAsync(f);
        // The same call, round after round, with its arguments written differently each time.
        var same = new object[] { new { name = "calculate", arguments = new { expression = "1+1" } } };
        var events = await AskAsync(b, "Again and again " + Script(Enumerable.Repeat(same, 10)));
        Assert.Equal(3, events.Count(e => e.GetProperty("type").GetString() == "tool_result"));
        var ended = events.Single(e => e.GetProperty("type").GetString() == "notice" && e.GetProperty("kind").GetString() == "rounds_ended");
        Assert.Contains("calculate was called with the same arguments 3 times", ended.GetProperty("text").GetString(), StringComparison.Ordinal);
        // The model was told on its last round, and could not call again.
        var last = app.Model.Requests.Last(r => r.Body["user"]?.GetValue<string>() == email).Body;
        Assert.Equal("none", last["tool_choice"]?.GetValue<string>());
        Assert.Contains("same arguments 3 times", last["messages"]!.AsArray().Last()!["content"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_admins_ceiling_still_holds()
    {
        await using var f = NewApp(new() { ["Chat:MaxToolRounds"] = "4" });
        var (b, _) = await PersonAsync(f);
        var rounds = Enumerable.Range(1, 10).Select(i => new object[] { new { name = "calculate", arguments = new { expression = $"{i}+0" } } });
        var events = await AskAsync(b, "Go " + Script(rounds));
        Assert.Equal(4, events.Count(e => e.GetProperty("type").GetString() == "tool_result"));
        Assert.Contains("the most rounds of tool calls an answer may take (4)",
            events.Single(e => e.GetProperty("type").GetString() == "notice" && e.GetProperty("kind").GetString() == "rounds_ended").GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_guard_counts_a_call_by_its_tool_and_arguments_however_they_are_written()
    {
        var guard = new LoopGuard(ceiling: 100);
        JsonArray Calls(string args) => [new JsonObject { ["function"] = new JsonObject { ["name"] = "read_file", ["arguments"] = args } }];
        guard.Saw(Calls("""{"path":"a.c","from":1}"""));
        guard.Saw(Calls("""{ "from": 1, "path": "a.c" }"""));
        Assert.False(guard.Last(2));
        guard.Saw(Calls("""{"path":"b.c","from":1}"""));
        Assert.False(guard.Last(3));
        guard.Saw(Calls("""{"from":1,"path":"a.c"}"""));
        Assert.True(guard.Last(4));
        Assert.Equal("loop", guard.Kind);
        Assert.False(new LoopGuard(ceiling: 5).Last(4));
        var ceiling = new LoopGuard(ceiling: 5);
        Assert.True(ceiling.Last(5));
        Assert.Equal("ceiling", ceiling.Kind);
    }
}
