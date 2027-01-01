// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Microsoft.Extensions.Options;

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
    private static readonly string[] Listed = ["chat", .. MediaKinds.All.Select(k => k.Mode)];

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
        if (Oidc.NetworkAccess.KeyRefusal(http.RequestServices.GetRequiredService<IConfiguration>(), http.Connection.RemoteIpAddress, holder) is { } elsewhere)
        {
            await ErrorAsync(http, 403, "permission_denied", elsewhere);
            return true;
        }
        var table = await own.AllRoutesAsync(ct);
        var routes = table.Where(r => r.CopyOf is null && Listed.Contains(r.Mode)).GroupBy(r => r.Name).Select(g => g.First())
            .Where(r => holder.Models.Count == 0 || holder.Models.Contains(r.Name, StringComparer.Ordinal)).ToList();

        if (HttpMethods.IsGet(http.Request.Method) && (path.EndsWith("/models", StringComparison.Ordinal)))
        {
            // The last three are Anthropic's list's: it is never paged here.
            await http.Response.WriteAsJsonAsync(new { @object = "list", data = routes.Select(r => Decorated(Model(r, Levels(http)), r, holder, own, table)), has_more = false, first_id = routes.FirstOrDefault()?.Name, last_id = routes.LastOrDefault()?.Name }, ct);
            return true;
        }
        if (HttpMethods.IsGet(http.Request.Method) && path.Contains("/models/", StringComparison.Ordinal))
        {
            var id = Uri.UnescapeDataString(path[(path.IndexOf("/models/", StringComparison.Ordinal) + 8)..]);
            if (routes.FirstOrDefault(r => r.Name == id) is { } one)
            {
                await http.Response.WriteAsJsonAsync(Decorated(Model(one, Levels(http)), one, holder, own, table), ct);
            }
            else
            {
                await ErrorAsync(http, 404, "model_not_found", $"There is no model {id}.");
            }
            return true;
        }
        if (HttpMethods.IsGet(http.Request.Method) && path.EndsWith("/model/info", StringComparison.Ordinal))
        {
            await http.Response.WriteAsJsonAsync(new { data = routes.Select(r => Info(r, Levels(http), holder, own, table)) }, ct);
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
        var counted = await http.RequestServices.GetRequiredService<ModelGateway>().CountPromptAsync(d, chat, ct);
        await http.Response.WriteAsJsonAsync(new { input_tokens = counted ?? (int)Math.Ceiling((chat["messages"]!.ToJsonString().Length + (chat["tools"]?.ToJsonString().Length ?? 0)) / 4.0) }, ct);
    }

    /// <summary>
    /// What else the app knows of a model, added to its page: who serves it (server, engine), its family, size and quantisation, the sampling
    /// its makers recommend, whether it is answering now, what one caller may ask at once, its cost per million tokens, and whether it takes
    /// a response schema. Only what is known is written, from <see cref="Deployment.Facts"/> and the deployment's own fields (never its
    /// key or address), so a client reads the same names on /v1/models and in /v1/model/info.
    /// </summary>
    private static JsonObject Decorated(JsonObject page, Deployment d, KeyHolder holder, ModelGateway own, IReadOnlyList<Deployment> table)
    {
        foreach (var (name, value) in d.Facts ?? [])
        {
            page[name] = value?.DeepClone();
        }
        page["engine"] ??= d.Kind;
        if (d.Server is { Length: > 0 } server)
        {
            page["server"] = server;
        }
        var copies = table.Where(r => r.Name == d.Name && r.CopyOf is null).ToList();
        page["status"] = own.StatusOf(copies);
        if (own.HoursOf(d.Name, copies) is { } hours)
        {
            // Outside them it is refused (503, model_out_of_hours): when it opens, before asking.
            if (hours["state"]?.ToString() != Models.OpenState.OpenNow)
            {
                page["status"] = Models.OpenState.Closed;
            }
            page["working_hours"] = hours;
        }
        var limits = new JsonObject { ["copies"] = d.Copies };
        if (d.MaxParallel is { } most)
        {
            limits["max_parallel_requests"] = most;
        }
        if (holder.Parallel is { } theirs)
        {
            limits["key_parallel_requests"] = theirs;
        }
        if ((page["context_length"] ?? page["max_input_tokens"]) is { } window)
        {
            limits["context_tokens"] = window.DeepClone();
        }
        page["limits"] = limits;
        if (d.Mode == "chat")
        {
            // The three engines of this stack take response_format (json_schema) as the gateway passes it; another server's own is not known.
            if (d.Kind is Deployment.LlamaCpp or Llm.Core.Models.EngineKinds.Vllm or Llm.Core.Models.EngineKinds.Sglang)
            {
                page["structured_output"] = true;
                page["supports_response_schema"] = true;
            }
            if (d.Price is { } p)
            {
                page["cost"] = new JsonObject { ["currency"] = "USD", ["per"] = "1M tokens", ["input"] = p.Input, ["cached_input"] = p.CachedInput, ["output"] = p.Output };
            }
        }
        return page;
    }

    private static Chat.ChatOptions Levels(HttpContext http) => http.RequestServices.GetRequiredService<IOptionsMonitor<Chat.ChatOptions>>().CurrentValue;

    /// <summary>
    /// The thinking a model takes, as the API lists it: reasoning_levels ([{level, label}] in the order the model offers them),
    /// supported_reasoning_efforts (the levels alone) and default_reasoning (the level a request that names none gets). A model that
    /// does not think has an empty list and no default. The list is the model's own (its family, or an admin's), else the company's.
    /// </summary>
    private static void Reasoning(JsonObject target, Deployment d, Chat.ChatOptions company)
    {
        string? Text(string k) => d.Info[k] is JsonValue t && t.TryGetValue<string>(out var x) ? x : null;
        var thinks = d.Info["supports_reasoning"] is not JsonValue v || !v.TryGetValue<bool>(out var b) || b;
        var levels = Chat.ThinkingPresets.Levels(thinks, Text("llm_app_thinking_levels"), company);
        var (level, _) = Chat.ThinkingPresets.Of(thinks, Text("llm_app_thinking_level"), Text("llm_app_thinking_default"), Text("llm_app_thinking_levels"), company);
        target["reasoning_levels"] = new JsonArray([.. levels.Select(l => (JsonNode)new JsonObject { ["level"] = l.Level, ["label"] = l.Label })]);
        target["supported_reasoning_efforts"] = new JsonArray([.. levels.Select(l => (JsonNode)l.Level)]);
        target["default_reasoning"] = level;
    }

    /// <summary>
    /// A model as /v1/models gives it: OpenAI's four fields, and what other vendors add to them, under their own names so
    /// that a client reads it whichever it knows: the window (context_length, context_window, max_model_len,
    /// max_input_tokens), the longest answer (max_output_tokens, max_completion_tokens, max_tokens), what goes in and comes
    /// out, what it can do, and its price per token in dollars (as strings, as OpenRouter writes them).
    /// </summary>
    private static JsonObject Model(Deployment d, Chat.ChatOptions company)
    {
        long? Number(string k) => d.Info[k] is JsonValue v && long.TryParse(v.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null;
        bool Can(string k, bool otherwise = false) => d.Info[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : otherwise;
        var chat = d.Mode == "chat";
        var (vision, audio, tools, reasoning) = (Can("supports_vision"), Can("supports_audio_input"), chat && Can("supports_function_calling", true), chat && Can("supports_reasoning", true));
        var media = MediaKinds.Of(d.Mode);
        List<string> takes = media is null ? ["text"] : [.. media.Takes];
        if (chat && vision)
        {
            takes.Add("image");
        }
        if (chat && audio)
        {
            takes.Add("audio");
        }
        var gives = media?.Gives ?? "text";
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
            ["completion_chat"] = chat, ["streaming"] = chat || media?.Streams == true, ["function_calling"] = tools, ["tools"] = tools, ["reasoning"] = reasoning, ["vision"] = chat && vision,
            ["audio_input"] = chat && audio,
        };
        model["endpoints"] = List(media?.Endpoints ?? ["/v1/chat/completions", "/v1/completions", "/v1/responses", "/v1/messages"]);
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
            Reasoning(model, d, company);
        }
        static string Dollars(decimal v) => v.ToString("0.############", CultureInfo.InvariantCulture);
        if (chat && d.Price is { } p)
        {
            model["pricing"] = new JsonObject
            {
                ["prompt"] = Dollars(p.Input / 1_000_000m), ["completion"] = Dollars(p.Output / 1_000_000m), ["input_cache_read"] = Dollars(p.CachedInput / 1_000_000m),
            };
        }
        // A media model's price per what it is billed by, in dollars.
        else if (media is not null)
        {
            var (name, key) = d.Mode switch
            {
                "image_generation" or "image_cutout" => ("image", "input_cost_per_image"), "audio_speech" => ("character", "input_cost_per_character"),
                "video_generation" => ("video_second", "output_cost_per_video_second"), "music_generation" => ("music_second", "output_cost_per_second"),
                "3d_generation" => ("model", "output_cost_per_model"),
                _ => ("audio_second", "input_cost_per_second"),
            };
            if (d.Params[key] is JsonValue v && v.TryGetValue<decimal>(out var unit))
            {
                model["pricing"] = new JsonObject { [name] = Dollars(unit) };
            }
        }
        return model;
    }

    /// <summary>A model as /v1/model/info gives it (LiteLLM's shape, which Code Arena reads): its window, longest answer, what it reads and does, its prices.</summary>
    private static JsonObject Info(Deployment d, Chat.ChatOptions company, KeyHolder holder, ModelGateway own, IReadOnlyList<Deployment> table)
    {
        var info = (JsonObject)d.Info.DeepClone();
        info["mode"] ??= d.Mode;
        if (d.Mode == "chat")
        {
            Reasoning(info, d, company);
        }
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
        return new JsonObject { ["model_name"] = d.Name, ["model_info"] = Decorated(info, d, holder, own, table) };
    }
}
