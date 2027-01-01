// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Meetings;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Decisions;

/// <summary>A decision as the page and the tool show it: its words, whose it is, what it was drafted from, and whether the person has confirmed it.</summary>
public sealed record DecisionRow(Guid Id, string Text, string Scope, bool Proposed, string Source, Guid? SourceId, string? SourceTitle, string? Link,
    DateTimeOffset At, bool Mine);

/// <summary>
/// The decision log: what was decided, and why, kept as the memories of kind "decision" (so a decision is read by the chat like
/// any memory, and its person lists, edits and forgets it in Memory too). A decision is its person's own (scope person)
/// and never leaves them; it is shared with everyone only by someone who keeps company knowledge (scope company), who
/// does so on purpose. A decision drafted from a meeting's minutes, or from a room by one of its members, waits for the
/// person (<see cref="Memory.Proposed"/>) and is read by no answer until they confirm it. Rooms are read only when a
/// member asks for it: nothing reads other people's messages in the background.
/// </summary>
public sealed class DecisionLog(Memories memories, AppDbContext db, OneQuestion ask)
{
    /// <summary>How a model is asked to find the decisions in a conversation (the tests' fake model knows it by its start).</summary>
    public const string Instructions =
        "You find the decisions a group made in a conversation, for a decision log. A decision is something the people settled on " +
        "(a choice between options, a rule, a date, an owner), not a suggestion, a question or a task. Write each as one or two short " +
        "sentences, in the conversation's language: what was decided, then why when the conversation says why. Leave out what is only " +
        "being discussed, and never include secrets, passwords or keys, or personal details about people. Answer with JSON only: " +
        "{\"decisions\":[\"…\"]} — at most 8, an empty list when nothing was decided.";

    public const string Tag = "decisions";

    /// <summary>The most of a room's conversation a model reads (its newest part).</summary>
    public const int MostChars = 12_000;

    public static string Compose(string decision, string? why)
    {
        var d = decision.Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(why) ? d + "." : $"{d}. Why: {why.Trim().TrimEnd('.')}.";
    }

    /// <summary>Keeps a decision for the person: at once when they gave it, waiting for them when it was drafted. Null when there is no room or the words cannot be kept.</summary>
    public async Task<(Memory? Made, string? Problem)> LogAsync(AppUser me, string decision, string? why, string source, Guid? sourceId, bool proposed, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(decision))
        {
            return (null, "Say what was decided.");
        }
        var (text, problem) = Memories.Check(Compose(decision, why));
        if (problem is not null)
        {
            return (null, problem);
        }
        var made = await memories.KeepAsync(me.Id, text, new MemoryFacts(Memory.Person, Memory.Decision, null, source, sourceId, Proposed: proposed), ct);
        return made is null ? (null, $"There is room for {Memories.PerPerson} memories: forget some first (Memory).") : (made, null);
    }

    /// <summary>Their decisions (kept and waiting) and the company's, the newest first.</summary>
    public async Task<List<DecisionRow>> ListAsync(AppUser me, CancellationToken ct)
    {
        var rows = await db.Memories.AsNoTracking()
            .Where(m => m.Kind == Memory.Decision && m.ReplacedBy == null && ((m.UserId == me.Id && m.Scope != Memory.Company) || (m.Scope == Memory.Company && !m.Proposed)))
            .OrderByDescending(m => m.CreatedAt).Take(500).ToListAsync(ct);
        return await RowsAsync(me, rows, ct);
    }

    private async Task<List<DecisionRow>> RowsAsync(AppUser me, List<Memory> rows, CancellationToken ct)
    {
        var meetings = rows.Where(m => m.Source == Memory.FromMeeting && m.SourceId is not null && m.UserId == me.Id).Select(m => m.SourceId!.Value).Distinct().ToList();
        var titles = meetings.Count == 0 ? [] : await db.Meetings.AsNoTracking().Where(x => meetings.Contains(x.Id) && x.UserId == me.Id).ToDictionaryAsync(x => x.Id, x => x.Title, ct);
        var rooms = rows.Where(m => m.Source is Memory.FromRoom or Memory.FromChat && m.SourceId is not null && m.UserId == me.Id).Select(m => m.SourceId!.Value).Distinct().ToList();
        // A chat or room the person can no longer open is not named, nor linked.
        var chats = new Dictionary<Guid, string>();
        foreach (var id in rooms)
        {
            if (await RoomAccess.FindAsync(db, id, me, Need.Read, ct) is { } chat)
            {
                chats[id] = string.IsNullOrWhiteSpace(chat.Title) ? "a chat" : chat.Title;
            }
        }
        return [.. rows.Select(m =>
        {
            var mine = m.UserId == me.Id;
            string? title = null, link = null;
            if (mine && m.SourceId is { } s)
            {
                if (m.Source == Memory.FromMeeting && titles.TryGetValue(s, out var t))
                {
                    (title, link) = (string.IsNullOrWhiteSpace(t) ? "a meeting" : t, $"/meetings/{s}");
                }
                else if (m.Source is Memory.FromRoom or Memory.FromChat && chats.TryGetValue(s, out var c))
                {
                    (title, link) = (c, $"/chat/{s}");
                }
            }
            return new DecisionRow(m.Id, m.Text, m.Scope, m.Proposed, m.Source, mine ? m.SourceId : null, title, link, m.CreatedAt, mine);
        })];
    }

    /// <summary>The decisions that bear on a question, nearest first: by meaning when the embedder answers, else by words.</summary>
    public async Task<List<DecisionRow>> FindAsync(AppUser me, string query, int most, CancellationToken ct)
    {
        if (!memories.On(me) || string.IsNullOrWhiteSpace(query))
        {
            return [];
        }
        var candidates = await memories.Readable(me.Id, null).AsNoTracking().Where(m => m.Kind == Memory.Decision).ToListAsync(ct);
        if (candidates.Count == 0)
        {
            return [];
        }
        var vector = await memories.QueryVectorAsync(query, me.Id, new ModelSource(SourceKind.EmbeddingBuild, name: "Decisions"), ct);
        var words = Memories.Words(query);
        var scored = candidates.Select(m => vector is not null && m.Embedding is { } e && e.Length == vector.Length
                ? (Memory: m, Score: Memories.Dot(vector, e), Floor: Memories.Near)
                : (Memory: m, Score: Memories.WordScore(words, Memories.Words(m.Text)), Floor: Memories.WordsNear))
            .Where(x => x.Score >= x.Floor).OrderByDescending(x => x.Score).ThenByDescending(x => x.Memory.CreatedAt).Take(Math.Clamp(most, 1, 25)).Select(x => x.Memory).ToList();
        return await RowsAsync(me, scored, ct);
    }

    /// <summary>A drafted decision confirmed: read from now on. Null when it is not one of theirs waiting.</summary>
    public async Task<Memory?> ConfirmAsync(AppUser me, Guid id, CancellationToken ct) =>
        await db.Memories.AnyAsync(m => m.Id == id && m.UserId == me.Id && m.Kind == Memory.Decision, ct) ? await memories.AcceptAsync(me.Id, id, ct) : null;

    /// <summary>
    /// One of their kept decisions shared with the company: made the company's, so everyone reads it. Only for someone who keeps
    /// company knowledge (the caller checks); a company's memory is at most <see cref="Memories.CompanyMost"/>. Null when it is not theirs, kept
    /// and a decision, or when there is no room.
    /// </summary>
    public async Task<Memory?> ShareAsync(AppUser me, Guid id, CancellationToken ct)
    {
        if (await db.Memories.SingleOrDefaultAsync(m => m.Id == id && m.UserId == me.Id && m.Kind == Memory.Decision && !m.Proposed && m.Scope == Memory.Person && m.ReplacedBy == null, ct) is not { } own)
        {
            return null;
        }
        if (await db.Memories.CountAsync(m => m.Scope == Memory.Company && m.ReplacedBy == null, ct) >= Memories.CompanyMost)
        {
            return null;
        }
        own.Scope = Memory.Company;
        own.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return own;
    }

    /// <summary>The decisions in a meeting's minutes, waiting for its owner. How many were new.</summary>
    public async Task<int> DraftFromMeetingAsync(AppUser owner, Meeting meeting, CancellationToken ct)
    {
        if (!memories.On(owner))
        {
            return 0;
        }
        var (made, since) = (0, DateTimeOffset.UtcNow);
        foreach (var said in Decided(meeting.Decisions))
        {
            var (kept, problem) = await LogAsync(owner, said, null, Memory.FromMeeting, meeting.Id, true, ct);
            // Only what is new: the same words again are the memory already there.
            if (problem is null && kept is not null && kept.CreatedAt >= since)
            {
                made++;
            }
        }
        return made;
    }

    /// <summary>The words of a meeting's decisions (JSON list), cut to what a memory takes.</summary>
    public static List<string> Decided(string json)
    {
        try
        {
            return [.. (JsonSerializer.Deserialize<List<string>>(json) ?? []).Select(d => d.Trim()).Where(d => d.Length > 0).Select(d => d.Length > Memories.MaxChars ? d[..Memories.MaxChars] : d)];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// The decisions in a room's conversation, drafted when one of its members asks (they read the room already), each waiting
    /// for that member. The reason when none is drafted, as words for the page.
    /// </summary>
    public async Task<(int Drafted, string? Problem)> DraftFromRoomAsync(AppUser me, Guid room, CancellationToken ct)
    {
        if (!memories.On(me))
        {
            return (0, "Memory is off for you or for everyone here (Settings → Chat → Memory).");
        }
        if (await RoomAccess.FindAsync(db, room, me, Need.Read, ct) is not { } chat)
        {
            return (0, "That chat is not there for you.");
        }
        var said = await db.ChatMessages.AsNoTracking().Where(m => m.ConversationId == chat.Id && (m.Role == "user" || m.Role == "assistant") && m.Content != "")
            .OrderByDescending(m => m.Sequence).Take(200).Select(m => new { m.Sequence, m.Role, m.Content, m.AuthorId }).ToListAsync(ct);
        if (said.Count == 0)
        {
            return (0, "Nothing was said there yet.");
        }
        var names = await db.Users.AsNoTracking().Where(u => said.Select(s => s.AuthorId).Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var text = new StringBuilder();
        foreach (var m in said.OrderBy(m => m.Sequence))
        {
            var who = m.Role == "assistant" ? "The assistant" : m.AuthorId is { } a && names.TryGetValue(a, out var n) && n.Length > 0 ? n : "A member";
            text.Append(who).Append(": ").Append(m.Content.Length > 800 ? m.Content[..800] + " …" : m.Content).Append("\n\n");
        }
        var conversation = text.Length > MostChars ? "…" + text.ToString()[^MostChars..] : text.ToString();
        var asked = await ask.AskAsync(me, "The conversation:\n\n" + conversation, Instructions, "small", 1_500, Tag, new ModelSource(SourceKind.Other, chat.Id, "Decisions"), ct);
        if (asked.Problem is not null || asked.Text is not { } answer)
        {
            return (0, "No model answered: try again in a moment.");
        }
        var (start, end) = (answer.IndexOf('{'), answer.LastIndexOf('}'));
        JsonNode? parsed = null;
        if (start >= 0 && end > start)
        {
            try
            {
                parsed = JsonNode.Parse(answer[start..(end + 1)]);
            }
            catch (JsonException)
            {
            }
        }
        var (drafted, since) = (0, DateTimeOffset.UtcNow);
        foreach (var d in (parsed?["decisions"] as JsonArray ?? []).Select(n => (n as JsonValue)?.ToString()).OfType<string>().Take(8))
        {
            var (kept, problem) = await LogAsync(me, d.Length > Memories.MaxChars ? d[..Memories.MaxChars] : d, null, Memory.FromRoom, room, true, ct);
            if (problem is null && kept is not null && kept.CreatedAt >= since)
            {
                drafted++;
            }
        }
        return (drafted, null);
    }
}
