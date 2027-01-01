// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Code.Business;
using Llm.Api.Identity;
using Llm.Api.Notifications;
using Llm.Api.Projects;
using Llm.Core.Access;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Llm.Api.Company;

/// <summary>What is shared, as its caller says it.</summary>
/// <param name="Project">With scope project: an Arena project's id, or a repository (host/group/name).</param>
/// <param name="Team">With scope team: the group's id or name; empty when the person is in one group only.</param>
/// <param name="Agent">The agent that shares it; empty: the person does.</param>
public sealed record CompanyShare(string? Text, IReadOnlyList<string>? Tags = null, string? Scope = null, string? Project = null, string? SourceId = null, string? Agent = null, string? Team = null);

/// <summary>What came of sharing: the item, or what refused it ("secret" or "policy") and why, in words that never repeat a secret.</summary>
public sealed record CompanyShared(CompanyMemory? Item, string? Blocked = null, string? Why = null);

/// <summary>An approved item with who wrote and approved it.</summary>
public sealed record CompanyRead(CompanyMemory Item, string Author, string ApprovedBy);

/// <summary>
/// The company's memory: what people and their agents propose, and, once an admin approved it, what the others of its scope
/// read. Every reader goes through <see cref="ReadableAsync"/>: Code Arena's list, the page's search, the chat's tool. It
/// works out who may read what from the server's own facts (groups, projects, the code host), never from what a caller says.
/// </summary>
public sealed partial class CompanyMemories(AppDbContext db, AccessService access, CoreIntelMcp coreIntel, BusinessMap repositories, IConfiguration config, Audit audit, Notifier notifier, TimeProvider clock)
{
    /// <summary>Most undecided ones a person has at once: the queue is read by people.</summary>
    public const int MostWaiting = 200;
    public const int MostFound = 10;
    /// <summary>A page of Code Arena's list, which follows twenty of them.</summary>
    public const int Page = 200;

    public const string Secret = "secret", ByPolicy = "policy";

    /// <summary>The policy; off until an admin sets one.</summary>
    public async Task<CompanyMemoryPolicy> PolicyAsync(CancellationToken ct) =>
        await db.CompanyMemoryPolicies.AsNoTracking().SingleOrDefaultAsync(p => p.Id == CompanyMemoryPolicy.TheOne, ct) ?? new CompanyMemoryPolicy();

    // ── Reading ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The approved items this person may read now; none when it is off for the company, for them or for the agent.
    /// </summary>
    /// <param name="project">Only what is about no project, and this one (an Arena project's id, or a repository); null: every Arena project of theirs.</param>
    public async Task<IQueryable<CompanyMemory>> ReadableAsync(AppUser me, string? project, string? agent, CancellationToken ct)
    {
        var policy = await PolicyAsync(ct);
        var member = await access.MembershipAsync(me, ct);
        if (policy.Mode == CompanyMemoryPolicy.Off || me.CompanyMemoryOff || !member.Has(Permissions.CompanyMemoryRead) || AgentOff(policy, agent))
        {
            return db.CompanyMemories.AsNoTracking().Where(_ => false);
        }
        var groups = member.Groups.ToList();
        var projects = ProjectAccess.Visible(db, me.Id, member);
        var repository = "";
        if (!string.IsNullOrWhiteSpace(project))
        {
            if (Guid.TryParse(project, out var id))
            {
                projects = projects.Where(p => p.Id == id);
            }
            else
            {
                projects = projects.Where(_ => false);
                repository = Repository(project) is { } key && await MayReadAsync(me, key, ct) ? key : "";
            }
        }
        return Within(db.CompanyMemories.AsNoTracking().Where(m => m.State == CompanyMemory.Approved
            && (m.Scope == CompanyMemory.Person
                || (m.Scope == CompanyMemory.Team && m.GroupId != null && groups.Contains(m.GroupId.Value))
                || (m.Scope == CompanyMemory.Project && m.ProjectId != null && projects.Any(p => p.Id == m.ProjectId))
                || (m.Scope == CompanyMemory.Project && repository != "" && m.Repository == repository))), policy);
    }

    /// <summary>What a limited policy lets through, of those to take and of those to serve alike; the other modes let all.</summary>
    public static IQueryable<CompanyMemory> Within(IQueryable<CompanyMemory> items, CompanyMemoryPolicy policy)
    {
        if (policy.Mode != CompanyMemoryPolicy.Limited)
        {
            return items;
        }
        var (scopes, groups, projects, repos, tags) = (policy.Scopes, policy.Groups, policy.Projects, policy.Repositories, policy.Tags);
        items = items.Where(m => scopes.Contains(m.Scope));
        if (groups.Length > 0)
        {
            items = items.Where(m => m.Scope != CompanyMemory.Team || (m.GroupId != null && groups.Contains(m.GroupId.Value)));
        }
        if (projects.Length + repos.Length > 0)
        {
            items = items.Where(m => m.Scope != CompanyMemory.Project || (m.ProjectId != null && projects.Contains(m.ProjectId.Value)) || (m.Repository != "" && repos.Contains(m.Repository)));
        }
        if (tags.Length > 0)
        {
            items = items.Where(m => m.Tags.Length > 0 && m.Tags.All(t => tags.Contains(t)));
        }
        return items;
    }

    /// <summary>A page of what the person may read, the first approved first, so that one approved meanwhile comes at the end.</summary>
    /// <param name="since">Those approved then or after.</param>
    public async Task<(List<CompanyRead> Items, string? Next)> PageAsync(AppUser me, string? project, DateTimeOffset? since, (DateTimeOffset At, string Id)? cursor, string? agent, int take, CancellationToken ct)
    {
        var items = await ReadableAsync(me, project, agent, ct);
        if (since is { } from)
        {
            items = items.Where(m => m.DecidedAt >= from);
        }
        if (cursor is var (at, last))
        {
            items = items.Where(m => m.DecidedAt > at || (m.DecidedAt == at && m.Id.CompareTo(last) > 0));
        }
        var found = await items.OrderBy(m => m.DecidedAt).ThenBy(m => m.Id).Take(take + 1).ToListAsync(ct);
        var more = found.Count > take;
        found = [.. found.Take(take)];
        return (await NamedAsync(found, ct), more ? Mark(found[^1]) : null);
    }

    /// <summary>Those that share words with the question, the nearest first; the newest when it is empty.</summary>
    public async Task<List<CompanyRead>> SearchAsync(AppUser me, string? query, string? project, string? agent, int take, CancellationToken ct)
    {
        var items = await ReadableAsync(me, project, agent, ct);
        var words = Word().Matches(query ?? "").Select(w => w.Value.ToLowerInvariant()).Distinct().Take(24).ToList();
        if (words.Count == 0)
        {
            return await NamedAsync(string.IsNullOrWhiteSpace(query) ? await items.OrderByDescending(m => m.DecidedAt).ThenBy(m => m.Id).Take(take).ToListAsync(ct) : [], ct);
        }
        var any = string.Join(" | ", words);
        var found = await items
            .Where(m => EF.Functions.ToTsVector(CompanyMemory.SearchWords, m.Text).Matches(EF.Functions.ToTsQuery(CompanyMemory.SearchWords, any)) || m.Tags.Any(t => words.Contains(t)))
            .OrderByDescending(m => EF.Functions.ToTsVector(CompanyMemory.SearchWords, m.Text).Rank(EF.Functions.ToTsQuery(CompanyMemory.SearchWords, any))).ThenByDescending(m => m.DecidedAt)
            .Take(take).ToListAsync(ct);
        return await NamedAsync(found, ct);
    }

    /// <summary>Of these ids, those of approved items, for the ledger: a made-up one, or one no longer served, is not kept.</summary>
    public async Task<string[]> KnownAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0 || (await PolicyAsync(ct)).Mode == CompanyMemoryPolicy.Off)
        {
            return [];
        }
        var known = await db.CompanyMemories.AsNoTracking().Where(m => m.State == CompanyMemory.Approved && ids.Contains(m.Id)).Select(m => m.Id).ToListAsync(ct);
        return [.. ids.Where(known.Contains)];
    }

    /// <summary>A person's own, every state, the newest first.</summary>
    public Task<List<CompanyMemory>> MineAsync(AppUser me, CancellationToken ct) =>
        db.CompanyMemories.AsNoTracking().Where(m => m.AuthorId == me.Id).OrderByDescending(m => m.UpdatedAt).ThenBy(m => m.Id).ToListAsync(ct);

    public async Task<List<CompanyRead>> NamedAsync(List<CompanyMemory> items, CancellationToken ct)
    {
        var ids = items.SelectMany(m => new[] { m.AuthorId, m.DecidedById }).OfType<Guid>().Distinct().ToList();
        var names = ids.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => string.IsNullOrWhiteSpace(u.DisplayName) ? u.UserName! : u.DisplayName, ct);
        string Name(Guid? id) => id is { } i ? names.GetValueOrDefault(i, "") : "";
        return [.. items.Select(m => new CompanyRead(m, Name(m.AuthorId), Name(m.DecidedById)))];
    }

    // ── What a person may do ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Whether the person, and their agents, may share now.</summary>
    public async Task<(bool Share, bool AgentShare)> MayShareAsync(AppUser me, CompanyMemoryPolicy policy, CancellationToken ct)
    {
        var share = policy.Mode != CompanyMemoryPolicy.Off && me.CompanyMemoryShare && me.ProcessingRestrictedAt is null && await access.MayAsync(me, Permissions.CompanyMemoryShare, ct);
        return (share, share && me.CompanyMemoryAgents);
    }

    public static bool AgentOff(CompanyMemoryPolicy policy, string? agent) =>
        agent?.Trim() is { Length: > 0 } name && policy.AgentsOff.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Proposes a memory for the company: kept as proposed, read by nobody but its author and the reviewers until one approves
    /// it. The same source of the same person is the same item: changed words make it a proposal again.
    /// </summary>
    public async Task<CompanyShared> ShareAsync(AppUser me, CompanyShare share, string from, CancellationToken ct)
    {
        var policy = await PolicyAsync(ct);
        if (policy.Mode == CompanyMemoryPolicy.Off)
        {
            return Refused("The company's memory is off.");
        }
        var agent = ModelSource.Clean(share.Agent, 2000);
        var (may, agents) = await MayShareAsync(me, policy, ct);
        if (!may)
        {
            return Refused(me.ProcessingRestrictedAt is not null ? "The processing of your data is restricted: nothing of yours is shared."
                : !await access.MayAsync(me, Permissions.CompanyMemoryShare, ct) ? "Sharing with the company is not among what you may do: ask an admin."
                : "Sharing with the company is off for you: turn it on in Arena, Memory, The company's memory.");
        }
        if (agent.Length > 0 && !agents)
        {
            return Refused("Your agents may not share with the company: turn it on in Arena, Memory, The company's memory.");
        }
        if (AgentOff(policy, agent))
        {
            return Refused("An admin turned the company's memory off for this agent.");
        }
        var (words, refused) = await WordsAsync(me, policy, share.Text, share.Tags, [share.Project, share.SourceId, share.Team, agent], ct);
        if (refused is not null)
        {
            return refused;
        }
        var source = ModelSource.Clean(share.SourceId, CompanyMemory.MostSourceId + 1);
        if (source.Length > CompanyMemory.MostSourceId)
        {
            return Refused($"A source's id is at most {CompanyMemory.MostSourceId} characters.");
        }
        var item = new CompanyMemory { Id = NewId(), AuthorId = me.Id, Text = words!.Value.Text, Tags = words.Value.Tags, SourceId = source, From = from, Agent = ModelSource.Clean(agent, ModelSource.MostName) };
        if (await PlaceAsync(me, item, share, ct) is { } nowhere)
        {
            return Refused(nowhere);
        }
        if (Outside(item, policy) is { } outside)
        {
            return Refused(outside);
        }
        for (var attempt = 1; ; attempt++)
        {
            var now = clock.GetUtcNow();
            var known = source.Length == 0 ? null : await db.CompanyMemories.SingleOrDefaultAsync(m => m.AuthorId == me.Id && m.SourceId == source, ct);
            if (known is not null && Same(known, item) && known.State != CompanyMemory.Private)
            {
                // Said already, and decided already if it was: saying it again asks nobody again.
                return new CompanyShared(known);
            }
            if (await db.CompanyMemories.CountAsync(m => m.AuthorId == me.Id && m.State == CompanyMemory.Proposed, ct) >= MostWaiting)
            {
                return Refused($"{MostWaiting} of yours wait for an admin already.");
            }
            if (known is null)
            {
                (item.ProposedAt, item.UpdatedAt) = (now, now);
                db.CompanyMemories.Add(item);
            }
            else
            {
                (known.Text, known.Tags, known.Scope, known.GroupId, known.ProjectId, known.Repository, known.From, known.Agent) =
                    (item.Text, item.Tags, item.Scope, item.GroupId, item.ProjectId, item.Repository, item.From, item.Agent);
                Propose(known, now);
            }
            try
            {
                await db.SaveChangesAsync(ct);
                await ProposedAsync(me, known ?? item, ct);
                return new CompanyShared(known ?? item);
            }
            catch (DbUpdateException ex) when (attempt < 3 && (ex is DbUpdateConcurrencyException || ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }))
            {
                // Shared twice at once, or decided meanwhile: read what is there now.
                db.ChangeTracker.Clear();
            }
        }
    }

    /// <summary>The author changes their own: a proposal again, served to nobody until it is approved as it is now.</summary>
    public async Task<CompanyShared?> EditAsync(AppUser me, string id, string? text, IReadOnlyList<string>? tags, CancellationToken ct)
    {
        var policy = await PolicyAsync(ct);
        if (!(await MayShareAsync(me, policy, ct)).Share)
        {
            return Refused("Sharing with the company is off.");
        }
        if (await db.CompanyMemories.SingleOrDefaultAsync(m => m.Id == id && m.AuthorId == me.Id, ct) is not { } item)
        {
            return null;
        }
        var (words, refused) = await WordsAsync(me, policy, text ?? item.Text, tags ?? item.Tags, [], ct);
        if (refused is not null)
        {
            return refused;
        }
        if (item.Text == words!.Value.Text && item.Tags.SequenceEqual(words.Value.Tags) && item.State != CompanyMemory.Private)
        {
            return new CompanyShared(item);
        }
        (item.Text, item.Tags) = words.Value;
        if (Outside(item, policy) is { } outside)
        {
            db.ChangeTracker.Clear();
            return Refused(outside);
        }
        Propose(item, clock.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return Refused("It was decided just now: look at it again.");
        }
        await ProposedAsync(me, item, ct);
        return new CompanyShared(item);
    }

    /// <summary>The author takes theirs back: served to nobody from now on, and seen by them alone. False: no such item of theirs.</summary>
    public async Task<bool> WithdrawAsync(AppUser me, string id, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var n = await db.CompanyMemories.Where(m => m.Id == id && m.AuthorId == me.Id && m.State != CompanyMemory.Private).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.State, CompanyMemory.Private).SetProperty(m => m.Version, m => m.Version + 1).SetProperty(m => m.UpdatedAt, now)
            .SetProperty(m => m.DecidedAt, (DateTimeOffset?)null).SetProperty(m => m.DecidedById, (Guid?)null).SetProperty(m => m.Reason, ""), ct);
        if (n > 0)
        {
            await audit.WriteAsync("company-memory.withdraw", $"item {id}", actor: me);
        }
        return n > 0 || await db.CompanyMemories.AnyAsync(m => m.Id == id && m.AuthorId == me.Id, ct);
    }

    /// <summary>The author deletes theirs, whatever its state. False: no such item of theirs.</summary>
    public async Task<bool> DeleteOwnAsync(AppUser me, string id, CancellationToken ct)
    {
        if (await db.CompanyMemories.Where(m => m.Id == id && m.AuthorId == me.Id).ExecuteDeleteAsync(ct) == 0)
        {
            return false;
        }
        await audit.WriteAsync("company-memory.delete", $"item {id}", detail: "by its author", actor: me);
        return true;
    }

    // ── The reviewers ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// What a reviewer may see: everything but what its author took back. One whose role is held for some groups sees what is
    /// for those groups only: what they approved for everyone would reach past them.
    /// </summary>
    public async Task<IQueryable<CompanyMemory>> ReviewableAsync(AppUser reviewer, string permission, CancellationToken ct)
    {
        // One with no author left is approved already, or about to be swept.
        var items = db.CompanyMemories.Where(m => m.State == CompanyMemory.Approved || (m.State != CompanyMemory.Private && m.AuthorId != null));
        if (await access.ReachAsync(reviewer, permission, ct) is not { } reach)
        {
            return items;
        }
        var groups = reach.Groups.ToList();
        return items.Where(m => m.GroupId != null && groups.Contains(m.GroupId.Value));
    }

    /// <summary>
    /// Approves or rejects the version that was read: words changed since are not approved unseen. A secret the scanner now
    /// knows stops an approval. Null: no such item for this reviewer.
    /// </summary>
    public async Task<(CompanyMemory? Item, string? Blocked, string? Why)?> DecideAsync(AppUser reviewer, string id, int version, bool approve, string? reason, CancellationToken ct)
    {
        if (await (await ReviewableAsync(reviewer, Permissions.CompanyMemoryReview, ct)).SingleOrDefaultAsync(m => m.Id == id, ct) is not { } item)
        {
            return null;
        }
        var state = approve ? CompanyMemory.Approved : CompanyMemory.Rejected;
        if (item.Version != version || item.State == state)
        {
            return (null, "changed", item.State == state ? $"It is {state} already." : "Its words changed since you read it: read it again.");
        }
        if (approve && Safeguards.Secrets.Find(string.Join('\n', [item.Text, .. item.Tags])) is { Count: > 0 } hits)
        {
            await audit.WriteAsync("company-memory.blocked", $"item {item.Id}", false, $"{Safeguards.Secrets.Kinds(hits)} found at its approval", actor: reviewer);
            return (null, Secret, $"It holds what looks like {Safeguards.Secrets.Kinds(hits)}: reject it.");
        }
        var why = ModelSource.Clean(reason, 4000);
        if (Safeguards.Secrets.Find(why).Count > 0)
        {
            return (null, Secret, "The reason holds what looks like a secret.");
        }
        (item.State, item.DecidedAt, item.DecidedById, item.Reason) = (state, clock.GetUtcNow(), reviewer.Id, approve ? "" : ModelSource.Clean(why, CompanyMemory.MostReason));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return (null, "changed", "It changed just now: read it again.");
        }
        await audit.WriteAsync(approve ? "company-memory.approve" : "company-memory.reject", $"item {item.Id}", detail: $"version {item.Version}, {Where(item)}{(item.AuthorId == reviewer.Id ? ", their own" : "")}", actor: reviewer);
        if (item.AuthorId is { } author && author != reviewer.Id)
        {
            await notifier.SendAsync(author, new News("task", approve ? "A memory you shared with the company was approved" : "A memory you shared with the company was not approved",
                item.Reason.Length > 0 ? item.Reason : null, "/memory", $"company-memory:{item.Id}:{item.Version}:{state}"), ct);
        }
        return (item, null, null);
    }

    /// <summary>Removes one for good. False: no such item for this admin.</summary>
    public async Task<bool> RemoveAsync(AppUser admin, string id, CancellationToken ct)
    {
        if (await (await ReviewableAsync(admin, Permissions.CompanyMemoryManage, ct)).Where(m => m.Id == id).ExecuteDeleteAsync(ct) == 0)
        {
            return false;
        }
        await audit.WriteAsync("company-memory.delete", $"item {id}", detail: "by an admin", actor: admin);
        return true;
    }

    // ── Keeping ──────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// What is past its time, and what a deleted person left undecided. Not for a person on legal hold.
    /// </summary>
    public static async Task<int> SweepAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var policy = await db.CompanyMemoryPolicies.AsNoTracking().SingleOrDefaultAsync(ct) ?? new CompanyMemoryPolicy();
        var items = db.CompanyMemories.Where(m => m.AuthorId == null || !db.Users.Any(u => u.Id == m.AuthorId && u.LegalHoldSince != null));
        var gone = await items.Where(m => m.State != CompanyMemory.Approved && m.AuthorId == null).ExecuteDeleteAsync(ct);
        if (policy.KeepDays > 0)
        {
            var before = now.AddDays(-policy.KeepDays);
            gone += await items.Where(m => m.State == CompanyMemory.Approved && m.DecidedAt < before).ExecuteDeleteAsync(ct);
        }
        if (policy.UndecidedDays > 0)
        {
            var before = now.AddDays(-policy.UndecidedDays);
            gone += await items.Where(m => (m.State == CompanyMemory.Proposed || m.State == CompanyMemory.Rejected) && m.UpdatedAt < before && (m.DecidedAt == null || m.DecidedAt < before)).ExecuteDeleteAsync(ct);
        }
        return gone;
    }

    // ── The parts ────────────────────────────────────────────────────────────────────────────────────────────────────

    private static CompanyShared Refused(string why) => new(null, ByPolicy, why);

    /// <summary>The words as they would be kept; or why not: too long, or a secret in any of what was sent.</summary>
    private async Task<((string Text, string[] Tags)? Words, CompanyShared? Refused)> WordsAsync(AppUser me, CompanyMemoryPolicy policy, string? said, IReadOnlyList<string>? labels, string?[] besides, CancellationToken ct)
    {
        if (said?.Length > CompanyMemoryPolicy.MostChars * 4)
        {
            return (null, Refused($"It is {said.Length} characters, more than the company's {policy.MaxChars}."));
        }
        var text = Shown(said);
        if (text.Length == 0)
        {
            return (null, Refused("It is empty."));
        }
        if (text.EnumerateRunes().Count() is var length && length > policy.MaxChars)
        {
            return (null, Refused($"It is {length} characters, more than the company's {policy.MaxChars}."));
        }
        if ((labels?.Count ?? 0) > CompanyMemory.MostTags || besides.Any(x => x?.Length > 2000) || labels?.Any(t => t?.Length > 2000) == true)
        {
            return (null, Refused($"At most {CompanyMemory.MostTags} tags, each of {CompanyMemory.MostTag} characters."));
        }
        // Everything that would be kept, before any of it is: also what is put in the wrong field.
        if (Safeguards.Secrets.Find(string.Join('\n', [text, .. labels ?? [], .. besides.OfType<string>()])) is { Count: > 0 } hits)
        {
            await audit.WriteAsync("company-memory.blocked", null, false, $"{Safeguards.Secrets.Kinds(hits)} found in what was shared: not kept", actor: me);
            return (null, new CompanyShared(null, Secret, $"It holds what looks like {Safeguards.Secrets.Kinds(hits)}: nothing of it was kept."));
        }
        var tags = Tags(labels);
        return tags.Any(t => t.Length > CompanyMemory.MostTag) ? (null, Refused($"A tag is at most {CompanyMemory.MostTag} characters.")) : ((text, tags), null);
    }

    /// <summary>
    /// The text without what a reviewer would not see: control characters (but a tab and a new line) and the invisible ones,
    /// which could carry words for a model past the person who approves it. The joiners stay: Persian is written with them.
    /// </summary>
    private static string Shown(string? text)
    {
        var kept = new StringBuilder();
        foreach (var rune in (text ?? "").EnumerateRunes())
        {
            if (rune.Value is '\n' or '\t' or 0x200C or 0x200D || Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format))
            {
                kept.Append(rune);
            }
        }
        return kept.ToString().Trim();
    }

    public static string[] Tags(IEnumerable<string?>? labels) =>
        [.. (labels ?? []).Select(t => ModelSource.Clean(Shown(t), 200).ToLowerInvariant()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>Puts it in its scope, when the person is of it; else why not.</summary>
    private async Task<string?> PlaceAsync(AppUser me, CompanyMemory item, CompanyShare share, CancellationToken ct)
    {
        item.Scope = string.IsNullOrWhiteSpace(share.Scope) ? CompanyMemory.Person : share.Scope.Trim().ToLowerInvariant();
        var member = await access.MembershipAsync(me, ct);
        switch (item.Scope)
        {
            case CompanyMemory.Person:
                return null;
            case CompanyMemory.Team:
                var mine = member.Groups.ToList();
                var groups = await db.Groups.AsNoTracking().Where(g => mine.Contains(g.Id)).Select(g => new { g.Id, g.Name }).ToListAsync(ct);
                var named = share.Team?.Trim() is { Length: > 0 } team ? groups.Where(g => g.Id.ToString() == team || string.Equals(g.Name, team, StringComparison.OrdinalIgnoreCase)).ToList() : groups;
                if (named.Count != 1)
                {
                    return share.Team is { Length: > 0 } ? "You are in no such group." : "Say for which of your groups.";
                }
                item.GroupId = named[0].Id;
                return null;
            case CompanyMemory.Project:
                if (Guid.TryParse(share.Project, out var id))
                {
                    if (await ProjectAccess.FindAsync(db, id, me.Id, member, ct) is not { Project: { } project })
                    {
                        return "You are in no such project.";
                    }
                    item.ProjectId = project.Id;
                    return null;
                }
                if (Repository(share.Project) is not { } key)
                {
                    return "Arena cannot tell who may read that project: only a repository of the company's code host, or a project of Arena's, can be shared for.";
                }
                if (!await MayReadAsync(me, key, ct))
                {
                    return "The code host does not say that you may read that repository.";
                }
                item.Repository = key;
                return null;
            default:
                return $"A scope is {string.Join(", ", CompanyMemory.Scopes)}.";
        }
    }

    /// <summary>Why a limited policy does not take it; null when it does.</summary>
    private static string? Outside(CompanyMemory item, CompanyMemoryPolicy policy) =>
        Within(new[] { item }.AsQueryable(), policy).Any() ? null
        : !policy.Scopes.Contains(item.Scope) ? $"The company's policy does not take memories of scope {item.Scope}."
        : policy.Tags.Length > 0 && (item.Tags.Length == 0 || item.Tags.Any(t => !policy.Tags.Contains(t))) ? $"The company's policy takes only the tags {string.Join(", ", policy.Tags)}."
        : "The company's policy does not take memories for that group or project.";

    /// <summary>
    /// "host/group/name" of the company's own code host, in small letters; null for a folder that is no clone, another host's, or
    /// when none is set: who may read those cannot be told.
    /// </summary>
    public string? Repository(string? project)
    {
        var key = (project ?? "").Trim().Trim('/').ToLowerInvariant();
        if (key.EndsWith(".git", StringComparison.Ordinal))
        {
            key = key[..^4];
        }
        return key.Length <= CompanyMemory.MostRepository && RepositoryKey().IsMatch(key) && !key.Contains("..", StringComparison.Ordinal)
            && Uri.TryCreate(config["CoreIntel:GitlabUrl"], UriKind.Absolute, out var host)
            && key[..key.IndexOf('/', StringComparison.Ordinal)] is var at && (at == host.Host || at == $"{host.Host}:{host.Port}")
            // One name for it, whether the remote said the port or not.
            ? host.Host + key[at.Length..] : null;
    }

    private Task<bool> MayReadAsync(AppUser me, string repository, CancellationToken ct) =>
        repositories.MayReadAsync(coreIntel, me, repository[(repository.IndexOf('/', StringComparison.Ordinal) + 1)..], ct);

    private static bool Same(CompanyMemory a, CompanyMemory b) =>
        a.Text == b.Text && a.Tags.SequenceEqual(b.Tags) && (a.Scope, a.GroupId, a.ProjectId, a.Repository) == (b.Scope, b.GroupId, b.ProjectId, b.Repository);

    private static void Propose(CompanyMemory item, DateTimeOffset now) =>
        (item.State, item.Version, item.ProposedAt, item.UpdatedAt, item.DecidedAt, item.DecidedById, item.Reason) = (CompanyMemory.Proposed, item.Version + 1, now, now, null, null, "");

    /// <summary>The audit and the admins' bell, once a day: that there is one, never its words.</summary>
    private async Task ProposedAsync(AppUser me, CompanyMemory item, CancellationToken ct)
    {
        await audit.WriteAsync("company-memory.propose", $"item {item.Id}", detail: $"version {item.Version}, {Where(item)}, from {item.From}{(item.Agent.Length > 0 ? ", by an agent" : "")}", actor: me);
        await notifier.ToAdminsAsync(new News("task", "Memories wait for your approval", "People or their agents shared them with the company.", "/admin/memory",
            $"company-memory-queue:{clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"), ct);
    }

    private static string Where(CompanyMemory item) => item.Scope == CompanyMemory.Person ? "for everyone" : $"for a {item.Scope}";

    private static string NewId() => RandomNumberGenerator.GetString("abcdefghijkmnpqrstuvwxyz23456789", CompanyMemory.IdLength);

    private static string Mark(CompanyMemory last) => $"{last.DecidedAt!.Value.UtcTicks.ToString(CultureInfo.InvariantCulture)}_{last.Id}";

    /// <summary>Where a page left off, as <see cref="PageAsync"/> gave it; null: it is not one.</summary>
    public static (DateTimeOffset At, string Id)? Cursor(string cursor) =>
        cursor.Split('_') is [var ticks, var id] && IdShape().IsMatch(id) && long.TryParse(ticks, NumberStyles.None, CultureInfo.InvariantCulture, out var t) && t <= DateTimeOffset.MaxValue.UtcTicks
            ? (new DateTimeOffset(t, TimeSpan.Zero), id) : null;

    public static bool IsId(string id) => IdShape().IsMatch(id);

    [GeneratedRegex("^[a-z0-9]{12}$")]
    private static partial Regex IdShape();

    [GeneratedRegex(@"[\p{L}\p{N}]{2,40}")]
    private static partial Regex Word();

    [GeneratedRegex(@"^[a-z0-9.-]+(:\d+)?(/[\w.-]+){2,}$")]
    private static partial Regex RepositoryKey();
}
