// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Media;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Media;

/// <summary>What a node holds after it ran: the items it made (the person's gallery's) or its words.</summary>
public sealed record GraphValue(IReadOnlyList<Guid> Items, string? Text, string Hash);

/// <summary>Where a node is in a run.</summary>
public sealed record GraphNodeState(string State, Guid? Job = null, IReadOnlyList<Guid>? Items = null, string? Text = null, string? Error = null, double? Seconds = null);

/// <summary>What a node made last, kept with the hash of what it was made from.</summary>
public sealed record GraphCached(string Hash, IReadOnlyList<Guid> Items, string? Text);

/// <summary>
/// Graphs run in the background, node by node in their order. A node that makes media is one ordinary media job (the person's
/// limits, safeguards, credit, GPU turn and log line apply as in the studio's pages); a node whose settings and inputs are as
/// they were when it last ran, and whose files are still there, is not made again. A run stopped, or one that failed, goes on
/// from where it was when it is run again: what was made is kept.
/// </summary>
public sealed partial class GraphRuns(IServiceScopeFactory scopes, TimeProvider clock, ILogger<GraphRuns> logger)
{
    public const string Waiting = "waiting";
    public const string Running = "running";
    public const string Made = "done";
    public const string Kept = "cached";
    public const string Broke = "failed";
    public const string Left = "skipped";

    /// <summary>A run still going after this was lost (its app stopped): shown as failed.</summary>
    public static readonly TimeSpan Lost = TimeSpan.FromHours(3);

    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<Guid, Task> _running = new();

    public Task Finished(Guid run) => _running.TryGetValue(run, out var t) ? t : Task.CompletedTask;

    /// <summary>Starts a run, and <paramref name="again"/> more after it, one after another while each ends well (the page's "run it several times").</summary>
    public void Go(Guid run, int again = 0)
    {
        _running[run] = Task.Run(async () =>
        {
            try
            {
                if (await RunAsync(run, again) is { } next)
                {
                    Go(next, again - 1);
                }
            }
            catch (Exception ex)
            {
                RunFailed(logger, run, ex);
                await EndAsync(run, MediaGraphRun.Failed, "It stopped unexpectedly. Run it again: what was made is kept.");
            }
            finally
            {
                _running.TryRemove(run, out _);
            }
        });
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Graph run {Run} failed")]
    private static partial void RunFailed(ILogger logger, Guid run, Exception ex);

    private sealed class Refused(string message) : Exception(message);

    private async Task EndAsync(Guid id, string status, string? why)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (await db.MediaGraphRuns.SingleOrDefaultAsync(r => r.Id == id && r.Status == MediaGraphRun.Working) is { } run)
        {
            (run.Status, run.Error, run.UpdatedAt, run.FinishedAt) = (status, why, clock.GetUtcNow(), clock.GetUtcNow());
            await db.SaveChangesAsync();
        }
    }

    private static string ProblemText(IResult problem)
    {
        try
        {
            var text = problem is IValueHttpResult { Value: { } v } ? JsonSerializer.Serialize(v) : "";
            return JsonNode.Parse(text)?["error"]?.GetValue<string>() ?? "It could not be started.";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return "It could not be started.";
        }
    }

    private async Task<Guid?> RunAsync(Guid id, int again)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<AppDbContext>();
        var run = await db.MediaGraphRuns.SingleAsync(r => r.Id == id);
        var graph = await db.MediaGraphs.SingleAsync(g => g.Id == run.GraphId);
        var me = await db.Users.AsNoTracking().SingleAsync(u => u.Id == run.OwnerId);
        var states = new Dictionary<string, GraphNodeState>();
        string status;
        string? why = null;
        try
        {
            // As it is now; a run again makes what the first made, whatever was changed meanwhile.
            run.Doc ??= graph.Doc;
            var doc = GraphModel.Parse(run.Doc);
            var order = GraphModel.Order(doc);
            var need = run.Target is { } target ? GraphModel.Needed(doc, target) : null;
            order = [.. order.Where(n => need is null || need.Contains(n.Id))];
            foreach (var n in order)
            {
                states[n.Id] = new GraphNodeState(Waiting);
            }
            await SaveAsync(db, run, states);
            await MakeAsync(sp, db, run, graph, me, doc, order, states);
            status = await StoppedAsync(db, run.Id) ? MediaGraphRun.Stopped : MediaGraphRun.Done;
        }
        catch (Exception ex) when (ex is Refused or GraphException)
        {
            (status, why) = (MediaGraphRun.Failed, ex.Message);
        }
        if (status == MediaGraphRun.Failed && await StoppedAsync(db, run.Id))
        {
            (status, why) = (MediaGraphRun.Stopped, null);
        }
        var made = run.Doc;
        await db.Entry(run).ReloadAsync();
        run.Doc = made;
        run.Nodes = JsonSerializer.Serialize(states, GraphModel.Json);
        run.Status = status;
        run.Error = why is { Length: > 2000 } ? why[..2000] : why;
        (run.UpdatedAt, run.FinishedAt) = (clock.GetUtcNow(), clock.GetUtcNow());
        // The next one is there as this one ends, so the page goes from one to the other.
        var next = status == MediaGraphRun.Done && again > 0 ? new MediaGraphRun { GraphId = run.GraphId, OwnerId = run.OwnerId, Target = run.Target, Fresh = true, Doc = made } : null;
        if (next is not null)
        {
            db.MediaGraphRuns.Add(next);
        }
        await db.SaveChangesAsync(CancellationToken.None);
        return next?.Id;
    }

    private static async Task<bool> StoppedAsync(AppDbContext db, Guid run) =>
        await db.MediaGraphRuns.AsNoTracking().Where(r => r.Id == run).Select(r => r.Status).SingleAsync() == MediaGraphRun.Stopped;

    private async Task SaveAsync(AppDbContext db, MediaGraphRun run, Dictionary<string, GraphNodeState> states)
    {
        var json = JsonSerializer.Serialize(states, GraphModel.Json);
        var at = clock.GetUtcNow();
        await db.MediaGraphRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Nodes, json).SetProperty(r => r.UpdatedAt, at));
    }

    private async Task MakeAsync(IServiceProvider sp, AppDbContext db, MediaGraphRun run, MediaGraph graph, AppUser me, GraphDoc doc, List<GraphNode> order,
        Dictionary<string, GraphNodeState> states)
    {
        var cache = JsonSerializer.Deserialize<Dictionary<string, GraphCached>>(graph.Cache, GraphModel.Json) ?? [];
        var values = new Dictionary<string, GraphValue>();
        var jobs = sp.GetRequiredService<MediaJobs>();
        // One that breaks stops what follows from it, not the rest: what does not need it is made all the same.
        Refused? first = null;
        var without = new HashSet<string>();
        foreach (var node in order)
        {
            if (await StoppedAsync(db, run.Id))
            {
                return;
            }
            if (doc.Links.Any(l => l.To == node.Id && without.Contains(l.From)))
            {
                without.Add(node.Id);
                states[node.Id] = new GraphNodeState(Left);
                await SaveAsync(db, run, states);
                continue;
            }
            try
            {
                await MakeNodeAsync(sp, db, run, graph, me, doc, node, states, cache, values, jobs);
            }
            catch (Refused ex)
            {
                first ??= ex;
                without.Add(node.Id);
                states[node.Id] = new GraphNodeState(Broke, null, null, null, ex.Message);
                await SaveAsync(db, run, states);
            }
        }
        if (first is not null)
        {
            throw first;
        }
    }

    private async Task MakeNodeAsync(IServiceProvider sp, AppDbContext db, MediaGraphRun run, MediaGraph graph, AppUser me, GraphDoc doc, GraphNode node,
        Dictionary<string, GraphNodeState> states, Dictionary<string, GraphCached> cache, Dictionary<string, GraphValue> values, MediaJobs jobs)
    {
        {
            var kind = GraphModel.Kind(node.Type)!;
            var label = $"{kind.Label} ({node.Id})";
            var inputs = new Dictionary<string, GraphValue>();
            foreach (var port in kind.In)
            {
                if (doc.Links.FirstOrDefault(l => l.To == node.Id && l.In == port.Name) is { } link && values.TryGetValue(link.From, out var from))
                {
                    inputs[port.Name] = from;
                }
                else if (port.Required && node.Params.GetValueOrDefault(GraphModel.Off) != "1" && !(GraphModel.SettingStands(kind, port) && node.Params.GetValueOrDefault(port.Name, "").Trim().Length > 0))
                {
                    throw new Refused($"{label} needs something linked to {port.Name}.");
                }
            }
            var hash = GraphModel.Hash(node, inputs.Select(i => (i.Key, i.Value.Hash)));
            var started = clock.GetUtcNow();
            // Switched off: passed by. What it takes of the type it gives goes on unchanged.
            if (node.Params.GetValueOrDefault(GraphModel.Off) == "1")
            {
                var through = kind.In.Where(p => kind.Out.Any(o => GraphModel.Joins(p.Type, o.Type))).Select(p => inputs.GetValueOrDefault(p.Name)).FirstOrDefault(v => v is not null);
                if (through is not null)
                {
                    values[node.Id] = through;
                }
                states[node.Id] = new GraphNodeState(Left, null, through?.Items, through?.Text);
                await SaveAsync(db, run, states);
                return;
            }
            if (!run.Fresh && cache.TryGetValue(node.Id, out var had) && had.Hash == hash && await StillThereAsync(db, me, had.Items))
            {
                values[node.Id] = new GraphValue(had.Items, had.Text, hash);
                states[node.Id] = new GraphNodeState(Kept, null, had.Items, had.Text);
                await SaveAsync(db, run, states);
                return;
            }
            states[node.Id] = new GraphNodeState(Running);
            await SaveAsync(db, run, states);
            GraphValue value;
            Guid? jobId = null;
            if (kind.Op is not null || node.Type == "mask_words")
            {
                value = await ToolAsync(sp, db, me, node, kind, inputs, hash, label, new ModelSource(SourceKind.Media, run.Id, "Graph"));
            }
            else if (node.Type == "write")
            {
                value = await WrittenAsync(sp, me, node, inputs, hash, label, new ModelSource(SourceKind.Media, run.Id, "Graph"));
            }
            else if (node.Type == "describe")
            {
                value = await DescribedAsync(sp, db, me, node, inputs, hash, label, new ModelSource(SourceKind.Media, run.Id, "Graph"));
            }
            else if (kind.Action is null)
            {
                value = await HeldAsync(db, me, node, kind, inputs, hash);
            }
            else
            {
                var (job, made) = await JobAsync(sp, db, me, run, node, kind, inputs, hash, label, states, jobs);
                (jobId, value) = (job, made);
            }
            values[node.Id] = value;
            cache[node.Id] = new GraphCached(hash, value.Items, value.Text);
            states[node.Id] = new GraphNodeState(Made, jobId, value.Items, value.Text, null, Math.Round((clock.GetUtcNow() - started).TotalSeconds, 1));
            var keep = JsonSerializer.Serialize(cache, GraphModel.Json);
            await db.MediaGraphs.Where(g => g.Id == graph.Id).ExecuteUpdateAsync(s => s.SetProperty(g => g.Cache, keep));
            await SaveAsync(db, run, states);
        }
    }

    private static async Task<bool> StillThereAsync(AppDbContext db, AppUser me, IReadOnlyList<Guid> items) =>
        items.Count == 0 || await db.MediaItems.AsNoTracking().CountAsync(i => i.OwnerId == me.Id && items.Contains(i.Id)) == items.Count;

    /// <summary>A node no model works for: its words, the item picked from the gallery, words worked on, or what flows through.</summary>
    private static async Task<GraphValue> HeldAsync(AppDbContext db, AppUser me, GraphNode node, GraphNodeKind kind, Dictionary<string, GraphValue> inputs, string hash)
    {
        string Setting(string key) => node.Params.GetValueOrDefault(key, "");
        string Linked(string port) => inputs.GetValueOrDefault(port)?.Text ?? "";
        GraphValue Words(string text) => text.Length > GraphModel.MostParam * 2
            ? throw new Refused($"{kind.Label} ({node.Id}): the words are longer than {GraphModel.MostParam * 2:N0} characters.")
            : new GraphValue([], text, hash);

        if (kind.Item is { } type)
        {
            if (!Guid.TryParse(Setting("item"), out var id))
            {
                throw new Refused($"{kind.Label} ({node.Id}): choose what from the gallery.");
            }
            var want = GraphModel.ItemKind(type);
            if (!await db.MediaItems.AsNoTracking().AnyAsync(i => i.Id == id && i.OwnerId == me.Id && i.Kind == want))
            {
                throw new Refused($"{kind.Label} ({node.Id}): what was chosen is not in your gallery any more.");
            }
            return new GraphValue([id], null, hash);
        }
        switch (node.Type)
        {
            case "text":
                return Words(Setting("text"));
            case "join":
                var between = Setting("between");
                return Words(string.Join(between.Length > 0 ? between : ", ", new[] { Linked("a"), Linked("b"), Linked("c") }.Where(x => x.Length > 0)));
            case "template":
                return Words(Setting("template").Replace("{a}", Linked("a"), StringComparison.Ordinal).Replace("{b}", Linked("b"), StringComparison.Ordinal));
            case "replace":
                return Words(Setting("find") is { Length: > 0 } find ? Linked("in").Replace(find, Setting("with"), StringComparison.OrdinalIgnoreCase) : Linked("in"));
            case "choose":
                var lines = (Linked("in") is { Length: > 0 } given ? given : Setting("lines")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length == 0)
                {
                    throw new Refused($"{kind.Label} ({node.Id}): write the choices, one on each line.");
                }
                var number = int.TryParse(Setting("number"), out var n) ? Math.Clamp(n, 1, lines.Length) - 1 : Random.Shared.Next(lines.Length);
                return Words(lines[number]);
            case "style":
                var said = Linked("prompt") is { Length: > 0 } linked ? linked : Setting("prompt");
                var extra = new[] { Setting("medium"), Setting("light"), Setting("shot") }.Where(x => x.Length > 0 && x != "any");
                return Words(string.Join(", ", new[] { said.Trim() }.Concat(extra).Where(x => x.Length > 0)));
            case "pick":
                var items = inputs.GetValueOrDefault("in")?.Items ?? [];
                var at = int.TryParse(Setting("number"), out var pick) ? pick : 1;
                return at >= 1 && at <= items.Count ? new GraphValue([items[at - 1]], null, hash)
                    : throw new Refused($"{kind.Label} ({node.Id}): there is no number {at}; {items.Count} came in.");
            case "lora":
                var before = Linked("in");
                var name = Setting("lora");
                if (name.Length == 0)
                {
                    throw new Refused($"{kind.Label} ({node.Id}): choose a LoRA (an admin adds them under Admin → Models).");
                }
                var weight = double.TryParse(Setting("weight"), NumberStyles.Float, CultureInfo.InvariantCulture, out var given2) && double.IsFinite(given2) ? given2 : 1;
                return Words(string.Create(CultureInfo.InvariantCulture, $"{before}{(before.Length > 0 ? "\n" : "")}{weight} {name}"));
            case "compare":
                return new GraphValue([.. FirstOf(inputs, "a"), .. FirstOf(inputs, "b")], null, hash);
            case "group":
            case "note":
                return new GraphValue([], null, hash);
            default:
                var from = inputs.GetValueOrDefault("in");
                return new GraphValue(from?.Items ?? [], from?.Text, hash);
        }
    }

    private static readonly Dictionary<string, string> Tasks = new(StringComparer.Ordinal)
    {
        ["improve a picture prompt"] = "Rewrite the words as one vivid prompt for a picture model: the subject, the setting, the light, the style. At most 80 words.",
        ["translate to English"] = "Translate the words into plain English.",
        ["describe a scene for a clip"] = "Describe, in at most 50 words, what moves in a short clip of this scene.",
        ["write song lyrics"] = "Write short song lyrics about this, with [verse] and [chorus] lines.",
        ["write narration"] = "Write a short narration to be read aloud over this, at most 80 words.",
        ["my own instruction"] = "",
    };

    /// <summary>Words the person's chat model writes, as any question of theirs: their safeguards, credit and policy apply.</summary>
    private static async Task<GraphValue> WrittenAsync(IServiceProvider sp, AppUser me, GraphNode node, Dictionary<string, GraphValue> inputs, string hash, string label, ModelSource source)
    {
        var words = inputs.GetValueOrDefault("in")?.Text is { Length: > 0 } linked ? linked : node.Params.GetValueOrDefault("text", "");
        var task = node.Params.GetValueOrDefault("task", "") is { Length: > 0 } chosen ? chosen : "improve a picture prompt";
        var instruction = $"{Tasks.GetValueOrDefault(task, "")} {node.Params.GetValueOrDefault("instruction", "")}".Trim();
        if (words.Trim().Length == 0 || instruction.Length == 0)
        {
            throw new Refused($"{label} needs words to work on{(instruction.Length == 0 ? " and an instruction" : "")}.");
        }
        var asked = await sp.GetRequiredService<Chat.OneQuestion>()
            .AskAsync(me, words, instruction + " Answer with the result only, nothing before or after it.", null, 800, "graph", source, CancellationToken.None);
        return asked.Text?.Trim() is { Length: > 0 } text
            ? new GraphValue([], text.Trim('"'), hash)
            : throw new Refused($"{label}: {(asked.Problem is { } problem ? ProblemText(problem) : "the model answered nothing.")}");
    }

    private static readonly Dictionary<string, string> Looks = new(StringComparer.Ordinal)
    {
        ["a prompt that would make it"] = "Write one vivid prompt for a picture model that would make this picture: the subject, the setting, the light, the style. At most 80 words.",
        ["a caption"] = "Write a caption for this picture, one sentence.",
        ["the words written in it"] = "Write out the words written in this picture, as they stand.",
        ["my own question"] = "",
    };

    /// <summary>What the person's chat model says of a picture (one that sees pictures), as any question of theirs.</summary>
    private static async Task<GraphValue> DescribedAsync(IServiceProvider sp, AppDbContext db, AppUser me, GraphNode node, Dictionary<string, GraphValue> inputs, string hash, string label, ModelSource source)
    {
        var task = node.Params.GetValueOrDefault("task", "") is { Length: > 0 } chosen ? chosen : "a prompt that would make it";
        var question = $"{Looks.GetValueOrDefault(task, "")} {node.Params.GetValueOrDefault("instruction", "")}".Trim();
        if (question.Length == 0)
        {
            throw new Refused($"{label} needs a question.");
        }
        var (data, type, _) = await PictureAsync(db, me, inputs["in"], label);
        var asked = await sp.GetRequiredService<Chat.OneQuestion>().AskAsync(me, question, "Answer with the result only, nothing before or after it.", null, 800, "graph", source, CancellationToken.None,
            picture: SdServer.DataUrl(data, type));
        return asked.Text?.Trim() is { Length: > 0 } text
            ? new GraphValue([], text.Trim('"'), hash)
            : throw new Refused($"{label}: {(asked.Problem is { } problem ? ProblemText(problem) : "the model answered nothing; it may not see pictures.")}");
    }

    private static IEnumerable<Guid> FirstOf(Dictionary<string, GraphValue> inputs, string port) => (inputs.GetValueOrDefault(port)?.Items ?? []).Take(1);

    /// <summary>The first picture of what flows in: its file and its item of the gallery.</summary>
    private static async Task<(byte[] Data, string Type, MediaItem Item)> PictureAsync(AppDbContext db, AppUser me, GraphValue value, string label)
    {
        if (value.Items is not { Count: > 0 } items)
        {
            throw new Refused($"{label}: no picture came in.");
        }
        var source = await db.MediaItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == items[0] && i.OwnerId == me.Id) ?? throw new Refused($"{label}: a picture it works on is gone.");
        var file = await db.ChatAttachments.AsNoTracking().Where(a => a.Id == source.AttachmentId).Select(a => new { a.Data, a.ContentType }).SingleOrDefaultAsync();
        return (file?.Data ?? throw new Refused($"{label}: a picture it works on is gone."), file.ContentType, source);
    }

    /// <summary>The picture and where to draw it again, as a painted change takes them: from a mask, or with room added around the picture.</summary>
    private static async Task<(string Picture, string Mask)> PaintedAsync(IServiceProvider sp, AppDbContext db, AppUser me, GraphNode node, GraphNodeKind kind,
        Dictionary<string, GraphValue> inputs, string label)
    {
        if (!await sp.GetRequiredService<Operations.Modules>().HasAsync("studio"))
        {
            throw new Refused($"{label} needs the studio server as well, which this install does not run.");
        }
        var studio = sp.GetRequiredService<StudioServer>();
        var (data, type, _) = await PictureAsync(db, me, inputs["in"], label);
        var settings = new JsonObject();
        foreach (var side in kind.Settings.Where(s => s.Key is "left" or "right" or "top" or "bottom"))
        {
            settings[side.Key] = node.Params.GetValueOrDefault(side.Key, "") is { Length: > 0 } given ? given : "0";
        }
        async Task<string> WorkedAsync(string op, params (byte[] Data, string Type)[] pictures) =>
            SdServer.DataUrl(await studio.PixelsAsync(op, pictures, (JsonObject)settings.DeepClone(), CancellationToken.None));
        try
        {
            if (node.Type == "extend")
            {
                return (await WorkedAsync("extend_picture", (data, type)), await WorkedAsync("extend_mask", (data, type)));
            }
            var (mask, maskType, _) = await PictureAsync(db, me, inputs["mask"], label);
            return (await WorkedAsync("paint_picture", (data, type)), await WorkedAsync("paint_mask", (data, type), (mask, maskType)));
        }
        catch (Exception ex) when (ex is SdServer.SdException or HttpRequestException)
        {
            throw new Refused($"{label}: {(ex is HttpRequestException ? "the studio server does not answer." : ex.Message)}");
        }
    }

    /// <summary>A picture worked on by the studio server without a model, kept in the gallery: the person's room and safeguards apply.</summary>
    private static async Task<GraphValue> ToolAsync(IServiceProvider sp, AppDbContext db, AppUser me, GraphNode node, GraphNodeKind kind, Dictionary<string, GraphValue> inputs,
        string hash, string label, ModelSource asked)
    {
        if (!await sp.GetRequiredService<Operations.Modules>().HasAsync(kind.Module!))
        {
            throw new Refused($"{label} needs the studio server, which this install does not run.");
        }
        var pictures = new List<(byte[] Data, string Type)>();
        var sources = new List<MediaItem>();
        foreach (var port in kind.In.Where(p => p.Type == GraphModel.Picture))
        {
            if (inputs.GetValueOrDefault(port.Name) is not { Items.Count: > 0 } value)
            {
                continue;
            }
            var (picture, type, source) = await PictureAsync(db, me, value, label);
            pictures.Add((picture, type));
            sources.Add(source);
        }
        var settings = new JsonObject();
        foreach (var setting in kind.Settings)
        {
            settings[setting.Key] = node.Params.GetValueOrDefault(setting.Key, "") is { Length: > 0 } given ? given : setting.Default ?? "";
        }
        if (inputs.GetValueOrDefault("words")?.Text is { Length: > 0 } linked)
        {
            settings["words"] = linked;
        }
        if (settings["words"]?.GetValue<string>() is { Length: > 0 } words)
        {
            var verdict = await sp.GetRequiredService<Safeguards.Safeguards>().CheckMessageAsync(me, words, 0, false, null, CancellationToken.None);
            if (!verdict.Allowed)
            {
                throw new Refused(verdict.Reason ?? "A rule here stopped these words.");
            }
            settings["words"] = verdict.Text ?? words;
        }
        byte[] data;
        try
        {
            var studio = sp.GetRequiredService<StudioServer>();
            var op = kind.Op;
            if (op is null)
            {
                // Found by words: where, by a small model on the CPU, then how sure it must be.
                if (settings["words"]?.GetValue<string>().Trim() is not { Length: > 0 } what)
                {
                    throw new Refused($"{label}: say what to find.");
                }
                pictures.Add(((await studio.SegmentAsync(pictures[0].Data, [what], new Gateway.GatewayCaller(me.Email!, asked, "app", "graph"), CancellationToken.None))[0], "image/png"));
                op = "mask_found";
            }
            data = await studio.PixelsAsync(op, pictures, settings, CancellationToken.None);
        }
        catch (Exception ex) when (ex is SdServer.SdException or HttpRequestException)
        {
            throw new Refused($"{label}: {(ex is HttpRequestException ? "the studio server does not answer." : ex.Message)}");
        }
        if (await sp.GetRequiredService<Storage.StorageQuotas>().RefusalAsync(me.Id, data.Length, CancellationToken.None) is { } noRoom)
        {
            throw new Refused(noRoom);
        }
        // Worked on what a model made: it stays marked as such (AI Act Art. 50(2)).
        if (sources.Any(s => s.Action != "upload"))
        {
            data = AiMark.Mark(data, "image/png", composite: true);
        }
        var size = Png.SizeOf(data);
        var attachment = new ChatAttachment
        {
            UserId = me.Id, FileName = $"{kind.Op ?? node.Type}.png", ContentType = "image/png", Size = data.Length, Kind = "image", Data = data, Text = "", Origin = "picture",
        };
        var item = new MediaItem
        {
            OwnerId = me.Id, AttachmentId = attachment.Id, Kind = MediaItem.Picture, Action = "process", Prompt = sources.FirstOrDefault()?.Prompt,
            ParentId = sources.FirstOrDefault()?.Id, Width = size?.Width, Height = size?.Height, Thumb = MediaJobs.Thumb(data),
        };
        db.ChatAttachments.Add(attachment);
        db.MediaItems.Add(item);
        await db.SaveChangesAsync();
        db.ChangeTracker.Entries<ChatAttachment>().Where(e => e.Entity.Id == attachment.Id).ToList().ForEach(e => e.State = EntityState.Detached);
        return new GraphValue([item.Id], null, hash);
    }

    private async Task<(Guid Job, GraphValue Value)> JobAsync(IServiceProvider sp, AppDbContext db, AppUser me, MediaGraphRun run, GraphNode node, GraphNodeKind kind,
        Dictionary<string, GraphValue> inputs, string hash, string label, Dictionary<string, GraphNodeState> states, MediaJobs jobs)
    {
        string Setting(string key) => node.Params.GetValueOrDefault(key, "").Trim();
        double? Number(string key) => double.TryParse(Setting(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
        var words = inputs.GetValueOrDefault("prompt")?.Text is { Length: > 0 } linked ? linked : Setting("prompt");
        var sung = inputs.GetValueOrDefault("lyrics")?.Text is { Length: > 0 } verses ? verses : Setting("lyrics");
        var picture = inputs.GetValueOrDefault("in")?.Items is { Count: > 0 } firsts ? firsts[0] : Guid.Empty;
        (string? Picture, string? Mask) painted = (null, null);
        if (node.Type is "inpaint" or "extend")
        {
            painted = await PaintedAsync(sp, db, me, node, kind, inputs, label);
        }
        if (node.Type == "extend")
        {
            // The model draws the whole scene's words where it is new: the picture's own, when none are said.
            words = words.Length > 0 ? words
                : await db.MediaItems.AsNoTracking().Where(i => i.Id == picture && i.OwnerId == me.Id && i.Action == MediaJob.Make).Select(i => i.Prompt).SingleOrDefaultAsync() is { Length: > 0 } own ? own
                : "the same scene goes on, natural and seamless";
        }
        var loras = (inputs.GetValueOrDefault("lora")?.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ', 2))
            .Select(l => new SdServer.Lora(l[^1], double.TryParse(l[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var weight) ? weight : 1)).ToList();
        List<Guid> more = [.. FirstOf(inputs, "also"), .. FirstOf(inputs, "third")];
        string? Said(string key) => Setting(key) is { Length: > 0 } said ? said : null;
        var request = new MediaJobRequest(kind.Action, words.Length > 0 ? words : null, picture == Guid.Empty ? null : picture, Number("count") is { } c ? (int)c : null,
            Number("width") is { } w ? (int)w : null, Number("height") is { } h ? (int)h : null, Number("strength"),
            Number("seconds") is { } s ? (int)Math.Round(s) : null, painted.Picture, painted.Mask, sung.Length > 0 ? sung : null,
            Trace: Setting("trace") is { Length: > 0 } trace ? trace : null, Animate: kind.Action == MediaJob.Trace ? "never" : null,
            Model: Setting("model") is { Length: > 0 } model ? model : null, Seed: Number("seed") is { } seed and >= 0 ? (long)seed : null,
            Negative: Said("negative"), Detail: Said("detail"), Faces: Number("faces") is { } f ? (int)Math.Clamp(f, 0, 10_000_000) : null,
            Steps: Number("steps") is { } st ? (int)Math.Clamp(st, 1, 100) : null, Cfg: Number("cfg"), Sampler: Said("sampler"), Scheduler: Said("scheduler"),
            Loras: loras.Count > 0 ? loras : null, Refine: Number("refine"), RefineStrength: Number("refineStrength"), Upscaler: Said("upscaler"), More: more.Count > 0 ? more : null, Extend: node.Type == "extend");
        var modules = sp.GetRequiredService<Operations.Modules>();
        var access = sp.GetRequiredService<AccessService>();
        MediaJob? job = null;
        var until = clock.GetUtcNow() + Patience;
        while (job is null)
        {
            var (made, problem) = await MediaEndpoints.BeginAsync(me, request, null, db, jobs, modules, access, clock, CancellationToken.None);
            if (made is not null)
            {
                job = made;
            }
            else if (problem is IStatusCodeHttpResult { StatusCode: 429 } && clock.GetUtcNow() < until)
            {
                // Other work of the person's holds the limit: this waits its turn.
                states[node.Id] = new GraphNodeState(Running, null, null, "Waiting for your other work to finish");
                await SaveAsync(db, run, states);
                await Task.Delay(TimeSpan.FromSeconds(3));
                if (await StoppedAsync(db, run.Id))
                {
                    throw new Refused("Stopped.");
                }
            }
            else
            {
                throw new Refused($"{label}: {ProblemText(problem!)}");
            }
        }
        states[node.Id] = new GraphNodeState(Running, job.Id);
        await SaveAsync(db, run, states);
        await jobs.Finished(job.Id);
        var done = await db.MediaJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id);
        if (done.Status != MediaJob.Done)
        {
            throw new Refused($"{label}: {done.Error ?? "it could not be made."}");
        }
        var items = JsonSerializer.Deserialize<List<Guid>>(done.Items) ?? [];
        return (job.Id, new GraphValue(items, null, hash));
    }
}
