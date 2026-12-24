// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.IncidentMemory;

/// <summary>
/// An incident and what was learned from it: what was seen, what caused it, what fixed it, and a postmortem a person signs off.
/// It is its person's own (scope person) until someone who keeps company knowledge shares it with everyone (scope company);
/// a postmortem drafted by a model is a draft until the person signs it, and only a signed one is read as the post-incident truth.
/// </summary>
public sealed class OpsIncident
{
    public const string Person = "person";
    public const string Company = "company";

    public const string Open = "open", Mitigated = "mitigated", Resolved = "resolved";
    public static readonly string[] Statuses = [Open, Mitigated, Resolved];

    public static readonly string[] Severities = ["sev1", "sev2", "sev3", "sev4"];

    /// <summary>No postmortem yet, one drafted for sign-off, one signed.</summary>
    public const string NoPostmortem = "none", Draft = "draft", SignedOff = "signed";

    /// <summary>Where it came from: typed, an alert, a ticket, or the chat that logged it.</summary>
    public const string Typed = "typed", FromAlert = "alert", FromTicket = "ticket", FromChat = "chat";
    public static readonly string[] Sources = [Typed, FromAlert, FromTicket, FromChat];

    public const int MostTitle = 200, MostField = 4_000, MostPostmortem = 20_000, MostServices = 300;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public string Scope { get; set; } = Person;
    public required string Title { get; set; }
    public string Severity { get; set; } = "sev3";
    public string Status { get; set; } = Open;
    /// <summary>The services or systems it touched, as words (comma separated).</summary>
    public string Services { get; set; } = "";
    /// <summary>What was seen: the alert's words, the ticket's, the symptoms.</summary>
    public string Symptoms { get; set; } = "";
    public string Cause { get; set; } = "";
    /// <summary>What fixed or mitigated it.</summary>
    public string Fix { get; set; } = "";
    /// <summary>What happened, in order, as lines ("14:02 alert fired").</summary>
    public string Timeline { get; set; } = "";
    public string Source { get; set; } = Typed;
    /// <summary>A ticket's link or an alert's name, when it came from one.</summary>
    public string? SourceRef { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ResolvedAt { get; set; }
    public string PostmortemState { get; set; } = NoPostmortem;
    public string Postmortem { get; set; } = "";
    public Guid? SignedById { get; set; }
    public DateTimeOffset? SignedAt { get; set; }
    /// <summary>A vector of its words for finding similar incidents by meaning; null while the embedder is away (words are read then).</summary>
    public float[]? Embedding { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The words that say what an incident was, for finding a similar one: the title, what was seen, the cause and the fix.</summary>
    public string Words() => string.Join('\n', new[] { Title, Services, Symptoms, Cause, Fix }.Where(s => !string.IsNullOrWhiteSpace(s)));
}
