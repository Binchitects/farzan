// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Identity;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Retention;

/// <summary>
/// A person's data as one zip: their profile and preferences, assistants, workflows
/// (never a secret: a webhook's address is only said to be set), every chat (all its
/// branches as JSON, and the branch on screen as Markdown) and every file. An admin's
/// export for eDiscovery has the chats they deleted while on legal hold too, marked so.
/// </summary>
public sealed class DataExport(AppDbContext db, AccessService access)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>How many chats and files the export holds, for the audit log before it is written.</summary>
    public async Task<(int Chats, int Files)> CountAsync(AppUser user, bool hidden, CancellationToken ct)
    {
        var chats = await Chats(user, hidden).CountAsync(ct);
        var files = await db.ChatAttachments.CountAsync(a => a.UserId == user.Id, ct);
        return (chats, files);
    }

    private IQueryable<Conversation> Chats(AppUser user, bool hidden) =>
        (hidden ? db.Conversations.IgnoreQueryFilters() : db.Conversations).AsNoTracking().Where(c => c.UserId == user.Id);

    /// <param name="hidden">With the chats deleted under legal hold (an admin's export).</param>
    public async Task WriteAsync(AppUser user, bool hidden, Stream output, CancellationToken ct)
    {
        await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, ct);
        var member = await access.MembershipAsync(user, ct);
        var groups = await db.Groups.AsNoTracking().Where(g => member.Groups.Contains(g.Id)).OrderBy(g => g.Name).Select(g => g.Name).ToListAsync(ct);
        await TextAsync(zip, "README.txt", Readme(user, hidden), ct);
        await JsonAsync(zip, "person.json", new
        {
            exportedAt = DateTimeOffset.UtcNow,
            user.UserName, user.DisplayName, user.Email,
            source = user.Source == UserSource.Ldap ? "ldap" : "local",
            user.CreatedAt, user.LastSignInAt,
            preferences = new { answerLength = user.AnswerLength ?? AnswerLengths.Normal, voice = VoiceChoices.Of(user.Voice), compactAt = user.CompactAt, colorTheme = user.ColorTheme ?? ColorThemes.Default, codeMetricsOffSince = user.CodeMetricsOffAt },
            groups,
            legalHold = hidden && user.LegalHoldSince is { } since ? new { since, reason = user.LegalHoldReason } : null,
        }, ct);

        var assistants = await db.Assistants.AsNoTracking().Where(p => p.UserId == user.Id).OrderBy(p => p.CreatedAt).ToListAsync(ct);
        var assistantIds = assistants.Select(p => p.Id).ToList();
        var assistantFiles = await db.AssistantFiles.AsNoTracking().Where(f => assistantIds.Contains(f.AssistantId)).ToListAsync(ct);
        await JsonAsync(zip, "assistants.json", assistants.Select(p => new
        {
            p.Id, p.Name, p.Description, p.Instructions, p.Model, p.Thinking, p.Tools, p.Starters, p.Icon, p.Color, reach = p.Reach.ToString().ToLowerInvariant(), p.CreatedAt, p.UpdatedAt,
            files = assistantFiles.Where(f => f.AssistantId == p.Id).OrderBy(f => f.AddedAt).Select(f => f.AttachmentId),
        }), ct);

        var workflows = await db.Workflows.AsNoTracking().Where(w => w.OwnerId == user.Id).OrderBy(w => w.CreatedAt).ToListAsync(ct);
        await JsonAsync(zip, "workflows.json", workflows.Select(w => new
        {
            w.Id, w.Name, w.Description, w.Enabled, w.Reach, flow = Studio.FlowModel.Shown(w.Flow), w.CreatedAt, w.UpdatedAt, w.LastRunAt,
        }), ct);

        // The request log: what they asked with their API keys and the answers, as long as it keeps them (Retention:RequestLogDays).
        var prompts = await db.RequestLog.AsNoTracking().Where(l => l.UserId == user.Id).OrderBy(l => l.At).ToListAsync(ct);
        var whole = new Dictionary<Guid, string>();
        foreach (var l in prompts)
        {
            whole[l.Id] = $"api-prompts/{l.At:yyyy-MM-dd}-{l.Id.ToString("N")[..8]}";
        }
        await JsonAsync(zip, "api-prompts.json", prompts.Select(l => new
        {
            l.At, l.Model, l.Prompt, l.Answer, l.PromptTokens, l.CompletionTokens, l.Status, l.State, l.Error, l.DurationMs, run = l.ChatId, l.Tags,
            whole = whole[l.Id] + ".json",
        }), ct);
        // Each request kept whole (Gateway:RequestLogFull): what it sent (its new messages, tool results among them, its tools and
        // settings) and its answer (thinking, words, tool calls with their arguments); and its question's pictures. A hundred at a time.
        foreach (var chunk in prompts.Select(l => l.Id).Chunk(100))
        {
            var bodies = await db.RequestLogBodies.AsNoTracking().Where(b => chunk.Contains(b.EntryId)).ToListAsync(ct);
            foreach (var b in bodies)
            {
                await JsonAsync(zip, whole[b.EntryId] + ".json", new
                {
                    request = Gateway.RequestLogWriter.Unzip(b.Request), answer = Gateway.RequestLogWriter.Unzip(b.Response),
                }, ct);
            }
            foreach (var f in await db.RequestLogFiles.AsNoTracking().Where(f => chunk.Contains(f.EntryId)).OrderBy(f => f.Id).ToListAsync(ct))
            {
                await BytesAsync(zip, $"{whole[f.EntryId]}-{Safe(f.Name)}", f.Data, ct);
            }
        }

        // What they shared with the company's memory; what they took back is theirs alone, so an admin's export has none of it.
        var shared = await db.CompanyMemories.AsNoTracking().Where(m => m.AuthorId == user.Id && (!hidden || m.State != CompanyMemory.Private)).OrderBy(m => m.ProposedAt).ToListAsync(ct);
        await JsonAsync(zip, "company-memory.json", shared.Select(m => new
        {
            m.Id, m.Text, m.Tags, m.Scope, project = m.ProjectId?.ToString() ?? m.Repository, team = m.GroupId, m.State, m.Reason, m.From, m.Agent, m.ProposedAt, m.DecidedAt,
        }), ct);

        // What is worked out about them: each week's skills; and their own answers to the weekly pulse.
        var skillWeeks = await db.PersonSkillWeeks.AsNoTracking().Where(w => w.UserId == user.Id).OrderBy(w => w.Week).ToListAsync(ct);
        await JsonAsync(zip, "skills.json", skillWeeks.Select(w => new { w.Week, w.Score, w.Level, skills = JsonNode.Parse(w.Skills) }), ct);
        // What change reports say of them, those from before they had an account here too: who ran each is not theirs to know.
        var address = user.Email?.Trim().ToLowerInvariant();
        var changes = await db.ChangeReportPeople.AsNoTracking().Where(x => x.UserId == user.Id || (x.UserId == null && address != null && x.Email == address))
            .Join(db.ChangeReports, x => x.ReportId, r => r.Id, (x, r) => new { r.CreatedAt, r.Since, r.Until, x.Repo, x.Name, x.Email, x.Content }).OrderBy(x => x.CreatedAt).ToListAsync(ct);
        await JsonAsync(zip, "change-reports.json", changes.Select(x => new { x.CreatedAt, x.Since, x.Until, x.Repo, x.Name, x.Email, says = JsonNode.Parse(x.Content) }), ct);
        var metrics = await db.PersonMetrics.AsNoTracking().Where(m => m.UserId == user.Id).OrderBy(m => m.Window).ThenBy(m => m.Metric).ToListAsync(ct);
        await JsonAsync(zip, "code-metrics.json", metrics.Select(m => new { m.Metric, windowDays = m.Window, m.Value, m.At, basis = JsonNode.Parse(m.Basis) }), ct);
        var pulse = await db.PulseAnswers.AsNoTracking().Where(a => a.UserId == user.Id).OrderBy(a => a.Week).ToListAsync(ct);
        await JsonAsync(zip, "pulse.json", pulse.Select(a => new { a.Week, a.Satisfaction, a.Helped, a.At }), ct);

        var names = new Dictionary<Guid, string>();
        foreach (var file in await db.ChatAttachments.AsNoTracking().Where(a => a.UserId == user.Id).OrderBy(a => a.CreatedAt).Select(a => new { a.Id, a.FileName }).ToListAsync(ct))
        {
            names[file.Id] = $"files/{file.Id.ToString("N")[..8]}-{Safe(file.FileName)}";
        }
        foreach (var id in await Chats(user, hidden).OrderBy(c => c.CreatedAt).Select(c => c.Id).ToListAsync(ct))
        {
            var c = await Chats(user, hidden).SingleAsync(x => x.Id == id, ct);
            var messages = await db.ChatMessages.AsNoTracking().Where(m => m.ConversationId == id).OrderBy(m => m.Sequence).ToListAsync(ct);
            if (hidden)
            {
                // An admin's export: what memory said in their chats is theirs alone. Their own export has it.
                PrivateParts.Hide(messages);
            }
            var stem = $"chats/{c.CreatedAt:yyyy-MM-dd}-{Safe(c.Title, 60)}-{c.Id.ToString("N")[..8]}";
            await JsonAsync(zip, stem + ".json", new
            {
                c.Id, c.Title, c.CreatedAt, c.UpdatedAt, c.DeletedAt, c.ArchivedAt, c.Model, c.Thinking, c.SystemPrompt, c.AssistantId, c.ForkedFromId, c.CurrentLeafId,
                messages = messages.Select(m => new
                {
                    m.Id, m.ParentId, m.Role, m.Content, m.Quote, m.Reasoning, m.ToolName, m.ToolCallId,
                    toolCalls = m.ToolCallsJson is null ? null : JsonNode.Parse(m.ToolCallsJson),
                    files = ChatService.ParseIds(m.AttachmentsJson).Select(f => names.GetValueOrDefault(f, f.ToString())),
                    status = m.Status.ToString().ToLowerInvariant(), m.Error, m.Model, m.PromptTokens, m.CompletionTokens, m.CreatedAt,
                }),
            }, ct);
            await TextAsync(zip, stem + ".md", Markdown(c, messages, names), ct);
        }

        // One file at a time: a video can be large.
        foreach (var (id, name) in names)
        {
            var a = await db.ChatAttachments.AsNoTracking().SingleAsync(x => x.Id == id, ct);
            if (a.Data is { } data)
            {
                await BytesAsync(zip, name, data, ct);
            }
            if (a.Text.Length > 0)
            {
                await TextAsync(zip, a.Data is null && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? name : name + ".txt", a.Text, ct);
            }
        }
    }

    private static string Readme(AppUser user, bool hidden) =>
        $"""
        The data of {user.DisplayName} ({user.UserName}, {user.Email}), exported {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC.

        person.json     the profile, preferences and groups
        assistants.json the assistants they made: instructions, settings and the files they hold
        workflows.json  Automations' workflows, their trigger and steps (a webhook's address is a secret: only that it is set)
        chats/          every chat: .json has every branch and message, .md the branch on screen
        files/          every file: the file itself, and the text the model read (.txt)
        api-prompts.json what they asked with their API keys and the answers (the request log, while it keeps them)
        api-prompts/    each of those requests whole, when kept so: what it sent and the answer, with its pictures
        company-memory.json what they shared with the company's memory, and what became of it
        skills.json     their skills as worked out each week
        change-reports.json  what change reports of code reviews say of them
        code-metrics.json  their code metrics, each with what it rests on
        pulse.json      their answers to the weekly pulse
        {(hidden ? "\nChats with a deletedAt were deleted by the person while on legal hold, and kept.\nWhat their memory said in a chat is left out (marked), and the memories they shared and took back: their own export has them.\n" : "")}
        """;

    /// <summary>The branch on screen, for reading: questions, answers, and the tools that were used.</summary>
    private static string Markdown(Conversation c, List<ChatMessage> messages, Dictionary<Guid, string> names)
    {
        var md = new StringBuilder().Append("# ").AppendLine(c.Title).AppendLine();
        md.Append('_').Append(c.CreatedAt.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)).Append(" UTC");
        if (c.DeletedAt is { } deleted)
        {
            md.Append(" · deleted ").Append(deleted.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Append(" under legal hold");
        }
        md.AppendLine("_").AppendLine();
        foreach (var m in ChatService.PathTo(messages.ToDictionary(m => m.Id), c.CurrentLeafId))
        {
            switch (m.Role)
            {
                case "user":
                    md.AppendLine("## You").AppendLine();
                    if (m.Quote is { Length: > 0 } quote)
                    {
                        // The part of an earlier answer it replied to, as a Markdown quote.
                        md.AppendLine(string.Join('\n', quote.Split('\n').Select(l => l.Length == 0 ? ">" : "> " + l))).AppendLine();
                    }
                    md.AppendLine(m.Content);
                    foreach (var f in ChatService.ParseIds(m.AttachmentsJson))
                    {
                        md.Append("- attached: ").AppendLine(names.GetValueOrDefault(f, f.ToString()));
                    }
                    md.AppendLine();
                    break;
                case "assistant" when m.Content.Length > 0 || m.Error is not null:
                    md.Append("## Assistant").AppendLine(m.Model is null ? "" : $" ({m.Model})").AppendLine().AppendLine(m.Content.Length > 0 ? m.Content : $"_{m.Error}_").AppendLine();
                    break;
                case "tool":
                    md.Append("_used ").Append(m.ToolName).AppendLine("_").AppendLine();
                    break;
            }
        }
        return md.ToString();
    }

    /// <summary>A name safe in a zip on any system.</summary>
    private static string Safe(string name, int max = 120)
    {
        var chars = name.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' or ' ' ? ch : '_').ToArray();
        var safe = new string(chars).Trim().Replace(' ', '-');
        safe = safe.Length > max ? safe[..max] : safe;
        return safe.Length == 0 || safe.All(ch => ch == '.') ? "file" : safe;
    }

    private static Task JsonAsync(ZipArchive zip, string name, object value, CancellationToken ct) =>
        BytesAsync(zip, name, JsonSerializer.SerializeToUtf8Bytes(value, Json), ct);

    private static Task TextAsync(ZipArchive zip, string name, string text, CancellationToken ct) =>
        BytesAsync(zip, name, Encoding.UTF8.GetBytes(text), ct);

    private static async Task BytesAsync(ZipArchive zip, string name, byte[] bytes, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
        await using var stream = await entry.OpenAsync(ct);
        await stream.WriteAsync(bytes, ct);
    }
}
