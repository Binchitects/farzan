// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Llm.Api.Pipelines;

/// <summary>A rule read before the model: an event it matches is flagged, or dropped (counted only).</summary>
public sealed class PipelineRule
{
    public string Name { get; set; } = "";
    /// <summary>flag or drop.</summary>
    public string Action { get; set; } = "flag";
    /// <summary>line (the whole event), message, host or user.</summary>
    public string Field { get; set; } = "line";
    /// <summary>Text it must contain (any case), or a pattern.</summary>
    public string? Contains { get; set; }
    public string? Pattern { get; set; }
}

/// <summary>A pipeline's settings.</summary>
public sealed partial class PipelineSpec
{
    public const int MostRules = 200;
    public const int MostQuestions = 8;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The questions asked of each event, as /v1/decide takes them; empty: rules only.</summary>
    public JsonObject Questions { get; set; } = [];
    public List<PipelineRule> Rules { get; set; } = [];
    /// <summary>An event is flagged when a question's answer is one of these.</summary>
    public Dictionary<string, List<string>> FlagWhen { get; set; } = [];
    /// <summary>The probability every answer needs; less, and a person looks.</summary>
    public double RouteAt { get; set; } = 0.85;
    /// <summary>The share of the other events whose text is kept.</summary>
    public double Sample { get; set; } = 0.001;
    public int RetainDays { get; set; } = 30;
    /// <summary>Events that may wait; more are refused until there is room (an upload is never refused).</summary>
    public int MostQueued { get; set; } = 200_000;
    /// <summary>A workflow with the trigger "pipeline", given the flagged events.</summary>
    public Guid? WorkflowId { get; set; }
    public int MostRunsPerHour { get; set; } = 6;
    /// <summary>Hours between reports; 0: only when asked.</summary>
    public int ReportEveryHours { get; set; } = 24;
    public List<string> ReportEmails { get; set; } = [];
    /// <summary>A chat or incident webhook the report is posted to (an allowed host's).</summary>
    public string? ReportWebhook { get; set; }
    /// <summary>The skills the report is written with, by name (how this log is to be read).</summary>
    public List<string> Skills { get; set; } = [];
    /// <summary>The model that writes the report; empty: the owner's default.</summary>
    public string? Model { get; set; }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex QuestionName();

    public static PipelineSpec Read(string json) => JsonSerializer.Deserialize<PipelineSpec>(json, Json) ?? new();

    public string Write() => JsonSerializer.Serialize(this, Json);

    /// <summary>Why these settings cannot be saved, or null.</summary>
    public string? Problem()
    {
        if (Questions.Count > MostQuestions)
        {
            return $"At most {MostQuestions} questions.";
        }
        foreach (var (name, node) in Questions)
        {
            if (!QuestionName().IsMatch(name) || node is not JsonObject q || q["type"]?.ToString() is not ("choice" or "score" or "noul")
                || string.IsNullOrWhiteSpace(q["instructions"]?.ToString()))
            {
                return $"Question \"{name}\": a short lowercase name, a type of choice, score or noul, and what to ask (instructions).";
            }
            var options = q["criteria"] switch { JsonArray a => a.Count, JsonObject o => o.Count, _ => 0 };
            if (q["type"]!.ToString() != "noul" && options < 2)
            {
                return $"Question \"{name}\": at least two options to choose from (criteria).";
            }
        }
        if (Rules.Count > MostRules)
        {
            return $"At most {MostRules} rules.";
        }
        foreach (var r in Rules)
        {
            if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 60 || r.Action is not ("flag" or "drop") || r.Field is not ("line" or "message" or "host" or "user")
                || string.IsNullOrEmpty(r.Contains) == string.IsNullOrEmpty(r.Pattern))
            {
                return "A rule needs a name (at most 60 characters), flag or drop, a field (line, message, host, user) and either a text or a pattern.";
            }
            if (r.Pattern is { Length: > 0 } pattern)
            {
                try
                {
                    _ = Matcher.Compile(pattern);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
                {
                    return $"Rule \"{r.Name}\": its pattern is not one that can be run (no back-references or look-around).";
                }
            }
        }
        if (FlagWhen.Keys.FirstOrDefault(k => !Questions.ContainsKey(k)) is { } unknown)
        {
            return $"\"Flag when\" names \"{unknown}\", which is not one of the questions.";
        }
        if (RouteAt is < 0.5 or > 1 || Sample is < 0 or > 1 || RetainDays is < 1 or > 3650 || MostQueued is < 1000 or > 5_000_000
            || MostRunsPerHour is < 0 or > 60 || ReportEveryHours is < 0 or > 744)
        {
            return "A number is out of range: route at 0.5–1, sample 0–1, keep 1–3650 days, queue 1,000–5,000,000, 0–60 runs an hour, report every 0–744 hours.";
        }
        if (Skills.Count > Chat.SkillLibrary.MostPerMessage)
        {
            return $"At most {Chat.SkillLibrary.MostPerMessage} skills.";
        }
        return ReportEmails.Count > 20 ? "At most 20 report addresses." : null;
    }
}

/// <summary>The rules, ready to run. Patterns run without back-tracking, so no line can hold the worker up.</summary>
public sealed class Matcher(PipelineSpec spec)
{
    private readonly (PipelineRule Rule, Regex? Pattern)[] _rules =
        [.. spec.Rules.Select(r => (r, r.Pattern is { Length: > 0 } p ? Compile(p) : null))];

    public static Regex Compile(string pattern) =>
        new(pattern, RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    /// <summary>The names of the rules that flag it, and whether one drops it (a flag wins over a drop).</summary>
    public (List<string> Flags, bool Drop) Match(LogEvent e)
    {
        List<string> flags = [];
        var drop = false;
        foreach (var (rule, pattern) in _rules)
        {
            var value = rule.Field switch { "message" => e.Message, "host" => e.Host, "user" => e.User, _ => e.Text };
            if (value is null)
            {
                continue;
            }
            bool hit;
            try
            {
                hit = pattern is not null ? pattern.IsMatch(value) : value.Contains(rule.Contains!, StringComparison.OrdinalIgnoreCase);
            }
            catch (RegexMatchTimeoutException)
            {
                hit = false;
            }
            if (hit && rule.Action == "flag")
            {
                flags.Add(rule.Name);
            }
            else if (hit)
            {
                drop = true;
            }
        }
        return (flags, drop && flags.Count == 0);
    }
}
