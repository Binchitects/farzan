// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using Llm.Api.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.IncidentMemory;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.IncidentMemory;

/// <summary>What a person says of an incident (a field left null stays as it was when changing one).</summary>
public sealed record IncidentFacts(string? Title, string? Severity, string? Status, string? Services, string? Symptoms, string? Cause, string? Fix,
    string? Timeline, string? Source, string? SourceRef, DateTimeOffset? StartedAt, DateTimeOffset? ResolvedAt);

/// <summary>An incident as the page and the tool show it. <see cref="Mine"/> is whether the asker may change it.</summary>
public sealed record IncidentRow(Guid Id, string Title, string Severity, string Status, string Services, string Symptoms, string Cause, string Fix,
    string Timeline, string Source, string? SourceRef, DateTimeOffset StartedAt, DateTimeOffset? ResolvedAt, string Scope, string PostmortemState,
    string Postmortem, DateTimeOffset? SignedAt, bool Mine, double? Score = null);

/// <summary>
/// OpsIncident memory: incidents with their cause and fix, found again from an alert's or a ticket's words (by meaning when the embedder
/// answers, else by words), and a postmortem a model drafts from the facts for a person to edit and sign. An incident is its person's
/// own until someone who keeps company knowledge shares it, and only one with a signed postmortem can be shared: what everyone reads
/// as "what happened" was read and signed by a person. A draft is never taken for the truth: lookups mark it as a draft.
/// </summary>
public sealed class IncidentLog(AppDbContext db, Memories memories, OneQuestion ask)
{
    /// <summary>How a model is asked to draft a postmortem (the tests' fake model knows it by its start).</summary>
    public const string Instructions =
        "You draft a blameless postmortem for an incident from the facts you are given, for a person to edit and sign. Write it in Markdown " +
        "with these sections: Summary, Impact, Timeline, Root cause, Resolution, What went well, What went badly, Action items. Use only " +
        "the facts given: where they do not say (the impact, who was affected, a number), write \"Not known\" and never invent a figure, a " +
        "time or a name. Blame no person: name teams and systems, not individuals. Never include secrets, passwords or keys. Action items " +
        "are suggestions the person will check, each starting with a verb. Answer with the postmortem only.";

    public const string Tag = "postmortem";

    /// <summary>The most incidents a lookup compares.</summary>
    private const int Compared = 2_000;

    private IQueryable<OpsIncident> Readable(Guid userId) => db.OpsIncidents.Where(i => i.UserId == userId || i.Scope == OpsIncident.Company);

    private static IncidentRow Row(OpsIncident i, Guid me, double? score = null) => new(i.Id, i.Title, i.Severity, i.Status, i.Services, i.Symptoms, i.Cause, i.Fix, i.Timeline,
        i.Source, i.SourceRef, i.StartedAt, i.ResolvedAt, i.Scope, i.PostmortemState, i.Postmortem, i.SignedAt, i.UserId == me, score);

    /// <summary>Why these facts cannot be an incident, if so.</summary>
    public static string? Problem(IncidentFacts f, bool creating)
    {
        if (creating && string.IsNullOrWhiteSpace(f.Title))
        {
            return "Give the incident a title.";
        }
        string? tooLong(string? text, int most, string what) => text is not null && text.Length > most ? $"The {what} is at most {most} characters." : null;
        return tooLong(f.Title, OpsIncident.MostTitle, "title") ?? tooLong(f.Services, OpsIncident.MostServices, "list of services")
            ?? tooLong(f.Symptoms, OpsIncident.MostField, "symptoms") ?? tooLong(f.Cause, OpsIncident.MostField, "cause") ?? tooLong(f.Fix, OpsIncident.MostField, "fix")
            ?? tooLong(f.Timeline, OpsIncident.MostField, "timeline") ?? tooLong(f.SourceRef, 500, "reference")
            ?? (f.Severity is not null && !OpsIncident.Severities.Contains(f.Severity) ? $"The severity is one of: {string.Join(", ", OpsIncident.Severities)}." : null)
            ?? (f.Status is not null && !OpsIncident.Statuses.Contains(f.Status) ? $"The status is one of: {string.Join(", ", OpsIncident.Statuses)}." : null)
            ?? (f.Source is not null && !OpsIncident.Sources.Contains(f.Source) ? $"The source is one of: {string.Join(", ", OpsIncident.Sources)}." : null);
    }

    private static void Apply(OpsIncident i, IncidentFacts f)
    {
        i.Title = f.Title?.Trim() is { Length: > 0 } t ? t : i.Title;
        i.Severity = f.Severity ?? i.Severity;
        i.Status = f.Status ?? i.Status;
        i.Services = f.Services?.Trim() ?? i.Services;
        i.Symptoms = f.Symptoms?.Trim() ?? i.Symptoms;
        i.Cause = f.Cause?.Trim() ?? i.Cause;
        i.Fix = f.Fix?.Trim() ?? i.Fix;
        i.Timeline = f.Timeline?.Trim() ?? i.Timeline;
        i.Source = f.Source ?? i.Source;
        i.SourceRef = f.SourceRef is null ? i.SourceRef : (f.SourceRef.Trim() is { Length: > 0 } r ? r : null);
        i.StartedAt = f.StartedAt ?? i.StartedAt;
        i.ResolvedAt = f.ResolvedAt ?? i.ResolvedAt;
        // A resolved incident has a time it was resolved; a reopened one has none.
        i.ResolvedAt = i.Status == OpsIncident.Resolved ? i.ResolvedAt ?? DateTimeOffset.UtcNow : null;
        i.UpdatedAt = DateTimeOffset.UtcNow;
    }

    public async Task<(IncidentRow? Made, string? Problem)> LogAsync(AppUser me, IncidentFacts facts, CancellationToken ct)
    {
        if (Problem(facts, true) is { } problem)
        {
            return (null, problem);
        }
        var incident = new OpsIncident { UserId = me.Id, Title = facts.Title!.Trim() };
        Apply(incident, facts);
        incident.Embedding = await memories.DocumentVectorAsync(incident.Words(), me.Id, new ModelSource(SourceKind.EmbeddingBuild, incident.Id, "Incidents"), ct);
        db.OpsIncidents.Add(incident);
        await db.SaveChangesAsync(ct);
        return (Row(incident, me.Id), null);
    }

    /// <summary>Changes an incident of theirs. A signed postmortem is of what was known then: reopen it first.</summary>
    public async Task<(IncidentRow? Made, string? Problem)> ChangeAsync(AppUser me, Guid id, IncidentFacts facts, CancellationToken ct)
    {
        if (await db.OpsIncidents.SingleOrDefaultAsync(i => i.Id == id && i.UserId == me.Id, ct) is not { } incident)
        {
            return (null, null);
        }
        if (incident.PostmortemState == OpsIncident.SignedOff)
        {
            return (null, "Its postmortem is signed: reopen the postmortem to change the incident.");
        }
        if (Problem(facts, false) is { } problem)
        {
            return (null, problem);
        }
        var before = incident.Words();
        Apply(incident, facts);
        if (incident.Words() != before)
        {
            incident.Embedding = await memories.DocumentVectorAsync(incident.Words(), me.Id, new ModelSource(SourceKind.EmbeddingBuild, incident.Id, "Incidents"), ct);
        }
        await db.SaveChangesAsync(ct);
        return (Row(incident, me.Id), null);
    }

    public async Task<List<IncidentRow>> ListAsync(AppUser me, CancellationToken ct) =>
        [.. (await Readable(me.Id).AsNoTracking().OrderByDescending(i => i.StartedAt).Take(500).ToListAsync(ct)).Select(i => Row(i, me.Id))];

    public async Task<IncidentRow?> GetAsync(AppUser me, Guid id, CancellationToken ct) =>
        await Readable(me.Id).AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct) is { } i ? Row(i, me.Id) : null;

    public async Task<bool> DeleteAsync(AppUser me, Guid id, CancellationToken ct) =>
        await db.OpsIncidents.Where(i => i.Id == id && i.UserId == me.Id).ExecuteDeleteAsync(ct) > 0;

    /// <summary>
    /// The incidents most like an alert's or a ticket's words, the nearest first: by meaning when the embedder answers (and the
    /// incident has a vector of it), else by the words they share. Only what the person may read.
    /// </summary>
    public async Task<List<IncidentRow>> SimilarAsync(AppUser me, string text, int most, Guid? except, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }
        var candidates = await Readable(me.Id).AsNoTracking().Where(i => i.Id != except).OrderByDescending(i => i.StartedAt).Take(Compared).ToListAsync(ct);
        if (candidates.Count == 0)
        {
            return [];
        }
        var vector = await memories.QueryVectorAsync(text, me.Id, new ModelSource(SourceKind.EmbeddingBuild, name: "Incidents"), ct);
        var words = Memories.Words(text);
        var scored = candidates.Select(i => vector is not null && i.Embedding is { } e && e.Length == vector.Length
                ? (OpsIncident: i, Score: Memories.Dot(vector, e), Floor: Memories.Near)
                : (OpsIncident: i, Score: Memories.WordScore(words, Memories.Words(i.Words())), Floor: Memories.WordsNear))
            .Where(s => s.Score >= s.Floor).OrderByDescending(s => s.Score).ThenByDescending(s => s.OpsIncident.StartedAt).Take(most).ToList();
        return [.. scored.Select(s => Row(s.OpsIncident, me.Id, Math.Round(s.Score, 3)))];
    }

    /// <summary>The facts a model drafts a postmortem from (what the person recorded, no more).</summary>
    public static string FactsOf(OpsIncident i)
    {
        var text = new StringBuilder();
        text.Append("Title: ").Append(i.Title).Append("\nSeverity: ").Append(i.Severity).Append("\nStatus: ").Append(i.Status)
            .Append("\nStarted: ").Append(i.StartedAt.ToString("u", System.Globalization.CultureInfo.InvariantCulture));
        if (i.ResolvedAt is { } r)
        {
            text.Append("\nResolved: ").Append(r.ToString("u", System.Globalization.CultureInfo.InvariantCulture));
        }
        foreach (var (name, value) in new[] { ("Services", i.Services), ("What was seen", i.Symptoms), ("Cause", i.Cause), ("Fix", i.Fix), ("Timeline", i.Timeline) })
        {
            if (value.Length > 0)
            {
                text.Append('\n').Append(name).Append(": ").Append(value);
            }
        }
        return text.ToString();
    }

    /// <summary>Drafts the postmortem of an incident of theirs from what they recorded. It waits for their edit and signature.</summary>
    public async Task<(IncidentRow? Made, string? Problem)> DraftAsync(AppUser me, Guid id, CancellationToken ct)
    {
        if (await db.OpsIncidents.SingleOrDefaultAsync(i => i.Id == id && i.UserId == me.Id, ct) is not { } incident)
        {
            return (null, null);
        }
        if (incident.PostmortemState == OpsIncident.SignedOff)
        {
            return (null, "Its postmortem is signed: reopen it to draft another.");
        }
        var asked = await ask.AskAsync(me, FactsOf(incident), Instructions, "small", 2_500, Tag, new ModelSource(SourceKind.Other, incident.Id, "Postmortem"), ct);
        if (asked.Problem is not null || string.IsNullOrWhiteSpace(asked.Text))
        {
            return (null, "No model answered: try again in a moment.");
        }
        incident.Postmortem = asked.Text.Trim().Length > OpsIncident.MostPostmortem ? asked.Text.Trim()[..OpsIncident.MostPostmortem] : asked.Text.Trim();
        incident.PostmortemState = OpsIncident.Draft;
        incident.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return (Row(incident, me.Id), null);
    }

    /// <summary>Their words for the postmortem (an edit of the draft, or one written by hand): a draft until signed.</summary>
    public async Task<(IncidentRow? Made, string? Problem)> EditPostmortemAsync(AppUser me, Guid id, string text, CancellationToken ct)
    {
        if (await db.OpsIncidents.SingleOrDefaultAsync(i => i.Id == id && i.UserId == me.Id, ct) is not { } incident)
        {
            return (null, null);
        }
        if (incident.PostmortemState == OpsIncident.SignedOff)
        {
            return (null, "Its postmortem is signed: reopen it to change it.");
        }
        if (text.Length > OpsIncident.MostPostmortem)
        {
            return (null, $"A postmortem is at most {OpsIncident.MostPostmortem} characters.");
        }
        incident.Postmortem = text.Trim();
        incident.PostmortemState = incident.Postmortem.Length == 0 ? OpsIncident.NoPostmortem : OpsIncident.Draft;
        incident.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return (Row(incident, me.Id), null);
    }

    /// <summary>Their signature on the postmortem: it was read, and says what happened. Needs a draft and a resolved incident.</summary>
    public async Task<(IncidentRow? Made, string? Problem)> SignAsync(AppUser me, Guid id, CancellationToken ct)
    {
        if (await db.OpsIncidents.SingleOrDefaultAsync(i => i.Id == id && i.UserId == me.Id, ct) is not { } incident)
        {
            return (null, null);
        }
        if (incident.PostmortemState != OpsIncident.Draft || incident.Postmortem.Length == 0)
        {
            return (null, "Draft the postmortem (or write it) before signing it.");
        }
        if (incident.Status != OpsIncident.Resolved)
        {
            return (null, "Mark the incident resolved before signing its postmortem.");
        }
        incident.PostmortemState = OpsIncident.SignedOff;
        incident.SignedById = me.Id;
        incident.SignedAt = DateTimeOffset.UtcNow;
        incident.UpdatedAt = incident.SignedAt.Value;
        await db.SaveChangesAsync(ct);
        return (Row(incident, me.Id), null);
    }

    /// <summary>Takes the signature back: the postmortem is a draft again, and the incident leaves the company's list.</summary>
    public async Task<IncidentRow?> ReopenAsync(AppUser me, Guid id, CancellationToken ct)
    {
        if (await db.OpsIncidents.SingleOrDefaultAsync(i => i.Id == id && i.UserId == me.Id && i.PostmortemState == OpsIncident.SignedOff, ct) is not { } incident)
        {
            return null;
        }
        (incident.PostmortemState, incident.SignedById, incident.SignedAt, incident.Scope) = (OpsIncident.Draft, null, null, OpsIncident.Person);
        incident.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Row(incident, me.Id);
    }

    /// <summary>Shares (or takes back) an incident of theirs with everyone. Only one with a signed postmortem is shared.</summary>
    public async Task<(IncidentRow? Made, string? Problem)> ShareAsync(AppUser me, Guid id, bool share, CancellationToken ct)
    {
        if (await db.OpsIncidents.SingleOrDefaultAsync(i => i.Id == id && i.UserId == me.Id, ct) is not { } incident)
        {
            return (null, null);
        }
        if (share && incident.PostmortemState != OpsIncident.SignedOff)
        {
            return (null, "Only an incident whose postmortem is signed can be shared with everyone.");
        }
        incident.Scope = share ? OpsIncident.Company : OpsIncident.Person;
        incident.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return (Row(incident, me.Id), null);
    }
}
