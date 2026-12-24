// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Llm.Api.Chat.Tools;

namespace Llm.Api.Experts;

/// <summary>
/// find_expert in a chat: who knows a subject, from the documents the person may read (with their authors) and the code they may
/// read (code owners, issue assignees), each person with the signs that name them. People who opted out are never named.
/// </summary>
public sealed class ExpertsTool(ExpertFinder finder) : IChatTool
{
    public const string ToolId = "experts";
    public const string Function = "find_expert";

    public string Id => ToolId;
    public string Title => "Experts";
    public string Description => "Finds who knows a subject: document authors, code owners and issue assignees, from what you may read. People can opt out (Wiki → People).";
    public string Icon => "users";

    public Task<string?> UnavailableAsync(CancellationToken ct) => Task.FromResult<string?>(null);

    public Task<IToolRun> StartAsync(ToolContext context, CancellationToken ct) => Task.FromResult<IToolRun>(new LocalRun(
        [
            Schema.Function(Function,
                "Finds the people who know a subject, the strongest first, each with the signs that name them (a code owner, an assignee, an author) and a link. Only people who have not opted out, from documents and code the person may read.",
                new JsonObject { ["subject"] = Schema.Text("What to find an expert in, in a few words (a system, a topic, a library).") }, "subject"),
        ],
        "When the person asks who knows about something, who to ask, or who owns it, use find_expert and name the people with why (the signs it returns). Never guess a name; say when no one is found.",
        async (function, args, token) =>
        {
            if (function != Function)
            {
                return new ToolResult($"There is no function {function}.", IsError: true);
            }
            var subject = Schema.Str(args, "subject") ?? "";
            if (subject.Trim().Length == 0)
            {
                return new ToolResult("Say what to find an expert in: {\"subject\":\"…\"}.", IsError: true);
            }
            var answer = await finder.FindAsync(context.User, subject, 5, token);
            return new ToolResult(Describe(answer));
        }));

    public static string Describe(ExpertAnswer answer) =>
        answer.Experts.Count == 0
            ? string.Join(' ', answer.Notes)
            : string.Join('\n', answer.Experts.Select(e => $"- {e.Name} ({e.Login}): " + string.Join("; ", e.Evidence.Select(l => $"{l.Kind}: {l.What}{(l.Url is { } u ? $" <{u}>" : "")}"))));
}
