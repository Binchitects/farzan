// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using Llm.Api.Access;
using Llm.Core.Access;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Quality;

/// <summary>
/// Model use: every request to a model, read from the ledger, with who or what it was for (<see cref="ModelSource"/>). What was
/// asked and answered is never here, nor an error's words (they may repeat them), nor a chat's title, nor a key: the
/// numbers, the source and a link to it, for those who may open it.
/// </summary>
public sealed class ModelUse(AppDbContext db, AccessService access, TimeProvider clock)
{
    /// <summary>The most rows a page carries.</summary>
    public const int Page = 50;

    /// <summary>How far back a search goes when it names no start.</summary>
    private static readonly TimeSpan Usual = TimeSpan.FromDays(7);

    public static readonly IReadOnlyList<string> Statuses = [GatewayRequest.Done, GatewayRequest.Failed, GatewayRequest.Stopped, GatewayRequest.Refused, GatewayRequest.Cached];

    /// <param name="Kind">A kind's text (<see cref="SourceKinds.All"/>).</param>
    /// <param name="Name">The agent's or automation's name, whole.</param>
    /// <param name="Before">The last row's time and id, as the page before gave it in "next".</param>
    public sealed record Filter(string? Kind = null, string? Name = null, string? Model = null, string? Status = null, DateTimeOffset? From = null, DateTimeOffset? To = null,
        string? Before = null)
    {
        /// <summary>What is wrong with it, in a sentence; null when nothing is.</summary>
        public string? Problem => Kind is { Length: > 0 } && SourceKinds.Find(Kind) is null ? $"There is no kind of source \"{ModelSource.Clean(Kind, 40)}\"."
            : Status is { Length: > 0 } && !Statuses.Contains(Status) ? $"A request is {string.Join(", ", Statuses)}."
            : Before is { Length: > 0 } && Cursor(Before) is null ? "The next page's mark is not one this gave."
            : From > To ? "The time starts after it ends." : null;
    }

    public sealed record Who(Guid Id, string? UserName, string? DisplayName);

    /// <param name="To">An address in the app.</param>
    public sealed record SourceLink(string To, string Label);

    /// <param name="Kind">The source's kind, as <see cref="SourceKinds.Text"/> says it.</param>
    /// <param name="Call">chat, embedding, rerank, image…</param>
    /// <param name="Refusal">Why it was refused, as a word (rpm, budget, safeguards…).</param>
    /// <param name="SourceSent">False for a key's request that said nothing of what it is for.</param>
    /// <param name="Memories">The company memories it was given, by their ids: who may read one finds it by its id.</param>
    public sealed record Row(Guid Id, DateTimeOffset At, Who? Person, string Kind, string Name, string Ref, bool SourceSent, string Call, string Surface, string Model, string? FallbackFrom,
        int PromptTokens, int CachedTokens, int CompletionTokens, bool Estimated, decimal Cost, int DurationMs, int? FirstTokenMs, string Status, int HttpStatus, string? Refusal,
        SourceLink? Link, IReadOnlyList<string> Memories);

    public sealed record KindUse(string Kind, int Requests, long Tokens, decimal Cost);

    public sealed record Totals(int Requests, int Failed, long PromptTokens, long CompletionTokens, decimal Cost, IReadOnlyList<KindUse> Kinds);

    /// <param name="Blind">Requests of the viewer's own comparisons they have not voted on yet, left out of everything here: their model or cost would tell which answer is whose.</param>
    public sealed record Result(IReadOnlyList<Row> Items, string? Next, Totals? Totals, int Blind);

    /// <summary>The app's own rows of a person: by their account, or by their email for a line written before accounts were kept in it.</summary>
    public static IQueryable<GatewayRequest> Of(IQueryable<GatewayRequest> rows, AppUser person)
    {
        var (id, email) = (person.Id, person.Email?.ToLowerInvariant());
        return rows.Where(r => r.UserId == id || (r.UserId == null && email != null && r.Person == email));
    }

    /// <summary>
    /// What an agent's chats asked of models, whoever had them. By the chats, not the name: a name changes, and two agents may
    /// have one. A key's requests are left out: what they say of themselves is their caller's word. A chat deleted since is
    /// no longer in it (nor one only hidden, for a legal hold: that is not to be seen here); one moved to another agent is that agent's.
    /// </summary>
    public IQueryable<GatewayRequest> OfAgent(Guid assistant) =>
        db.GatewayRequests.Where(r => r.KeyHash == null && r.SourceRef != "" && db.Conversations.Where(c => c.AssistantId == assistant).Select(c => c.Id.ToString()).Contains(r.SourceRef));

    /// <summary>What an automation's runs asked of models, by the runs (see <see cref="OfAgent"/>).</summary>
    public IQueryable<GatewayRequest> OfAutomation(Guid workflow) =>
        db.GatewayRequests.Where(r => r.KeyHash == null && r.SourceRef != "" && db.WorkflowRuns.Where(w => w.WorkflowId == workflow).Select(w => w.Id.ToString()).Contains(r.SourceRef));

    /// <summary>A page of these rows, newest first, and with the first page what they come to.</summary>
    /// <param name="rows">Those the viewer may see: this does not decide it.</param>
    /// <param name="people">Say whose each row is (a reviewer's view).</param>
    public async Task<Result> ReadAsync(IQueryable<GatewayRequest> rows, Filter filter, AppUser viewer, bool people, CancellationToken ct)
    {
        var end = filter.To ?? clock.GetUtcNow().AddMinutes(1);
        var start = filter.From ?? end - Usual;
        rows = rows.AsNoTracking().Where(r => r.StartedAt >= start && r.StartedAt < end);
        // Counted before the filters: a filter by model must not tell it either.
        var me = viewer.Id;
        var unvoted = db.ArenaMatches.Where(m => m.UserId == me && m.Vote == null && m.ConversationId != null);
        var blind = 0;
        if (await unvoted.AnyAsync(ct))
        {
            blind = await rows.CountAsync(r => r.UserId == me && unvoted.Any(m => m.ConversationId.ToString() == r.SourceRef && m.CreatedAt <= r.StartedAt), ct);
            rows = rows.Where(r => r.UserId != me || !unvoted.Any(m => m.ConversationId.ToString() == r.SourceRef && m.CreatedAt <= r.StartedAt));
        }
        if (SourceKinds.Find(filter.Kind) is { } kind)
        {
            rows = rows.Where(r => r.SourceKind == kind);
        }
        if (filter.Name?.Trim() is { Length: > 0 } name)
        {
            rows = rows.Where(r => r.SourceName == name);
        }
        if (filter.Model?.Trim() is { Length: > 0 } model)
        {
            rows = rows.Where(r => r.Model == model);
        }
        if (filter.Status is { Length: > 0 } status)
        {
            rows = rows.Where(r => r.Status == status);
        }
        var page = rows;
        if (Cursor(filter.Before) is var (at, last))
        {
            page = page.Where(r => r.StartedAt < at || (r.StartedAt == at && r.Id.CompareTo(last) < 0));
        }
        var found = await page.OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Take(Page + 1).ToListAsync(ct);
        var more = found.Count > Page;
        found = [.. found.Take(Page)];
        var ids = people ? found.Select(r => r.UserId).OfType<Guid>().Distinct().ToList() : [];
        var names = ids.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new Who(u.Id, u.UserName, u.DisplayName)).ToDictionaryAsync(u => u.Id, ct);
        var links = await LinksAsync(found, viewer, ct);
        return new Result([.. found.Select(r => new Row(r.Id, r.StartedAt, r.UserId is { } u ? names.GetValueOrDefault(u) : null, r.SourceKind.Text(), r.SourceName, r.SourceRef,
                r.SourceKind != SourceKind.ApiKey || r.SourceRef.Length > 0 || r.SourceName.Length > 0, r.Call, r.Surface, r.Model, r.FallbackFrom, r.PromptTokens, r.CachedTokens,
                r.CompletionTokens, r.UsageEstimated, r.Cost, r.DurationMs, r.FirstTokenAt is { } first ? (int)Math.Max(0, (first - r.StartedAt).TotalMilliseconds) : null, r.Status,
                r.HttpStatus, r.Refusal, links.GetValueOrDefault(r.Id), r.SourceMemories))],
            more ? $"{found[^1].StartedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)}_{found[^1].Id:N}" : null, string.IsNullOrEmpty(filter.Before) ? await TotalsAsync(rows, ct) : null, blind);
    }

    /// <summary>What these rows come to, and by kind, the dearest first (then the busiest).</summary>
    private static async Task<Totals> TotalsAsync(IQueryable<GatewayRequest> rows, CancellationToken ct)
    {
        var kinds = await rows.GroupBy(r => r.SourceKind).Select(g => new
        {
            Kind = g.Key, Requests = g.Count(), Failed = g.Count(r => r.Status == GatewayRequest.Failed), Prompt = g.Sum(r => (long)r.PromptTokens), Completion = g.Sum(r => (long)r.CompletionTokens),
            Cost = g.Sum(r => r.Cost),
        }).ToListAsync(ct);
        return new Totals(kinds.Sum(k => k.Requests), kinds.Sum(k => k.Failed), kinds.Sum(k => k.Prompt), kinds.Sum(k => k.Completion), kinds.Sum(k => k.Cost),
            [.. kinds.OrderByDescending(k => k.Cost).ThenByDescending(k => k.Requests).Select(k => new KindUse(k.Kind.Text(), k.Requests, k.Prompt + k.Completion, k.Cost))]);
    }

    private static (DateTimeOffset At, Guid Last)? Cursor(string? before) =>
        before?.Split('_') is [var ticks, var id] && long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var t) && t <= DateTimeOffset.MaxValue.UtcTicks
            && Guid.TryParseExact(id, "N", out var g) ? (new DateTimeOffset(t, TimeSpan.Zero), g) : null;

    /// <summary>
    /// Each row's way to what it was part of, when this viewer may open it there: a chat, a run, a review, a benchmark. What they
    /// may not open has no link; a reviewer gets another person's chat in the request log, where looking at it is audited.
    /// </summary>
    private async Task<Dictionary<Guid, SourceLink>> LinksAsync(List<GatewayRequest> rows, AppUser viewer, CancellationToken ct)
    {
        var links = new Dictionary<Guid, SourceLink>();
        var refs = new Dictionary<Guid, Guid>();
        foreach (var r in rows)
        {
            // A key's request: the chat its tags named, which the ledger checked; else Code Arena's "session/job", whose session may be the chat.
            if (r.KeyHash is not null && r.ConversationId is { } chat)
            {
                refs[r.Id] = chat;
            }
            else if (Guid.TryParse(r.SourceRef.Split('/')[0], out var id))
            {
                refs[r.Id] = id;
            }
        }
        if (refs.Count == 0)
        {
            return links;
        }
        var member = await access.MembershipAsync(viewer, ct);
        var me = viewer.Id;
        void Link(IEnumerable<GatewayRequest> of, IReadOnlyDictionary<Guid, SourceLink> to)
        {
            foreach (var r in of)
            {
                if (refs.TryGetValue(r.Id, out var at) && to.TryGetValue(at, out var link))
                {
                    links.TryAdd(r.Id, link);
                }
            }
        }
        List<Guid> Asked(params SourceKind[] kinds) => [.. rows.Where(r => r.KeyHash is null && kinds.Contains(r.SourceKind) && refs.ContainsKey(r.Id)).Select(r => refs[r.Id]).Distinct()];
        IEnumerable<GatewayRequest> OfKind(params SourceKind[] kinds) => rows.Where(r => r.KeyHash is null && kinds.Contains(r.SourceKind));

        SourceKind[] runs = [SourceKind.Automation, SourceKind.Workflow, SourceKind.Agent, SourceKind.SubAgent, SourceKind.Memory, SourceKind.EmbeddingBuild, SourceKind.Rerank];
        if (Asked(runs) is { Count: > 0 } ran)
        {
            Link(OfKind(runs), await db.WorkflowRuns.AsNoTracking().Where(w => ran.Contains(w.Id)).Join(db.Workflows.Where(w => w.OwnerId == me), r => r.WorkflowId, w => w.Id, (r, w) => new { r.Id, Workflow = w.Id })
                .ToDictionaryAsync(r => r.Id, r => new SourceLink($"/studio/{r.Workflow}?run={r.Id}", "The run"), ct));
            if (member.Has(Permissions.ToolsManage))
            {
                Link(OfKind(SourceKind.Automation), await db.Pipelines.AsNoTracking().Where(p => ran.Contains(p.Id)).Select(p => p.Id)
                    .ToDictionaryAsync(p => p, p => new SourceLink($"/admin/pipelines/{p}", "The pipeline"), ct));
            }
        }
        if (Asked(SourceKind.Review) is { Count: > 0 } reviews)
        {
            var all = member.Has(Permissions.ReviewsAdmin);
            var to = new Dictionary<Guid, SourceLink>();
            void Add(IEnumerable<Guid> ids, string path, string label)
            {
                foreach (var id in ids)
                {
                    to[id] = new SourceLink(path + id, label);
                }
            }
            Add(await db.CodeReviews.AsNoTracking().Where(x => reviews.Contains(x.Id) && (all || x.UserId == me)).Select(x => x.Id).ToListAsync(ct), "/code/reviews/", "The review");
            Add(await db.CodeReviewBatches.AsNoTracking().Where(x => reviews.Contains(x.Id) && (all || x.UserId == me)).Select(x => x.Id).ToListAsync(ct), "/code/reviews/batches/", "The reviews");
            Add(await db.SecurityScans.AsNoTracking().Where(x => reviews.Contains(x.Id) && (all || x.UserId == me)).Select(x => x.Id).ToListAsync(ct), "/code-review/scans/", "The review");
            Add(await db.CodeReviewRuns.AsNoTracking().Where(x => reviews.Contains(x.Id) && (all || x.UserId == me)).Select(x => x.Id).ToListAsync(ct), "/code-review/runs/", "The review");
            // The look across a run's repositories is asked in its batch's name.
            foreach (var x in await db.CodeReviewRuns.AsNoTracking().Where(x => x.BatchId != null && reviews.Contains(x.BatchId.Value) && (all || x.UserId == me)).Select(x => new { x.Id, Batch = x.BatchId!.Value }).ToListAsync(ct))
            {
                to[x.Batch] = new SourceLink($"/code-review/runs/{x.Id}", "The reviews");
            }
            Link(OfKind(SourceKind.Review), to);
        }
        if (Asked(SourceKind.Agent) is { Count: > 0 } agents)
        {
            Link(OfKind(SourceKind.Agent), await db.CodeFixes.AsNoTracking().Where(f => agents.Contains(f.Id) && f.UserId == me).Select(f => f.Id)
                .ToDictionaryAsync(f => f, f => new SourceLink($"/code/fixes/{f}", "The fix"), ct));
        }
        if (member.Has(Permissions.ModelsManage))
        {
            Link(OfKind(SourceKind.Benchmark, SourceKind.LoadTest), refs.Values.Distinct().ToDictionary(x => x, _ => new SourceLink("/admin/benchmarks", "Benchmarks")));
        }
        if (Asked(SourceKind.App) is { Count: > 0 } apps)
        {
            Link(OfKind(SourceKind.App).Where(r => r.UserId == me), await db.Apps.AsNoTracking().Where(a => apps.Contains(a.Id)).Select(a => a.Id)
                .ToDictionaryAsync(a => a, a => new SourceLink($"/apps/{a}", "The app"), ct));
        }
        if (Asked(SourceKind.Meeting) is { Count: > 0 } meetings)
        {
            Link(OfKind(SourceKind.Meeting), await db.Meetings.AsNoTracking().Where(m => meetings.Contains(m.Id) && m.UserId == me).Select(m => m.Id)
                .ToDictionaryAsync(m => m, m => new SourceLink($"/meetings/{m}", "The meeting"), ct));
        }
        if (Asked(SourceKind.Panel) is { Count: > 0 } panels)
        {
            Link(OfKind(SourceKind.Panel), await db.Panels.AsNoTracking().Where(x => panels.Contains(x.Id) && x.UserId == me).Select(x => new { x.Id, x.ConversationId })
                .ToDictionaryAsync(x => x.Id, x => new SourceLink($"/chat/{x.ConversationId}", "The chat"), ct));
        }
        if (Asked(SourceKind.Media) is { Count: > 0 } media)
        {
            Link(OfKind(SourceKind.Media), await db.MediaGraphRuns.AsNoTracking().Where(x => media.Contains(x.Id) && x.OwnerId == me).Select(x => new { x.Id, x.GraphId })
                .ToDictionaryAsync(x => x.Id, x => new SourceLink($"/media/graphs/{x.GraphId}", "The graph"), ct));
            Link(OfKind(SourceKind.Media), await db.MediaJobs.AsNoTracking().Where(x => media.Contains(x.Id) && x.OwnerId == me).Select(x => x.Id)
                .ToDictionaryAsync(x => x, _ => new SourceLink("/media/gallery", "The gallery"), ct));
        }
        // What is left may be a chat's: its own kinds, and the work done for it (a summary, a claim checked, its files' vectors). A
        // key's request names a chat only as its caller says, so it links to one only when it is that person's own.
        var rest = rows.Where(r => !links.ContainsKey(r.Id) && refs.ContainsKey(r.Id)).ToList();
        var chats = rest.Select(r => refs[r.Id]).Distinct().ToList();
        if (chats.Count > 0)
        {
            var reviewer = member.Has(Permissions.RequestsReview);
            var known = await db.Conversations.IgnoreQueryFilters().AsNoTracking().Where(c => chats.Contains(c.Id)).Select(c => new { c.Id, c.UserId, Gone = c.DeletedAt != null }).ToDictionaryAsync(c => c.Id, ct);
            foreach (var r in rest)
            {
                if (!known.TryGetValue(refs[r.Id], out var c) || (r.KeyHash is not null && r.UserId != c.UserId))
                {
                    continue;
                }
                if (c.UserId == me && !c.Gone)
                {
                    links[r.Id] = new SourceLink($"/chat/{c.Id}", "The chat");
                }
                else if (reviewer)
                {
                    links[r.Id] = new SourceLink($"/admin/requests?run={c.Id}", "In the log");
                }
            }
        }
        return links;
    }
}
