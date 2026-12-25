// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api.Scorecard;

/// <summary>A KPI: what it means, how it is scored, and where its number comes from.</summary>
public sealed record Kpi(string Key, string Domain, string Name, string Unit, double Floor, double Target, string Source, string Description)
{
    public double Weight { get; init; } = 1;
    /// <summary>Only the whole company has it (a group has no GPUs or incidents of its own).</summary>
    public bool CompanyOnly { get; init; }
}

public sealed record KpiDomain(string Key, string Name, string Description);

public sealed record Gate(string Domain, string Why);

/// <summary>A KPI's number with what it is scored against.</summary>
public sealed record Scored(string Kpi, string Domain, double? Value, double Floor, double Target, double Weight);

public sealed record DomainScore(string Domain, double? Score, string Band, double Covered, IReadOnlyList<string> Gates);

public sealed record CardScore(double? Score, string Band, double Covered, IReadOnlyList<DomainScore> Domains);

/// <summary>The KPIs that come with Arena, and the arithmetic that turns numbers into scores.</summary>
public static class KpiCatalog
{
    public const string Measured = "measured";
    public const string Pulse = "pulse";
    public const string Entered = "entered";

    public const string OnTrack = "on_track";
    public const string AtRisk = "at_risk";
    public const string OffTrack = "off_track";
    public const string NoData = "no_data";

    public const string People = "people";
    public const string Delivery = "delivery";
    public const string Adoption = "adoption";
    public const string Platform = "platform";
    public const string Safety = "safety";

    public const double DomainWeight = 20;

    public static readonly IReadOnlyList<KpiDomain> Domains =
    [
        new(Adoption, "Adoption", "Whether people use Arena, how often and for how much of their work."),
        new(Delivery, "Delivery", "Whether the work in projects gets done when it was meant to."),
        new(People, "People", "How people find it: the weekly pulse, answers to their feedback, training."),
        new(Platform, "Platform", "Whether the service answers, quickly, and what it runs on is used."),
        new(Safety, "Quality and safety", "Whether answers are good, models pass their checks, and nothing goes wrong."),
    ];

    public static readonly IReadOnlyList<Kpi> All =
    [
        new("active_people", Adoption, "People active", "%", 20, 80, Measured, "Share of enabled accounts that used Arena themselves in the week.") { Weight = 2 },
        new("active_days", Adoption, "Days used", "days", 1, 4, Measured, "Days of the week an active person used it, on average."),
        new("ways_used", Adoption, "Ways used", "ways", 1, 3, Measured, "Of chat, API, studio and media: how many an active person used, on average."),
        new("project_share", Adoption, "Work in projects", "%", 20, 80, Measured, "Share of people's requests that count to a project."),

        new("tasks_on_time", Delivery, "Tasks done on time", "%", 50, 90, Measured, "Of the tasks with a due date finished in the week, those finished by it.") { Weight = 2 },
        new("tasks_overdue", Delivery, "Tasks overdue", "%", 40, 5, Measured, "Share of open tasks past their due date at the end of the week."),
        new("tasks_blocked", Delivery, "Tasks blocked", "%", 30, 5, Measured, "Share of open tasks marked blocked when the week was measured."),
        new("budgets_kept", Delivery, "Projects within budget", "%", 60, 100, Measured, "Of projects with a monthly budget, those not over it in the week's month.") { CompanyOnly = true },

        new("pulse_satisfaction", People, "Pulse: satisfied", "of 5", 2.5, 4.2, Pulse, "The week's pulse: satisfied with Arena (at least 3 answers).") { Weight = 2 },
        new("pulse_helped", People, "Pulse: helped my work", "of 5", 2.5, 4.2, Pulse, "The week's pulse: it helped me get work done (at least 3 answers)."),
        new("pulse_answered", People, "Pulse answered", "%", 10, 60, Pulse, "Share of active people who answered the week's pulse."),
        new("feedback_answered", People, "Feedback answered", "%", 30, 90, Measured, "Of the feedback sent in the four weeks to the end of the week, the share answered or done."),
        new("training_done", People, "AI training done", "%", 20, 90, Entered, "Share of people who have done the company's training on using AI."),

        new("request_success", Platform, "Requests answered", "%", 95, 99.5, Measured, "Share of requests that were answered rather than failed.") { Weight = 2, CompanyOnly = true },
        new("first_token", Platform, "First words, p95", "s", 15, 3, Measured, "19 of 20 chat and API answers began within this."),
        new("availability", Platform, "Services up", "%", 97, 99.9, Measured, "Share of the week the required services were up, from monitoring.") { CompanyOnly = true },
        new("load_users", Platform, "Users a model carries", "users", 4, 64, Measured, "Average of the users each model carried within its limits in its latest load test of the last four weeks (a test whose first step was past them counts 0).") { CompanyOnly = true },
        new("gpu_use", Platform, "GPUs in use", "%", 2, 40, Measured, "The GPUs' average load over the week, from monitoring.") { CompanyOnly = true },

        new("answers_liked", Safety, "Answers rated good", "%", 50, 90, Measured, "Share of rated answers rated good (at least 5 ratings).") { Weight = 2 },
        new("benchmark_quality", Safety, "Benchmark score", "of 100", 50, 90, Measured, "Average of each model's latest quality benchmarks of the last four weeks.") { CompanyOnly = true },
        new("guardrail_pass", Safety, "Guardrail tests passed", "%", 80, 100, Measured, "Share of tasks passed in each model's latest guardrail benchmarks of the last four weeks.") { Weight = 2, CompanyOnly = true },
        new("serious_incidents", Safety, "Serious incidents", "incidents", 2, 0, Measured, "High and critical incidents found in the week.") { Weight = 2, CompanyOnly = true },
    ];

    /// <summary>What usually helps when a KPI is behind.</summary>
    public static readonly IReadOnlyDictionary<string, string> Advice = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["active_people"] = "Find who has not signed in, and show each team one use that fits its work.",
        ["active_days"] = "Put Arena where work already happens: Code Arena in the editor, assistants for repeated tasks.",
        ["ways_used"] = "Introduce one more way of working at a time: the API, the studio, media.",
        ["project_share"] = "Give people projects to work in, or put one on them by default.",
        ["tasks_on_time"] = "Look at the late tasks: were the dates real, and is the work too large to a task?",
        ["tasks_overdue"] = "Go through overdue tasks and finish, move or drop each.",
        ["tasks_blocked"] = "Ask what each blocked task waits for, and who can free it.",
        ["budgets_kept"] = "Check the projects over budget: a cheaper model for their routine steps often does.",
        ["pulse_satisfaction"] = "Read the feedback sent, and answer it: ask a few people what gets in their way.",
        ["pulse_helped"] = "Collect the uses that did help, and share them as skills or assistants.",
        ["pulse_answered"] = "Say why the pulse is asked and what changed because of it.",
        ["feedback_answered"] = "Answer the waiting feedback under Admin → Feedback.",
        ["training_done"] = "Plan the training for the teams that have not had it.",
        ["request_success"] = "Look at failed requests in the logs: an engine out of memory and context too long are the usual causes.",
        ["first_token"] = "Keep the models in use loaded in working hours, and check the line under Admin → Line.",
        ["availability"] = "See which service was down under Admin → Dashboards, and why.",
        ["load_users"] = "Run a load test again after a change, and look at where latency or errors pass the limit: more copies, a smaller context or another engine may carry more.",
        ["gpu_use"] = "Idle GPUs can serve more people or a second model; check what holds them back.",
        ["answers_liked"] = "Read the reasons given with the low ratings, then try the model or instructions against a benchmark.",
        ["benchmark_quality"] = "Compare the models on the tasks they fail, and change the one in use if another does better.",
        ["guardrail_pass"] = "Fix what the failed tasks show: instructions, safeguard rules or the model.",
        ["serious_incidents"] = "Close the incidents with their lessons, and make each lesson a check.",
    };

    public static Kpi? Find(string key) => All.FirstOrDefault(k => k.Key == key);

    /// <summary>0 at the floor (or beyond it), 100 at the target (or beyond it), straight between; less is better when the target is below the floor.</summary>
    public static double? Score(double? value, double floor, double target)
    {
        if (value is not { } v || !double.IsFinite(v))
        {
            return null;
        }
        if (floor == target)
        {
            return v >= target ? 100 : 0;
        }
        return Math.Clamp((v - floor) / (target - floor), 0, 1) * 100;
    }

    public static string Band(double? score, double onTrack, double atRisk) =>
        score is not { } s ? NoData : s >= onTrack ? OnTrack : s >= atRisk ? AtRisk : OffTrack;

    /// <summary>
    /// A domain is the weighted average of its KPIs that have a number; the whole is the weighted average of the domains that
    /// have one. What is missing is left out and the weights of the rest carry it: never zero, never guessed. A gate marks its
    /// domain, and the whole, off track whatever the numbers say.
    /// </summary>
    public static CardScore Card(IReadOnlyList<Scored> values, IReadOnlyDictionary<string, double> domainWeights, IReadOnlyList<Gate> gates, double onTrack, double atRisk)
    {
        var domains = new List<DomainScore>();
        double sum = 0, weights = 0, covered = 0, all = 0;
        foreach (var d in Domains)
        {
            var mine = values.Where(v => v.Domain == d.Key && v.Weight > 0).ToList();
            var with = mine.Select(v => (v.Weight, Score: Score(v.Value, v.Floor, v.Target))).Where(x => x.Score is not null).ToList();
            var of = mine.Sum(v => v.Weight);
            var have = with.Sum(x => x.Weight);
            double? score = have > 0 ? with.Sum(x => x.Weight * x.Score!.Value) / have : null;
            var why = gates.Where(g => g.Domain == d.Key).Select(g => g.Why).ToList();
            var share = of > 0 ? have / of : 0;
            var weight = domainWeights.GetValueOrDefault(d.Key, DomainWeight);
            domains.Add(new DomainScore(d.Key, score is { } s ? Math.Round(s, 1) : null, why.Count > 0 ? OffTrack : Band(score, onTrack, atRisk), Math.Round(share, 3), why));
            if (mine.Count > 0)
            {
                all += weight;
                covered += weight * share;
            }
            if (score is { } have1 && weight > 0)
            {
                sum += weight * have1;
                weights += weight;
            }
        }
        double? total = weights > 0 ? sum / weights : null;
        return new CardScore(total is { } t ? Math.Round(t, 1) : null, gates.Count > 0 ? OffTrack : Band(total, onTrack, atRisk), all > 0 ? Math.Round(covered / all, 3) : 0, domains);
    }

    /// <summary>The Monday of the week a day is in.</summary>
    public static DateOnly WeekOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    public static DateOnly WeekOf(DateTimeOffset at) => WeekOf(DateOnly.FromDateTime(at.UtcDateTime));

    public static DateTimeOffset Start(DateOnly week) => new(week.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
}
