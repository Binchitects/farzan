// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Quality;

/// <summary>
/// Admin → Request log, with requests.review: everyone's questions and their answers, newest first, in any state: waiting,
/// running, done, failed (and why), stopped, refused. The chat's (Code Arena's sessions kept in Arena and rooms among them)
/// are read from the chats themselves, as long as they are kept, a question's state from its answer (running while its chat
/// answers it); the API requests from the request log (Gateway:LogRequests, Retention:RequestLogDays), which keeps each from its
/// arrival. Every search is audited: who looked, for what.
/// </summary>
public static class RequestLogEndpoints
{
    /// <summary>The most a search gives at once; the next page goes on from the last one's time.</summary>
    public const int Page = 50;

    /// <summary>The most of a question or an answer a row carries.</summary>
    public const int Shown = 4000;

    public static void MapRequestLog(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/admin/requests").RequirePermissions(Llm.Core.Access.Permissions.RequestsReview, Llm.Core.Access.Permissions.RequestsReview);
        g.MapGet("", SearchAsync);
        g.MapGet("/files/{source}/{id:guid}", FileAsync);
        g.MapRequestLogDetail();
        g.MapRequestLogReports();
        g.MapRequestLogAnalysis();
        g.MapModelUseReview();
    }

    /// <summary>A file of a question (a picture, a document) or one its answer made (a picture, a file Python wrote), read at /files/SOURCE/ID.</summary>
    internal sealed record FileRef(Guid Id, string Name, string Kind, string ContentType, long Size);

    internal sealed record Row(string Source, DateTimeOffset At, Guid Person, string? Model, string Question, string? Answer, Guid? Chat, string? Title, bool Deleted, int? Tokens,
        string State, string? Error, int? DurationMs, Guid? Id = null, Guid? Answered = null, IReadOnlyList<string>? Tags = null, string? Brief = null, Guid? Run = null)
    {
        public IReadOnlyList<FileRef> Asked { get; set; } = [];
        public IReadOnlyList<FileRef> Made { get; set; } = [];
    }

    /// <summary>The states a search may ask for; "all" (or none) is every one.</summary>
    public static readonly string[] States = [RequestLogEntry.Waiting, RequestLogEntry.Running, RequestLogEntry.Done, RequestLogEntry.Failed, RequestLogEntry.Stopped, RequestLogEntry.Refused];

    /// <summary>With a state asked for, how many of the newest questions a page looks through for it.</summary>
    private const int Scanned = 1000;

    /// <summary>A chat question's state, from its answer's rounds: the last one's, a stop or a failure anywhere winning.</summary>
    private static (string State, string? Error) ChatState(IReadOnlyList<(MessageStatus Status, string? Error)> rounds, bool answering)
    {
        if (answering)
        {
            return (RequestLogEntry.Running, null);
        }
        if (rounds.Count == 0)
        {
            return (RequestLogEntry.Failed, "No answer was kept.");
        }
        if (rounds.FirstOrDefault(r => r.Status == MessageStatus.Failed) is { Status: MessageStatus.Failed } failed)
        {
            return (RequestLogEntry.Failed, failed.Error);
        }
        return rounds.Any(r => r.Status == MessageStatus.Stopped) ? (RequestLogEntry.Stopped, null) : (RequestLogEntry.Done, null);
    }

    /// <summary>The safeguards' records of a verdict as lines of the log, newest first: the rule and what it found as the line's error.</summary>
    private static async Task<List<Row>> VerdictRowsAsync(string verdict, Guid? who, string? model, Guid? run, string? text, DateTimeOffset start, DateTimeOffset end, int take,
        AppDbContext db, CancellationToken ct)
    {
        var events = db.SafeguardEvents.AsNoTracking().Where(e => e.At >= start && e.At < end && !e.Monitor);
        events = verdict == "injection" ? events.Where(e => e.Detector == "injection") : events.Where(e => e.Outcome == verdict);
        if (who is { } w)
        {
            events = events.Where(e => e.UserId == w);
        }
        if (model is not null)
        {
            events = events.Where(e => e.Model == model);
        }
        if (run is { } r)
        {
            events = events.Where(e => e.ConversationId == r);
        }
        if (text is not null)
        {
            events = events.Where(e => e.Excerpt != null && EF.Functions.ILike(e.Excerpt, Like(text), "\\"));
        }
        var found = await events.OrderByDescending(e => e.At).Take(take).ToListAsync(ct);
        return [.. found.Select(e => new Row("safeguard", e.At, e.UserId ?? Guid.Empty, e.Model, e.Excerpt ?? $"({e.Detector} in the {e.Stage})", null, e.ConversationId, null, false, null,
            e.Outcome == "blocked" ? RequestLogEntry.Refused : RequestLogEntry.Done, $"{e.RuleName}: {e.Outcome}, {e.Detail}", null, e.Id))];
    }

    private static string Cut(string? s) => s is null ? "" : s.Length <= Shown ? s : s[..(Shown - 1)] + "…";

    /// <summary>What the person typed of a Code Arena message, without the files that went with it (after "&lt;attached&gt;").</summary>
    private static string Typed(string content) => content.IndexOf("\n\n<attached>", StringComparison.Ordinal) is var at and >= 0 ? content[..at] : content;

    private static string Like(string q) => "%" + q.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";

    /// <summary>What a search asks for: the words, the person, where, the state, the tag, the time, the model, the project, the tool, the run.</summary>
    public sealed record LogFilter(string? Q = null, string? Person = null, string? Source = null, string? State = null, string? Tag = null, DateTimeOffset? From = null,
        DateTimeOffset? To = null, DateTimeOffset? Before = null, string? Model = null, Guid? Project = null, string? Tool = null, Guid? Run = null, string? Verdict = null);

    /// <summary>
    /// What the safeguards did with a prompt, as a search asks for it: an outcome of a rule (blocked, masked, warned, asked for a
    /// reason, logged, sent to another model), or "injection" (any rule looking for injection acted). Such lines are the
    /// safeguards' own records: a blocked question never reached its chat.
    /// </summary>
    public static readonly string[] Verdicts = ["blocked", "masked", "warned", "justified", "logged", "rerouted", "injection"];

    /// <summary>The newest lines that match, at most <paramref name="take"/> (the chat's and the API's, each up to it), newest first.</summary>
    internal static async Task<(List<Row>? Rows, IResult? Problem)> FindAsync(LogFilter filter, int take, AppDbContext db, Chat.AnswerJobs jobs, TimeProvider clock, CancellationToken ct)
    {
        var (q, person, source, state, tag, from, to, before, model, project, tool, run) =
            (filter.Q, filter.Person, filter.Source, filter.State, filter.Tag, filter.From, filter.To, filter.Before, filter.Model, filter.Project, filter.Tool, filter.Run);
        model = model?.Trim() is { Length: > 0 } m0 ? m0 : null;
        tool = tool?.Trim() is { Length: > 0 } t0 ? t0 : null;
        source = source is "chat" or "api" ? source : "all";
        state = state is not null && States.Contains(state) ? state : null;
        var text = q?.Trim() is { Length: > 0 } t ? t : null;
        var tagged = Tags.Tagging.One(tag);
        Guid? who = null;
        if (person?.Trim() is { Length: > 0 } named)
        {
            var lower = named.ToLowerInvariant();
            who = await db.Users.AsNoTracking().Where(u => u.UserName == lower || u.Email == named).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
            if (who is null)
            {
                return (null, AuthEndpoints.Problem(404, "person", $"There is no one named {named}."));
            }
        }
        var end = before ?? to ?? clock.GetUtcNow().AddMinutes(1);
        var start = from ?? DateTimeOffset.MinValue;
        if (filter.Verdict is { Length: > 0 } verdict)
        {
            return Verdicts.Contains(verdict)
                ? (await VerdictRowsAsync(verdict, who, model, run, text, start, end, take, db, ct), null)
                : (null, AuthEndpoints.Problem(400, "verdict", $"A verdict is one of {string.Join(", ", Verdicts)}."));
        }
        var rows = new List<Row>();
        if (source != "api")
        {
            var questions = db.ChatMessages.AsNoTracking().Where(m => m.Role == "user" && m.CreatedAt < end && m.CreatedAt >= start)
                .Join(db.Conversations.AsNoTracking(), m => m.ConversationId, c => c.Id, (m, c) => new { m, c })
                .Where(x => who == null || (x.m.AuthorId ?? x.c.UserId) == who);
            if (run is { } r1)
            {
                questions = questions.Where(x => x.c.Id == r1);
            }
            if (project is { } p1)
            {
                questions = questions.Where(x => x.c.WorkProjectId == p1);
            }
            if (model is not null)
            {
                questions = questions.Where(x => db.ChatMessages.Any(a => a.ParentId == x.m.Id && a.Role == "assistant" && a.Model == model));
            }
            if (tool is not null)
            {
                questions = questions.Where(x => db.ChatMessages.Any(a => a.ParentId == x.m.Id && a.Role == "assistant"
                    && db.ChatMessages.Any(t => t.Role == "tool" && t.ToolName == tool && (t.AnswerId == a.Id || t.ParentId == a.Id))));
            }
            if (text is not null)
            {
                questions = questions.Where(x => EF.Functions.ILike(x.m.Content, Like(text), "\\"));
            }
            if (tagged is not null)
            {
                questions = questions.Where(x => x.c.Tags.Contains(tagged));
            }
            // A chat's question is answered while its chat answers (its newest question), "waiting" included: the line is the answer's.
            if (state is RequestLogEntry.Waiting or RequestLogEntry.Refused)
            {
                questions = questions.Where(_ => false);
            }
            var asked = await questions.OrderByDescending(x => x.m.CreatedAt).Take(state is null ? take : Math.Max(Scanned, take))
                .Select(x => new { x.m.Id, x.m.Content, x.m.CreatedAt, Person = x.m.AuthorId ?? x.c.UserId, Chat = x.c.Id, x.c.Title, Deleted = x.c.DeletedAt != null, x.m.AttachmentsJson, x.c.Tags, x.c.Brief })
                .ToListAsync(ct);
            var ids = asked.Select(a => (Guid?)a.Id).ToList();
            // Each question's answer: its first message (whose parent is the question) and the rest of it (AnswerId), its last words.
            var firsts = await db.ChatMessages.AsNoTracking().Where(a => a.Role == "assistant" && ids.Contains(a.ParentId))
                .Select(a => new { a.Id, a.ParentId, a.Model }).ToListAsync(ct);
            var firstIds = firsts.Select(f => (Guid?)f.Id).ToList();
            var rounds = (await db.ChatMessages.AsNoTracking().Where(a => a.Role == "assistant" && (firstIds.Contains(a.AnswerId) || firstIds.Contains(a.Id)))
                .Select(a => new { Answer = a.AnswerId ?? a.Id, a.Content, a.Sequence, Tokens = a.CompletionTokens, a.Status, a.Error, a.AnswerMs }).ToListAsync(ct))
                .GroupBy(a => a.Answer).ToDictionary(g => g.Key, g => g.OrderBy(a => a.Sequence).ToList());
            // The newest question of each chat that is answering now: the one being answered.
            var newest = asked.GroupBy(a => a.Chat).ToDictionary(g => g.Key, g => g.Max(a => a.CreatedAt));
            foreach (var a in asked)
            {
                var first = firsts.FirstOrDefault(f => f.ParentId == a.Id);
                var said = first is not null && rounds.TryGetValue(first.Id, out var r) ? r : [];
                var words = said.LastOrDefault(x => x.Content != "")?.Content;
                var tokens = said.Sum(x => x.Tokens ?? 0);
                var answering = jobs.IsAnswering(a.Chat) && newest[a.Chat] == a.CreatedAt;
                var (now, why) = ChatState([.. said.Select(x => (x.Status, x.Error))], answering);
                if (state is not null && now != state)
                {
                    continue;
                }
                rows.Add(new Row("chat", a.CreatedAt, a.Person, first?.Model, Cut(Typed(a.Content)), words is null ? null : Cut(words), a.Chat, a.Title, a.Deleted,
                    tokens > 0 ? tokens : null, now, why, said.LastOrDefault(x => x.AnswerMs is not null)?.AnswerMs, a.Id, first?.Id, a.Tags, a.Brief)
                {
                    Asked = [.. Chat.ChatService.ParseIds(a.AttachmentsJson).Select(id => new FileRef(id, "", "", "", 0))],
                });
                if (rows.Count == take)
                {
                    break;
                }
            }
        }
        if (source != "chat")
        {
            var api = db.RequestLog.AsNoTracking().Where(p => p.At < end && p.At >= start && (who == null || p.UserId == who) && (state == null || p.State == state)
                && (tagged == null || p.Tags.Contains(tagged)) && (model == null || p.Model == model) && (run == null || p.ChatId == run)
                && (project == null || db.Conversations.Any(c => c.Id == p.ChatId && c.WorkProjectId == project)));
            if (tool is not null)
            {
                // "Called a, b": the tools its answer called.
                api = api.Where(p => EF.Functions.ILike(p.Answer!, "Called %" + Like(tool).Trim('%') + "%", "\\"));
            }
            if (text is not null)
            {
                api = api.Where(p => EF.Functions.ILike(p.Prompt, Like(text), "\\") || EF.Functions.ILike(p.Answer!, Like(text), "\\"));
            }
            rows.AddRange((await api.OrderByDescending(p => p.At).Take(take).ToListAsync(ct)).Select(p => new Row("api", p.At, p.UserId, p.Model, Cut(p.Prompt), p.Answer is null ? null : Cut(p.Answer),
                null, null, false, (p.PromptTokens ?? 0) + (p.CompletionTokens ?? 0) is > 0 and var n ? n : null, p.State, p.Error, p.DurationMs, p.Id, null, p.Tags, p.Brief, p.ChatId)));
        }
        return ([.. rows.OrderByDescending(r => r.At).Take(take)], null);
    }

    /// <param name="model">Answered by this model.</param>
    /// <param name="project">In this project: a chat's, or an API step of one of its chats or sessions.</param>
    /// <param name="tool">Its answer called this tool.</param>
    /// <param name="run">A step of this chat or Code Arena session.</param>
    private static async Task<IResult> SearchAsync(string? q, string? person, string? source, string? state, string? tag, DateTimeOffset? from, DateTimeOffset? to, DateTimeOffset? before,
        string? model, Guid? project, string? tool, Guid? run, string? verdict, AppDbContext db, Audit audit, Chat.AnswerJobs jobs, TimeProvider clock, CancellationToken ct)
    {
        source = source is "chat" or "api" ? source : "all";
        state = state is not null && States.Contains(state) ? state : null;
        model = model?.Trim() is { Length: > 0 } m0 ? m0 : null;
        tool = tool?.Trim() is { Length: > 0 } t0 ? t0 : null;
        var text = q?.Trim() is { Length: > 0 } t ? t : null;
        var tagged = Tags.Tagging.One(tag);
        var (found, problem) = await FindAsync(new LogFilter(q, person, source, state, tag, from, to, before, model, project, tool, run, verdict), Page, db, jobs, clock, ct);
        if (problem is not null)
        {
            return problem;
        }
        var page = found!;
        await FilesAsync(db, page, ct);
        var people = page.Select(r => r.Person).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new { u.Id, u.UserName, u.DisplayName }, ct);
        await audit.WriteAsync("requests.viewed", person, detail: string.Join("; ", new[]
        {
            $"source {source}", state is null ? null : $"state {state}", model is null ? null : $"model {model}", project is null ? null : $"project {project}",
            tool is null ? null : $"tool {tool}", run is null ? null : $"run {run}", verdict is { Length: > 0 } ? $"verdict {verdict}" : null, tagged is null ? null : $"tag {tagged}", text is null ? null : $"text \"{text}\"", person is null ? null : $"person {person}",
            from is null ? null : $"from {from.Value.ToString("O", CultureInfo.InvariantCulture)}", to is null ? null : $"to {to.Value.ToString("O", CultureInfo.InvariantCulture)}",
            $"{page.Count} shown",
        }.OfType<string>()));
        return Results.Ok(new
        {
            items = page.Select(r => new
            {
                r.Source, r.Id, r.At, person = names.GetValueOrDefault(r.Person), r.Model, r.Question, r.Answer, r.Chat, r.Title, r.Deleted, r.Tokens, r.State, r.Error, r.DurationMs,
                tags = r.Tags ?? [], r.Brief, run = r.Run ?? (r.Source == "chat" ? r.Chat : null),
                files = r.Asked.Select(f => new { f.Id, f.Name, f.Kind, f.ContentType, f.Size, url = $"/api/admin/requests/files/{r.Source}/{f.Id}" }),
                made = r.Made.Select(f => new { f.Id, f.Name, f.Kind, f.ContentType, f.Size, url = $"/api/admin/requests/files/{r.Source}/{f.Id}" }),
            }),
            next = page.Count == Page ? page[^1].At : (DateTimeOffset?)null,
        });
    }
    /// <summary>
    /// Each row's files: a chat question's (what went with it) and what its answer's tools made (pictures, documents,
    /// Python's files), from the chat's own files; an API question's pictures, from its line.
    /// </summary>
    private static async Task FilesAsync(AppDbContext db, List<Row> page, CancellationToken ct)
    {
        var chat = page.Where(r => r.Source == "chat").ToList();
        if (chat.Count > 0)
        {
            var answers = chat.Select(r => r.Answered).OfType<Guid>().Select(id => (Guid?)id).ToList();
            var made = (await db.ChatMessages.AsNoTracking().Where(t => t.Role == "tool" && answers.Contains(t.AnswerId) && t.AttachmentsJson != null)
                .Select(t => new { t.AnswerId, t.AttachmentsJson, t.Sequence }).ToListAsync(ct))
                .GroupBy(t => t.AnswerId!.Value).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Sequence).SelectMany(t => Chat.ChatService.ParseIds(t.AttachmentsJson)).Distinct().ToList());
            var ids = chat.SelectMany(r => r.Asked.Select(f => f.Id)).Concat(made.Values.SelectMany(v => v)).Distinct().ToList();
            var known = await db.ChatAttachments.AsNoTracking().Where(a => ids.Contains(a.Id))
                .Select(a => new FileRef(a.Id, a.FileName, a.Kind, a.ContentType, a.Size)).ToDictionaryAsync(a => a.Id, ct);
            foreach (var r in chat)
            {
                r.Asked = [.. r.Asked.Select(f => known.GetValueOrDefault(f.Id)).OfType<FileRef>()];
                r.Made = r.Answered is { } answer && made.TryGetValue(answer, out var list) ? [.. list.Select(known.GetValueOrDefault).OfType<FileRef>()] : [];
            }
        }
        var lines = page.Where(r => r.Source == "api").Select(r => r.Id).OfType<Guid>().ToList();
        if (lines.Count > 0)
        {
            var pictures = (await db.RequestLogFiles.AsNoTracking().Where(f => lines.Contains(f.EntryId))
                .Select(f => new { f.EntryId, f.Id, f.Name, f.ContentType, f.Data.Length }).ToListAsync(ct))
                .Select(f => new { f.EntryId, File = new FileRef(f.Id, f.Name, f.ContentType.Split('/')[0], f.ContentType, f.Length) })
                .GroupBy(f => f.EntryId).ToDictionary(g => g.Key, g => g.Select(f => f.File).ToList());
            foreach (var r in page.Where(r => r.Source == "api" && r.Id is not null))
            {
                var list = pictures.GetValueOrDefault(r.Id!.Value, []);
                r.Asked = [.. list.Where(f => !f.Name.StartsWith(Gateway.MediaFiles.Made, StringComparison.Ordinal))];
                r.Made = [.. list.Where(f => f.Name.StartsWith(Gateway.MediaFiles.Made, StringComparison.Ordinal))];
            }
        }
    }

    /// <summary>
    /// A file of the request log, as requests.review reads it (audited): a chat's file that went with a question or that an
    /// answer made, or an API question's picture. Pictures are shown (an SVG made safe runs nothing); anything else is saved.
    /// </summary>
    private static async Task<IResult> FileAsync(string source, Guid id, AppDbContext db, Audit audit, HttpContext http, CancellationToken ct)
    {
        string name, type, kind;
        byte[] data;
        if (source == "api" && await db.RequestLogFiles.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, ct) is { } picture)
        {
            (name, type, kind, data) = (picture.Name, picture.ContentType, picture.ContentType.Split('/')[0], picture.Data);
        }
        else if (source == "chat" && await db.ChatAttachments.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) is { } file
            && await db.ChatMessages.AsNoTracking().AnyAsync(m => m.AttachmentsJson != null && m.AttachmentsJson.Contains(id.ToString()), ct))
        {
            (name, type, kind, data) = (file.FileName, file.ContentType, file.Kind, file.Data ?? System.Text.Encoding.UTF8.GetBytes(file.Text));
        }
        else
        {
            return Results.NotFound();
        }
        await audit.WriteAsync("requests.file.viewed", id.ToString(), detail: $"{source}: {name}");
        http.Response.Headers.CacheControl = "private, max-age=300";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        if (kind == "image" && type.StartsWith("image/", StringComparison.Ordinal))
        {
            if (type == "image/svg+xml")
            {
                http.Response.Headers.ContentSecurityPolicy = Vector.SvgSafe.Policy;
            }
            return Results.File(data, type);
        }
        // Sound and video play in the page; they run nothing.
        if (kind is "audio" or "video" && type.StartsWith(kind + "/", StringComparison.Ordinal))
        {
            return Results.File(data, type, enableRangeProcessing: true);
        }
        return Results.File(data, "application/octet-stream", name);
    }
}
