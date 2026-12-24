// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using System.Text.Json.Nodes;
using Llm.Api.Chat.Tools;
using Llm.Core.IncidentMemory;

namespace Llm.Api.IncidentMemory;

/// <summary>
/// OpsIncident memory in a chat: find_similar_incidents looks up past incidents from an alert's or a ticket's words (each with its cause,
/// its fix and whether its postmortem was signed), log_incident keeps one the person asked to keep, draft_postmortem drafts a
/// postmortem for them to edit and sign on the Incidents page. A draft is never given as settled: the tool says it is a draft.
/// </summary>
public sealed class IncidentsTool(IncidentLog log, TicketReader tickets) : IChatTool
{
    public const string ToolId = "incidents";
    public const string SimilarFunction = "find_similar_incidents", LogFunction = "log_incident", DraftFunction = "draft_postmortem";

    public string Id => ToolId;
    public string Title => "Incidents";
    public string Description => "Finds past incidents like an alert or a ticket, keeps incidents, and drafts postmortems for you to sign (Incidents page).";
    public string Icon => "siren";

    public Task<string?> UnavailableAsync(CancellationToken ct) => Task.FromResult<string?>(null);

    private const string Instructions =
        "The company keeps incident memory. When the person pastes an alert or a ticket, or asks whether something like this happened before, " +
        "call find_similar_incidents with its words and say what the nearest incidents were caused by and how they were fixed, with their dates; " +
        "say when a postmortem is only a draft, and when nothing is like it. When they ask you to record an incident, keep it with " +
        "log_incident (only what they said: never guess a cause). When they ask for a postmortem, call draft_postmortem with the incident's id: " +
        "it is a draft they must read, edit and sign. Never include secrets, passwords or keys.";

    public Task<IToolRun> StartAsync(ToolContext context, CancellationToken ct) => Task.FromResult<IToolRun>(new LocalRun(
        [
            Schema.Function(SimilarFunction, "Finds past incidents like an alert's or a ticket's words, the nearest first, each with its cause, fix, date and whether its postmortem is signed.",
                new JsonObject
                {
                    ["text"] = Schema.Text("The alert's or the ticket's words (its title and body), or a description of what is happening."),
                    ["ticket_link"] = Schema.Text("Instead of the words: the ticket's link, when it is a document the company's knowledge holds (read as the person; not fetched)."),
                }),
            Schema.Function(LogFunction, "Keeps an incident the person asked to record: what was seen, and the cause and fix when they said them.",
                new JsonObject
                {
                    ["title"] = Schema.Text("A short title."),
                    ["symptoms"] = Schema.Text("What was seen (the alert's words, the impact)."),
                    ["cause"] = Schema.Text("The cause, when known (optional)."),
                    ["fix"] = Schema.Text("What fixed or mitigated it, when known (optional)."),
                    ["services"] = Schema.Text("The services touched, comma separated (optional)."),
                    ["severity"] = Schema.Text("sev1 (worst) to sev4; sev3 when not said."),
                    ["status"] = Schema.Text("open, mitigated or resolved; open when not said."),
                    ["ticket"] = Schema.Text("A ticket's link, when there is one (optional)."),
                }, "title"),
            Schema.Function(DraftFunction, "Drafts the postmortem of one of the person's incidents from what was recorded. It is a draft for them to edit and sign.",
                new JsonObject { ["incident_id"] = Schema.Text("The incident's id, as find_similar_incidents or log_incident gave it.") }, "incident_id"),
        ],
        Instructions,
        (function, args, token) => function switch
        {
            SimilarFunction => SimilarAsync(context, args, token),
            LogFunction => LogAsync(context, args, token),
            DraftFunction => DraftAsync(context, args, token),
            _ => Task.FromResult(new ToolResult($"There is no function {function}.", IsError: true)),
        }));

    public static string Describe(IncidentRow i)
    {
        var text = new StringBuilder($"- {i.Title} [id {i.Id}] ({i.Severity}, {i.Status}, {i.StartedAt:yyyy-MM-dd}{(i.Scope == OpsIncident.Company ? ", the company's" : "")}{(i.Services.Length > 0 ? ", " + i.Services : "")})");
        if (i.Cause.Length > 0)
        {
            text.Append("\n  Cause: ").Append(i.Cause);
        }
        if (i.Fix.Length > 0)
        {
            text.Append("\n  Fix: ").Append(i.Fix);
        }
        text.Append(i.PostmortemState switch
        {
            OpsIncident.SignedOff => "\n  Postmortem: signed " + i.SignedAt?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            OpsIncident.Draft => "\n  Postmortem: only a draft (not signed by anyone)",
            _ => "\n  Postmortem: none",
        });
        return text.ToString();
    }

    private async Task<ToolResult> SimilarAsync(ToolContext context, JsonObject args, CancellationToken ct)
    {
        var text = Schema.Str(args, "text") ?? "";
        if (Schema.Str(args, "ticket_link") is { Length: > 0 } link)
        {
            var (_, words, problem) = await tickets.ReadAsync(context.User, link, ct);
            if (words is null)
            {
                return new ToolResult(problem ?? TicketReader.NotFound, IsError: true);
            }
            text = (text + "\n" + words).Trim();
        }
        if (text.Trim().Length == 0)
        {
            return new ToolResult("Give the alert's or ticket's words, or the ticket's link: {\"text\":\"…\"}.", IsError: true);
        }
        var found = await log.SimilarAsync(context.User, text, 5, null, ct);
        return found.Count == 0 ? new ToolResult("No incident in the log is like that.") : new ToolResult(string.Join('\n', found.Select(Describe)));
    }

    private async Task<ToolResult> LogAsync(ToolContext context, JsonObject args, CancellationToken ct)
    {
        var (made, problem) = await log.LogAsync(context.User, new IncidentFacts(Schema.Str(args, "title"), Schema.Str(args, "severity")?.ToLowerInvariant(), Schema.Str(args, "status")?.ToLowerInvariant(),
            Schema.Str(args, "services"), Schema.Str(args, "symptoms"), Schema.Str(args, "cause"), Schema.Str(args, "fix"), null,
            Schema.Str(args, "ticket") is null ? OpsIncident.FromChat : OpsIncident.FromTicket, Schema.Str(args, "ticket"), null, null), ct);
        return problem is not null || made is null ? new ToolResult((problem ?? "It could not be kept.") + " Call log_incident again with {\"title\":\"…\"}.", IsError: true)
            : new ToolResult($"Logged incident [id {made.Id}]: {made.Title}. It is the person's own until they share it (Incidents page).");
    }

    private async Task<ToolResult> DraftAsync(ToolContext context, JsonObject args, CancellationToken ct)
    {
        if (!Guid.TryParse(Schema.Str(args, "incident_id"), out var id))
        {
            return new ToolResult("Give the incident's id: {\"incident_id\":\"…\"}.", IsError: true);
        }
        var (made, problem) = await log.DraftAsync(context.User, id, ct);
        return made is null ? new ToolResult(problem ?? "That incident is not one of the person's.", IsError: true)
            : new ToolResult("Drafted. It is only a draft: the person reads, edits and signs it on the Incidents page.\n\n" + made.Postmortem);
    }
}
