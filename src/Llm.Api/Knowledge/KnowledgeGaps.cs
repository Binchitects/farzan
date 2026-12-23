// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat.Tools;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Llm.Api.Knowledge;

/// <summary>
/// What company knowledge does not know: the questions nobody could answer, the answers people rated down and the sources they leaned on,
/// the documents never found, and the questions sent to an owner. Questions are kept without who asked, for Knowledge:QuestionDays.
/// </summary>
public static class KnowledgeGaps
{
    /// <summary>
    /// Notes a search: its question (cut, no person) and each document with a passage that held a word of it, once a day. A question counts as answered by the passages that hold
    /// at least one of its words that mean something: a search by meaning always returns its nearest passages, so what it returns is no proof.
    /// </summary>
    public static async Task RecordAsync(AppDbContext db, string query, IReadOnlyList<Passage> found, int days, DateTimeOffset now, CancellationToken ct)
    {
        if (days <= 0)
        {
            return;
        }
        var words = KnowledgeStore.Words(query);
        var holding = words.Length == 0 ? [.. found] : found.Where(p => words.Any(w => p.Text.Contains(w, StringComparison.OrdinalIgnoreCase) || p.Title.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var documents = holding.Select(p => p.DocumentId).ToList();
        var supported = holding.Count;
        db.KnowledgeQuestions.Add(new KnowledgeQuestion { Query = query.Length > 500 ? query[..500] : query, Results = supported, At = now });
        await db.SaveChangesAsync(ct);
        if (supported > 0)
        {
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO knowledge_hits (\"DocumentId\", \"Day\", \"Count\") SELECT unnest(@ids), @day, 1 ON CONFLICT (\"DocumentId\", \"Day\") DO UPDATE SET \"Count\" = knowledge_hits.\"Count\" + 1",
                [new NpgsqlParameter("ids", documents.Distinct().ToArray()), new NpgsqlParameter("day", DateOnly.FromDateTime(now.UtcDateTime))], ct);
        }
    }

    /// <summary>Questions and counts older than their keeping time go.</summary>
    public static async Task ForgetAsync(AppDbContext db, int days, DateTimeOffset now, CancellationToken ct)
    {
        var before = now - TimeSpan.FromDays(Math.Max(days, 0));
        await db.KnowledgeQuestions.Where(q => q.At < before).ExecuteDeleteAsync(ct);
        var day = DateOnly.FromDateTime(before.UtcDateTime);
        await db.KnowledgeHits.Where(h => h.Day < day).ExecuteDeleteAsync(ct);
    }

    public static string Normal(string q) => string.Join(' ', q.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('?', '.', '!', ' ');

    public static async Task<JsonObject> ReportAsync(AppDbContext db, DateTimeOffset now, int days, CancellationToken ct)
    {
        var since = now - TimeSpan.FromDays(days);
        var asked = await db.KnowledgeQuestions.AsNoTracking().Where(q => q.At >= since).Select(q => new { q.Query, q.Results, q.At }).ToListAsync(ct);
        var unanswered = asked.Where(q => q.Results == 0).GroupBy(q => Normal(q.Query)).Select(g => new { Question = g.OrderByDescending(x => x.At).First().Query, Count = g.Count(), Last = g.Max(x => x.At) })
            .OrderByDescending(g => g.Count).ThenByDescending(g => g.Last).Take(100).ToList();
        var trackedSince = await db.KnowledgeQuestions.AsNoTracking().OrderBy(q => q.At).Select(q => (DateTimeOffset?)q.At).FirstOrDefaultAsync(ct);
        var day = DateOnly.FromDateTime(since.UtcDateTime);
        var never = await db.KnowledgeDocuments.AsNoTracking().Where(d => d.SourceId != null && !db.KnowledgeHits.Any(h => h.DocumentId == d.Id && h.Day >= day))
            .OrderBy(d => d.Title).Take(200)
            .Select(d => new { d.Id, d.Title, Source = db.KnowledgeSources.Where(s => s.Id == d.SourceId).Select(s => s.Name).FirstOrDefault(),
                Owner = db.KnowledgeTrust.Where(t => t.DocumentId == d.Id).Select(t => t.Owner).FirstOrDefault() }).ToListAsync(ct);
        // The answers rated down that used company documents, by the documents their searches found.
        var down = await db.AnswerFeedback.AsNoTracking().Where(f => !f.Up && f.UpdatedAt >= since).OrderByDescending(f => f.UpdatedAt).Take(300).Select(f => new { f.MessageId, f.ConversationId, f.Reason }).ToListAsync(ct);
        var perDocument = new Dictionary<string, (int Count, List<string?> Reasons)>(StringComparer.Ordinal);
        var ratedAnswers = 0;
        foreach (var conversation in down.GroupBy(f => f.ConversationId))
        {
            var all = await db.ChatMessages.AsNoTracking().Where(m => m.ConversationId == conversation.Key).Select(m => new { m.Id, m.ParentId, m.Role, m.ToolName, m.Content }).ToListAsync(ct);
            var byId = all.ToDictionary(m => m.Id);
            foreach (var f in conversation)
            {
                var tools = new List<string>();
                for (var at = byId.TryGetValue(f.MessageId, out var answer) ? answer.ParentId : null; at is { } p && byId.TryGetValue(p, out var m) && m.Role != "user"; at = m.ParentId)
                {
                    if (m.Role == "tool" && m.ToolName == KnowledgeTool.Function)
                    {
                        tools.Add(m.Content);
                    }
                }
                var sources = ClaimCheck.SourcesOf(tools);
                if (sources.Count == 0)
                {
                    continue;
                }
                ratedAnswers++;
                foreach (var title in sources.Select(s => s.Title).Distinct(StringComparer.Ordinal))
                {
                    var (count, reasons) = perDocument.GetValueOrDefault(title, (0, []));
                    reasons.Add(f.Reason);
                    perDocument[title] = (count + 1, reasons);
                }
            }
        }
        var asks = await db.KnowledgeAsks.AsNoTracking().Where(a => a.At >= since).OrderByDescending(a => a.At).Take(100)
            .Select(a => new { a.Id, a.Query, a.Owner, a.State, a.At, Document = db.KnowledgeDocuments.Where(d => d.Id == a.DocumentId).Select(d => d.Title).FirstOrDefault() }).ToListAsync(ct);
        return new JsonObject
        {
            ["days"] = days,
            ["questions"] = asked.Count,
            ["trackedSince"] = trackedSince?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["unanswered"] = new JsonArray([.. unanswered.Select(u => (JsonNode)new JsonObject { ["question"] = u.Question, ["times"] = u.Count, ["last"] = u.Last.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) })]),
            ["ratedDownAnswers"] = ratedAnswers,
            ["ratedDownBySource"] = new JsonArray([.. perDocument.OrderByDescending(p => p.Value.Count).Take(50).Select(p => (JsonNode)new JsonObject
            {
                ["title"] = p.Key, ["answers"] = p.Value.Count,
                ["reasons"] = new JsonArray([.. p.Value.Reasons.Where(r => r is not null).GroupBy(r => r!).OrderByDescending(g => g.Count()).Select(g => (JsonNode)$"{g.Key} {g.Count()}")]),
            })]),
            ["neverFound"] = new JsonArray([.. never.Select(d => (JsonNode)new JsonObject { ["id"] = d.Id, ["title"] = d.Title, ["source"] = d.Source, ["owner"] = d.Owner })]),
            ["asks"] = new JsonArray([.. asks.Select(a => (JsonNode)new JsonObject
            {
                ["id"] = a.Id, ["question"] = a.Query, ["owner"] = a.Owner, ["document"] = a.Document, ["state"] = a.State, ["at"] = a.At.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            })]),
        };
    }
}

public sealed record AskOwnerBody(string? Question, Guid? Document);

public static class KnowledgeGapEndpoints
{
    public static void MapKnowledgeGaps(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin/knowledge/gaps").RequirePermission(Llm.Core.Access.Permissions.KnowledgeRead);
        admin.MapGet("", async (AppDbContext db, TimeProvider clock, int? days, CancellationToken ct) =>
            Results.Content((await KnowledgeGaps.ReportAsync(db, clock.GetUtcNow(), Math.Clamp(days ?? 30, 1, 365), ct)).ToJsonString(), "application/json"));
        admin.MapPost("/triage", TriageAsync).RequirePermission(Llm.Core.Access.Permissions.ToolsManage);
        admin.MapPost("/asks/{id:guid}/answered", async (Guid id, AppDbContext db, Audit audit, CancellationToken ct) =>
        {
            var n = await db.KnowledgeAsks.Where(a => a.Id == id).ExecuteUpdateAsync(u => u.SetProperty(a => a.State, "answered"), ct);
            if (n == 0)
            {
                return Results.NotFound();
            }
            await audit.WriteAsync("knowledge.ask_answered", id.ToString());
            return Results.NoContent();
        }).RequirePermission(Llm.Core.Access.Permissions.KnowledgeEdit);
        app.MapPost("/api/knowledge/ask-owner", AskOwnerAsync).PersonOnly().RequirePermission(Llm.Core.Access.Permissions.Wiki);
    }

    /// <summary>A question for the owner of a document (the one an answer leaned on that was wrong or missing); with no owner it waits for the admins.</summary>
    private static async Task<IResult> AskOwnerAsync(AskOwnerBody body, ClaimsPrincipal principal, UserManager<AppUser> users, AppDbContext db, Audit audit, CancellationToken ct)
    {
        var question = body.Question?.Trim() ?? "";
        if (question.Length == 0 || question.Length > 2000)
        {
            return Results.BadRequest(new { error = "Say what you want the owner to answer (up to 2,000 characters)." });
        }
        var me = (await users.GetUserAsync(principal))!;
        string? owner = null;
        if (body.Document is { } doc)
        {
            if (!await db.KnowledgeDocuments.AnyAsync(d => d.Id == doc, ct))
            {
                return Results.NotFound();
            }
            owner = await db.KnowledgeTrust.Where(t => t.DocumentId == doc).Select(t => t.Owner).FirstOrDefaultAsync(ct);
        }
        var ask = new KnowledgeAsk { DocumentId = body.Document, FromUserId = me.Id, Query = question, Owner = owner };
        db.KnowledgeAsks.Add(ask);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("knowledge.ask_owner", owner ?? "admins", detail: body.Document?.ToString());
        return Results.Ok(new { id = ask.Id, owner });
    }

    private static readonly JsonObject Workflow = new()
    {
        ["questions"] = new JsonObject
        {
            ["gap"] = new JsonObject
            {
                ["type"] = "choice",
                ["instructions"] = "Why can the company's documents not answer this question?",
                ["criteria"] = new JsonObject
                {
                    ["missing_document"] = "nobody has written this down yet",
                    ["outdated_document"] = "it was written once and may have changed",
                    ["unclear_question"] = "the question is too vague or too short to search for",
                    ["out_of_scope"] = "it is not about the company's work at all",
                },
            },
        },
    };

    /// <summary>The unanswered questions sorted by Laya, the decision model: which are missing documents, which need an update, which are not questions for the documents.</summary>
    private static async Task<IResult> TriageAsync(AppDbContext db, TimeProvider clock, LayaClient laya, Llm.Api.Operations.Modules modules, CancellationToken ct)
    {
        if (!await modules.HasAsync(LayaTool.Module, ct))
        {
            return Results.Json(new { error = "The Laya decision model does not run here (COMPOSE_PROFILES=laya turns it on)." }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        var report = await KnowledgeGaps.ReportAsync(db, clock.GetUtcNow(), 90, ct);
        var items = (report["unanswered"] as JsonArray ?? []).OfType<JsonObject>().Take(200).Select((u, i) => new JsonObject { ["id"] = i.ToString(CultureInfo.InvariantCulture), ["state"] = u["question"]!.ToString() }).ToList();
        if (items.Count == 0)
        {
            return Results.Ok(new { items = Array.Empty<object>() });
        }
        try
        {
            await laya.ForwardAsync(HttpMethod.Put, "/v1/triage/workflows/knowledge-gaps", System.Text.Encoding.UTF8.GetBytes(Workflow.ToJsonString()), ct);
            var (status, answer) = await laya.ForwardAsync(HttpMethod.Post, "/v1/triage",
                System.Text.Encoding.UTF8.GetBytes(new JsonObject { ["workflow"] = "knowledge-gaps", ["items"] = new JsonArray([.. items]), ["learn"] = true }.ToJsonString()), ct);
            return Results.Text(System.Text.Encoding.UTF8.GetString(answer), "application/json", System.Text.Encoding.UTF8, status);
        }
        catch (LayaException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }
}
