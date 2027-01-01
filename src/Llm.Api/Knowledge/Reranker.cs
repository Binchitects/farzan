// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Llm.Api.Knowledge;

/// <summary>
/// A reranker's second look at the passages a search found: each one read together with the question and scored by a model that
/// reads both (a cross-encoder), best first. Through an OpenAI/Jina-style /v1/rerank (llama.cpp's server with --reranking, vLLM,
/// Infinity): Knowledge:RerankUrl, empty for none. Slower than the search, so it looks only at the best few.
/// </summary>
public sealed partial class Reranker(IHttpClientFactory http, IOptionsMonitor<KnowledgeOptions> options, ILogger<Reranker> logger, Gateway.IDirectLedger ledger, TimeProvider clock, Models.WorkingHoursBook? hours = null)
{
    public const string Client = "rerank";
    /// <summary>A passage past this is cut before it is read (the model reads 8,192 tokens at most, with the question).</summary>
    private const int MaxChars = 3_000;

    public bool On => options.CurrentValue.RerankUrl is { Length: > 0 };

    /// <summary>How many of a search's best passages go to the reranker.</summary>
    public int Depth => Math.Clamp(options.CurrentValue.RerankDepth, 1, 100);

    /// <summary>
    /// The first <see cref="Depth"/> passages, scored by the reranker, best first, each with its score as a number from 0 to 1;
    /// the rest dropped (their scores are not comparable). Where it is off or does not answer, the passages as they were.
    /// </summary>
    public async Task<List<Passage>> RankAsync(string question, IReadOnlyList<Passage> found, Guid? user, ModelSource source, CancellationToken ct)
    {
        if (!On || found.Count < 2)
        {
            return [.. found];
        }
        var top = found.Take(Depth).ToList();
        try
        {
            var scores = await ScoreAsync(question, [.. top.Select(Text)], user, source, ct);
            var order = Enumerable.Range(0, top.Count).OrderByDescending(i => scores[i]).ToList();
            return [.. order.Select(i => top[i].WithScore(Logistic(scores[i])))];
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException && !ct.IsCancellationRequested)
        {
            LogFailed(logger, ex.Message);
            return [.. found];
        }
    }

    private static string Text(Passage p)
    {
        var text = (p.Heading is { Length: > 0 } h ? $"{p.Title} › {h}" : p.Title) + "\n\n" + p.Text;
        return text.Length > MaxChars ? text[..MaxChars] : text;
    }

    /// <summary>The reranker's score of each text for the question, in the texts' order (a logit: higher is a better match).</summary>
    /// <param name="user">Whose search it is, for the ledger; null: the app's own.</param>
    public async Task<double[]> ScoreAsync(string question, IReadOnlyList<string> texts, Guid? user, ModelSource source, CancellationToken ct)
    {
        var o = options.CurrentValue;
        if (hours?.Refuse(o.RerankModel, "ranking") is { } closed)
        {
            throw new InvalidDataException(Models.AppModels.Blocked(closed, Models.AppModels.Reranking));
        }
        var (started, tokens) = (clock.GetUtcNow(), (int?)null);
        void Book(string status, int http, string? failure) => ledger.Direct(new Gateway.GatewayCaller("", source, "app", "rerank"),
            new Gateway.DirectUse("rerank", o.RerankModel, o.RerankUrl!, started)
            {
                // The question is read with each text.
                UserId = user, PromptTokens = tokens ?? Gateway.ModelGateway.RoughTokens(texts.Sum(t => (long)t.Length + question.Length)), Estimated = tokens is null,
                Status = status, HttpStatus = http, Failure = failure,
            });
        try
        {
            var scores = await AskAsync(question, texts, o, used => tokens = used, ct);
            Book(Llm.Core.Gateway.GatewayRequest.Done, 200, null);
            return scores;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Book(Llm.Core.Gateway.GatewayRequest.Stopped, 499, null);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException)
        {
            Book(Llm.Core.Gateway.GatewayRequest.Failed, ex is HttpRequestException { StatusCode: { } s } ? (int)s : ex is InvalidDataException ? 502 : 503,
                ex is InvalidDataException or HttpRequestException { StatusCode: not null } ? "The reranker gave no scores." : "The reranker could not be reached.");
            throw;
        }
    }

    private async Task<double[]> AskAsync(string question, IReadOnlyList<string> texts, KnowledgeOptions o, Action<int> used, CancellationToken ct)
    {
        var payload = new JsonObject
        {
            ["model"] = o.RerankModel, ["query"] = question, ["documents"] = new JsonArray([.. texts.Select(t => (JsonNode)t)]), ["top_n"] = texts.Count,
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{o.RerankUrl!.TrimEnd('/')}/v1/rerank")
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (o.RerankKey is { Length: > 0 } key)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        using var response = await http.CreateClient(Client).SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"the reranker answered {(int)response.StatusCode}", null, response.StatusCode);
        }
        JsonNode? body;
        try
        {
            body = JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            body = null;
        }
        if ((body?["usage"]?["prompt_tokens"] ?? body?["usage"]?["total_tokens"]) is JsonValue counted && counted.TryGetValue<int>(out var n))
        {
            used(n);
        }
        var scores = new double[texts.Count];
        var seen = 0;
        foreach (var item in (body?["results"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (item["index"]?.GetValue<int>() is { } i && i >= 0 && i < scores.Length && item["relevance_score"] is JsonNode s)
            {
                scores[i] = s.GetValue<double>();
                seen++;
            }
        }
        return seen == texts.Count ? scores : throw new InvalidDataException("the reranker's answer has no score for each passage");
    }

    private static double Logistic(double logit) => 1 / (1 + Math.Exp(-logit));

    [LoggerMessage(Level = LogLevel.Warning, Message = "The reranker did not answer ({Reason}): passages stay as the search ranked them")]
    private static partial void LogFailed(ILogger logger, string reason);
}
