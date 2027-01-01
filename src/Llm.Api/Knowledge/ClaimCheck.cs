// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Endpoints;
using Llm.Api.Code;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Knowledge;

/// <summary>One source an answer was given from: a passage of a company document as the search returned it, with the document's version.</summary>
public sealed record AnswerSource(int Number, Guid? DocumentId, string Title, string? Link, string? Source, string? Section, string? Version, DateTimeOffset? SyncedAt,
    string? Status, string? Owner, string Text);

/// <summary>One claim of an answer and whether a source says it: a claim is supported only when the quote the checker gave for it is found, word for word, in that source.</summary>
public sealed record ClaimResult(string Claim, bool Supported, int? Source, string? Quote);

/// <summary>
/// A claim-to-passage check of an answer from company knowledge. The model splits the answer into its claims and, for each, names the source
/// and quotes the line that says it; the quote is then looked for in the source's text, so a claim counts as supported only on words that are
/// really there (the way a security review's findings are grounded in a line of the file). No quote, or a quote that is not in the source,
/// is an unsupported claim. The checker is the answer's own model, as the person.
/// </summary>
public static class ClaimCheck
{
    public const string Tag = "knowledge";

    private const string Prompt = """
        You check an answer against the sources it was given from. List each factual claim the answer makes (skip greetings, questions,
        offers to help and opinions). For each claim say which source number says it, and copy the line from that source that says it,
        word for word, at most 300 characters. If no source says it, give source null and quote null: do not stretch a source to fit.
        Answer only with JSON: {"claims":[{"claim":"...","source":2,"quote":"..."}]}
        """;

    /// <summary>The sources a search_knowledge call returned, numbered, from the tool message's text (its first line is a heading).</summary>
    public static List<AnswerSource> SourcesOf(IEnumerable<string> toolMessages)
    {
        var sources = new List<AnswerSource>();
        foreach (var text in toolMessages)
        {
            var at = text.IndexOf('{', StringComparison.Ordinal);
            if (at < 0 || ReviewEngine.Json(text[at..]) is not { } json || json["results"] is not JsonArray results)
            {
                continue;
            }
            foreach (var r in results.OfType<JsonObject>())
            {
                sources.Add(new AnswerSource(sources.Count + 1, Guid.TryParse(r["document_id"]?.ToString(), out var id) ? id : null, r["title"]?.ToString() ?? "",
                    r["link"]?.ToString(), r["source"]?.ToString(), r["section"]?.ToString(), r["version"]?.ToString(),
                    DateTimeOffset.TryParse(r["synced_at"]?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var at2) ? at2 : null,
                    r["status"]?.ToString(), r["owner"]?.ToString(), r["passage"]?.ToString() ?? ""));
            }
        }
        return sources;
    }

    /// <summary>Whether the quote is in the text, word for word (case, spacing, punctuation and markup aside).</summary>
    public static bool Holds(string text, string? quote) =>
        quote is { Length: >= 8 } && Squash(text).Contains(Squash(quote), StringComparison.Ordinal);

    /// <summary>The words alone, lower case: markup, brackets and punctuation a checker drops or adds when it copies a line do not count.</summary>
    private static string Squash(string s) => string.Join(' ', new string([.. s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ')]).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The claims the model found, each verified against its source; none when the model did not answer as asked.</summary>
    public static List<ClaimResult> Verify(JsonObject? answer, IReadOnlyList<AnswerSource> sources)
    {
        var results = new List<ClaimResult>();
        foreach (var c in (answer?["claims"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var claim = c["claim"]?.ToString() ?? "";
            if (claim.Length == 0)
            {
                continue;
            }
            var number = int.TryParse(c["source"]?.ToString(), out var n) ? n : (int?)null;
            var quote = c["quote"]?.ToString();
            var source = number is { } k && k >= 1 && k <= sources.Count ? sources[k - 1] : null;
            results.Add(new ClaimResult(claim, source is not null && Holds(source.Text, quote), source is null ? null : number, quote));
        }
        return results;
    }

    public static async Task<List<ClaimResult>> CheckAsync(IServiceProvider services, string model, string email, string answer, IReadOnlyList<AnswerSource> sources, ModelSource source, CancellationToken ct)
    {
        var ask = new StringBuilder("SOURCES\n");
        foreach (var s in sources)
        {
            ask.Append("\n[").Append(s.Number).Append("] ").Append(s.Title).Append('\n').Append(s.Text.Length > 3_000 ? s.Text[..3_000] : s.Text).Append('\n');
        }
        ask.Append("\nANSWER\n").Append(answer);
        var request = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = Prompt }, new JsonObject { ["role"] = "user", ["content"] = ask.ToString() }),
            ["stream"] = true, ["max_tokens"] = 3_000, ["temperature"] = 0.0, ["user"] = email,
            ["metadata"] = new JsonObject { ["tags"] = new JsonArray(Tag) },
            ["chat_template_kwargs"] = ThinkingPresets.TemplateKwargs("off"),
        };
        var text = new StringBuilder();
        await foreach (var e in services.GetRequiredService<GatewayChat>().StreamAsync(request, email, source, ct))
        {
            if (e is ContentDelta c)
            {
                text.Append(c.Text);
            }
        }
        return Verify(ReviewEngine.Json(text.ToString()), sources);
    }
}

/// <summary>An answer's sources (with their documents' versions) and a claim-to-passage check of what it says: /api/chat/conversations/{id}/messages/{message}/sources.</summary>
public static class AnswerSourcesEndpoints
{
    public static void MapAnswerSources(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/chat/conversations/{id:guid}/messages/{message:guid}").PersonOnly().RequirePermission(Llm.Core.Access.Permissions.Chat);
        g.MapGet("/sources", SourcesAsync);
        g.MapPost("/check", CheckAsync);
    }

    /// <summary>The answer and the company-knowledge results that came before it on its branch, back to the question.</summary>
    private static async Task<(ChatMessage Answer, List<AnswerSource> Sources)?> LoadAsync(Guid id, Guid message, AppUser me, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Conversations.AsNoTracking().AnyAsync(c => c.Id == id && c.UserId == me.Id, ct))
        {
            return null;
        }
        var all = await db.ChatMessages.AsNoTracking().Where(m => m.ConversationId == id).Select(m => new { m.Id, m.ParentId, m.Role, m.ToolName, m.Content, m.Model, m.Sequence }).ToListAsync(ct);
        var byId = all.ToDictionary(m => m.Id);
        if (!byId.TryGetValue(message, out var answer) || answer.Role != "assistant")
        {
            return null;
        }
        var tools = new List<string>();
        for (var at = answer.ParentId; at is { } p && byId.TryGetValue(p, out var m) && m.Role != "user"; at = m.ParentId)
        {
            if (m.Role == "tool" && m.ToolName == KnowledgeTool.Function)
            {
                tools.Insert(0, m.Content);
            }
        }
        return (new ChatMessage { Id = answer.Id, Role = answer.Role, Content = answer.Content, Model = answer.Model, ConversationId = id }, ClaimCheck.SourcesOf(tools));
    }

    private static async Task<IResult> SourcesAsync(Guid id, Guid message, System.Security.Claims.ClaimsPrincipal principal, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(principal))!;
        return await LoadAsync(id, message, me, db, ct) is { } loaded
            ? Results.Ok(new { sources = loaded.Sources.Select(s => new { s.Number, s.DocumentId, s.Title, s.Link, s.Source, s.Section, s.Version, s.SyncedAt, s.Status, s.Owner }) })
            : Results.NotFound();
    }

    private static async Task<IResult> CheckAsync(Guid id, Guid message, System.Security.Claims.ClaimsPrincipal principal, UserManager<AppUser> users, AppDbContext db,
        IServiceProvider services, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(principal))!;
        if (await LoadAsync(id, message, me, db, ct) is not { } loaded)
        {
            return Results.NotFound();
        }
        if (loaded.Sources.Count == 0)
        {
            return Results.Ok(new { sources = Array.Empty<object>(), claims = Array.Empty<object>(), unsupported = 0, note = "This answer used no company documents." });
        }
        if (loaded.Answer.Model is not { Length: > 0 } model)
        {
            return Results.BadRequest(new { error = "The answer's model is not known." });
        }
        var claims = await ClaimCheck.CheckAsync(services, model, me.Email ?? me.UserName ?? "", loaded.Answer.Content, loaded.Sources, new ModelSource(SourceKind.Judge, id, "Claim check"), ct);
        var unsupported = claims.Count(c => !c.Supported);
        return Results.Ok(new
        {
            sources = loaded.Sources.Select(s => new { s.Number, s.DocumentId, s.Title, s.Link, s.Version, s.SyncedAt, s.Status, s.Owner }),
            claims, unsupported, rate = claims.Count == 0 ? 0 : Math.Round(unsupported / (double)claims.Count, 3),
        });
    }
}
