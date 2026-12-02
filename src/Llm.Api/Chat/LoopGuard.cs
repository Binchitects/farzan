// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Llm.Api.Chat;

/// <summary>
/// What ends an answer's tool rounds besides its own final words: a real loop (the same tool called with the same
/// arguments <see cref="Repeats"/> times in one answer: it learns nothing new by asking again), or the ceiling an admin set
/// (Chat:MaxToolRounds, high, against a run that would never end). Either way the model is told why and answers with what
/// it has, and the answer says so, offering to go on.
/// </summary>
public sealed class LoopGuard(int ceiling, int repeats = LoopGuard.Repeats)
{
    public const int Repeats = 3;

    private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal);

    /// <summary>Why the rounds end now (null: they go on).</summary>
    public string? Why { get; private set; }

    /// <summary>"loop" or "ceiling": which of the two ended them.</summary>
    public string? Kind { get; private set; }

    /// <summary>A round's calls, counted by tool and arguments (the same arguments however they were spaced or ordered).</summary>
    public void Saw(JsonArray toolCalls)
    {
        foreach (var call in toolCalls.OfType<JsonObject>())
        {
            var name = call["function"]?["name"]?.GetValue<string>() ?? "";
            var key = name + "\n" + Canonical(call["function"]?["arguments"]?.GetValue<string>() ?? "");
            var n = _seen[key] = _seen.GetValueOrDefault(key) + 1;
            if (n >= repeats && Why is null)
            {
                (Kind, Why) = ("loop", $"{name} was called with the same arguments {n} times");
            }
        }
    }

    /// <summary>Whether this round is the last that may call tools: a loop seen, or the ceiling reached.</summary>
    public bool Last(int round)
    {
        if (Why is null && round >= ceiling)
        {
            (Kind, Why) = ("ceiling", $"the answer reached the most rounds of tool calls an answer may take ({ceiling})");
        }
        return Why is not null;
    }

    /// <summary>What the model is told on its last round.</summary>
    public string Note => $"(No more tool calls in this answer: {Why}. Answer now with what you have, say what is still open, and that the person can ask you to go on.)";

    /// <summary>Arguments as one text whatever their spacing and key order; not JSON: as written, trimmed.</summary>
    public static string Canonical(string arguments)
    {
        try
        {
            return JsonNode.Parse(arguments) is { } node ? Sorted(node)?.ToJsonString() ?? "null" : "null";
        }
        catch (JsonException)
        {
            return arguments.Trim();
        }
    }

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray a => new JsonArray([.. a.Select(Sorted)]),
        _ => node?.DeepClone(),
    };
}
