// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Api.Chat.Tools;
using Llm.Core.Chat;

namespace Llm.Api.Decisions;

/// <summary>
/// The decision log in a chat: log_decision keeps what was decided (and why) for the person, find_decisions finds what was
/// decided about a subject, each with its date and where it came from. What the model logs on its own waits for the person
/// to confirm it on the Decisions page; what they asked it to log is kept at once.
/// </summary>
public sealed class DecisionsTool(DecisionLog log, Memories memories) : IChatTool
{
    public const string ToolId = "decisions";
    public const string LogFunction = "log_decision", FindFunction = "find_decisions";

    public string Id => ToolId;
    public string Title => "Decisions";
    public string Description => "Keeps what was decided, and why, and finds what was decided before (Decisions page): drafts wait for you to confirm them.";
    public string Icon => "gavel";

    public Task<string?> UnavailableAsync(CancellationToken ct) =>
        Task.FromResult(memories.Enabled ? null : "Memory is off for everyone here (Settings → Chat → Memory), and decisions are kept as memories.");

    private const string Instructions =
        "The company keeps a decision log. When the person asks what was decided about something, or you need the reason behind a past " +
        "choice, look with find_decisions before answering, and say when each was decided. When they tell you something was decided, or ask " +
        "you to log or record a decision, keep it with log_decision: what was decided, and why when they say. What you log without being " +
        "asked waits for them to confirm it. Never log secrets, passwords or keys, or other people's personal details.";

    public Task<IToolRun> StartAsync(ToolContext context, CancellationToken ct) => Task.FromResult<IToolRun>(!memories.On(context.User)
        ? new LocalRun([], null, (function, _, _) => Task.FromResult(new ToolResult($"There is no function {function}.", IsError: true)))
        : new LocalRun(
            [
                Schema.Function(LogFunction, "Keeps one decision in the person's decision log: what was decided and, when known, why.",
                    new JsonObject
                    {
                        ["decision"] = Schema.Text("What was decided, in one short sentence."),
                        ["why"] = Schema.Text("The reason, when known (optional)."),
                        ["asked"] = new JsonObject { ["type"] = "boolean", ["description"] = "True when the person asked you to log it; false when you noticed it yourself (it then waits for their confirmation)." },
                    }, "decision"),
                Schema.Function(FindFunction, "Finds decisions in the log (the person's and the company's) about a subject, the nearest first, each with its date and where it came from.",
                    new JsonObject { ["query"] = Schema.Text("What the decision was about, in a few words or a question.") }, "query"),
            ],
            Instructions,
            (function, args, token) => function switch
            {
                LogFunction => LogAsync(context, args, token),
                FindFunction => FindAsync(context, args, token),
                _ => Task.FromResult(new ToolResult($"There is no function {function}.", IsError: true)),
            }));

    private async Task<ToolResult> LogAsync(ToolContext context, JsonObject args, CancellationToken ct)
    {
        var asked = args["asked"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        var (made, problem) = await log.LogAsync(context.User, Schema.Str(args, "decision") ?? "", Schema.Str(args, "why"), Memory.FromChat, context.Conversation.Id, !asked, ct);
        return problem is not null || made is null
            ? new ToolResult((problem ?? "It could not be kept.") + " Call log_decision again with {\"decision\":\"…\"}.", IsError: true)
            : new ToolResult(made.Proposed ? "Logged as a draft: it waits for the person to confirm it on the Decisions page. Go on with your answer."
                : $"Logged: {made.Text}");
    }

    private async Task<ToolResult> FindAsync(ToolContext context, JsonObject args, CancellationToken ct)
    {
        var query = Schema.Str(args, "query") ?? "";
        if (query.Trim().Length == 0)
        {
            return new ToolResult("Say what to look for: {\"query\":\"…\"}.", IsError: true);
        }
        var found = await log.FindAsync(context.User, query, 10, ct);
        return found.Count == 0
            ? new ToolResult("No decision in the log bears on that.")
            : new ToolResult(string.Join('\n', found.Select(d =>
                $"- {d.Text} (decided {d.At:yyyy-MM-dd}{(d.Scope == Memory.Company ? ", the company's" : "")}{(d.SourceTitle is { } t ? $", from “{t}”" : "")})")));
    }
}
