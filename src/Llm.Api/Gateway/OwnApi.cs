// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;

namespace Llm.Api.Gateway;

/// <summary>
/// The rest of the model API with keys, answered by the app itself: the models a key may use (/v1/models, one by its
/// name, /v1/model/info as Code Arena reads it); Anthropic's count_tokens; and a plain 404 for what is not served to keys
/// (embeddings, rerank, moderations, translations, picture edits). A copy of a model under its own name (NAME@i) is in no
/// list, and neither is the app's own embeddings model.
/// </summary>
public static class OwnApi
{
    // Never an embeddings model: those are the app's own (its knowledge search), not something a key is given.
    private static readonly string[] Listed = ["chat", "image_generation", "audio_transcription", "audio_speech"];

    private static Task ErrorAsync(HttpContext http, int status, string type, string message)
    {
        http.Response.StatusCode = status;
        return http.Response.WriteAsJsonAsync(new { error = new { message, type, code = status.ToString(CultureInfo.InvariantCulture) } }, http.RequestAborted);
    }

    /// <summary>Answers the request (true: always, a path it does not serve with a 404 that says so).</summary>
    public static async Task<bool> TryAsync(HttpContext http)
    {
        var own = http.RequestServices.GetRequiredService<ModelGateway>();
        var path = http.Request.Path.Value ?? "";
        if (KeyMedia.Preflight(http))
        {
            return true;
        }
        http.Response.Headers.AccessControlAllowOrigin = "*";
        var ct = http.RequestAborted;
        var auth = http.Request.Headers.Authorization.ToString();
        var secret = auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : http.Request.Headers["x-api-key"].ToString();
        var holder = secret is { Length: > 0 } ? await http.RequestServices.GetRequiredService<KeyBook>().ForAsync(secret, ct) : null;
        var now = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
        if (holder is null || holder.ExpiredAt(now))
        {
            await ErrorAsync(http, 401, "invalid_api_key", "Authentication Error: this API key is not known (Your account → API keys makes one).");
            return true;
        }
        if (holder.Disabled || holder.ApiOff)
        {
            await ErrorAsync(http, 403, "permission_denied", holder.Disabled ? "This account is disabled." : "Your API access is off. Ask an admin to turn it on (Admin → People).");
            return true;
        }
        if (Oidc.NetworkAccess.KeyRefusal(http.RequestServices.GetRequiredService<IConfiguration>(), http.Connection.RemoteIpAddress) is { } elsewhere)
        {
            await ErrorAsync(http, 403, "permission_denied", elsewhere);
            return true;
        }
        var routes = (await own.AllRoutesAsync(ct)).Where(r => r.CopyOf is null && Listed.Contains(r.Mode)).GroupBy(r => r.Name).Select(g => g.First())
            .Where(r => holder.Models.Count == 0 || holder.Models.Contains(r.Name, StringComparer.Ordinal)).ToList();

        if (HttpMethods.IsGet(http.Request.Method) && (path.EndsWith("/models", StringComparison.Ordinal)))
        {
            // The last three are Anthropic's list's: it is never paged here.
            await http.Response.WriteAsJsonAsync(new { @object = "list", data = routes.Select(Model), has_more = false, first_id = routes.FirstOrDefault()?.Name, last_id = routes.LastOrDefault()?.Name }, ct);
            return true;
        }
        if (HttpMethods.IsGet(http.Request.Method) && path.Contains("/models/", StringComparison.Ordinal))
        {
            var id = Uri.UnescapeDataString(path[(path.IndexOf("/models/", StringComparison.Ordinal) + 8)..]);
            if (routes.FirstOrDefault(r => r.Name == id) is { } one)
            {
                await http.Response.WriteAsJsonAsync(Model(one), ct);
            }
            else
            {
                await ErrorAsync(http, 404, "model_not_found", $"There is no model {id}.");
            }
            return true;
        }
        if (HttpMethods.IsGet(http.Request.Method) && path.EndsWith("/model/info", StringComparison.Ordinal))
        {
            await http.Response.WriteAsJsonAsync(new { data = routes.Select(Info) }, ct);
            return true;
        }
        if (HttpMethods.IsPost(http.Request.Method) && path.EndsWith("/messages/count_tokens", StringComparison.Ordinal))
        {
            await CountTokensAsync(http, routes, ct);
            return true;
        }
        // Embeddings, rerank, moderations, translations, picture edits and variations: not served to keys.
        await ErrorAsync(http, 404, "model_not_found", "No model here serves this.");
        return true;
    }

    /// <summary>
    /// Anthropic's count_tokens: the request as the chat completion it becomes, counted by its engine's tokenizer
    /// (llama.cpp: its chat template applied, then tokenized; vLLM and SGLang: tokenized with the messages), else about four
    /// characters a token.
    /// </summary>
    private static async Task CountTokensAsync(HttpContext http, IReadOnlyList<Deployment> routes, CancellationToken ct)
    {
        JsonObject chat;
        try
        {
            chat = Protocols.AnthropicMessages.ToChat(await JsonNode.ParseAsync(http.Request.Body, cancellationToken: ct) as JsonObject ?? throw new Protocols.AdapterException(400, "The request is not a JSON object."));
        }
        catch (Exception e) when (e is JsonException or Protocols.AdapterException)
        {
            http.Response.StatusCode = e is Protocols.AdapterException a ? a.Status : 400;
            await http.Response.WriteAsync(Protocols.AnthropicMessages.Error(http.Response.StatusCode, e.Message), ct);
            return;
        }
        var model = chat["model"]?.ToString();
        var d = routes.FirstOrDefault(r => r.Name == model);
        if (d is null)
        {
            http.Response.StatusCode = 404;
            await http.Response.WriteAsync(Protocols.AnthropicMessages.Error(404, $"There is no model {model}."), ct);
            return;
        }
        var counted = await TokenizeAsync(http.RequestServices, d, chat, ct);
        await http.Response.WriteAsJsonAsync(new { input_tokens = counted ?? (int)Math.Ceiling((chat["messages"]!.ToJsonString().Length + (chat["tools"]?.ToJsonString().Length ?? 0)) / 4.0) }, ct);
    }

    private static async Task<int?> TokenizeAsync(IServiceProvider services, Deployment d, JsonObject chat, CancellationToken ct)
    {
        var root = d.BaseUrl.EndsWith("/v1", StringComparison.Ordinal) ? d.BaseUrl[..^3] : d.BaseUrl;
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(d.VerifyTls == false ? ModelGateway.UpstreamUnchecked : ModelGateway.Upstream);
        var key = d.EngineKey ? services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Models.EngineOptions>>().Value.ApiKey : d.Key;
        async Task<JsonNode?> PostAsync(string path, JsonObject body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, root + path) { Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
            if (key is { Length: > 0 })
            {
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            }
            using var res = await client.SendAsync(req, ct);
            return res.IsSuccessStatusCode ? JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) : null;
        }
        try
        {
            if (d.Kind == Deployment.LlamaCpp)
            {
                var prompt = (await PostAsync("/apply-template", new JsonObject { ["model"] = d.Model, ["messages"] = chat["messages"]!.DeepClone() }))?["prompt"]?.ToString();
                return prompt is null ? null : (await PostAsync("/tokenize", new JsonObject { ["model"] = d.Model, ["content"] = prompt }))?["tokens"]?.AsArray().Count;
            }
            if (Llm.Core.Models.EngineKinds.Priority(d.Kind))
            {
                return (await PostAsync("/tokenize", new JsonObject { ["model"] = d.Model, ["messages"] = chat["messages"]!.DeepClone() }))?["count"]?.GetValue<int>();
            }
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
        return null;
    }

    /// <summary>
    /// A model as /v1/models gives it: OpenAI's four fields, and what other vendors add to them, under their own names so
    /// that a client reads it whichever it knows: the window (context_length, context_window, max_model_len,
    /// max_input_tokens), the longest answer (max_output_tokens, max_completion_tokens, max_tokens), what goes in and comes
    /// out, what it can do, and its price per token in dollars (as strings, as OpenRouter writes them).
    /// </summary>
    private static JsonObject Model(Deployment d)
    {
        long? Number(string k) => d.Info[k] is JsonValue v && long.TryParse(v.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
        bool Can(string k, bool otherwise = false) => d.Info[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : otherwise;
        var chat = d.Mode == "chat";
        var (vision, audio, tools, reasoning) = (Can("supports_vision"), Can("supports_audio_input"), chat && Can("supports_function_calling", true), chat && Can("supports_reasoning", true));
        List<string> takes = d.Mode == "audio_transcription" ? ["audio"] : ["text"];
        if (chat && vision)
        {
            takes.Add("image");
        }
        if (chat && audio)
        {
            takes.Add("audio");
        }
        var gives = d.Mode switch { "image_generation" => "image", "audio_speech" => "audio", _ => "text" };
        static JsonArray List(IEnumerable<string> items) => new([.. items.Select(i => (JsonNode)i)]);
        var model = new JsonObject
        {
            ["id"] = d.Name, ["object"] = "model", ["created"] = 0, ["owned_by"] = "arena",
            ["type"] = "model", ["display_name"] = d.Name, ["mode"] = d.Mode,
        };
        if (Number("max_input_tokens") is { } window)
        {
            foreach (var name in new[] { "context_length", "context_window", "max_model_len", "max_input_tokens" })
            {
                model[name] = window;
            }
        }
        if (Number("max_output_tokens") is { } most)
        {
            foreach (var name in new[] { "max_output_tokens", "max_completion_tokens", "max_tokens" })
            {
                model[name] = most;
            }
        }
        model["input_modalities"] = List(takes);
        model["output_modalities"] = List([gives]);
        model["architecture"] = new JsonObject { ["modality"] = string.Join('+', takes) + "->" + gives, ["input_modalities"] = List(takes), ["output_modalities"] = List([gives]) };
        model["capabilities"] = new JsonObject
        {
            ["completion_chat"] = chat, ["streaming"] = chat, ["function_calling"] = tools, ["tools"] = tools, ["reasoning"] = reasoning, ["vision"] = chat && vision,
            ["audio_input"] = chat && audio,
        };
        if (chat)
        {
            List<string> parameters = ["max_tokens", "temperature", "top_p", "stop", "stream"];
            if (tools)
            {
                parameters.AddRange(["tools", "tool_choice"]);
            }
            if (reasoning)
            {
                parameters.Add("reasoning");
            }
            model["supported_parameters"] = List(parameters);
        }
        static string Dollars(decimal v) => v.ToString("0.############", CultureInfo.InvariantCulture);
        if (chat && d.Price is { } p)
        {
            model["pricing"] = new JsonObject
            {
                ["prompt"] = Dollars(p.Input / 1_000_000m), ["completion"] = Dollars(p.Output / 1_000_000m), ["input_cache_read"] = Dollars(p.CachedInput / 1_000_000m),
            };
        }
        return model;
    }

    /// <summary>A model as /v1/model/info gives it (LiteLLM's shape, which Code Arena reads): its window, longest answer, what it reads and does, its prices.</summary>
    private static JsonObject Info(Deployment d)
    {
        var info = (JsonObject)d.Info.DeepClone();
        info["mode"] ??= d.Mode;
        if (d.Price is { } p)
        {
            info["input_cost_per_token"] = p.Input / 1_000_000m;
            info["cache_read_input_token_cost"] = p.CachedInput / 1_000_000m;
            info["output_cost_per_token"] = p.Output / 1_000_000m;
        }
        foreach (var k in new[] { "input_cost_per_image", "input_cost_per_second", "input_cost_per_character" })
        {
            if (d.Params[k] is { } v)
            {
                info[k] = v.DeepClone();
            }
        }
        return new JsonObject { ["model_name"] = d.Name, ["model_info"] = info };
    }
}
