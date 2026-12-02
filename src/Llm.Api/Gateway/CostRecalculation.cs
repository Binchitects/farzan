// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Gateway;

/// <summary>Past costs worked out again over one window: requests at the gateway, and the parts of chat answers (rounds, sub-agents, pictures, video, speech).</summary>
public sealed record Recalculation(DateTimeOffset From, DateTimeOffset To, bool OnlyFree, SpendChange Requests, SpendChange Answers, bool Applied,
    IReadOnlyList<SpendLog.CostChange> By);

/// <summary>
/// Admin → Settings → Prices → Recalculate costs: past costs worked out again at today's prices, the whole history by default,
/// as a job (<see cref="CostRecalculationJob"/>) that goes a day at a time, keeping where it got to: a restart or a stop
/// goes on from there. A dry run counts what would change; a run changes the ledger's requests (what usage, credit,
/// chargeback and the dashboards count) and the chats' answers (what each shows). Its report has the totals before and
/// after, by month, model and person. Started, stopped and finished runs are audited, with the old and new totals.
/// It never runs by itself, not on upgrade either.
/// </summary>
public sealed class CostRecalculation(AppDbContext db, PriceBook prices, SpendLog log, Identity.Audit audit, TimeProvider clock)
{
    /// <summary>The tool functions whose calls cost what they made.</summary>
    private static readonly string[] Media = ["generate_image", "generate_video", "speak"];

    /// <summary>One window of a job: a day.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(1);

    /// <summary>One window, worked out again (and changed, with apply).</summary>
    public async Task<Recalculation> RunAsync(DateTimeOffset from, DateTimeOffset to, bool onlyFree, bool apply, CancellationToken ct = default)
    {
        var models = await prices.ModelsAsync(ct);
        var (requests, byRequest) = await log.RepriceAsync(from, to, onlyFree, models, prices.Defaults, apply, breakdown: true, ct);
        var (answers, byAnswer) = await AnswersAsync(from, to, onlyFree, apply, ct);
        return new Recalculation(from, to, onlyFree, requests, answers, apply, [.. byRequest, .. byAnswer]);
    }

    /// <summary>The first and the last thing that has a cost: where the whole history starts and ends.</summary>
    public async Task<(DateTimeOffset From, DateTimeOffset To)> HistoryAsync(CancellationToken ct)
    {
        var first = await db.GatewayRequests.AsNoTracking().MinAsync(r => (DateTimeOffset?)r.StartedAt, ct);
        var firstAnswer = await db.ChatMessages.AsNoTracking().Where(m => m.AnswerId != null).MinAsync(m => (DateTimeOffset?)m.CreatedAt, ct);
        var from = new[] { first, firstAnswer }.OfType<DateTimeOffset>().DefaultIfEmpty(clock.GetUtcNow()).Min();
        return (new DateTimeOffset(from.UtcDateTime.Date, TimeSpan.Zero), clock.GetUtcNow().AddMinutes(1));
    }

    /// <summary>A new job (a dry run unless <paramref name="apply"/>): refused while another runs.</summary>
    public async Task<CostRecalculationJob> StartAsync(Guid by, DateTimeOffset? from, DateTimeOffset? to, bool onlyFree, bool apply, CancellationToken ct)
    {
        if (await db.CostRecalculations.AnyAsync(j => j.State == CostRecalculationJob.Running || j.State == CostRecalculationJob.Queued, ct))
        {
            throw new InvalidOperationException("A recalculation is under way: stop it, or wait for it to end.");
        }
        var (first, last) = await HistoryAsync(ct);
        var job = new CostRecalculationJob
        {
            ById = by, From = from ?? first, To = to ?? last, OnlyFree = onlyFree, Apply = apply, State = CostRecalculationJob.Queued, CreatedAt = clock.GetUtcNow(),
        };
        job.Cursor = job.From;
        db.CostRecalculations.Add(job);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("usage.recalculate.started", Range(job), detail: $"{(apply ? "a run" : "a dry run")}, {(onlyFree ? "costs booked as free" : "every cost")}");
        return job;
    }

    /// <summary>The next day of a job: worked out, its totals and breakdown added, its cursor moved on (one transaction a part). True when the job is done.</summary>
    public async Task<bool> StepAsync(CostRecalculationJob job, CancellationToken ct)
    {
        var end = job.Cursor + Window < job.To ? job.Cursor + Window : job.To;
        var r = await RunAsync(job.Cursor, end, job.OnlyFree, job.Apply, ct);
        job.RequestRows += r.Requests.Rows;
        job.RequestsBefore += r.Requests.Before;
        job.RequestsAfter += r.Requests.After;
        job.AnswerRows += r.Answers.Rows;
        job.AnswersBefore += r.Answers.Before;
        job.AnswersAfter += r.Answers.After;
        job.Unpriced += r.Requests.Unpriced + r.Answers.Unpriced;
        job.Breakdown = Merge(job.Breakdown, r.By);
        job.Cursor = end;
        job.State = end >= job.To ? CostRecalculationJob.Done : CostRecalculationJob.Running;
        if (job.State == CostRecalculationJob.Done)
        {
            job.FinishedAt = clock.GetUtcNow();
        }
        // Saved whole: repricing the answers clears what the context tracks, the job with it.
        db.CostRecalculations.Update(job);
        await db.SaveChangesAsync(ct);
        if (job.State == CostRecalculationJob.Done)
        {
            await audit.WriteAsync(job.Apply ? "usage.recalculate" : "usage.recalculate.counted", Range(job), detail: Said(job));
        }
        return job.State == CostRecalculationJob.Done;
    }

    /// <summary>"1 Oct 2026 to 1 Dec 2026 UTC".</summary>
    public static string Range(CostRecalculationJob j) =>
        $"{j.From.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} to {j.To.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC";

    /// <summary>The job's totals in words, old and new, as the audit log keeps them.</summary>
    public static string Said(CostRecalculationJob j) =>
        $"{(j.Apply ? "changed" : "would change")} {(j.OnlyFree ? "costs booked as free" : "every cost")}: {j.RequestRows:N0} requests, {SpendLog.Money(j.RequestsBefore)} → {SpendLog.Money(j.RequestsAfter)}; " +
        $"{j.AnswerRows:N0} parts of chat answers, {SpendLog.Money(j.AnswersBefore)} → {SpendLog.Money(j.AnswersAfter)}; {j.Unpriced:N0} could not be priced again";

    /// <summary>A job's breakdown: what changed by month, by model and by person, each with how many and their cost before and after.</summary>
    public sealed record Breakdown(Dictionary<string, Totals> Months, Dictionary<string, Totals> Models, Dictionary<string, Totals> People);

    public sealed record Totals(int Rows, decimal Before, decimal After);

    public static Breakdown Read(string json)
    {
        try
        {
            var b = JsonSerializer.Deserialize<Breakdown>(json, JsonSerializerOptions.Web);
            return new Breakdown(b?.Months ?? [], b?.Models ?? [], b?.People ?? []);
        }
        catch (JsonException)
        {
            return new Breakdown([], [], []);
        }
    }

    private static string Merge(string json, IReadOnlyList<SpendLog.CostChange> changes)
    {
        var b = Read(json);
        static void Add(Dictionary<string, Totals> d, string key, SpendLog.CostChange c)
        {
            var t = d.GetValueOrDefault(key) ?? new Totals(0, 0, 0);
            d[key] = new Totals(t.Rows + c.Rows, t.Before + c.Before, t.After + c.After);
        }
        foreach (var c in changes)
        {
            Add(b.Months, c.Month, c);
            Add(b.Models, c.Model.Length > 0 ? c.Model : "(no model)", c);
            Add(b.People, c.Person.Length > 0 ? c.Person : "(nobody: the master key)", c);
        }
        return JsonSerializer.Serialize(b, JsonSerializerOptions.Web);
    }

    /// <summary>
    /// The chats' rounds and tool calls of the range, by when they ran, at today's prices: a round by its
    /// tokens; a picture, video or speech call by the files it made; a delegate call by its sub-agents'
    /// tokens and the files their own such calls made (its details name them).
    /// </summary>
    private async Task<(SpendChange, List<SpendLog.CostChange>)> AnswersAsync(DateTimeOffset from, DateTimeOffset to, bool onlyFree, bool apply, CancellationToken ct)
    {
        var parts = await db.ChatMessages.AsNoTracking()
            .Where(m => m.AnswerId != null && m.CreatedAt >= from && m.CreatedAt < to && (!onlyFree || m.Cost == null || m.Cost == 0)
                && (m.PromptTokens != null || (m.Role == "tool" && m.Status == MessageStatus.Complete && Media.Contains(m.ToolName!))))
            .Select(m => new { m.Id, m.ToolName, m.Model, m.PromptTokens, m.CachedTokens, m.CompletionTokens, m.Cost, m.AttachmentsJson, m.CreatedAt, m.ConversationId,
                Details = m.ToolName == "delegate" ? m.DetailsJson : null })
            .ToListAsync(ct);
        // What each made: a media call its own files; a delegate call its sub-agents' media calls' files.
        var made = parts.ToDictionary(p => p.Id, p => p.Details is not null ? AgentsMade(p.Details)
            : p.PromptTokens is null ? [(p.ToolName!, ChatService.ParseIds(p.AttachmentsJson).ToList())] : new List<(string Tool, List<Guid> Files)>());
        var fileIds = made.Values.SelectMany(calls => calls.SelectMany(c => c.Files)).ToHashSet();
        var files = await db.ChatAttachments.AsNoTracking().Where(a => fileIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Kind, a.Seconds, Chars = a.Text.Length }).ToDictionaryAsync(a => a.Id, ct);
        var changed = new Dictionary<Guid, decimal>();
        var changes = new List<(DateTimeOffset At, string Model, Guid Chat, decimal Before, decimal After)>();
        var before = 0m;
        var unpriced = 0;
        foreach (var p in parts)
        {
            // A round at its model's prices; a delegate call's sub-agents at theirs (one model for all of a call's).
            decimal? cost = p.PromptTokens is { } prompt ? await prices.CostAsync(p.Model ?? AgentsModel(p.Details), prompt, p.CachedTokens ?? 0, p.CompletionTokens ?? 0, ct) : 0;
            foreach (var (tool, ids) in made[p.Id])
            {
                // What it made, by its files; with them deleted since (retention), it is not known any more.
                var kept = ids.Where(files.ContainsKey).Select(id => files[id]).ToList();
                cost = kept.Count == 0 ? null : cost + tool switch
                {
                    "generate_image" => prices.Images(kept.Count(f => f.Kind == "image")),
                    "generate_video" => prices.Video(kept.Sum(f => f.Seconds ?? 0)),
                    _ => prices.Speech(kept.Sum(f => f.Chars)),
                };
            }
            if (cost is not { } c)
            {
                unpriced++;
                continue;
            }
            if (p.Cost is { } old && Math.Abs(old - c) < 1e-12m)
            {
                continue;
            }
            changed[p.Id] = c;
            before += p.Cost ?? 0;
            changes.Add((p.CreatedAt, p.Model ?? (p.ToolName is { } toolName ? $"({toolName})" : ""), p.ConversationId, p.Cost ?? 0, c));
        }
        if (apply)
        {
            foreach (var chunk in changed.Keys.Chunk(1000))
            {
                foreach (var m in await db.ChatMessages.Where(m => chunk.Contains(m.Id)).ToListAsync(ct))
                {
                    m.Cost = changed[m.Id];
                }
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }
        var chats = changes.Select(c => c.Chat).Distinct().ToList();
        var owners = await db.Conversations.AsNoTracking().Where(c => chats.Contains(c.Id)).Join(db.Users, c => c.UserId, u => u.Id, (c, u) => new { c.Id, u.Email })
            .ToDictionaryAsync(x => x.Id, x => x.Email ?? "", ct);
        var by = changes.GroupBy(c => (c.At.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture), c.Model, owners.GetValueOrDefault(c.Chat, "")))
            .Select(g => new SpendLog.CostChange(g.Key.Item1, g.Key.Model, g.Key.Item3.ToLowerInvariant(), g.Count(), g.Sum(x => x.Before), g.Sum(x => x.After))).ToList();
        return (new SpendChange(changed.Count, before, changed.Values.Sum(), unpriced), by);
    }

    /// <summary>A delegate call's sub-agents' picture, video and speech calls that made files, from its details.</summary>
    private static List<(string Tool, List<Guid> Files)> AgentsMade(string details)
    {
        try
        {
            return [.. (JsonNode.Parse(details)?["agents"] as JsonArray ?? []).OfType<JsonObject>()
                .SelectMany(a => (a["steps"] as JsonArray ?? []).OfType<JsonObject>())
                .Where(s => s["name"]?.GetValue<string>() is { } n && Media.Contains(n) && s["files"] is JsonArray { Count: > 0 })
                .Select(s => (s["name"]!.GetValue<string>(), ((JsonArray)s["files"]!).OfType<JsonObject>()
                    .Select(f => Guid.TryParse(f["id"]?.ToString(), out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToList()))];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>The model a delegate call's sub-agents ran on, from its details.</summary>
    private static string? AgentsModel(string? details)
    {
        try
        {
            return details is null ? null : JsonNode.Parse(details)?["agents"]?[0]?["model"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
