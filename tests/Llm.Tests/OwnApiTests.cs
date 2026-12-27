// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Llm.Api.Gateway;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// The models API answered by the app's own gateway: the models a key may use, a copy under its own
/// name and an embeddings model kept out, what is said of each as other vendors say it, /v1/model/info in the shape Code
/// Arena reads, and a plain 404 for what is not served to keys.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class OwnApiTests(AppFixture app)
{
    private sealed class Given(params Deployment[] given) : IRoutesSource
    {
        public IEnumerable<Deployment> Routes() => given;
    }

    [Fact]
    public async Task A_key_lists_its_models_with_what_they_hold_and_cost_and_never_an_embeddings_model()
    {
        var copy = new Deployment
        {
            Name = "Qwen3.8-Flash-Next@1", CopyOf = "Qwen3.8-Flash-Next", Kind = "vllm", BaseUrl = "http://engine.test/v1", Model = "q", Mode = "chat", Info = [], Params = [], Fingerprint = "copy",
        };
        var embed = new Deployment
        {
            Name = "test-embed", Kind = "embed", BaseUrl = "http://engine.test/v1", Model = "nomic", Mode = "embedding", Info = new JsonObject { ["mode"] = "embedding" },
            Params = [], Fingerprint = "embed", Price = new TokenPrice(1, 0, 0),
        };
        await using var f = app.Create(app.ConnectionStringFor("ownapi_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), null,
            s => s.AddSingleton<IRoutesSource>(new Given(copy, embed)));
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "oa" + Guid.NewGuid().ToString("N")[..8];
        var key = (await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }))).GetProperty("apiKey").GetString()!;
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
        async Task<(HttpStatusCode, JsonNode?)> SendAsync(HttpMethod method, string path, string? body = null, string? bearer = null)
        {
            using var req = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (body is not null)
            {
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer ?? key);
            var res = await client.SendAsync(req);
            var text = await res.Content.ReadAsStringAsync();
            return (res.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
        }

        var (status, models) = await SendAsync(HttpMethod.Get, "/v1/models");
        Assert.Equal(HttpStatusCode.OK, status);
        var ids = models!["data"]!.AsArray().Select(m => m!["id"]!.GetValue<string>()).ToList();
        Assert.Contains("Qwen3.8-Flash-Next", ids);
        // An embeddings model is the app's own: no list has it, and it is not answered by name.
        Assert.DoesNotContain("test-embed", ids);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/v1/models/test-embed")).Item1);
        Assert.DoesNotContain("Qwen3.8-Flash-Next@1", ids);
        Assert.Equal("Qwen3.8-Flash-Next", (await SendAsync(HttpMethod.Get, "/models/Qwen3.8-Flash-Next")).Item2!["id"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, "/v1/models/nothing")).Item1);

        // What other vendors say of a model, under their names for it.
        var one = (await SendAsync(HttpMethod.Get, "/v1/models/Qwen3.8-Flash-Next")).Item2!;
        foreach (var field in new[] { "context_length", "context_window", "max_model_len", "max_input_tokens" })
        {
            Assert.Equal(32768, one[field]!.GetValue<int>());
        }
        Assert.Equal((8192, 8192, 8192), (one["max_output_tokens"]!.GetValue<int>(), one["max_completion_tokens"]!.GetValue<int>(), one["max_tokens"]!.GetValue<int>()));
        Assert.True(one["capabilities"]!["function_calling"]!.GetValue<bool>());
        Assert.Contains("text", one["architecture"]!["input_modalities"]!.AsArray().Select(m => m!.GetValue<string>()));
        Assert.Contains("tools", one["supported_parameters"]!.AsArray().Select(m => m!.GetValue<string>()));
        Assert.Equal("0.0000002", one["pricing"]!["prompt"]!.GetValue<string>());
        Assert.False(models["has_more"]!.GetValue<bool>());
        Assert.DoesNotContain("test-embed", (await SendAsync(HttpMethod.Get, "/v1/model/info")).Item2!["data"]!.AsArray().Select(m => m!["model_name"]!.GetValue<string>()));

        // As Code Arena reads it: the window, the longest answer, what it does, its prices a token.
        var info = (await SendAsync(HttpMethod.Get, "/v1/model/info")).Item2!["data"]!.AsArray().Single(m => m!["model_name"]!.GetValue<string>() == "Qwen3.8-Flash-Next")!["model_info"]!;
        Assert.Equal((32768, 8192, true), (info["max_input_tokens"]!.GetValue<int>(), info["max_output_tokens"]!.GetValue<int>(), info["supports_function_calling"]!.GetValue<bool>()));
        Assert.Equal(0.0000002m, info["input_cost_per_token"]!.GetValue<decimal>());

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, "/v1/embeddings", """{"model":"test-embed","input":"hello"}""")).Item1);
        Assert.DoesNotContain(app.Model.Passed, p => p.Path.EndsWith("/embeddings", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, "/v1/rerank", "{}")).Item1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/v1/models", bearer: "sk-nobody")).Item1);
    }

    [Fact]
    public async Task A_model_page_gives_what_the_app_knows_of_it_and_never_a_servers_key_or_address()
    {
        var local = new Deployment
        {
            Name = "Facts-Local", Kind = "llamacpp", BaseUrl = "http://engine.test/v1", Model = "facts", Mode = "chat", MaxParallel = 4, Price = new TokenPrice(0.2m, 0.05m, 0.8m),
            Info = new JsonObject { ["mode"] = "chat", ["max_input_tokens"] = 32768, ["max_output_tokens"] = 8192, ["supports_vision"] = true, ["supports_function_calling"] = true, ["supports_reasoning"] = true },
            Params = [], Fingerprint = "facts-local",
            Facts = new JsonObject
            {
                ["engine"] = "llamacpp", ["family"] = "qwen3", ["architecture"] = "qwen3", ["parameters"] = 30_000_000_000, ["active_parameters"] = 3_000_000_000, ["quantization"] = "Q4_K_M",
                ["default_sampling"] = new JsonObject { ["temperature"] = 0.7, ["top_p"] = 0.8, ["top_k"] = 20 }, ["replicas"] = 1,
            },
        };
        var remote = new Deployment
        {
            Name = "Facts-Remote", Kind = "remote", BaseUrl = "https://secret-host.test/v1", Model = "far", Key = "sk-remote-secret-1", Server = "gpu-box", Mode = "chat",
            Info = new JsonObject { ["mode"] = "chat", ["max_input_tokens"] = 8192 }, Params = new JsonObject { ["api_base"] = "https://secret-host.test/v1", ["api_key"] = "sk-remote-secret-1" },
            Fingerprint = "facts-remote",
        };
        await using var f = app.Create(app.ConnectionStringFor("ownapi_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), null, s => s.AddSingleton<IRoutesSource>(new Given(local, remote)));
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "oa" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
        async Task<string> GetAsync(string path)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", made.GetProperty("apiKey").GetString());
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            return await res.Content.ReadAsStringAsync();
        }

        var list = await GetAsync("/v1/models");
        var one = JsonNode.Parse(await GetAsync("/v1/models/Facts-Local"))!;
        var info = JsonNode.Parse(await GetAsync("/v1/model/info"))!["data"]!.AsArray().Single(m => m!["model_name"]!.GetValue<string>() == "Facts-Local")!["model_info"]!;
        foreach (var page in new[] { one, info })
        {
            Assert.Equal("qwen3", page["family"]!.GetValue<string>());
            Assert.Equal(30_000_000_000, page["parameters"]!.GetValue<long>());
            Assert.Equal(3_000_000_000, page["active_parameters"]!.GetValue<long>());
            Assert.Equal("Q4_K_M", page["quantization"]!.GetValue<string>());
            Assert.Equal(0.7, page["default_sampling"]!["temperature"]!.GetValue<double>());
            Assert.Equal("available", page["status"]!.GetValue<string>());
            Assert.Equal(4, page["limits"]!["max_parallel_requests"]!.GetValue<int>());
            Assert.Equal(32768, page["limits"]!["context_tokens"]!.GetValue<int>());
            Assert.True(page["structured_output"]!.GetValue<bool>());
            Assert.Equal(0.8m, page["cost"]!["output"]!.GetValue<decimal>());
            Assert.Equal("llamacpp", page["engine"]!.GetValue<string>());
        }
        // Still what it was: OpenAI's four fields, the window under each name, the reasoning levels.
        Assert.Equal("model", one["object"]!.GetValue<string>());
        Assert.Equal("arena", one["owned_by"]!.GetValue<string>());
        Assert.Equal(32768, one["context_window"]!.GetValue<int>());
        Assert.NotNull(one["reasoning_levels"]);
        // A model on another server says which, and nothing of how to reach it; what is not known is not written.
        var far = JsonNode.Parse(await GetAsync("/v1/models/Facts-Remote"))!;
        Assert.Equal("gpu-box", far["server"]!.GetValue<string>());
        Assert.Null(far["structured_output"]);
        Assert.Null(far["family"]);
        foreach (var text in new[] { list, far.ToJsonString(), await GetAsync("/v1/model/info") })
        {
            Assert.DoesNotContain("sk-remote-secret-1", text, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-host.test", text, StringComparison.Ordinal);
            Assert.DoesNotContain("engine.test", text, StringComparison.Ordinal);
        }
    }
}
