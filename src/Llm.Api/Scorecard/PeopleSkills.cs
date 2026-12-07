// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Llm.Core.Scorecard;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Scorecard;

public sealed record SkillWeek(DateOnly Week, double Score, string Level);

public sealed record SkillMoved(string Key, double Change, int Days);

public sealed record MySkills(PersonScore Now, DateOnly? Since, IReadOnlyList<SkillMoved> Moved, IReadOnlyList<SkillWeek> History);

public sealed record RankedPerson(Guid Id, string Name, double Score, string Level, string? TopSkill);

/// <summary>
/// People's skills, from their own work in Arena. Who is disabled or has had processing of their data restricted is not scored,
/// shown or ranked.
/// </summary>
public sealed class PeopleSkills(AppDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<SkillSettings> SettingsAsync(CancellationToken ct) =>
        await db.SkillSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Id == SkillSettingsRow.OnlyId, ct) is { } row
            ? JsonSerializer.Deserialize<SkillSettings>(row.Content, Json)!
            : new SkillSettings();

    public async Task SaveSettingsAsync(SkillSettings settings, CancellationToken ct)
    {
        var row = await db.SkillSettings.SingleOrDefaultAsync(s => s.Id == SkillSettingsRow.OnlyId, ct) ?? db.SkillSettings.Add(new SkillSettingsRow()).Entity;
        row.Content = JsonSerializer.Serialize(settings, Json);
        await db.SaveChangesAsync(ct);
    }

    private IQueryable<Guid> Scored() => db.Users.Where(u => !u.IsDisabled && u.ProcessingRestrictedAt == null).Select(u => u.Id);

    /// <summary>Everything that counts as evidence in the window up to a moment, for everyone or one person.</summary>
    private async Task<List<Evidence>> EvidenceAsync(DateTimeOffset until, SkillSettings settings, Guid? person, CancellationToken ct)
    {
        var from = until.AddDays(-settings.WindowDays);
        var ids = person is { } p ? Scored().Where(id => id == p) : Scored();
        var all = new List<Evidence>();

        async Task Add(string signal, IQueryable<Seen> rows)
        {
            // Different things a day, counted in the database: asking the same thing again adds nothing.
            var days = await rows.Select(r => new { r.Person, Day = r.At.Date, r.Item }).Distinct()
                .GroupBy(r => new { r.Person, r.Day }).Select(g => new { g.Key.Person, g.Key.Day, Items = g.Count() }).ToListAsync(ct);
            all.AddRange(days.Select(d => new Evidence(d.Person, DateOnly.FromDateTime(d.Day), signal, d.Items)));
        }

        var own = db.GatewayRequests.AsNoTracking().Where(r => r.StartedAt >= from && r.StartedAt < until && r.Tag != "benchmark" && r.Status == GatewayRequest.Done
            && r.UserId != null && ids.Contains(r.UserId.Value));
        await Add(SkillRules.Chat, own.Where(r => r.Surface == "chat" && r.ConversationId != null)
            .Select(r => new Seen { Person = r.UserId!.Value, At = r.StartedAt, Item = r.ConversationId!.Value.ToString() }));
        await Add(SkillRules.Api, own.Where(r => r.Surface == "api").Select(r => new Seen { Person = r.UserId!.Value, At = r.StartedAt, Item = "" }));

        var tools = SkillRules.All.SelectMany(s => s.Signals).Where(s => s.StartsWith(SkillRules.ToolPrefix, StringComparison.Ordinal))
            .Select(s => s[SkillRules.ToolPrefix.Length..]).Distinct().ToList();
        foreach (var tool in tools)
        {
            await Add(SkillRules.ToolPrefix + tool, db.ToolCalls.AsNoTracking()
                .Where(t => t.ToolId == tool && !t.Failed && t.At >= from && t.At < until && t.UserId != null && ids.Contains(t.UserId.Value))
                .Select(t => new Seen { Person = t.UserId!.Value, At = t.At, Item = "" }));
        }

        await Add(SkillRules.CodeReviews, db.CodeReviews.AsNoTracking().Where(x => x.CreatedAt >= from && x.CreatedAt < until && ids.Contains(x.UserId))
            .Select(x => new Seen { Person = x.UserId, At = x.CreatedAt, Item = x.Id.ToString() }));
        await Add(SkillRules.CodeFixes, db.CodeFixes.AsNoTracking().Where(x => x.CreatedAt >= from && x.CreatedAt < until && ids.Contains(x.UserId))
            .Select(x => new Seen { Person = x.UserId, At = x.CreatedAt, Item = x.Id.ToString() }));
        await Add(SkillRules.DataQueries, db.DataQueries.AsNoTracking().Where(x => x.At >= from && x.At < until && ids.Contains(x.UserId))
            .Select(x => new Seen { Person = x.UserId, At = x.At, Item = x.Id.ToString() }));
        await Add(SkillRules.Decks, db.Decks.AsNoTracking().Where(x => x.CreatedAt >= from && x.CreatedAt < until && ids.Contains(x.OwnerId))
            .Select(x => new Seen { Person = x.OwnerId, At = x.CreatedAt, Item = x.Id.ToString() }));
        await Add(SkillRules.Media, db.MediaItems.AsNoTracking().Where(x => x.CreatedAt >= from && x.CreatedAt < until && ids.Contains(x.OwnerId))
            .Select(x => new Seen { Person = x.OwnerId, At = x.CreatedAt, Item = x.Id.ToString() }));
        await Add(SkillRules.Workflows, db.Workflows.AsNoTracking().Where(x => x.CreatedAt >= from && x.CreatedAt < until && ids.Contains(x.OwnerId))
            .Select(x => new Seen { Person = x.OwnerId, At = x.CreatedAt, Item = x.Id.ToString() }));
        await Add(SkillRules.SkillsMade, db.Skills.AsNoTracking().Where(x => x.CreatedAt >= from && x.CreatedAt < until && x.UserId != null && ids.Contains(x.UserId.Value))
            .Select(x => new Seen { Person = x.UserId!.Value, At = x.CreatedAt, Item = x.Id.ToString() }));
        await Add(SkillRules.AssistantsMade, db.Assistants.AsNoTracking().Where(x => x.CreatedAt >= from && x.CreatedAt < until && ids.Contains(x.UserId))
            .Select(x => new Seen { Person = x.UserId, At = x.CreatedAt, Item = x.Id.ToString() }));
        await Add(SkillRules.Meetings, db.Meetings.AsNoTracking().Where(x => x.CreatedAt >= from && x.CreatedAt < until && ids.Contains(x.UserId))
            .Select(x => new Seen { Person = x.UserId, At = x.CreatedAt, Item = x.Id.ToString() }));
        await Add(SkillRules.TasksDone, db.ProjectTasks.AsNoTracking().Where(x => x.DoneAt >= from && x.DoneAt < until && x.AssigneeId != null && ids.Contains(x.AssigneeId.Value))
            .Select(x => new Seen { Person = x.AssigneeId!.Value, At = x.DoneAt!.Value, Item = x.Id.ToString() }));
        await Add(SkillRules.Rated, db.AnswerFeedback.AsNoTracking().Where(x => x.CreatedAt >= from && x.CreatedAt < until && ids.Contains(x.UserId))
            .Select(x => new Seen { Person = x.UserId, At = x.CreatedAt, Item = x.Id.ToString() }));
        await Add(SkillRules.Compared, db.ArenaMatches.AsNoTracking().Where(x => x.VotedAt >= from && x.VotedAt < until && ids.Contains(x.UserId))
            .Select(x => new Seen { Person = x.UserId, At = x.VotedAt!.Value, Item = x.Id.ToString() }));
        return all;
    }

    private sealed class Seen
    {
        public Guid Person { get; set; }
        public DateTimeOffset At { get; set; }
        public string Item { get; set; } = "";
    }

    /// <summary>Keeps everyone's skills as they stood at the end of the last finished week, once.</summary>
    public async Task<int> MeasureLastWeekAsync(CancellationToken ct)
    {
        var week = KpiCatalog.WeekOf(clock.GetUtcNow()).AddDays(-7);
        if (await db.PersonSkillWeeks.AnyAsync(w => w.Week == week, ct))
        {
            return 0;
        }
        var settings = await SettingsAsync(ct);
        var evidence = await EvidenceAsync(KpiCatalog.Start(week).AddDays(7), settings, null, ct);
        var rows = evidence.GroupBy(e => e.Person).Select(g =>
        {
            var score = SkillRules.Score(g, settings);
            return new PersonSkillWeek { Week = week, UserId = g.Key, Score = score.Score, Level = score.Level, Skills = JsonSerializer.Serialize(score.Skills, Json) };
        }).ToList();
        db.PersonSkillWeeks.AddRange(rows);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another replica kept it first.
            rows.Clear();
        }
        db.ChangeTracker.Clear();
        return rows.Count;
    }

    /// <summary>A person's skills now, what moved since the last week kept, and their weeks.</summary>
    /// <returns>null when they are not scored.</returns>
    public async Task<MySkills?> OfAsync(Guid person, CancellationToken ct)
    {
        if (!await Scored().AnyAsync(id => id == person, ct))
        {
            return null;
        }
        var settings = await SettingsAsync(ct);
        var now = SkillRules.Score(await EvidenceAsync(clock.GetUtcNow(), settings, person, ct), settings);
        var weeks = await db.PersonSkillWeeks.AsNoTracking().Where(w => w.UserId == person).OrderByDescending(w => w.Week).Take(26).ToListAsync(ct);
        var last = weeks.Count > 0 ? JsonSerializer.Deserialize<List<SkillScore>>(weeks[0].Skills, Json)! : [];
        var before = last.ToDictionary(s => s.Key, StringComparer.Ordinal);
        var moved = weeks.Count == 0
            ? []
            : now.Skills.Select(s => new SkillMoved(s.Key, Math.Round(s.Score - (before.GetValueOrDefault(s.Key)?.Score ?? 0), 1), s.Days - (before.GetValueOrDefault(s.Key)?.Days ?? 0)))
                .Where(m => m.Change != 0).OrderByDescending(m => Math.Abs(m.Change)).ToList();
        return new MySkills(now, weeks.Count > 0 ? weeks[0].Week : null, moved, [.. weeks.AsEnumerable().Reverse().Select(w => new SkillWeek(w.Week, w.Score, w.Level))]);
    }

    /// <summary>Everyone, by the score of the last week kept (as of now before the first is kept).</summary>
    public async Task<(DateOnly? Week, List<RankedPerson> People)> RankedAsync(CancellationToken ct)
    {
        var week = await db.PersonSkillWeeks.OrderByDescending(w => w.Week).Select(w => (DateOnly?)w.Week).FirstOrDefaultAsync(ct);
        List<(Guid Person, double Score, string Level, IReadOnlyList<SkillScore> Skills)> scores;
        if (week is { } kept)
        {
            scores = [.. (await db.PersonSkillWeeks.AsNoTracking().Where(w => w.Week == kept).ToListAsync(ct))
                .Select(w => (w.UserId, w.Score, w.Level, (IReadOnlyList<SkillScore>)JsonSerializer.Deserialize<List<SkillScore>>(w.Skills, Json)!))];
        }
        else
        {
            var settings = await SettingsAsync(ct);
            scores = [.. (await EvidenceAsync(clock.GetUtcNow(), settings, null, ct)).GroupBy(e => e.Person).Select(g =>
            {
                var s = SkillRules.Score(g, settings);
                return (g.Key, s.Score, s.Level, s.Skills);
            })];
        }
        // Asked again at reading: someone restricted since the week was kept is not shown.
        var ids = scores.Select(s => s.Person).ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && !u.IsDisabled && u.ProcessingRestrictedAt == null)
            .Select(u => new { u.Id, u.DisplayName, u.UserName }).ToDictionaryAsync(u => u.Id, u => u.DisplayName.Length > 0 ? u.DisplayName : u.UserName!, ct);
        var people = scores.Where(s => names.ContainsKey(s.Person) && s.Score > 0)
            .Select(s => new RankedPerson(s.Person, names[s.Person], s.Score, s.Level,
                s.Skills.Where(k => k.Score > 0).OrderByDescending(k => k.Score).Select(k => SkillRules.All.FirstOrDefault(a => a.Key == k.Key)?.Name).FirstOrDefault()))
            .OrderByDescending(p => p.Score).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return (week, people);
    }
}
