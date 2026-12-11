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
}
