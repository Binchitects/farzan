// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Chat;

/// <summary>What to look at ("all", "tag:X", "project:KEY" or {"ids":[…]}), what to do (merge, shrink, both), and at most how many items.</summary>
public sealed record CompactPreviewRequest(JsonElement Scope, string? Mode = null, int? MaxItems = null);

/// <summary>The preview to apply, and which of its changes (by their place in it); all when left out.</summary>
public sealed record CompactApplyRequest(string? PreviewId, int[]? Only = null);

public sealed record CompactUndoRequest(string? BackupId);

/// <summary>Whose items are compacted: the person's own, or (an admin who keeps them) the company's.</summary>
public sealed record CompactOwner(AppUser Me, bool Company = false);

/// <summary>
/// Compacts memories and skills on request: near-duplicates merged into one, long ones summarised, what is not read any more
/// dropped. A preview plans the changes and makes none; Apply makes those chosen, whose items are still as the preview saw them,
/// and keeps what each was; Undo puts them back. Only ever one person's own items (never another's, a pinned one, a proposal, a
/// shared or built-in skill, a plugin's), or the company's for the admins who keep those.
/// </summary>
public sealed partial class Compactor(AppDbContext db, Memories memories, OneQuestion model, Audit audit, TimeProvider clock)
{
    /// <summary>How long a preview can be applied, and a backup undone.</summary>
    public static readonly TimeSpan PreviewFor = TimeSpan.FromMinutes(30), BackupFor = TimeSpan.FromDays(90);

    /// <summary>How long a preview may ask the model: Code Arena waits 30 seconds for its answer, the web longer.</summary>
    public static readonly TimeSpan CodeArenaTime = TimeSpan.FromSeconds(22), WebTime = TimeSpan.FromSeconds(75);

    /// <summary>Items looked at in one preview at most; questions to the model; previews of one person kept at once.</summary>
    public const int MostItems = 500, MostAsked = 12, MostPreviews = 5;

    /// <summary>Alike enough to propose as one (the person sees the words first, so less than the garden asks): by meaning, by words.</summary>
    public const double Alike = 0.86, WordsAlike = 0.65, SkillsAlike = 0.7;

    /// <summary>A memory, and a skill's instructions, longer than this are summarised; a skill longer than the last is not given to the model.</summary>
    public const int LongMemory = 200, LongSkill = 1_500, LongestSkill = 16_000;

    public const string Tag = "compaction";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A change planned: its items (each with the print it had), the one that stays, and what that one says then.</summary>
    internal sealed record Planned(string Kind, List<Guid> Ids, Guid? Into, string? Text, string? Description, string Reason, int Saves, List<string> Prints);

    /// <summary>A change made: the items as they were (whole rows), the one that stayed and its print then, and its skills' histories.</summary>
    internal sealed record Kept(string Kind, string Reason, Guid? Into, string? After, string? Text, List<JsonObject> Items, List<JsonObject>? Changes = null);

    private const string Drop = "drop", Summarise = "summarise";

    private static int Tokens(string text) => (text.Length + 3) / 4;

    private static string Print(Memory m) => Hash(m.Text, m.Kind, m.Scope, m.ProjectKey ?? "", m.Pinned ? "pinned" : "", m.ReplacedBy?.ToString() ?? "", m.Proposed ? "proposed" : "");

    private static string Print(Skill s) => Hash(SkillScans.Hash(s), s.Sharing.ToString(), s.AutoUse ? "auto" : "", s.UserId?.ToString() ?? "", s.Proposed ? "proposed" : "");

    private static string Hash(params string[] parts) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u0001', parts))));

    private IQueryable<Compaction> Of(CompactOwner who, string store) =>
        db.Compactions.Where(c => c.Store == store && (who.Company ? c.Company : !c.Company && c.UserId == who.Me.Id));

    // ---- Preview

    /// <summary>What compacting would do. Nothing of the person's is changed.</summary>
    public async Task<IResult> PreviewAsync(CompactOwner who, string store, CompactPreviewRequest body, TimeSpan time, CancellationToken ct)
    {
        if (await OffAsync(who, store) is { } off)
        {
            return off;
        }
        var mode = body.Mode?.Trim().ToLowerInvariant() ?? Compaction.Both;
        if (!Compaction.Modes.Contains(mode))
        {
            return AuthEndpoints.Problem(400, "mode", $"The mode is one of: {string.Join(", ", Compaction.Modes)}.");
        }
        if (body.MaxItems is <= 0)
        {
            return AuthEndpoints.Problem(400, "maxItems", "maxItems is 1 or more.");
        }
        var (scope, problem) = ScopeOf(body.Scope, store);
        if (problem is not null)
        {
            return AuthEndpoints.Problem(400, "scope", problem);
        }
        var most = Math.Min(body.MaxItems ?? MostItems, MostItems);
        var plan = new Plan(who.Me, time, ct);
        int before;
        if (store == Compaction.Memories)
        {
            before = await PlanMemoriesAsync(who, scope!, mode, most, plan);
        }
        else
        {
            before = await PlanSkillsAsync(who, scope!, mode, most, plan);
        }
        if (plan.Changes.Count == 0 && plan.Problem is not null)
        {
            // The model could not be asked, and there was nothing to do without it: said, rather than "nothing to do".
            return plan.Problem;
        }
        var now = clock.GetUtcNow();
        await SweepAsync(db, now, ct);
        // The newest few previews stay (the web's and Code Arena's may be open at once).
        var older = await Of(who, store).Where(c => c.AppliedAt == null && c.UserId == who.Me.Id).OrderByDescending(c => c.CreatedAt).Skip(MostPreviews - 1).Select(c => c.Id).ToListAsync(ct);
        await db.Compactions.Where(c => older.Contains(c.Id)).ExecuteDeleteAsync(ct);
        var preview = new Compaction
        {
            UserId = who.Me.Id, Store = store, Company = who.Company, Mode = mode, Scope = scope!.Words, Changes = JsonSerializer.Serialize(plan.Changes, Json),
            CreatedAt = now, ExpiresAt = now + PreviewFor,
        };
        db.Compactions.Add(preview);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new
        {
            previewId = preview.Id, expiresAt = preview.ExpiresAt, more = plan.More,
            changes = plan.Changes.Select(c => View(c, store)),
            totals = new { before, after = before - plan.Changes.Sum(c => c.Saves) },
        });
    }

    /// <summary>A change as it is given: <c>into</c> is left out of a drop, never null.</summary>
    private static JsonObject View(Planned c, string store)
    {
        var view = new JsonObject { ["kind"] = c.Kind, ["ids"] = new JsonArray([.. c.Ids.Select(i => (JsonNode)i.ToString())]), ["reason"] = c.Reason, ["saves"] = new JsonObject { ["tokens"] = c.Saves } };
        if (c.Into is { } into)
        {
            var left = new JsonObject { ["id"] = into.ToString(), [store == Compaction.Memories ? "text" : "body"] = c.Text };
            if (c.Description is not null)
            {
                left["description"] = c.Description;
            }
            view["into"] = left;
        }
        return view;
    }

    /// <summary>What a preview found, and what is left of its questions and time.</summary>
    private sealed class Plan(AppUser me, TimeSpan time, CancellationToken ct)
    {
        private readonly Stopwatch _since = Stopwatch.StartNew();
        public AppUser Me => me;
        public CancellationToken Ct => ct;
        public List<Planned> Changes { get; } = [];
        public HashSet<Guid> Taken { get; } = [];
        public int Asked { get; set; }
        public IResult? Problem { get; set; }
        /// <summary>Not everything was looked at: another preview would find more.</summary>
        public bool More { get; set; }
        public TimeSpan Left => time - _since.Elapsed;
        public void Add(Planned change)
        {
            Changes.Add(change);
            Taken.UnionWith(change.Ids);
        }
    }

    /// <summary>The small model's words for these, or null (refused, unreached, empty, out of questions or time).</summary>
    private async Task<string?> AskAsync(Plan plan, string instructions, string given, int maxTokens)
    {
        if (plan.Asked >= MostAsked || plan.Left <= TimeSpan.Zero || plan.Problem is not null)
        {
            plan.More |= plan.Problem is null;
            return null;
        }
        plan.Asked++;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(plan.Ct);
        limit.CancelAfter(plan.Left);
        try
        {
            var asked = await model.AskAsync(plan.Me, given, instructions, "small", maxTokens, Tag, new ModelSource(SourceKind.Memory, name: "Compaction"), limit.Token);
            if (asked.Problem is not null)
            {
                // No model for them, or none that answers: no use asking again for the next. A rule's refusal is of this text alone.
                plan.Problem = asked.Unreached || asked.Model is null ? asked.Problem : null;
                return null;
            }
            return asked.Text?.Trim() is { Length: > 0 } text ? text : null;
        }
        catch (OperationCanceledException) when (!plan.Ct.IsCancellationRequested)
        {
            plan.More = true;
            return null;
        }
        catch (Exception ex) when (ex is ChatGatewayException or HttpRequestException)
        {
            plan.Problem = AuthEndpoints.Problem(502, "model", "The model did not answer: try again in a moment.");
            return null;
        }
    }

    private sealed record Scoped(string Words, string? Tag = null, string? Project = null, List<Guid>? Ids = null);

    private static (Scoped? Scope, string? Problem) ScopeOf(JsonElement asked, string store)
    {
        if (asked.ValueKind == JsonValueKind.Object && asked.TryGetProperty("ids", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            var ids = new List<Guid>();
            foreach (var id in list.EnumerateArray())
            {
                if (id.ValueKind != JsonValueKind.String || !Guid.TryParse(id.GetString(), out var known))
                {
                    return (null, "ids are Arena's own (a memory's or a skill's).");
                }
                ids.Add(known);
            }
            return ids.Count is 0 or > MostItems ? (null, $"ids: 1 to {MostItems} of them.") : (new Scoped("ids", Ids: ids), null);
        }
        var words = asked.ValueKind == JsonValueKind.String ? asked.GetString()!.Trim() : "";
        if (words == "all")
        {
            return (new Scoped("all"), null);
        }
        var (tag, project) = (Rest(words, "tag:"), Rest(words, "project:"));
        if ((tag ?? project) is null || words.Length > 400)
        {
            return (null, "The scope is \"all\", \"tag:X\", \"project:KEY\" or {\"ids\":[…]}.");
        }
        if (store == Compaction.Skills)
        {
            return (null, "Skills have no tags or projects here: compact all of them, or some by their ids.");
        }
        return tag is not null && !Memory.Kinds.Contains(tag)
            ? (null, $"Memories have no tags here; a tag is one of their kinds: {string.Join(", ", Memory.Kinds)}.")
            : (new Scoped(words, tag, project), null);
    }

    private static string? Rest(string words, string prefix) =>
        words.StartsWith(prefix, StringComparison.Ordinal) && words[prefix.Length..].Trim() is { Length: > 0 } rest ? rest : null;

    /// <summary>Why nothing is compacted for them: memory off (for everyone, or by them), or their processing restricted.</summary>
    private Task<IResult?> OffAsync(CompactOwner who, string store) => Task.FromResult(
        who.Me.ProcessingRestrictedAt is not null && !who.Company ? AuthEndpoints.Problem(409, "restricted", "Nothing is made of this person's data: they asked for its processing to be restricted.")
        : store == Compaction.Memories && !who.Company && !memories.On(who.Me) ? AuthEndpoints.Problem(409, "off", "Memory is off: turn it on to compact your memories.")
        : null);

    // ---- Memories

    /// <summary>The memories that may be compacted: theirs (never the company's, which carry their writer's id), or the company's; none pinned or proposed.</summary>
    private IQueryable<Memory> MemoriesOf(CompactOwner who) => db.Memories.Where(m => !m.Pinned && !m.Proposed
        && (who.Company ? m.Scope == Memory.Company : m.UserId == who.Me.Id && m.Scope != Memory.Company));

    private async Task<int> PlanMemoriesAsync(CompactOwner who, Scoped scope, string mode, int most, Plan plan)
    {
        var asked = MemoriesOf(who).AsNoTracking();
        asked = scope.Tag is { } kind ? asked.Where(m => m.Kind == kind) : scope.Project is { } key ? asked.Where(m => m.Scope == Memory.Project && m.ProjectKey == key)
            : scope.Ids is { } ids ? asked.Where(m => ids.Contains(m.Id)) : asked;
        var all = await asked.OrderBy(m => m.CreatedAt).ThenBy(m => m.Id).Take(most + 1).ToListAsync(plan.Ct);
        if (all.Count > most)
        {
            plan.More = true;
            all.RemoveAt(most);
        }
        var now = clock.GetUtcNow();
        if (mode != Compaction.Merge)
        {
            foreach (var m in all)
            {
                var why = m.ReplacedBy is not null ? "a newer memory replaced it"
                    : m.Uses == 0 && m.CreatedAt < now - MemoryGarden.NeverUsedFor ? "never read in six months"
                    : m.UsedAt is { } used && used < now - MemoryGarden.UnusedFor ? "not read for a year" : null;
                if (why is not null)
                {
                    plan.Add(new Planned(Drop, [m.Id], null, null, null, why, Tokens(m.Text), [Print(m)]));
                }
            }
        }
        var active = all.Where(m => m.ReplacedBy is null && !plan.Taken.Contains(m.Id)).ToList();
        if (mode != Compaction.Shrink)
        {
            // Of one writer, scope and project only; the same words first, which need no model.
            foreach (var place in active.GroupBy(m => (m.UserId, m.Scope, m.ProjectKey)))
            {
                foreach (var same in place.GroupBy(m => Memories.Key(m.Text)).Where(g => g.Count() > 1))
                {
                    var group = same.ToList();
                    Merged(plan, group, Survivor(group).Text, $"{group.Count} are the same words");
                }
                var words = place.Where(m => !plan.Taken.Contains(m.Id)).ToDictionary(m => m.Id, m => Memories.Words(m.Text));
                foreach (var m in place)
                {
                    if (plan.Taken.Contains(m.Id))
                    {
                        continue;
                    }
                    var group = place.Where(o => o.Id != m.Id && !plan.Taken.Contains(o.Id) && Same(m, o, words)).OrderBy(o => o.CreatedAt).Take(MemoryGarden.MostMerged - 1)
                        .Append(m).OrderBy(o => o.CreatedAt).ThenBy(o => o.Id).ToList();
                    if (group.Count > 1 && Words(await AskAsync(plan, MemoryGarden.MergeInstructions, string.Join('\n', group.Select(g => "- " + g.Text)), 300)) is { } text)
                    {
                        Merged(plan, group, text, $"{group.Count} say nearly the same");
                    }
                }
            }
        }
        if (mode != Compaction.Merge)
        {
            foreach (var m in active.Where(m => !plan.Taken.Contains(m.Id) && m.Text.Length > LongMemory).OrderByDescending(m => m.Text.Length))
            {
                if (Words(await AskAsync(plan, MemoryGarden.TightenInstructions, m.Text, 300)) is { } text && Tokens(text) < Tokens(m.Text))
                {
                    plan.Add(new Planned(Summarise, [m.Id], m.Id, text, null, $"{m.Text.Length} characters in {text.Length}", Tokens(m.Text) - Tokens(text), [Print(m)]));
                }
            }
        }
        return all.Sum(m => Tokens(m.Text));

        static Memory Survivor(List<Memory> group) => group.OrderByDescending(g => g.Uses).ThenByDescending(g => g.UpdatedAt).ThenBy(g => g.Id).First();
        static void Merged(Plan plan, List<Memory> group, string text, string reason)
        {
            var saves = group.Sum(g => Tokens(g.Text)) - Tokens(text);
            if (saves > 0)
            {
                plan.Add(new Planned(Compaction.Merge, [.. group.Select(g => g.Id)], Survivor(group).Id, text, null, reason, saves, [.. group.Select(Print)]));
            }
        }
        static bool Same(Memory a, Memory b, Dictionary<Guid, HashSet<string>> words) =>
            a.Embedding is { Length: > 0 } x && b.Embedding is { Length: > 0 } y && x.Length == y.Length
                ? Memories.Dot(x, y) >= Alike : Memories.WordScore(words[a.Id], words[b.Id]) >= WordsAlike;
        // The model's memory, as one is checked when it is kept.
        static string? Words(string? said)
        {
            if (said?.Trim('"') is not { } text)
            {
                return null;
            }
            var (words, problem) = Memories.Check(text.StartsWith("- ", StringComparison.Ordinal) ? text[2..] : text);
            return problem is null ? words : null;
        }
    }

    // ---- Skills

    internal const string MergeSkillsInstructions =
        "You tidy the skills an AI assistant follows: each is a set of instructions. The skills given do nearly the same. Write the one set of instructions " +
        "that does what they all do, in fewer words: keep every step, rule, name, number, command and file name; say a step they share once; where they " +
        "disagree, the last one wins. Keep every {{placeholder}} and $ARGUMENTS exactly as written. Markdown, in the language they are written in. Write only the instructions.";

    internal const string ShrinkSkillInstructions =
        "You tidy the skills an AI assistant follows. Write the instructions given in clearly fewer words: keep every step, rule, name, number, command and " +
        "file name; leave out what is said twice, and filler. Keep every {{placeholder}} and $ARGUMENTS exactly as written. Markdown, in the language it is " +
        "written in. Write only the instructions.";

    /// <summary>The skills that may be compacted: the person's own and only theirs (none shared), or the company's; none built in, a plugin's, proposed, held as unsafe or used by a code review.</summary>
    private async Task<List<Skill>> SkillsOfAsync(CompactOwner who, List<Guid>? ids, int most, CancellationToken ct)
    {
        var asked = db.Skills.AsNoTracking().Where(s => !s.BuiltIn && s.ServerId == null && !s.Proposed && s.ScanRecommendation != Skill.UnsafeScan
            && !db.CodeReviewTasks.Any(t => t.SkillIds.Contains(s.Id))
            && (who.Company ? s.UserId == null && s.Sharing == SkillSharing.Company : s.UserId == who.Me.Id && s.Sharing == SkillSharing.Personal));
        return await (ids is null ? asked : asked.Where(s => ids.Contains(s.Id))).OrderBy(s => s.CreatedAt).ThenBy(s => s.Id).Take(most).ToListAsync(ct);
    }

    private async Task<int> PlanSkillsAsync(CompactOwner who, Scoped scope, string mode, int most, Plan plan)
    {
        var all = await SkillsOfAsync(who, scope.Ids, most + 1, plan.Ct);
        if (all.Count > most)
        {
            plan.More = true;
            all.RemoveAt(most);
        }
        if (mode != Compaction.Shrink)
        {
            // One with files beside it stands on its own; two merge only when they take the same parameters.
            var plain = all.Where(s => SkillTransfer.FilesOf(s).Count == 0).ToList();
            var words = plain.ToDictionary(s => s.Id, s => Memories.Words($"{s.Title} {s.Description} {s.Instructions}"));
            var takes = plain.ToDictionary(s => s.Id, s => string.Join(',', SkillLibrary.ParametersOf(s).Select(p => p.Name).Order(StringComparer.Ordinal)));
            foreach (var s in plain)
            {
                if (plan.Taken.Contains(s.Id))
                {
                    continue;
                }
                var group = plain.Where(o => o.Id != s.Id && !plan.Taken.Contains(o.Id) && takes[o.Id] == takes[s.Id] && Memories.WordScore(words[s.Id], words[o.Id]) >= SkillsAlike)
                    .Take(MemoryGarden.MostMerged - 1).Append(s).OrderBy(o => o.UpdatedAt).ThenBy(o => o.Name, StringComparer.Ordinal).ToList();
                if (group.Count < 2 || group.Sum(g => g.Instructions.Length) > LongestSkill)
                {
                    continue;
                }
                // The newest stays: its name, its title and its parameters.
                var stays = group[^1];
                var body = group.Select(g => g.Instructions.Trim()).Distinct(StringComparer.Ordinal).Count() == 1 ? stays.Instructions
                    : Body(await AskAsync(plan, MergeSkillsInstructions, string.Join("\n\n", group.Select((g, i) => $"<skill number=\"{i + 1}\">\n{g.Instructions.Trim()}\n</skill>")), AnswerTokens(group)), group);
                var saves = body is null ? 0 : group.Sum(g => Tokens(g.Instructions)) - Tokens(body);
                if (saves > 0)
                {
                    plan.Add(new Planned(Compaction.Merge, [.. group.Select(g => g.Id)], stays.Id, body, Descriptions(group),
                        $"{string.Join(", ", group.Select(g => "/" + g.Name))} do nearly the same", saves, [.. group.Select(Print)]));
                }
            }
        }
        if (mode != Compaction.Merge)
        {
            foreach (var s in all.Where(s => !plan.Taken.Contains(s.Id) && s.Instructions.Length is > LongSkill and <= LongestSkill).OrderByDescending(s => s.Instructions.Length))
            {
                // Worth it only when clearly shorter.
                if (Body(await AskAsync(plan, ShrinkSkillInstructions, s.Instructions, AnswerTokens([s])), [s]) is { } body && body.Length <= s.Instructions.Length * 9 / 10)
                {
                    plan.Add(new Planned(Summarise, [s.Id], s.Id, body, null, $"/{s.Name}: {s.Instructions.Length:N0} characters in {body.Length:N0}", Tokens(s.Instructions) - Tokens(body), [Print(s)]));
                }
            }
        }
        return all.Sum(s => Tokens(s.Instructions));

        static int AnswerTokens(List<Skill> group) => Math.Clamp(group.Sum(g => Tokens(g.Instructions)) * 5 / 4, 400, 8_000);
    }

    /// <summary>When the one left is for: what each was for, the newest first, while it fits.</summary>
    private static string Descriptions(List<Skill> group)
    {
        var said = new List<string>();
        foreach (var d in Enumerable.Reverse(group).Select(g => g.Description.Trim()).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (said.Sum(s => s.Length + 1) + d.Length <= SkillLibrary.MaxDescription)
            {
                said.Add(d);
            }
        }
        return string.Join('\n', said);
    }

    /// <summary>The model's instructions, when they will do: as long as a skill may be, with every parameter, $ARGUMENTS and file of the originals, and no parameter of its own.</summary>
    private static string? Body(string? said, IReadOnlyList<Skill> from)
    {
        if (said is null)
        {
            return null;
        }
        var text = said.Trim();
        if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal) && text.IndexOf('\n', StringComparison.Ordinal) is var line and > 0)
        {
            text = text[(line + 1)..^3].Trim();
        }
        bool Says(Func<Skill, bool> was) => from.Any(was);
        return text.Length is > 0 and <= SkillLibrary.MaxText
            && SkillLibrary.Variables(text).ToHashSet(StringComparer.Ordinal).SetEquals(from.SelectMany(s => SkillLibrary.Variables(s.Instructions)))
            && text.Contains(SkillLibrary.Arguments, StringComparison.Ordinal) == Says(s => s.Instructions.Contains(SkillLibrary.Arguments, StringComparison.Ordinal))
            && from.SelectMany(s => SkillTransfer.FilesOf(s).Keys).Distinct(StringComparer.Ordinal)
                .All(f => !Says(s => s.Instructions.Contains(f, StringComparison.Ordinal)) || text.Contains(f, StringComparison.Ordinal))
            ? text : null;
    }

    // ---- Apply

    /// <summary>Makes the preview's changes (those chosen), once; what was changed or pinned since the preview is skipped.</summary>
    public async Task<IResult> ApplyAsync(CompactOwner who, string store, CompactApplyRequest body, CancellationToken ct)
    {
        if (await OffAsync(who, store) is { } off)
        {
            return off;
        }
        var now = clock.GetUtcNow();
        if (!Guid.TryParse(body.PreviewId, out var id) || await Of(who, store).AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.UserId == who.Me.Id, ct) is not { } preview)
        {
            return Gone("There is no such preview any more: make a new one.");
        }
        if (preview.AppliedAt is not null)
        {
            return AuthEndpoints.Problem(409, "applied", "This preview was applied already: make a new one.");
        }
        if (preview.ExpiresAt <= now)
        {
            return Gone("This preview is too old to apply: make a new one.");
        }
        var planned = JsonSerializer.Deserialize<List<Planned>>(preview.Changes, Json)!;
        var chosen = (body.Only ?? [.. Enumerable.Range(0, planned.Count)]).Distinct().Order().ToList();
        if (chosen.Count == 0 || chosen.Any(i => i < 0 || i >= planned.Count))
        {
            return AuthEndpoints.Problem(400, "only", planned.Count == 0 ? "The preview has no changes to apply." : $"Choose changes of the preview: 0 to {planned.Count - 1}.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Claimed first: of two applies at once (or of two replicas), one makes it.
        if (await db.Compactions.Where(c => c.Id == id && c.AppliedAt == null).ExecuteUpdateAsync(s => s.SetProperty(c => c.AppliedAt, now), ct) == 0)
        {
            return AuthEndpoints.Problem(409, "applied", "This preview was applied already: make a new one.");
        }
        var (made, skipped, saved, written, said) = (new List<Kept>(), new List<int>(), 0, new List<Memory>(), new List<Planned>());
        foreach (var i in chosen)
        {
            var kept = store == Compaction.Memories ? await MakeMemoryAsync(who, planned[i], now, written, ct) : await MakeSkillAsync(who, planned[i], now, ct);
            if (kept is null)
            {
                skipped.Add(i);
                continue;
            }
            made.Add(kept);
            // Which items became which: kept after the backup and its words are gone.
            said.Add(planned[i] with { Text = null, Description = null, Prints = [] });
            saved += planned[i].Saves;
        }
        if (made.Count == 0)
        {
            await tx.RollbackAsync(ct);
            return AuthEndpoints.Problem(409, "changed", "What this preview would change was changed since: make a new one.");
        }
        await db.SaveChangesAsync(ct);
        var (backup, until, backupJson, saidJson) = (Guid.CreateVersion7(), now + BackupFor, JsonSerializer.Serialize(made, Json), JsonSerializer.Serialize(said, Json));
        await db.Compactions.Where(c => c.Id == id).ExecuteUpdateAsync(s => s.SetProperty(c => c.BackupId, backup).SetProperty(c => c.BackupUntil, until).SetProperty(c => c.Backup, backupJson)
            .SetProperty(c => c.Applied, made.Count).SetProperty(c => c.SavedTokens, saved).SetProperty(c => c.Changes, saidJson), ct);
        await tx.CommitAsync(ct);
        // Counts alone: whose words they were is nobody else's to read.
        await audit.WriteAsync($"{store}.compact", who.Company ? "the company's" : who.Me.UserName, detail: $"{made.Count} changes, {saved} tokens saved", actor: who.Me);
        foreach (var m in written)
        {
            await memories.ReembedAsync(m, ct);
        }
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { applied = made.Count, backupId = backup, skipped, savedTokens = saved, undoUntil = until });
    }

    private static IResult Gone(string why) => AuthEndpoints.Problem(410, "gone", why);

    /// <summary>The change's memories, held for it, when each is still the owner's to change and as the preview saw it; else null.</summary>
    private async Task<List<Memory>?> HeldAsync(CompactOwner who, Planned change, CancellationToken ct)
    {
        Guid[] ids = [.. change.Ids];
        var rows = (await db.Memories.FromSql($"""SELECT * FROM memories WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR UPDATE""").ToListAsync(ct)).ToDictionary(m => m.Id);
        var found = change.Ids.Select(rows.GetValueOrDefault).OfType<Memory>().ToList();
        return found.Count == change.Ids.Count
            && found.All(m => !m.Pinned && !m.Proposed && (who.Company ? m.Scope == Memory.Company : m.UserId == who.Me.Id && m.Scope != Memory.Company))
            && found.Select(Print).SequenceEqual(change.Prints) ? found : null;
    }

    private async Task<Kept?> MakeMemoryAsync(CompactOwner who, Planned change, DateTimeOffset now, List<Memory> written, CancellationToken ct)
    {
        if (await HeldAsync(who, change, ct) is not { } items)
        {
            return null;
        }
        var was = items.Select(Whole).ToList();
        if (change.Into is not { } into)
        {
            db.Memories.RemoveRange(items);
            return new Kept(change.Kind, change.Reason, null, null, null, was);
        }
        var stays = items.Single(m => m.Id == into);
        (stays.Uses, stays.UsedAt, stays.UpdatedAt) = (items.Sum(m => m.Uses), items.Max(m => m.UsedAt), now);
        if (stays.Text != change.Text)
        {
            // Its vector is written again once the change is made (or by the upkeep, when the embedder is away).
            (stays.Text, stays.Embedding) = (change.Text!, null);
            written.Add(stays);
        }
        db.Memories.RemoveRange(items.Where(m => m.Id != into));
        return new Kept(change.Kind, change.Reason, into, Print(stays), change.Text, was);
    }

    private async Task<Kept?> MakeSkillAsync(CompactOwner who, Planned change, DateTimeOffset now, CancellationToken ct)
    {
        Guid[] ids = [.. change.Ids];
        await db.Database.ExecuteSqlAsync($"""SELECT 1 FROM skills WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR UPDATE""", ct);
        var mayChange = (await SkillsOfAsync(who, change.Ids, change.Ids.Count, ct)).ToDictionary(s => s.Id);
        if (mayChange.Count != change.Ids.Count || !change.Ids.Select(i => Print(mayChange[i])).SequenceEqual(change.Prints))
        {
            return null;
        }
        var items = await db.Skills.Where(s => ids.Contains(s.Id)).ToListAsync(ct);
        var was = change.Ids.Select(i => Whole(items.Single(s => s.Id == i))).ToList();
        var stays = items.Single(s => s.Id == change.Into);
        var gone = items.Where(s => s.Id != stays.Id).ToList();
        var goneIds = gone.Select(s => s.Id).ToList();
        // A skill's own history goes with it: kept here, to come back with it.
        var changes = (await db.SkillChanges.AsNoTracking().Where(c => goneIds.Contains(c.SkillId)).ToListAsync(ct)).Select(Whole).ToList();
        (stays.Instructions, stays.Description, stays.UpdatedAt) = (change.Text!, change.Description ?? stays.Description, now);
        stays.Version++;
        db.Skills.RemoveRange(gone);
        return new Kept(change.Kind, change.Reason, stays.Id, Print(stays), change.Text, was, changes);
    }

    /// <summary>A row as it is, every field but a memory's vector (written again when it is put back).</summary>
    private static JsonObject Whole<T>(T row)
    {
        var json = JsonSerializer.SerializeToNode(row, Json)!.AsObject();
        json.Remove("embedding");
        return json;
    }

    // ---- Undo

    /// <summary>
    /// Puts back what the backup kept: what was merged into another or dropped is there again, and the one that stayed says what it
    /// did, unless it was edited since. A change whose remaining item the person deleted since is not brought back: they forgot it.
    /// </summary>
    public async Task<IResult> UndoAsync(CompactOwner who, string store, CompactUndoRequest body, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (!Guid.TryParse(body.BackupId, out var id) || await Of(who, store).AsNoTracking().SingleOrDefaultAsync(c => c.BackupId == id, ct) is not { } done)
        {
            return Gone("There is no such backup any more.");
        }
        if (done.UndoneAt is not null)
        {
            return AuthEndpoints.Problem(409, "undone", "This was undone already.");
        }
        if (done.Backup is null || done.BackupUntil <= now)
        {
            return Gone("This backup is past its time.");
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.Compactions.Where(c => c.Id == done.Id && c.UndoneAt == null).ExecuteUpdateAsync(s => s.SetProperty(c => c.UndoneAt, now).SetProperty(c => c.Backup, (string?)null), ct) == 0)
        {
            return AuthEndpoints.Problem(409, "undone", "This was undone already.");
        }
        var restored = 0;
        foreach (var kept in JsonSerializer.Deserialize<List<Kept>>(done.Backup, Json)!)
        {
            restored += store == Compaction.Memories ? await BackMemoriesAsync(who, kept, now, ct) : await BackSkillsAsync(who, kept, now, ct);
            await db.SaveChangesAsync(ct);
        }
        if (restored == 0)
        {
            await tx.RollbackAsync(ct);
            return AuthEndpoints.Problem(409, "changed", "Nothing of it could be put back: it was edited or deleted since.");
        }
        await tx.CommitAsync(ct);
        await audit.WriteAsync($"{store}.compact.undo", who.Company ? "the company's" : who.Me.UserName, detail: $"{restored} put back", actor: who.Me);
        return Results.Ok(new { restored });
    }

    private async Task<int> BackMemoriesAsync(CompactOwner who, Kept kept, DateTimeOffset now, CancellationToken ct)
    {
        var was = kept.Items.Select(j => j.Deserialize<Memory>(Json)!).ToList();
        Guid[] ids = [.. was.Select(m => m.Id)];
        var there = (await db.Memories.FromSql($"""SELECT * FROM memories WHERE "Id" = ANY({ids}) FOR UPDATE""").ToListAsync(ct)).ToDictionary(m => m.Id);
        var restored = 0;
        if (kept.Into is { } into)
        {
            if (!there.TryGetValue(into, out var stays))
            {
                return 0;
            }
            if (Print(stays) == kept.After)
            {
                var before = was.Single(m => m.Id == into);
                // Read since as one: what it was read as the others' stays theirs.
                stays.Uses = Math.Max(0, stays.Uses - was.Where(m => m.Id != into).Sum(m => m.Uses));
                if (stays.Text != before.Text)
                {
                    (stays.Text, stays.Embedding) = (before.Text, null);
                }
                stays.UpdatedAt = now;
                restored++;
            }
        }
        foreach (var m in was.Where(m => !there.ContainsKey(m.Id)))
        {
            // The company's, whose writer is gone: the admin's who puts it back.
            m.UserId = !who.Company || await db.Users.AnyAsync(u => u.Id == m.UserId, ct) ? m.UserId : who.Me.Id;
            db.Memories.Add(m);
            restored++;
        }
        return restored;
    }

    private async Task<int> BackSkillsAsync(CompactOwner who, Kept kept, DateTimeOffset now, CancellationToken ct)
    {
        var was = kept.Items.Select(j => j.Deserialize<Skill>(Json)!).ToList();
        var ids = was.Select(s => s.Id).ToList();
        var there = await db.Skills.Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        if (!there.TryGetValue(kept.Into!.Value, out var stays))
        {
            return 0;
        }
        var restored = 0;
        if (Print(stays) == kept.After)
        {
            var before = was.Single(s => s.Id == stays.Id);
            (stays.Instructions, stays.Description, stays.UpdatedAt) = (before.Instructions, before.Description, now);
            stays.Version++;
            restored++;
        }
        foreach (var s in was.Where(s => !there.ContainsKey(s.Id)))
        {
            // Its slash name was given to another since: the next free one.
            var name = s.Name;
            for (var n = 2; await db.Skills.AnyAsync(x => x.UserId == s.UserId && x.ServerId == null && !x.BuiltIn && x.Name == name, ct); n++)
            {
                name = $"{s.Name[..Math.Min(s.Name.Length, SkillLibrary.MaxName - 4)]}-{n}";
            }
            (s.Name, s.ScanAllowedById) = (name, null);
            db.Skills.Add(s);
            restored++;
        }
        await db.SaveChangesAsync(ct);
        foreach (var c in (kept.Changes ?? []).Select(j => j.Deserialize<SkillChange>(Json)!))
        {
            if (!there.ContainsKey(c.SkillId) && await db.Users.AnyAsync(u => u.Id == c.UserId, ct))
            {
                db.SkillChanges.Add(c);
            }
        }
        return restored;
    }

    // ---- What was done

    /// <summary>The compactions done, the newest first: when, how much, which items by their ids, and for a person's own, the words.</summary>
    public async Task<IResult> ListAsync(CompactOwner who, string store, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var done = await Of(who, store).AsNoTracking().Where(c => c.AppliedAt != null).OrderByDescending(c => c.AppliedAt).Take(50).ToListAsync(ct);
        return Results.Ok(new { compactions = done.Select(c => Shown(c, now)) });
    }

    private static object Shown(Compaction c, DateTimeOffset now)
    {
        // The words while the backup holds them; which items became which, always.
        var words = c.Backup is null ? [] : JsonSerializer.Deserialize<List<Kept>>(c.Backup, Json)!;
        return new
        {
            backupId = c.BackupId, c.Mode, c.Scope, at = c.AppliedAt, c.Applied, c.SavedTokens, c.UndoneAt, undoUntil = c.BackupUntil,
            canUndo = c.UndoneAt is null && c.Backup is not null && c.BackupUntil > now,
            changes = JsonSerializer.Deserialize<List<Planned>>(c.Changes, Json)!.Select((k, i) => new
            {
                k.Kind, k.Reason, k.Ids, k.Into, after = words.ElementAtOrDefault(i)?.Text,
                before = (words.ElementAtOrDefault(i)?.Items ?? []).Select(x => new { id = x["id"]!.GetValue<Guid>(), name = x["name"]?.GetValue<string>(), text = (x["text"] ?? x["instructions"])!.GetValue<string>() }),
            }),
        };
    }

    /// <summary>People's compactions in numbers, for admins: how many, and the tokens saved. Never whose, never a word.</summary>
    public async Task<object> TotalsAsync(string store, CancellationToken ct)
    {
        var of = db.Compactions.Where(c => c.Store == store && !c.Company && c.AppliedAt != null);
        return new
        {
            people = await of.Select(c => c.UserId).Distinct().CountAsync(ct), applied = await of.CountAsync(ct), undone = await of.CountAsync(c => c.UndoneAt != null, ct),
            changes = await of.SumAsync(c => c.Applied, ct), savedTokens = await of.Where(c => c.UndoneAt == null).SumAsync(c => (long)c.SavedTokens, ct),
        };
    }

    /// <summary>Previews past their time go; a backup past its time lets go of the words (what was done stays, in numbers). How many rows.</summary>
    public static async Task<int> SweepAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct) =>
        await db.Compactions.Where(c => c.AppliedAt == null && c.ExpiresAt <= now).ExecuteDeleteAsync(ct)
        + await db.Compactions.Where(c => c.Backup != null && c.BackupUntil <= now).ExecuteUpdateAsync(s => s.SetProperty(c => c.Backup, (string?)null), ct);
}
