// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api.Chat;

/// <summary>Configuration section "Chat" (most of it defaults from the Stack and core-intel sections).</summary>
public sealed class ChatOptions
{

    /// <summary>A ceiling, not a target: rounds go on until the model answers, a loop (LoopGuard) ending them sooner.</summary>
    public int MaxToolRounds { get; set; } = 200;

    /// <summary>Tool definitions past this many characters go on demand (OnDemandTools); 0: always whole.</summary>
    public int ToolTextChars { get; set; } = 6000;

    /// <summary>A tool result past this many characters: the model reads its start, the whole is a file in the chat; 0: no limit.</summary>
    public int ToolResultChars { get; set; } = 24_000;

    /// <summary>Tool results the model has used go to it summarised before each step (ResultCondenser); the chat keeps them whole.</summary>
    public bool CondenseResults { get; set; } = true;

    /// <summary>
    /// Whether Code Arena may use other providers' models (Anthropic, OpenAI, DeepSeek...) with a person's own key, beside
    /// the gateway's. Off by default: what is sent to them leaves the company, and the gateway neither sees nor counts it.
    /// </summary>
    public bool CodeArenaProviders { get; set; }

    /// <summary>
    /// A chat is compacted (its older messages summarized) before an answer when the
    /// request would fill this share of the model's context, in percent (20 to 95), as
    /// the context gauge shows it. 0: only when the next request would not fit. Either
    /// way a chat is always compacted before a request would not fit. Each person may
    /// choose their own (Your account → Chat); this is the default.
    /// </summary>
    public int CompactAt { get; set; } = DefaultCompactAt;

    public const int DefaultCompactAt = 80;
    public const int MinCompactAt = 20;
    public const int MaxCompactAt = 95;

    /// <summary>Whether <paramref name="percent"/> is a share compaction may start at: 0 (only when needed), or 20 to 95.</summary>
    public static bool ValidCompactAt(int percent) => percent == 0 || percent is >= MinCompactAt and <= MaxCompactAt;

    /// <summary>Text kept per attachment (what the Files panel shows and read_file reads).</summary>
    public int MaxAttachmentChars { get; set; } = 1_000_000;
    /// <summary>What of one attachment goes into the question itself; the rest is read in parts.</summary>
    public int InlineAttachmentChars { get; set; } = 30_000;
    public long MaxUploadBytes { get; set; } = 20 * 1024 * 1024;

    /// <summary>The most people a room holds, its owner and its groups' members included; 0: no limit.</summary>
    public int RoomMostPeople { get; set; } = 50;

    /// <summary>Sub-agents of one answer that run at once (the Sub-agents tool); the others wait their turn.</summary>
    public int AgentsAtOnce { get; set; } = 3;

    /// <summary>Longest one tool call (core-intel, an MCP server) may take; a server can have its own.</summary>
    public TimeSpan ToolCallTimeout { get; set; } = TimeSpan.FromMinutes(60);

    /// <summary>Answers one person may have running at once, across their chats; more wait their turn.</summary>
    public int AnswersPerPerson { get; set; } = 1;

    /// <summary>Answers running at once in the whole chat, all models together; 0: no limit but each model's own (its slots, AnswerGate).</summary>
    public int AnswersAtOnce { get; set; }

    /// <summary>The model new chats use ("auto": Auto, while <see cref="SmallModel"/> is set); empty: the first kept loaded (Admin -> Models).</summary>
    public string? DefaultModel { get; set; }

    /// <summary>The model for sub-agents and small steps (titles, compaction, the safeguards' check, Auto); empty: each step uses the answer's own model.</summary>
    public string? SmallModel { get; set; }

    /// <summary>The model that translates rooms for their readers; empty: the model for small steps.</summary>
    public string? TranslationModel { get; set; }

    /// <summary>The model that draws, changes and animates SVG in the media studio; empty: the person's own.</summary>
    public string? SvgModel { get; set; }

    /// <summary>The thinking levels a chat offers: level:Label pairs, comma-separated.</summary>
    public string ThinkingPresets { get; set; } = "xhigh:Deep think,medium:Balanced,low:Quick,off:No thinking";

    /// <summary>How hard the model thinks when a chat does not choose.</summary>
    public string DefaultThinking { get; set; } = "medium";

    /// <summary>
    /// How hard the model thinks in the rounds after a tool's result, when it only reads it and calls the next
    /// tool or answers: one of the levels, never above the chat's own; "same": as the chat's.
    /// </summary>
    public string ThinkingBetweenTools { get; set; } = "low";

    /// <summary>Longest an answer waits in line before it gives up.</summary>
    public TimeSpan QueueTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The most requests waiting in the line (chat answers and API requests together); one more is refused at once as busy; 0: no limit.</summary>
    public int QueueLength { get; set; }

    /// <summary>Requests one API key has answered at once; more wait their turn (KeyLine); 0: no limit.</summary>
    public int ApiRequestsPerKey { get; set; } = 4;

    /// <summary>Longest one API key's request waits for its turn before it is refused (429).</summary>
    public TimeSpan ApiQueueTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>GitLab as people's browsers reach it, for links from core-intel's answers; empty: CORE_INTEL_GITLAB_URL.</summary>
    public string? GitlabLinkUrl { get; set; }

    /// <summary>CORE_INTEL_CHAT_CLIENT_TOKEN: the credential core-intel accepts for the chat, with the person's email beside it.</summary>
    public string? CoreIntelChatToken { get; set; }
}

public sealed record ThinkingPreset(string Level, string Label);

public static class ThinkingPresets
{
    /// <summary>"xhigh:Deep think,medium:Balanced,low:Quick,off:No thinking" (THINKING_PRESETS).</summary>
    public static IReadOnlyList<ThinkingPreset> Parse(string? raw) =>
        [.. (raw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.Split(':', 2, StringSplitOptions.TrimEntries))
            .Where(p => p[0].Length > 0)
            .Select(p => new ThinkingPreset(p[0].ToLowerInvariant(), p.Length > 1 && p[1].Length > 0 ? p[1] : p[0]))];

    /// <summary>
    /// The thinking for a round after a tool's result: <see cref="ChatOptions.ThinkingBetweenTools"/>, never above the
    /// chat's own (the levels as <see cref="ChatOptions.ThinkingPresets"/> lists them, hardest first); the chat's own
    /// when either is not a level there, or the setting says "same".
    /// </summary>
    public static string? Between(string? chat, ChatOptions o)
    {
        var between = o.ThinkingBetweenTools?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(between) || between == "same" || chat is null)
        {
            return chat;
        }
        var levels = Parse(o.ThinkingPresets).Select(p => p.Level).ToList();
        int Rank(string level) => level == "off" ? int.MaxValue : levels.IndexOf(level);
        var (mine, theirs) = (Rank(chat), Rank(between));
        return mine < 0 || theirs < 0 ? chat : theirs > mine ? between : chat;
    }

    /// <summary>
    /// The levels a model has: its own list (<see cref="Models.ThinkingFamilies"/>, or the admin's), else the company's
    /// (<see cref="ChatOptions.ThinkingPresets"/>) for a model that has none; none for a model that does not think. A level of its own list
    /// takes the company's label when it has one and its own list gives none.
    /// </summary>
    public static IReadOnlyList<ThinkingPreset> Levels(bool thinks, string? own, ChatOptions o)
    {
        if (!thinks)
        {
            return [];
        }
        var company = Parse(o.ThinkingPresets);
        var mine = Parse(own);
        return mine.Count == 0 ? company : [.. mine.Select(p => p.Label == p.Level && company.FirstOrDefault(c => c.Level == p.Level) is { } named ? named : p)];
    }

    /// <summary>The levels of this model (<see cref="Levels"/>); every level when the gateway does not list it.</summary>
    public static IReadOnlyList<ThinkingPreset> Levels(Gateway.GatewayModel? model, ChatOptions o) => Levels(model?.Thinking ?? true, model?.ThinkingLevels, o);

    /// <summary>
    /// The level a request to this model thinks at when it names none: the one an admin set for the model, else the one its
    /// record says (each only when it is one of the model's levels), else the model's own list's usual (medium, on, or its first),
    /// else <see cref="ChatOptions.DefaultThinking"/>. Null for a model that does not think: no thinking parameter
    /// is ever sent to it. Source: "set", "model", "global" or "none".
    /// </summary>
    public static (string? Level, string Source) For(Gateway.GatewayModel? model, ChatOptions o) =>
        Of(model?.Thinking ?? true, model?.ThinkingLevel, model?.ThinkingDefault, model?.ThinkingLevels, o);

    /// <summary>The same from the parts: whether the model thinks, the level set for it, the level its record says, its own list.</summary>
    public static (string? Level, string Source) Of(bool thinks, string? set, string? recorded, string? own, ChatOptions o)
    {
        if (!thinks)
        {
            return (null, "none");
        }
        var list = Levels(true, own, o);
        var levels = list.Select(p => p.Level).ToHashSet(StringComparer.Ordinal);
        string? Known(string? level) => level?.Trim().ToLowerInvariant() is { Length: > 0 } l && levels.Contains(l) ? l : null;
        if (Known(set) is { } chosen)
        {
            return (chosen, "set");
        }
        if (Known(recorded) is { } fromRecord)
        {
            return (fromRecord, "model");
        }
        if (Known(o.DefaultThinking) is { } global)
        {
            return (global, "global");
        }
        // A model with a list of its own is never left without a level.
        return Parse(own).Count > 0 ? (Known("medium") ?? Known("on") ?? list[0].Level, "model") : (null, "none");
    }

    /// <summary>A model's levels as the models pages and the servers' list give them: the levels, the default, where each comes from, and whether an admin wrote the list.</summary>
    public static object Describe(bool thinks, string? set, string? recorded, string? own, bool written, ChatOptions o)
    {
        var (level, source) = Of(thinks, set, recorded, own, o);
        return new
        {
            supported = thinks, levels = Levels(thinks, own, o), @default = level, source,
            // Whether the list is the model's own (its family's, or one an admin wrote: written) or the company's, which a model nothing is known about follows.
            own = own is { Length: > 0 }, written, text = own, effective = level, level = set, recorded,
        };
    }

    /// <summary>Whether a level is one a model may be given: one of the chat's levels, or the on and off of a toggle.</summary>
    public static bool Valid(string? level, ChatOptions o) =>
        level is not null && (level.Trim().ToLowerInvariant() is "off" or "on" || Parse(o.ThinkingPresets).Any(p => string.Equals(p.Level, level.Trim(), StringComparison.OrdinalIgnoreCase)));

    private static int Rank(string level) => level switch { "off" => 0, "minimal" or "low" => 1, "on" or "medium" => 2, "high" => 3, "xhigh" or "max" => 4, _ => -1 };

    /// <summary>
    /// A level as this model can take it: itself when it is one of the model's own list; else the nearest of the list (off:
    /// the lowest, for a model that cannot be turned off; xhigh on a model that stops at high: high; any thinking on an off/on
    /// model: on); the model's own level when the one asked is none the words rank. A model with no list of its own takes what
    /// it is given, as before; a model that does not think is given none.
    /// </summary>
    public static string? Clamp(string? level, Gateway.GatewayModel? model, ChatOptions o)
    {
        if (level is null || model is null)
        {
            return level;
        }
        if (!model.Thinking)
        {
            return null;
        }
        var own = Parse(model.ThinkingLevels);
        var l = level.Trim().ToLowerInvariant();
        if (own.Count == 0 || own.Any(p => p.Level == l))
        {
            return own.Count == 0 ? level : l;
        }
        if (Rank(l) is var asked && asked < 0)
        {
            return For(model, o).Level;
        }
        var ranked = own.Select(p => (p.Level, Rank: Rank(p.Level))).Where(p => p.Rank >= 0).ToList();
        if (ranked.Count == 0)
        {
            return For(model, o).Level;
        }
        var pool = asked == 0 ? ranked : ranked.Where(p => p.Rank > 0).DefaultIfEmpty(ranked[0]).ToList();
        return pool.OrderBy(p => Math.Abs(p.Rank - asked)).ThenBy(p => p.Rank).First().Level;
    }

    /// <summary>
    /// A chat completion from the API as the model should get it: a model that does not think gets none of the thinking
    /// fields the caller sent; for one that does, a request that names no thinking gets the model's level
    /// (<see cref="For"/>). What the caller asked for stays.
    /// </summary>
    public static void Apply(System.Text.Json.Nodes.JsonObject chat, Gateway.GatewayModel? model, ChatOptions o)
    {
        if (model is null || chat["messages"] is null)
        {
            return;
        }
        var kwargs = chat["chat_template_kwargs"] as System.Text.Json.Nodes.JsonObject;
        if (!model.Thinking)
        {
            kwargs?.Remove("reasoning_effort");
            kwargs?.Remove("enable_thinking");
            if (kwargs is { Count: 0 })
            {
                chat.Remove("chat_template_kwargs");
            }
            chat.Remove("reasoning_effort");
            chat.Remove("reasoning");
            return;
        }
        ClampAsked(chat, kwargs, model, o);
        kwargs = chat["chat_template_kwargs"] as System.Text.Json.Nodes.JsonObject;
        var asked = kwargs?.ContainsKey("reasoning_effort") == true || kwargs?.ContainsKey("enable_thinking") == true || chat["reasoning_effort"] is not null || chat["reasoning"] is not null;
        if (!asked && TemplateKwargs(For(model, o).Level) is { } own)
        {
            if (kwargs is null)
            {
                chat["chat_template_kwargs"] = own;
            }
            else
            {
                foreach (var (k, v) in own)
                {
                    kwargs[k] = v?.DeepClone();
                }
            }
        }
    }

    /// <summary>What the caller asked, as the model can take it: an effort it does not list is the nearest it does; "off" on a model that cannot be turned off is its lowest level.</summary>
    private static void ClampAsked(System.Text.Json.Nodes.JsonObject chat, System.Text.Json.Nodes.JsonObject? kwargs, Gateway.GatewayModel model, ChatOptions o)
    {
        if (Parse(model.ThinkingLevels).Count == 0)
        {
            return;
        }
        static string? Text(System.Text.Json.Nodes.JsonNode? n) => n is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var x) ? x : null;
        var reasoning = chat["reasoning"] as System.Text.Json.Nodes.JsonObject;
        var asked = Text(kwargs?["reasoning_effort"]) ?? Text(chat["reasoning_effort"]) ?? Text(reasoning?["effort"]);
        var off = kwargs?["enable_thinking"] is System.Text.Json.Nodes.JsonValue sw && sw.TryGetValue<bool>(out var on) && !on && !Parse(model.ThinkingLevels).Any(p => p.Level == "off");
        if (asked is null && !off)
        {
            return;
        }
        // The level as the model takes it, in the switch the model's template reads: on and off are enable_thinking, the rest reasoning_effort.
        var level = Clamp(off && asked is null ? "off" : asked, model, o);
        kwargs?.Remove("reasoning_effort");
        kwargs?.Remove("enable_thinking");
        chat.Remove("reasoning_effort");
        reasoning?.Remove("effort");
        if (reasoning is { Count: 0 })
        {
            chat.Remove("reasoning");
        }
        if (TemplateKwargs(level) is { } own)
        {
            var target = kwargs ?? new System.Text.Json.Nodes.JsonObject();
            foreach (var (k, v) in own)
            {
                target[k] = v?.DeepClone();
            }
            chat["chat_template_kwargs"] = target;
        }
    }

    /// <summary>
    /// What reaches the model's chat template: chat_template_kwargs, which every engine
    /// passes to it (a top-level reasoning_effort was dropped on the way before 8.0).
    /// "off" is the switch that really turns thinking off.
    /// </summary>
    public static System.Text.Json.Nodes.JsonObject? TemplateKwargs(string? level) => level switch
    {
        null or "" => null,
        "off" => new() { ["enable_thinking"] = false },
        "on" => new() { ["enable_thinking"] = true },
        _ => new() { ["reasoning_effort"] = level },
    };
}
