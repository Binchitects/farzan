// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat.Tools;
using Llm.Api.Company;
using Llm.Core.Chat;

namespace Llm.Api.Chat;

/// <summary>
/// A chat as anyone but its person sees it (a shared link, its fork, a reviewer): without what memory said in it. The memories an
/// answer read, a memory's card, what the memory tools were asked and gave back, and the company's memories the person could
/// read and this reader may not. The questions and answers stay as they are: those are what was shared.
/// </summary>
internal static class PrivateParts
{
    public const string Left = "(from the person's memory: not shown to others)";

    private static readonly string[] Details = ["memories", "memory", CompanyMemoryTool.Listed];

    private static readonly HashSet<string> Functions = new(StringComparer.Ordinal)
    {
        MemoryTool.Function, MemoryTool.RecallFunction, MemoryTool.HistoryFunction, MemoryTool.OpenFunction, CompanyMemoryTool.SearchFunction, CompanyMemoryTool.ProposeFunction,
    };

    /// <summary>Takes them out of these messages, which are not saved again (read without tracking).</summary>
    public static void Hide(IEnumerable<ChatMessage> messages)
    {
        foreach (var m in messages)
        {
            if (m.Role == "tool" && m.ToolName is { } tool && Functions.Contains(tool))
            {
                (m.Content, m.DetailsJson) = (Left, null);
            }
            m.DetailsJson = Without(m.DetailsJson);
            m.ToolCallsJson = Calls(m.ToolCallsJson);
        }
    }

    /// <summary>The details without the memories in them, those of sub-agents' steps too.</summary>
    private static string? Without(string? json)
    {
        if (json is null || Parse(json) is not JsonObject details)
        {
            return json;
        }
        var changed = false;
        foreach (var key in Details)
        {
            changed |= details.Remove(key);
        }
        foreach (var step in (details["agents"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(a => a["steps"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (step["name"] is JsonValue v && v.TryGetValue<string>(out var name) && Functions.Contains(name))
            {
                (step["arguments"], step["result"]) = ("{}", Left);
                changed = true;
            }
        }
        return changed ? details.Count == 0 ? null : details.ToJsonString() : json;
    }

    private static string? Calls(string? json)
    {
        if (json is null || Parse(json) is not JsonArray calls)
        {
            return json;
        }
        var changed = false;
        foreach (var function in calls.OfType<JsonObject>().Select(c => c["function"]).OfType<JsonObject>())
        {
            if (function["name"] is JsonValue v && v.TryGetValue<string>(out var name) && Functions.Contains(name))
            {
                function["arguments"] = "{}";
                changed = true;
            }
        }
        return changed ? calls.ToJsonString() : json;
    }

    private static JsonNode? Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
