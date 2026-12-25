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
        Assert.Equal((level, source), ThinkingPresets.Of(thinks, set, recorded, null, Options));

    [Fact]
    public void A_global_default_that_is_no_level_gives_none()
    {
        Assert.Equal((null, "none"), ThinkingPresets.Of(true, null, null, null, new ChatOptions { ThinkingPresets = "low:Quick", DefaultThinking = "medium" }));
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

    // ---- 8.13.3: each model has its own list of levels ----

    private const string Gpt = "low:Low,medium:Medium,high:High";

    [Theory]
    [InlineData("gpt-oss-20b", true, null, "low:Low,medium:Medium,high:High", "medium")]
    [InlineData("Qwen3-8B-Q4_K_M", true, null, "off:Off,on:On", "on")]
    [InlineData("DeepSeek-R1-0528", true, null, "off:Off,on:On", "on")]
    [InlineData("Kimi-K2-Thinking", true, null, "on:On", "on")]
    [InlineData("Qwen3-8B", false, null, null, null)]
    [InlineData("some-new-model", true, null, null, null)]
    [InlineData("some-new-model", true, "effort", "low:Low,medium:Medium,high:High", "medium")]
    [InlineData("some-new-model", true, "toggle", "off:Off,on:On", "on")]
    public void A_models_own_levels_come_from_its_family_or_its_template_and_a_model_that_does_not_think_has_none(string name, bool thinks, string? style, string? levels, string? level)
    {
        var profile = style is null ? null : new ModelProfile { Kind = ModelKind.Language, Thinking = true, ThinkingStyle = style };
        var own = ThinkingFamilies.Infer(thinks, name, name + ".gguf", profile);
        Assert.Equal((levels, level), (own?.Levels, own?.Default));
        Assert.Null(ThinkingFamilies.Infer(true, "Qwen3-8B", null, new ModelProfile { Kind = ModelKind.Language, Thinking = false }));
    }

    [Fact]
    public void A_model_with_its_own_list_offers_those_levels_and_a_model_with_none_offers_the_companys()
    {
        Assert.Equal(["low", "medium", "high"], ThinkingPresets.Levels(true, Gpt, Options).Select(l => l.Level));
        Assert.Equal(["xhigh", "low", "off"], ThinkingPresets.Levels(true, null, Options).Select(l => l.Level));
        Assert.Empty(ThinkingPresets.Levels(false, Gpt, Options));
        // A level without a label of its own takes the company's.
        Assert.Equal("Quick", ThinkingPresets.Levels(true, "low,off", Options)[0].Label);
        // Its level: the one set, the record's, else medium or on or its first: never one it does not list.
        Assert.Equal(("medium", "model"), ThinkingPresets.Of(true, "xhigh", "ultra", Gpt, Options));
        Assert.Equal(("high", "set"), ThinkingPresets.Of(true, "high", "medium", Gpt, Options));
        Assert.Equal(("on", "model"), ThinkingPresets.Of(true, null, null, "off:Off,on:On", Options));
        Assert.Equal(("only", "model"), ThinkingPresets.Of(true, null, null, "only", Options));
    }

    [Theory]
    [InlineData("xhigh", "high")]
    [InlineData("off", "low")]
    [InlineData("on", "medium")]
    [InlineData("high", "high")]
    [InlineData("HIGH", "high")]
    [InlineData("turbo", "medium")]
    public void A_level_a_model_does_not_list_is_the_nearest_it_does(string asked, string expected) =>
        Assert.Equal(expected, ThinkingPresets.Clamp(asked, new GatewayModel("m", null, null, false, true, true, null, null, null, ThinkingLevels: Gpt), Options));

    [Fact]
    public void An_on_off_model_takes_any_thinking_as_on_and_a_model_that_does_not_think_none()
    {
        var toggle = new GatewayModel("m", null, null, false, true, true, null, null, null, ThinkingLevels: "off:Off,on:On");
        Assert.Equal(("on", "on", "off"), (ThinkingPresets.Clamp("medium", toggle, Options), ThinkingPresets.Clamp("xhigh", toggle, Options), ThinkingPresets.Clamp("off", toggle, Options)));
        Assert.Equal("enable_thinking", ThinkingPresets.TemplateKwargs("on")!.First().Key);
        Assert.Null(ThinkingPresets.Clamp("low", toggle with { Thinking = false }, Options));
        // A model with no list takes what it is given, as the company's levels allow.
        Assert.Equal("xhigh", ThinkingPresets.Clamp("xhigh", toggle with { ThinkingLevels = null }, Options));
    }

    [Fact]
    public void The_apis_request_is_clamped_to_the_models_levels()
    {
        static JsonObject Chat(string extra) => (JsonObject)JsonNode.Parse("{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"x\"}]" + extra + "}")!;
        var gpt = new GatewayModel("m", null, null, false, true, true, null, null, null, ThinkingLevels: Gpt);
        var a = Chat(",\"reasoning_effort\":\"xhigh\",\"reasoning\":{\"effort\":\"xhigh\"},\"chat_template_kwargs\":{\"reasoning_effort\":\"xhigh\"}");
        ThinkingPresets.Apply(a, gpt, Options);
        Assert.Equal("high", a["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
        Assert.Null(a["reasoning_effort"]);
        Assert.Null(a["reasoning"]);
        // Thinking off on a model that cannot be turned off: its lowest level.
        var off = Chat(",\"chat_template_kwargs\":{\"enable_thinking\":false}");
        ThinkingPresets.Apply(off, gpt, Options);
        Assert.Equal("low", off["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
        Assert.Null(off["chat_template_kwargs"]!["enable_thinking"]);
        // An off/on model takes any of the three spellings as the switch it reads, never an effort of "on".
        var toggle = new GatewayModel("m", null, null, false, true, true, null, null, null, ThinkingLevels: "off:Off,on:On");
        foreach (var spelling in new[] { ",\"reasoning_effort\":\"high\"", ",\"reasoning\":{\"effort\":\"high\"}", ",\"chat_template_kwargs\":{\"reasoning_effort\":\"high\"}" })
        {
            var t = Chat(spelling);
            ThinkingPresets.Apply(t, toggle, Options);
            Assert.True(t["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
            Assert.Null(t["chat_template_kwargs"]!["reasoning_effort"]);
            Assert.Null(t["reasoning_effort"]);
            Assert.Null(t["reasoning"]);
        }
        // A level it lists stays.
        var ok = Chat(",\"reasoning_effort\":\"low\"");
        ThinkingPresets.Apply(ok, gpt, Options);
        Assert.Equal("low", ok["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
    }

    [Fact]
    public void The_list_an_admin_writes_is_checked()
    {
        Assert.Equal(("low:Quick,high", null), ThinkingFamilies.Check("Low:Quick, high", "high"));
        Assert.NotNull(ThinkingFamilies.Check("low,low", null).Problem);
        Assert.NotNull(ThinkingFamilies.Check("Not a level", null).Problem);
        Assert.NotNull(ThinkingFamilies.Check("low,high", "medium").Problem);
        Assert.Equal((null, null), ThinkingFamilies.Check("", null));
    }

    private async Task<(WebApplicationFactory<Program> F, TestBrowser Admin, HttpClient Api, string Key)> SetUpAsync(string name)
    {
        var gateway = new FakeGateway();
        gateway.Models.Add(new GatewayModel("Gpt-Like", 32768, 8192, false, true, true, 0.1m, 0.01m, 0.4m, ThinkingDefault: "medium", ThinkingLevels: Gpt));
        gateway.Models.Add(new GatewayModel("Toggle-Like", 32768, 8192, false, true, true, 0.1m, 0.01m, 0.4m, ThinkingDefault: "on", ThinkingLevels: "off:Off,on:On"));
        gateway.Models.Add(new GatewayModel("Unknown-Model", 32768, 8192, false, true, true, 0.1m, 0.01m, 0.4m));
        gateway.Models.Add(new GatewayModel("Mute-Model", 32768, 8192, false, true, false, 0.1m, 0.01m, 0.4m));
        var f = app.Create(app.ConnectionStringFor(name + Guid.NewGuid().ToString("N")[..8]), gateway, new Dictionary<string, string?> { ["Chat:DefaultThinking"] = "xhigh", ["Chat:ThinkingPresets"] = "xhigh:Deep,low:Quick,off:None" });
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var user = "tl" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = user, email = $"{user}@example.test" }));
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
        return (f, admin, client, made.GetProperty("apiKey").GetString()!);
    }

    private static async Task<JsonNode> GetAsync(HttpClient client, string key, string path)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        req.Headers.Authorization = new("Bearer", key);
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync())!;
    }

    [Fact]
    public async Task The_models_list_of_the_api_shows_each_models_levels_and_default()
    {
        var (f, _, api, key) = await SetUpAsync("tlapi_");
        await using var _f = f;
        var list = (await GetAsync(api, key, "/v1/models"))["data"]!.AsArray().ToDictionary(m => m!["id"]!.GetValue<string>(), m => m!);
        static string[] Efforts(JsonNode m) => [.. m["supported_reasoning_efforts"]!.AsArray().Select(x => x!.GetValue<string>())];
        Assert.Equal(["low", "medium", "high"], Efforts(list["Gpt-Like"]));
        Assert.Equal("medium", list["Gpt-Like"]["default_reasoning"]!.GetValue<string>());
        Assert.Equal("High", list["Gpt-Like"]["reasoning_levels"]!.AsArray()[2]!["label"]!.GetValue<string>());
        Assert.Equal(["off", "on"], Efforts(list["Toggle-Like"]));
        Assert.Equal("on", list["Toggle-Like"]["default_reasoning"]!.GetValue<string>());
        // A model that lists none follows the company's levels; one that does not think has an empty list and no default.
        Assert.Equal(["xhigh", "low", "off"], Efforts(list["Unknown-Model"]));
        Assert.Equal("xhigh", list["Unknown-Model"]["default_reasoning"]!.GetValue<string>());
        Assert.Empty(Efforts(list["Mute-Model"]));
        Assert.Null(list["Mute-Model"]["default_reasoning"]);
        // One model, and /model/info (LiteLLM's shape, which Code Arena reads).
        Assert.Equal(["low", "medium", "high"], Efforts((await GetAsync(api, key, "/v1/models/Gpt-Like"))));
        var info = (await GetAsync(api, key, "/v1/model/info"))["data"]!.AsArray().Single(m => m!["model_name"]!.GetValue<string>() == "Gpt-Like")!["model_info"]!;
        Assert.Equal(["low", "medium", "high"], Efforts(info));
        Assert.Equal("medium", info["default_reasoning"]!.GetValue<string>());
        Assert.True(info["supports_reasoning"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_chat_config_and_the_code_arena_config_offer_only_the_levels_of_each_model_and_the_answer_is_clamped()
    {
        var (f, admin, api, key) = await SetUpAsync("tlcfg_");
        await using var _f = f;
        var name = "tc" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var b = await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!);
        var config = await b.JsonAsync(await b.GetAsync("/api/chat/config"));
        Assert.Equal("xhigh", config.GetProperty("defaultThinking").GetString());
        var models = config.GetProperty("models").EnumerateArray().ToDictionary(m => m.GetProperty("name").GetString()!);
        static string[] Levels(JsonElement m) => [.. m.GetProperty("thinkingLevels").EnumerateArray().Select(l => l.GetProperty("level").GetString()!)];
        Assert.Equal(["low", "medium", "high"], Levels(models["Gpt-Like"]));
        Assert.Equal("medium", models["Gpt-Like"].GetProperty("thinkingDefault").GetString());
        Assert.Equal(["off", "on"], Levels(models["Toggle-Like"]));
        Assert.Equal(["xhigh", "low", "off"], Levels(models["Unknown-Model"]));
        Assert.Empty(Levels(models["Mute-Model"]));
        // Code Arena reads the same (its own address, its own key).
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/code-arena/config", UriKind.Relative));
        req.Headers.Authorization = new("Bearer", key);
        var arena = await api.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, arena.StatusCode);
        var arenaConfig = JsonDocument.Parse(await arena.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("xhigh", arenaConfig.GetProperty("defaultThinking").GetString());
        Assert.Equal(["low", "medium", "high"], Levels(arenaConfig.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Gpt-Like")));

        // A chat that asks xhigh of a model that stops at high thinks at high; an unknown level is refused.
        async Task<JsonObject> AskAsync(string model, string thinking)
        {
            var res = await b.PostAsync("/api/chat/conversations", new { model, thinking, useCoreIntel = false });
            await StatusAssert.Is(HttpStatusCode.Created, res);
            var id = (await b.JsonAsync(res)).GetProperty("id").GetGuid();
            var sent = await b.PostAsync($"/api/chat/conversations/{id}/messages", new { content = "hi " + Guid.NewGuid().ToString("N")[..6] });
            Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());
            await sent.Content.ReadAsStringAsync();
            return app.Model.Requests.Last(r => r.Body["model"]?.GetValue<string>() == model && r.Body["messages"]![0]!["content"]!.GetValue<string>().StartsWith("Today is", StringComparison.Ordinal)).Body;
        }
        Assert.Equal("high", (await AskAsync("Gpt-Like", "xhigh"))["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
        Assert.True((await AskAsync("Toggle-Like", "low"))["chat_template_kwargs"]!["enable_thinking"]!.GetValue<bool>());
        Assert.Equal("xhigh", (await AskAsync("Unknown-Model", "xhigh"))["chat_template_kwargs"]!["reasoning_effort"]!.GetValue<string>());
        await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/chat/conversations", new { model = "Gpt-Like", thinking = "nonsense", useCoreIntel = false }));
    }

    [Fact]
    public async Task An_admin_edits_a_models_levels_in_its_form_and_resets_them_to_the_models_own()
    {
        var dir = Directory.CreateTempSubdirectory("llm-thinking-").FullName;
        var library = Path.Combine(dir, "library");
        var config = Path.Combine(dir, "config");
        Directory.CreateDirectory(config);
        GgufFile.Language("qwen3", name: "Tiny").Write(Path.Combine(library, "tiny", "gpt-oss-tiny-Q4_K_M.gguf"));
        app.Engine.Reset(Path.Combine(config, "models.ini"));
        await using var f = app.Create(app.ConnectionStringFor("thinkedit_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>
        {
            ["Engine:Enabled"] = "true", ["Engine:ApiKey"] = FakeEngine.Key, ["Engine:ConfigDir"] = config, ["Engine:LibraryDir"] = library, ["Chat:DefaultThinking"] = "xhigh",
            ["Chat:ThinkingPresets"] = "xhigh:Deep,low:Quick,off:None",
        });
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.LocalModels.Add(new LocalModel { Name = "Own-Model", File = "tiny/gpt-oss-tiny-Q4_K_M.gguf", Thinking = true, ThinkingLevels = Gpt, ThinkingDefault = "medium" });
            db.RemoteServers.Add(new RemoteServer { Name = "far", BaseUrl = "https://far.test/v1", Models = [new RemoteModel { Remote = "qwen3-far", Name = "Far-Model", Thinking = true }, new RemoteModel { Remote = "r2", Name = "Far-Mute" }] });
            await db.SaveChangesAsync();
        }
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        async Task<JsonElement> ReadAsync(string model) => (await admin.JsonAsync(await admin.GetAsync("/api/admin/models"))).GetProperty("models").EnumerateArray()
            .Single(m => m.GetProperty("name").GetString() == model).GetProperty("thinkingLevel");
        static string Of(JsonElement t) => string.Join(",", t.GetProperty("levels").EnumerateArray().Select(l => l.GetProperty("level").GetString()!));

        var start = await ReadAsync("Own-Model");
        Assert.Equal(("low,medium,high", "medium", true, false), (Of(start), start.GetProperty("default").GetString(), start.GetProperty("own").GetBoolean(), start.GetProperty("written").GetBoolean()));

        // The edit form: a list with labels, and its default.
        var put = await admin.PatchAsync("/api/admin/models/Own-Model", new { thinkingLevels = "high:Hard,low:Quick", thinkingDefault = "low" });
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        var edited = await ReadAsync("Own-Model");
        Assert.Equal(("high,low", "low", "set", true), (Of(edited), edited.GetProperty("default").GetString(), edited.GetProperty("source").GetString(), edited.GetProperty("written").GetBoolean()));
        Assert.Equal("Hard", edited.GetProperty("levels")[0].GetProperty("label").GetString());

        // A default that is not in the list, a twice-named and a misspelt level are refused, and nothing changes.
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PatchAsync("/api/admin/models/Own-Model", new { thinkingLevels = "high,low", thinkingDefault = "medium" }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PatchAsync("/api/admin/models/Own-Model", new { thinkingLevels = "high,high" }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PatchAsync("/api/admin/models/Own-Model", new { thinkingLevels = "Very Hard" }));
        Assert.Equal("high,low", Of(await ReadAsync("Own-Model")));
        // Another save of the form leaves the written list as it is.
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PatchAsync("/api/admin/models/Own-Model", new { context = 8192 }));
        Assert.Equal("high,low", Of(await ReadAsync("Own-Model")));

        // Reset to the model's own: its family's list again.
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PatchAsync("/api/admin/models/Own-Model", new { resetThinking = true }));
        var reset = await ReadAsync("Own-Model");
        Assert.Equal(("low,medium,high", "medium", false), (Of(reset), reset.GetProperty("default").GetString(), reset.GetProperty("written").GetBoolean()));

        // A model that does not think has no list.
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PatchAsync("/api/admin/models/Own-Model", new { thinking = false }));
        var mute = await ReadAsync("Own-Model");
        Assert.Equal((false, ""), (mute.GetProperty("supported").GetBoolean(), Of(mute)));

        // A model of another server: its list is the family's from its id, and the server's form writes its own.
        Assert.Equal(("xhigh,low,off", false), (Of(await ReadAsync("Far-Model")), (await ReadAsync("Far-Model")).GetProperty("own").GetBoolean()));
        var server0 = (await admin.JsonAsync(await admin.GetAsync("/api/admin/servers"))).EnumerateArray().Single(s => s.GetProperty("name").GetString() == "far");
        // The server's form saved with no list: the model takes its family's (qwen3: off, on).
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PatchAsync($"/api/admin/servers/{server0.GetProperty("id").GetGuid()}", new { name = "far" }));
        Assert.Equal("off,on", Of(await ReadAsync("Far-Model")));
        var server = (await admin.JsonAsync(await admin.GetAsync("/api/admin/servers"))).EnumerateArray().Single(s => s.GetProperty("name").GetString() == "far");
        var send = await admin.PatchAsync($"/api/admin/servers/{server.GetProperty("id").GetGuid()}", new
        {
            models = new object[]
            {
                new { remote = "qwen3-far", name = "Far-Model", thinking = true, thinkingLevels = "off,low,high", thinkingDefault = "low" },
                new { remote = "r2", name = "Far-Mute", thinking = false },
            },
        });
        Assert.True(send.IsSuccessStatusCode, await send.Content.ReadAsStringAsync());
        var far = await ReadAsync("Far-Model");
        Assert.Equal(("off,low,high", "low", true), (Of(far), far.GetProperty("default").GetString(), far.GetProperty("written").GetBoolean()));
        Assert.Equal("", Of(await ReadAsync("Far-Mute")));
    }

    [Fact]
    public async Task A_model_from_before_the_lists_is_filled_once_and_a_written_list_is_never_touched()
    {
        var cs = app.ConnectionStringFor("thinkup_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        // The database as 8.13.2 left it: a row of a model that thinks, with the one default of 8.13.1 and nothing else.
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_ThinkingLevelsPerModel", StringComparison.Ordinal)) - 1]);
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
            string Value((string Name, string Type) c, string name) => c.Name == "Name" ? $"'{name}'" : c.Name == "File" ? $"'{name}.gguf'" : c.Type switch
            {
                "boolean" => "true", "uuid" => "'" + Guid.NewGuid() + "'", "integer" or "bigint" or "smallint" => "0", "timestamp with time zone" => "now()", "ARRAY" => "'{}'", "jsonb" => "'{}'", _ => "'x'",
            };
            foreach (var name in new[] { "Qwen3-8B", "gpt-oss-20b", "mystery" })
            {
                await using var insert = new NpgsqlCommand($"insert into local_models ({string.Join(", ", columns.Select(c => $"\"{c.Name}\""))}) values ({string.Join(", ", columns.Select(c => Value(c, name)))})", conn);
                await insert.ExecuteNonQueryAsync();
            }
            await using var recorded = new NpgsqlCommand("update local_models set \"ThinkingDefault\" = 'medium', \"ThinkingLevel\" = 'low' where \"Name\" = 'gpt-oss-20b'; update local_models set \"ThinkingDefault\" = 'medium' where \"Name\" = 'Qwen3-8B'", conn);
            await recorded.ExecuteNonQueryAsync();
        }
        await db.Database.MigrateAsync();
        var before = await db.LocalModels.AsNoTracking().SingleAsync(m => m.Name == "Qwen3-8B");
        Assert.Equal((null, false), (before.ThinkingLevels, before.ThinkingLevelsSet));

        // An admin's list on one more model, and a remote model.
        db.LocalModels.Add(new LocalModel { Name = "Written", File = "w.gguf", Thinking = true, ThinkingLevels = "low,high", ThinkingLevelsSet = true, ThinkingLevel = "high" });
        db.RemoteServers.Add(new RemoteServer { Name = "far", BaseUrl = "http://far.invalid", Models = [new RemoteModel { Name = "kimi", Remote = "kimi-k2-thinking", Thinking = true }, new RemoteModel { Name = "plain", Remote = "plain", Thinking = false }] });
        await db.SaveChangesAsync();

        Assert.Equal(3, await ThinkingFamilies.FillAsync(db, null, default));
        Assert.Equal(0, await ThinkingFamilies.FillAsync(db, null, default));

        db.ChangeTracker.Clear();
        var rows = await db.LocalModels.AsNoTracking().ToDictionaryAsync(m => m.Name);
        Assert.Equal(("off:Off,on:On", "on", null), (rows["Qwen3-8B"].ThinkingLevels, rows["Qwen3-8B"].ThinkingDefault, rows["Qwen3-8B"].ThinkingLevel));
        // The level an admin chose stays (the resolver takes it only while the list has it).
        Assert.Equal((Gpt, "medium", "low"), (rows["gpt-oss-20b"].ThinkingLevels, rows["gpt-oss-20b"].ThinkingDefault, rows["gpt-oss-20b"].ThinkingLevel));
        Assert.Null(rows["mystery"].ThinkingLevels);
        Assert.Equal(("low,high", true, "high"), (rows["Written"].ThinkingLevels, rows["Written"].ThinkingLevelsSet, rows["Written"].ThinkingLevel));
        var far = (await db.RemoteServers.AsNoTracking().SingleAsync(x => x.Name == "far")).Models;
        Assert.Equal(("on:On", null), (far.Single(m => m.Name == "kimi").ThinkingLevels, far.Single(m => m.Name == "plain").ThinkingLevels));
    }
}
