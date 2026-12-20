// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Llm.Api.Chat.Tools;
using Llm.Api.Operations;
using Llm.Core.Data;
using Llm.Core.Pipelines;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Pipelines;

/// <summary>What was decided of a kept event.</summary>
public sealed class EventDecision
{
    public Dictionary<string, string> Tags { get; set; } = [];
    public Dictionary<string, double> Sure { get; set; } = [];
    public List<string> Rules { get; set; } = [];
    public string? Source { get; set; }

    public string Write() => JsonSerializer.Serialize(this, PipelineSpec.Json);
}

/// <summary>
/// Reads the pipelines' queues: a batch is claimed (FOR UPDATE SKIP LOCKED, so replicas share the work), its rules run, the
/// rest asked of the triage cascade, and in one transaction the counts are added and each event kept or removed. A batch
/// that fails stays queued.
/// </summary>
public sealed partial class PipelineWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<PipelineWorker> logger) : BackgroundService
{
    public const int Batch = 1_000;
    private static readonly TimeSpan Idle = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan NotYet = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var read = 0;
            try
            {
                read = await OnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                RoundFailed(logger, ex);
            }
            if (read == 0)
            {
                await Task.Delay(Idle, stoppingToken);
            }
        }
    }

    /// <summary>One batch of each pipeline with events waiting; how many were settled.</summary>
    public async Task<int> OnceAsync(CancellationToken ct)
    {
        List<Guid> ids;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = clock.GetUtcNow();
            ids = await db.Pipelines.Where(p => p.Enabled && db.PipelineEvents.Any(e => e.PipelineId == p.Id && e.Status == PipelineEvent.Queued && (e.NotBefore == null || e.NotBefore <= now)))
                .Select(p => p.Id).ToListAsync(ct);
        }
        var settled = 0;
        foreach (var id in ids)
        {
            settled += await ReadAsync(id, ct);
        }
        return settled;
    }

    private async Task<int> ReadAsync(Guid id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var events = await db.PipelineEvents.FromSql(
            $"""SELECT * FROM pipeline_events WHERE "PipelineId" = {id} AND "Status" = 'queued' AND ("NotBefore" IS NULL OR "NotBefore" <= {now}) ORDER BY "Id" LIMIT {Batch} FOR UPDATE SKIP LOCKED""")
            .ToListAsync(ct);
        if (events.Count == 0)
        {
            return 0;
        }
        var pipeline = await db.Pipelines.SingleAsync(p => p.Id == id, ct);
        var spec = PipelineSpec.Read(pipeline.Spec);
        var matcher = new Matcher(spec);
        var read = events.Select(e => (Row: e, Event: LogReader.Read(e.Text, now: e.ReceivedAt)!)).ToList();
        var ruled = read.Select(x => matcher.Match(x.Event)).ToList();

        var answers = new Dictionary<long, JsonObject>();
        var asked = Enumerable.Range(0, read.Count).Where(i => spec.Questions.Count > 0 && !ruled[i].Drop).ToList();
        string? problem = null;
        if (asked.Count > 0)
        {
            (answers, problem) = await AskAsync(scope.ServiceProvider, id, spec, [.. asked.Select(i => (read[i].Row.Id, read[i].Event.Message))], ct);
        }

        var counts = new Dictionary<(DateTimeOffset Hour, string Dim, string Value), long>();
        var settled = 0;
        for (var i = 0; i < read.Count; i++)
        {
            var (row, e) = read[i];
            var (flags, drop) = ruled[i];
            var asks = spec.Questions.Count > 0 && !drop;
            if (asks && (!answers.TryGetValue(row.Id, out var a) || a["source"]?.ToString() == "pending"))
            {
                // Not read yet: again soon (the decision model learns its answer meanwhile).
                row.NotBefore = now + NotYet;
                continue;
            }
            var decision = new EventDecision { Rules = flags };
            var unsure = false;
            if (asks)
            {
                var result = answers[row.Id];
                decision.Source = result["source"]?.ToString();
                foreach (var (question, node) in result["answers"] as JsonObject ?? [])
                {
                    var tag = Tag(node?["answer"]);
                    var p = node?["p"] is JsonValue v && v.TryGetValue(out double d) ? d : 0;
                    decision.Tags[question] = tag;
                    decision.Sure[question] = p;
                    unsure |= p < spec.RouteAt;
                }
            }
            var flagged = flags.Count > 0 || decision.Tags.Any(t => spec.FlagWhen.GetValueOrDefault(t.Key)?.Contains(t.Value, StringComparer.OrdinalIgnoreCase) == true);
            var status = flagged ? PipelineEvent.Flagged : unsure ? PipelineEvent.Unsure : !drop && Sampled(row.Id, spec.Sample) ? PipelineEvent.Sampled : null;
            Count(counts, row, e, decision, status, drop);
            settled++;
            if (status is null)
            {
                db.PipelineEvents.Remove(row);
                continue;
            }
            row.Status = status;
            row.NotBefore = null;
            row.Decision = decision.Write();
            row.Waiting = flagged && spec.WorkflowId is not null;
        }
        pipeline.Problem = problem is { Length: > 500 } ? problem[..500] : problem;
        await db.SaveChangesAsync(ct);
        await AddAsync(db, id, counts, ct);
        await tx.CommitAsync(ct);
        return settled;
    }

    /// <summary>The cascade's results by event id, and why some are missing.</summary>
    private static async Task<(Dictionary<long, JsonObject>, string?)> AskAsync(IServiceProvider services, Guid pipeline, PipelineSpec spec, List<(long Id, string Message)> events, CancellationToken ct)
    {
        var laya = services.GetRequiredService<LayaClient>();
        if (!await services.GetRequiredService<Modules>().HasAsync(LayaTool.Module, ct))
        {
            return ([], "The Laya decision model does not run here (the laya module is off), so events wait. Turn it on, or remove the questions to use rules only.");
        }
        var body = new JsonObject
        {
            ["workflow"] = WorkflowName(pipeline),
            ["questions"] = spec.Questions.DeepClone(),
            ["items"] = new JsonArray([.. events.Select(e => (JsonNode)new JsonObject { ["id"] = e.Id.ToString(CultureInfo.InvariantCulture), ["state"] = e.Message })]),
        };
        try
        {
            var (status, answer) = await laya.ForwardAsync(HttpMethod.Post, "/v1/triage", JsonSerializer.SerializeToUtf8Bytes(body), ct);
            var json = JsonNode.Parse(answer) as JsonObject;
            if (status != 200)
            {
                return ([], $"The decision model refused the events: {json?["error"]?.ToString() ?? status.ToString(CultureInfo.InvariantCulture)}");
            }
            var results = new Dictionary<long, JsonObject>();
            foreach (var r in json?["results"] as JsonArray ?? [])
            {
                if (r is JsonObject o && long.TryParse(o["id"]?.ToString(), CultureInfo.InvariantCulture, out var eventId))
                {
                    results[eventId] = o;
                }
            }
            return (results, null);
        }
        catch (Exception ex) when (ex is LayaException or JsonException)
        {
            return ([], ex.Message);
        }
    }

    public static string WorkflowName(Guid pipeline) => "pipeline-" + pipeline.ToString("N");

    public static string Tag(JsonNode? answer) => answer switch
    {
        null => "none",
        JsonValue v when v.TryGetValue(out bool b) => b ? "yes" : "no",
        var n => n.ToString() is var s && s.Length > 100 ? s[..100] : n.ToString(),
    };

    /// <summary>The same events every time: by their ids, spread evenly.</summary>
    private static bool Sampled(long id, double share) => (ulong)id * 0x9E3779B97F4A7C15UL / (double)ulong.MaxValue < share;

    private static void Count(Dictionary<(DateTimeOffset, string, string), long> counts, PipelineEvent row, LogEvent e, EventDecision decision, string? status, bool dropped)
    {
        var at = row.At.ToUniversalTime();
        var hour = new DateTimeOffset(at.Year, at.Month, at.Day, at.Hour, 0, 0, TimeSpan.Zero);
        void Add(string dim, string value)
        {
            var key = (hour, dim, value.Length > 200 ? value[..200] : value);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        Add("total", "all");
        if (e.Host is { } host)
        {
            Add("host", host);
        }
        if (e.User is { } user)
        {
            Add("user", user);
        }
        if (status is PipelineEvent.Flagged or PipelineEvent.Unsure)
        {
            Add("status", status);
        }
        if (dropped)
        {
            Add("status", "dropped");
        }
        foreach (var (question, tag) in decision.Tags)
        {
            Add("tag:" + question, tag);
        }
        foreach (var rule in decision.Rules)
        {
            Add("rule", rule);
        }
        // The message's shape: its numbers, ids and addresses named, so "disk 91% on node-17" and "disk 88% on node-04" are one.
        Add("shape", Shape(e.Message));
    }

    public static string Shape(string message)
    {
        var shape = Numbers().Replace(message.Length > 400 ? message[..400] : message, "#");
        if (shape.Length <= 160)
        {
            return shape;
        }
        return shape[..150] + " …" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(shape)))[..6];
    }

    private static async Task AddAsync(AppDbContext db, Guid pipeline, Dictionary<(DateTimeOffset Hour, string Dim, string Value), long> counts, CancellationToken ct)
    {
        if (counts.Count == 0)
        {
            return;
        }
        Fold(counts);
        // Sorted, so two replicas adding to the same rows take their locks in one order.
        var rows = counts.OrderBy(c => c.Key.Hour).ThenBy(c => c.Key.Dim, StringComparer.Ordinal).ThenBy(c => c.Key.Value, StringComparer.Ordinal).ToList();
        var hours = rows.Select(r => r.Key.Hour).ToArray();
        var dims = rows.Select(r => r.Key.Dim).ToArray();
        var values = rows.Select(r => r.Key.Value).ToArray();
        var ns = rows.Select(r => r.Value).ToArray();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO pipeline_counts ("PipelineId", "Hour", "Dim", "Value", "N")
            SELECT {pipeline}, * FROM unnest({hours}, {dims}, {values}, {ns})
            ON CONFLICT ("PipelineId", "Hour", "Dim", "Value") DO UPDATE SET "N" = pipeline_counts."N" + excluded."N"
            """, ct);
    }

    /// <summary>A batch adds at most this many hosts, users or shapes an hour: the rarer are counted together, so free text cannot fill the table.</summary>
    private const int MostValues = 200;

    private static void Fold(Dictionary<(DateTimeOffset Hour, string Dim, string Value), long> counts)
    {
        foreach (var group in counts.Keys.Where(k => k.Dim is "host" or "user" or "shape").GroupBy(k => (k.Hour, k.Dim)).Where(g => g.Count() > MostValues).ToList())
        {
            foreach (var key in group.OrderByDescending(k => counts[k]).Skip(MostValues).ToList())
            {
                var other = (key.Hour, key.Dim, "(other)");
                counts[other] = counts.GetValueOrDefault(other) + counts[key];
                counts.Remove(key);
            }
        }
    }

    [GeneratedRegex(@"\b(?:0x)?[0-9a-fA-F]{8,}\b|\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Numbers();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the pipelines' queues failed")]
    private static partial void RoundFailed(ILogger logger, Exception ex);
}
