// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Chat;
using Llm.Api.Chat.Tools;
using Llm.Api.Knowledge;
using Llm.Api.Operations;
using Microsoft.Extensions.Options;

namespace Llm.Api.Models;

/// <summary>
/// The models the app itself depends on, and the work that stops without each: closing one (its working hours) blocks that
/// work too, which the page warns of and the refusal names.
/// </summary>
public sealed class AppModels(IOptionsMonitor<KnowledgeOptions> knowledge, IOptionsMonitor<ChatOptions> chat, Modules modules)
{
    public const string Embedding = "searching and indexing company knowledge, files and memories";
    public const string Reranking = "ranking what a search of company knowledge finds";
    public const string Deciding = "the Decide tool, triage and classifying pipelines (Laya)";

    /// <summary>A server of the app's own, which no list of models has: the embedder's, the reranker's, Laya's.</summary>
    /// <param name="Stops">Whether closing it stops its server (small.sh); else its requests are refused, and it stays where it is.</param>
    public sealed record Server(string Name, string Job, bool Stops);

    /// <summary>The app's own model servers that are there.</summary>
    public async Task<IReadOnlyList<Server>> ServersAsync(CancellationToken ct)
    {
        var o = knowledge.CurrentValue;
        var servers = new List<Server>();
        if (await ThereAsync(o.EmbedUrl, ct))
        {
            servers.Add(new Server(o.EmbedModel, Embedding, Host(o.EmbedUrl) == "embed"));
        }
        if (o.RerankUrl is { Length: > 0 } rerank)
        {
            servers.Add(new Server(o.RerankModel, Reranking, Host(rerank) == "rerank"));
        }
        if (await modules.HasAsync(LayaTool.Module, ct))
        {
            servers.Add(new Server(LayaTool.Module, Deciding, false));
        }
        return servers;
    }

    private static string? Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : null;

    private async Task<bool> ThereAsync(string url, CancellationToken ct) => Host(url) is { } host && await modules.HasAsync(host, ct);

    /// <summary>The work of the app that needs each model, by its name.</summary>
    public async Task<IReadOnlyDictionary<string, string>> JobsAsync(CancellationToken ct)
    {
        var jobs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in await ServersAsync(ct))
        {
            jobs[s.Name] = s.Job;
        }
        var o = chat.CurrentValue;
        if (o.DefaultModel?.Trim() is { Length: > 0 } usual && usual != SmallModel.Auto)
        {
            jobs.TryAdd(usual, "new chats, which start on it");
        }
        if (o.SmallModel?.Trim() is { Length: > 0 } small)
        {
            jobs.TryAdd(small, "the small steps around answers: titles, summaries, routing and sub-agents (the answer's own model does them meanwhile)");
        }
        return jobs;
    }

    /// <summary>A refusal of one of the app's own servers: its hours, and the work that waits.</summary>
    public static string Blocked(ClosedModel closed, string job) => $"{closed.Message} Blocked until then: {job}.";
}
