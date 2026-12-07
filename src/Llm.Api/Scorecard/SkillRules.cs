// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api.Scorecard;

/// <summary>A skill and the kinds of work that show it.</summary>
public sealed record PersonSkill(string Key, string Name, string Description, IReadOnlyList<string> Signals, string Next);

/// <summary>One kind of work on one day: how many different things of it there were.</summary>
public sealed record Evidence(Guid Person, DateOnly Day, string Signal, int Items);

public sealed record SkillScore(string Key, double Score, int Days, double Points);

public sealed record PersonScore(double Score, string Level, IReadOnlyList<SkillScore> Skills);

public sealed record Level(string Name, double From);

/// <summary>What an admin may change of the rules.</summary>
public sealed record SkillSettings
{
    /// <summary>How far back work counts.</summary>
    public int WindowDays { get; init; } = 90;
    /// <summary>The most different things of a skill a day counts: more in one day adds nothing.</summary>
    public int DayCap { get; init; } = 4;
    /// <summary>The points of a skill's full score (100).</summary>
    public double FullPoints { get; init; } = 30;
    /// <summary>A person's score is the average of this many of their best skills.</summary>
    public int Best { get; init; } = 5;
    public List<Level> Levels { get; init; } = [.. SkillRules.DefaultLevels];
    /// <summary>Skills left out.</summary>
    public List<string> Off { get; init; } = [];
}

/// <summary>
/// The rules that turn people's own work into skills. They reward doing different things on different days, not volume: a day
/// counts once, a second thing the same day adds a quarter of that, and past the day's cap nothing. What a person only says
/// of themselves (a task they tick, a rating they give) counts half.
/// </summary>
public static class SkillRules
{
    public const string Chat = "chat";
    public const string Api = "api";
    public const string ToolPrefix = "tool:";
    public const string CodeReviews = "code_reviews";
    public const string CodeFixes = "code_fixes";
    public const string DataQueries = "data_queries";
    public const string Decks = "decks";
    public const string Media = "media";
    public const string Workflows = "workflows";
    public const string SkillsMade = "skills_made";
    public const string AssistantsMade = "assistants_made";
    public const string Meetings = "meetings";
    public const string TasksDone = "tasks_done";
    public const string Rated = "rated";
    public const string Compared = "compared";

    public static readonly IReadOnlySet<string> SelfReported = new HashSet<string>(StringComparer.Ordinal) { TasksDone, Rated, Compared };

    public static readonly IReadOnlyList<Level> DefaultLevels =
        [new("Starting", 0), new("Regular", 20), new("Practised", 40), new("Advanced", 60), new("Expert", 80)];

    public static readonly IReadOnlyList<PersonSkill> All =
    [
        new("conversation", "Working with the assistant", "Asking and following up in chats.", [Chat], "Take a task of yours to a chat on more days."),
        new("programming", "Programming with AI", "Code Arena and the API, code reviews and fixes, running code.", [Api, CodeReviews, CodeFixes, ToolPrefix + "python"], "Use Code Arena on a change, or ask for a code review."),
        new("research", "Research", "Searching the web and the company's knowledge and code.", [ToolPrefix + "web", ToolPrefix + "knowledge", ToolPrefix + "core-intel"], "Ask a question that needs sources, with web search or company knowledge on."),
        new("data", "Data analysis", "Asking the company's data and working with numbers.", [DataQueries, ToolPrefix + "data"], "Put a question to a data source under Workspace → Data."),
        new("writing", "Writing and presenting", "Documents in the canvas and slide decks.", [Decks, ToolPrefix + "canvas"], "Draft a document in the canvas, or make a deck."),
        new("media", "Pictures, video and sound", "Making media in the studio and chats.", [Media], "Make a picture or a sound for something you are working on."),
        new("automation", "Automation", "Workflows, and skills and assistants made for others to use.", [Workflows, SkillsMade, AssistantsMade], "Turn something you repeat into a skill, an assistant or a workflow."),
        new("teamwork", "Teamwork", "Meetings with minutes, and tasks of projects finished.", [Meetings, TasksDone], "Record a meeting's minutes, or keep your project tasks up to date."),
        new("judgement", "Judging answers", "Comparing models blind and rating answers.", [Compared, Rated], "Rate answers, or compare two models on a question that matters to you."),
    ];

    public static string LevelOf(double score, IReadOnlyList<Level> levels) =>
        levels.OrderByDescending(l => l.From).FirstOrDefault(l => score >= l.From)?.Name ?? "";

    /// <summary>One person's skills from their evidence.</summary>
    public static PersonScore Score(IEnumerable<Evidence> evidence, SkillSettings settings)
    {
        var byDay = evidence.GroupBy(e => e.Signal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var skills = new List<SkillScore>();
        foreach (var skill in All.Where(s => !settings.Off.Contains(s.Key)))
        {
            var days = skill.Signals.SelectMany(s => byDay.GetValueOrDefault(s) ?? []).GroupBy(e => e.Day).ToList();
            double points = 0;
            foreach (var day in days)
            {
                var items = Math.Min(day.Sum(e => Math.Max(1, e.Items)), settings.DayCap);
                var worth = 1 + 0.25 * (items - 1);
                points += day.All(e => SelfReported.Contains(e.Signal)) ? worth / 2 : worth;
            }
            skills.Add(new SkillScore(skill.Key, Math.Round(Math.Min(100, 100 * points / settings.FullPoints), 1), days.Count, Math.Round(points, 2)));
        }
        var best = skills.Select(s => s.Score).OrderDescending().Take(settings.Best).ToList();
        // The count asked for, not the count there is: one strong skill is not five.
        var of = Math.Min(settings.Best, Math.Max(1, skills.Count));
        var score = Math.Round(best.Sum() / of, 1);
        return new PersonScore(score, LevelOf(score, settings.Levels), skills);
    }
}
