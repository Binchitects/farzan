// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Api.Gateway;
using Llm.Api.Models;
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Llm.Tests;

/// <summary>How hard a model thinks when nobody asks: the level an admin set for it, else its record's, else the global default; none for a model that does not think.</summary>
[Collection(nameof(AppCollection))]
public sealed class ThinkingPerModelTests(AppFixture app)
{
    private static readonly ChatOptions Options = new() { ThinkingPresets = "xhigh:Deep,low:Quick,off:None", DefaultThinking = "xhigh" };

    [Theory]
    [InlineData(true, "low", "off", "low", "set")]
    [InlineData(true, null, "off", "off", "model")]
    [InlineData(true, null, null, "xhigh", "global")]
    [InlineData(true, " LOW ", null, "low", "set")]
    [InlineData(true, "ultra", "also-not-a-level", "xhigh", "global")]
    [InlineData(false, "low", "off", null, "none")]
    public void A_models_level_is_the_one_set_then_its_records_then_the_global_default(bool thinks, string? set, string? recorded, string? level, string source) =>
        Assert.Equal((level, source), ThinkingPresets.Of(thinks, set, recorded, Options));

    [Fact]
    public void A_global_default_that_is_no_level_gives_none()
    {
        Assert.Equal((null, "none"), ThinkingPresets.Of(true, null, null, new ChatOptions { ThinkingPresets = "low:Quick", DefaultThinking = "medium" }));
    }

    [Fact]
    public void The_apis_request_gets_the_models_level_unless_it_names_one_and_a_model_that_does_not_think_gets_none()
    {
        static JsonObject Chat(string extra = "") => (JsonObject)JsonNode.Parse("{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}]" + extra + "}")!;
        var thinks = new GatewayModel("m", null, null, false, true, true, null, null, null, ThinkingLevel: "low");
        var mute = thinks with { Thinking = false };

        var plain = Chat();
        ThinkingPresets.Apply(plain, thinks, Options);
        Assert.Equal("low", plain["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());

        var off = Chat();
        ThinkingPresets.Apply(off, thinks with { ThinkingLevel = "off" }, Options);
        Assert.False(off["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());

        // What the caller asked for stays, in each of the ways it can ask.
        foreach (var extra in new[] { ",\"chat_template_kwargs\":{\"reasoning_effort\":\"xhigh\"}", ",\"chat_template_kwargs\":{\"enable_thinking\":true}", ",\"reasoning_effort\":\"high\"", ",\"reasoning\":{\"effort\":\"high\"}" })
        {
            var asked = Chat(extra);
            var before = asked.ToJsonString();
            ThinkingPresets.Apply(asked, thinks, Options);
            Assert.Equal(before, asked.ToJsonString());
        }

        var other = Chat(",\"chat_template_kwargs\":{\"keep\":1}");
        ThinkingPresets.Apply(other, thinks, Options);
        Assert.Equal((1, "low"), (other["chat_template_kwargs"]!["keep"]!.GetValue<int>(), other["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>()));

        var refused = Chat(",\"chat_template_kwargs\":{\"reasoning_effort\":\"low\"},\"reasoning_effort\":\"low\",\"reasoning\":{\"effort\":\"low\"}");
        ThinkingPresets.Apply(refused, mute, Options);
        Assert.Null(refused["chat_template_kwargs"]);
        Assert.Null(refused["reasoning_effort"]);
        Assert.Null(refused["reasoning"]);
        var unsent = Chat();
        ThinkingPresets.Apply(unsent, mute, Options);
        Assert.Equal(Chat().ToJsonString(), unsent.ToJsonString());
        // A model the gateway does not list is left alone.
        var unknown = Chat(",\"reasoning_effort\":\"high\"");
        ThinkingPresets.Apply(unknown, null, Options);
        Assert.Equal("high", unknown["reasoning_effort"]!.GetValue<string>());
    }

    private WebApplicationFactory<Program> NewApp()
    {
        var gateway = new FakeGateway();
        gateway.Models.Add(new GatewayModel("Set-Model", 32768, 8192, false, true, true, 0.1m, 0.01m, 0.4m, ThinkingDefault: "off", ThinkingLevel: "low"));
        gateway.Models.Add(new GatewayModel("Record-Model", 32768, 8192, false, true, true, 0.1m, 0.01m, 0.4m, ThinkingDefault: "off"));
        gateway.Models.Add(new GatewayModel("Plain-Model", 32768, 8192, false, true, true, 0.1m, 0.01m, 0.4m));
        gateway.Models.Add(new GatewayModel("Mute-Model", 32768, 8192, false, true, false, 0.1m, 0.01m, 0.4m, ThinkingLevel: "low"));
        return app.Create(app.ConnectionStringFor("thinkm_" + Guid.NewGuid().ToString("N")[..8]), gateway,
            new Dictionary<string, string?> { ["Chat:DefaultThinking"] = "xhigh", ["Chat:ThinkingPresets"] = "xhigh:Deep,low:Quick,off:None" });
    }

    /// <summary>The answer's own request: the last that carries the person's tools (a title or a summary has none).</summary>
    private JsonObject LastBody(string model) => app.Model.Requests.Last(r => r.Body["model"]?.GetValue<string>() == model && r.Body["messages"]![0]!["content"]!.GetValue<string>().StartsWith("Today is", StringComparison.Ordinal)).Body;

    [Fact]
    public async Task The_chat_asks_each_model_at_its_own_level_and_a_choice_in_the_chat_wins()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "tp" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var b = await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!);

        var config = await b.JsonAsync(await b.GetAsync("/api/chat/config"));
        Assert.Equal("xhigh", config.GetProperty("defaultThinking").GetString()); // the company default, for a client that reads one level (Code Arena); each model has its own in thinkingDefault
        var levels = config.GetProperty("models").EnumerateArray().ToDictionary(m => m.GetProperty("name").GetString()!, m => m.GetProperty("thinkingDefault").GetString());
        Assert.Equal(("low", "off", "xhigh", null), (levels["Set-Model"], levels["Record-Model"], levels["Plain-Model"], levels["Mute-Model"]));

        async Task<JsonObject> AskAsync(string model, string? thinking = null)
        {
            var res = await b.PostAsync("/api/chat/conversations", new { model, thinking, useCoreIntel = false });
            await StatusAssert.Is(HttpStatusCode.Created, res);
            var id = (await b.JsonAsync(res)).GetProperty("id").GetGuid();
            var sent = await b.PostAsync($"/api/chat/conversations/{id}/messages", new { content = "hi " + Guid.NewGuid().ToString("N")[..6] });
            Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
            await sent.Content.ReadAsStringAsync();
            return LastBody(model);
        }

        Assert.Equal("low", (await AskAsync("Set-Model"))["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
        Assert.False((await AskAsync("Record-Model"))["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.Equal("xhigh", (await AskAsync("Plain-Model"))["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
        Assert.Null((await AskAsync("Mute-Model"))["chat_template_kwargs"]);
        Assert.Equal("xhigh", (await AskAsync("Set-Model", "xhigh"))["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_api_and_the_code_arena_key_get_the_models_level_when_the_request_names_none()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "ta" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var key = made.GetProperty("apiKey").GetString()!;
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
        async Task<JsonObject> AskAsync(string model, string extra = "")
        {
            var tag = Guid.NewGuid().ToString("N")[..8];
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri("/v1/chat/completions", UriKind.Relative))
            {
                Content = new StringContent($"{{\"model\":\"{model}\",\"messages\":[{{\"role\":\"user\",\"content\":\"api {tag}\"}}]{extra}}}", Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new("Bearer", key);
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            await res.Content.ReadAsStringAsync();
            return app.Model.Requests.Last(r => r.Body["model"]?.GetValue<string>() == model && r.Body["messages"]!.ToJsonString().Contains(tag, StringComparison.Ordinal)).Body;
        }

        Assert.Equal("low", (await AskAsync("Set-Model"))["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
        Assert.False((await AskAsync("Record-Model"))["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.Equal("xhigh", (await AskAsync("Plain-Model"))["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
        // A model that does not think is never sent the parameter, not even one the caller wrote.
        var mute = await AskAsync("Mute-Model", ",\"chat_template_kwargs\":{\"reasoning_effort\":\"low\"},\"reasoning_effort\":\"low\"");
        Assert.Null(mute["chat_template_kwargs"]);
        Assert.Null(mute["reasoning_effort"]);
        // The caller's own level wins over the model's.
        Assert.Equal("xhigh", (await AskAsync("Set-Model", ",\"chat_template_kwargs\":{\"reasoning_effort\":\"xhigh\"}"))["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_admin_sets_a_models_level_and_sets_it_back_to_its_records()
    {
        await using var f = NewApp();
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.LocalModels.Add(new LocalModel { Name = "Own-Model", File = "own/Own-Q4_K_M.gguf", ThinkingDefault = "off" });
            db.RemoteServers.Add(new RemoteServer { Name = "far", BaseUrl = "https://far.test/v1", Models = [new RemoteModel { Remote = "r1", Name = "Far-Model", Thinking = true }, new RemoteModel { Remote = "r2", Name = "Far-Mute" }] });
            await db.SaveChangesAsync();
        }
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        async Task<JsonElement> ReadAsync(string model) => (await admin.JsonAsync(await admin.GetAsync("/api/admin/models"))).GetProperty("models").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == model).GetProperty("thinkingLevel");

        var start = await ReadAsync("Own-Model");
        Assert.Equal(("off", "model", JsonValueKind.Null), (start.GetProperty("effective").GetString(), start.GetProperty("source").GetString(), start.GetProperty("level").ValueKind));
        var put = await admin.JsonAsync(await admin.PutAsync("/api/admin/models/Own-Model/thinking", new { level = "low" }));
        Assert.Equal(("low", "set", "off"), (put.GetProperty("thinkingLevel").GetProperty("effective").GetString(), put.GetProperty("thinkingLevel").GetProperty("source").GetString(), put.GetProperty("thinkingLevel").GetProperty("recorded").GetString()));
        Assert.Equal("low", (await ReadAsync("Own-Model")).GetProperty("level").GetString());
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PutAsync("/api/admin/models/Own-Model/thinking", new { level = "ultra" }));
        Assert.Equal("low", (await ReadAsync("Own-Model")).GetProperty("level").GetString());
        var reset = await admin.JsonAsync(await admin.PutAsync("/api/admin/models/Own-Model/thinking", new { resetLevel = true }));
        Assert.Equal(("off", "model"), (reset.GetProperty("thinkingLevel").GetProperty("effective").GetString(), reset.GetProperty("thinkingLevel").GetProperty("source").GetString()));

        // A model of another server keeps its level through the server's own edit; one that does not think has none.
        await admin.PutAsync("/api/admin/models/Far-Model/thinking", new { level = "low" });
        Assert.Equal("low", (await ReadAsync("Far-Model")).GetProperty("effective").GetString());
        Assert.Equal(JsonValueKind.Null, (await ReadAsync("Far-Mute")).GetProperty("effective").ValueKind);
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.PutAsync("/api/admin/models/Nobody/thinking", new { level = "low" }));
    }

    [Fact]
    public async Task A_model_from_before_the_levels_keeps_working_and_has_none_set()
    {
        var cs = app.ConnectionStringFor("thinkup_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_ThinkingPerModel", StringComparison.Ordinal)) - 1]);
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            var columns = new List<(string Name, string Type)>();
            await using (var q = new NpgsqlCommand("select column_name, data_type from information_schema.columns where table_name = 'local_models' and is_nullable = 'NO' and column_default is null", conn))
            await using (var r = await q.ExecuteReaderAsync())
            {
                while (await r.ReadAsync())
                {
                    columns.Add((r.GetString(0), r.GetString(1)));
                }
            }
            string Value((string Name, string Type) c) => c.Name == "Name" ? "'Old-Model'" : c.Type switch
            {
                "boolean" => "false", "uuid" => "'" + Guid.NewGuid() + "'", "integer" or "bigint" or "smallint" => "0", "timestamp with time zone" => "now()", "ARRAY" => "'{}'", "jsonb" => "'{}'", _ => "'x'",
            };
            await using var insert = new NpgsqlCommand($"insert into local_models ({string.Join(", ", columns.Select(c => $"\"{c.Name}\""))}) values ({string.Join(", ", columns.Select(Value))})", conn);
            await insert.ExecuteNonQueryAsync();
        }
        await db.Database.MigrateAsync();
        var old = await db.LocalModels.AsNoTracking().SingleAsync(m => m.Name == "Old-Model");
        Assert.Equal((null, null), (old.ThinkingLevel, old.ThinkingDefault));
    }

    [Theory]
    [InlineData("Qwen3-8B-Q4_K_M", true, null, "medium")]
    [InlineData("gpt-oss-120b", true, null, "medium")]
    [InlineData("DeepSeek-R1-0528", true, null, "medium")]
    [InlineData("GLM-4.6", true, null, "medium")]
    [InlineData("Qwen3-8B", false, null, null)]
    [InlineData("some-new-model", true, null, null)]
    [InlineData("some-new-model", true, "effort", "medium")]
    [InlineData("some-new-model", true, "toggle", "medium")]
    public void A_models_own_level_comes_from_its_family_or_its_template_and_a_model_that_does_not_think_has_none(string name, bool thinks, string? style, string? expected)
    {
        var profile = style is null ? null : new ModelProfile { Kind = ModelKind.Language, Thinking = true, ThinkingStyle = style };
        Assert.Equal(expected, ThinkingFamilies.Infer(thinks, name, name + ".gguf", profile));
        Assert.Null(ThinkingFamilies.Infer(true, "Qwen3-8B", null, new ModelProfile { Kind = ModelKind.Language, Thinking = false }));
    }

    [Fact]
    public async Task The_models_there_already_are_get_their_own_level_once_and_nothing_set_is_touched()
    {
        var cs = app.ConnectionStringFor("thinkfill_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        await db.Database.MigrateAsync();
        db.LocalModels.AddRange(
            new LocalModel { Name = "Qwen3-8B", File = "qwen3-8b.gguf", Thinking = true },
            new LocalModel { Name = "gpt-oss-20b", File = "gpt-oss-20b.gguf", Thinking = true, ThinkingLevel = "low" },
            new LocalModel { Name = "Qwen3-4B-Instruct", File = "q.gguf", Thinking = false },
            new LocalModel { Name = "GLM-4.6", File = "glm.gguf", Thinking = true, ThinkingDefault = "off" },
            new LocalModel { Name = "mystery", File = "m.gguf", Thinking = true });
        db.RemoteServers.Add(new RemoteServer { Name = "far", BaseUrl = "http://far.invalid", Models = [new RemoteModel { Name = "kimi", Remote = "kimi-k2-thinking", Thinking = true }, new RemoteModel { Name = "plain", Remote = "plain", Thinking = false }] });
        await db.SaveChangesAsync();

        Assert.Equal(3, await ThinkingFamilies.FillAsync(db, null, default));
        Assert.Equal(0, await ThinkingFamilies.FillAsync(db, null, default));

        db.ChangeTracker.Clear();
        var rows = await db.LocalModels.AsNoTracking().ToDictionaryAsync(m => m.Name);
        Assert.Equal(("medium", null), (rows["Qwen3-8B"].ThinkingDefault, rows["Qwen3-8B"].ThinkingLevel));
        Assert.Equal(("medium", "low"), (rows["gpt-oss-20b"].ThinkingDefault, rows["gpt-oss-20b"].ThinkingLevel));
        Assert.Null(rows["Qwen3-4B-Instruct"].ThinkingDefault);
        Assert.Equal("off", rows["GLM-4.6"].ThinkingDefault);
        Assert.Null(rows["mystery"].ThinkingDefault);
        var far = (await db.RemoteServers.AsNoTracking().SingleAsync(x => x.Name == "far")).Models;
        Assert.Equal(("medium", null), (far.Single(m => m.Name == "kimi").ThinkingDefault, far.Single(m => m.Name == "plain").ThinkingDefault));
    }
}
