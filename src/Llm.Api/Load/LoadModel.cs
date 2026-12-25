// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;

namespace Llm.Api.Load;

/// <summary>What a load test asks: a ramp of users, each asking, thinking, and asking again for a time, step by step.</summary>
public sealed record LoadParams
{
    public const int MostUsers = 1024;
    public const int MostSteps = 64;
    /// <summary>
    /// Through the gateway each answer is booked in the ledger, and those writes share the app's database connections (100 by
    /// default) with everyone's requests: more users than this ask an engine straight.
    /// </summary>
    public const int MostUsersThroughGateway = 128;

    public int StartUsers { get; init; } = 1;
    public int StepUsers { get; init; } = 4;
    public int MaxUsers { get; init; } = 32;
    /// <summary>How long each step holds its users.</summary>
    public int StepSeconds { get; init; } = 30;
    /// <summary>What a user waits between an answer and the next question.</summary>
    public double ThinkSeconds { get; init; } = 1;
    /// <summary>questions, stories or code: what the users ask.</summary>
    public string PromptSet { get; init; } = "questions";
    /// <summary>About how long each prompt is, in tokens (the set's words, padded).</summary>
    public int PromptTokens { get; init; } = 64;
    public int MaxTokens { get; init; } = 128;
    public bool Stream { get; init; } = true;
    /// <summary>A request that takes longer is an error (timeout).</summary>
    public int RequestTimeoutSeconds { get; init; } = 120;
    /// <summary>A step is cut short, and the ramp ends, when this share of its answers are errors.</summary>
    public double StopErrorPercent { get; init; } = 50;
    /// <summary>The knee's limits: the highest users whose latency (at <see cref="KneePercentile"/>) and error rate stay within them.</summary>
    public double KneeLatencyMs { get; init; } = 10_000;
    public double KneeErrorPercent { get; init; } = 1;
    public int KneePercentile { get; init; } = 95;

    public static readonly string[] PromptSets = ["questions", "stories", "code"];

    /// <summary>The users of each step: start, then step more each time, and the most as the last (a ramp that does not land on it still reaches it).</summary>
    public IReadOnlyList<int> Steps()
    {
        var steps = new List<int>();
        for (long u = StartUsers; u <= MaxUsers && steps.Count <= MostSteps; u += Math.Max(1, StepUsers))
        {
            steps.Add((int)u);
        }
        if (steps.Count > 0 && steps[^1] < MaxUsers && steps.Count <= MostSteps)
        {
            steps.Add(MaxUsers);
        }
        return steps;
    }

    /// <summary>What is wrong with the parameters, or null.</summary>
    public string? Problem() =>
        StartUsers < 1 || MaxUsers < StartUsers ? "Start with at least one user, and go up to as many or more."
        : MaxUsers > MostUsers ? $"At most {MostUsers} users."
        : StepUsers < 1 ? "A step adds at least one user."
        : Steps().Count > MostSteps ? $"At most {MostSteps} steps: raise the step or lower the most users."
        : StepSeconds is < 1 or > 3600 ? "A step lasts 1 second to an hour."
        : ThinkSeconds is < 0 or > 600 || double.IsNaN(ThinkSeconds) ? "Think time is 0 to 600 seconds."
        : !PromptSets.Contains(PromptSet) ? $"The prompts are {string.Join(", ", PromptSets)}."
        : PromptTokens is < 1 or > 32_000 ? "A prompt is 1 to 32,000 tokens."
        : MaxTokens is < 1 or > 32_000 ? "An answer is 1 to 32,000 tokens at most."
        : RequestTimeoutSeconds is < 1 or > 3600 ? "A request's time limit is 1 second to an hour."
        : StopErrorPercent is <= 0 or > 100 ? "The error limit that stops a step is above 0 and up to 100 %."
        : KneeLatencyMs <= 0 ? "The latency limit is above zero."
        : KneeErrorPercent is < 0 or > 100 ? "The knee's error limit is 0 to 100 %."
        : KneePercentile is not (50 or 95 or 99) ? "The knee's latency is the 50th, 95th or 99th percentile."
        : null;
}

/// <summary>A GPU, queue and power reading during a step; each null when the stack does not say.</summary>
public sealed record ProbeSample(double? GpuBusyPercent, double? VramMiB, double? PowerWatts, int? QueueDepth);

/// <summary>One step of the ramp as it ended: everything but the answers' words.</summary>
public sealed record StepResult
{
    public int Users { get; init; }
    public double Seconds { get; init; }
    /// <summary>Answers that ended in the step (good or not).</summary>
    public int Requests { get; init; }
    public int Ok { get; init; }
    public int Errors { get; init; }
    public Dictionary<string, int> ErrorKinds { get; init; } = [];
    /// <summary>Null with no streamed answer.</summary>
    public double? FirstTokenP50Ms { get; init; }
    public double? FirstTokenP95Ms { get; init; }
    public double? FirstTokenP99Ms { get; init; }
    public double? LatencyP50Ms { get; init; }
    public double? LatencyP95Ms { get; init; }
    public double? LatencyP99Ms { get; init; }
    public long OutputTokens { get; init; }
    /// <summary>All users together.</summary>
    public double TokensPerSecond { get; init; }
    /// <summary>What one user got while their answer was written (the mean of the answers').</summary>
    public double? TokensPerSecondPerUser { get; init; }
    public int PeakInFlight { get; init; }
    public double? GpuBusyPercent { get; init; }
    public double? VramMiB { get; init; }
    public double? PowerWatts { get; init; }
    public int? QueueDepth { get; init; }
    /// <summary>The step was cut short: too many answers were errors.</summary>
    public bool StoppedEarly { get; init; }

    public double ErrorPercent => Requests == 0 ? 0 : 100.0 * Errors / Requests;
}

/// <summary>The knee: how many users a model carries within the limits.</summary>
public static class Knee
{
    /// <summary>
    /// The most users of the steps from the first that all stay within the limits (the latency at the percentile, the error
    /// rate); a step with no answer does not. Null when the first step is already past them.
    /// </summary>
    public static int? Of(IEnumerable<StepResult> steps, double latencyMs, double errorPercent, int percentile)
    {
        int? users = null;
        foreach (var s in steps)
        {
            var latency = percentile switch { 99 => s.LatencyP99Ms, 50 => s.LatencyP50Ms, _ => s.LatencyP95Ms };
            if (s.Ok == 0 || s.ErrorPercent > errorPercent || latency is not { } l || l > latencyMs)
            {
                break;
            }
            users = s.Users;
        }
        return users;
    }

    /// <summary>The value this share of the values are at or below (nearest rank); null with none. The values must be sorted.</summary>
    public static double? Percentile(IReadOnlyList<double> sorted, double share) =>
        sorted.Count == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(share * sorted.Count) - 1, 0, sorted.Count - 1)];
}

/// <summary>The words users ask. Every prompt begins with its own number, so no engine answers one from another's cache.</summary>
public static class LoadPrompts
{
    private static readonly string[] Questions =
    [
        "Explain in a few sentences why the sky is blue.", "What is the difference between a list and a tuple in Python?", "Give me three tips for a job interview.",
        "How does a hash table work?", "Summarise what a REST API is.", "What should I pack for a weekend hike?", "Why do leaves change colour in autumn?",
    ];

    private static readonly string[] Stories =
    [
        "Write a story of about 300 words about a lighthouse keeper.", "Write a short story about a robot who learns to paint.",
        "Tell a story about two friends who find a map in an old book.", "Write a story about the last train of the night.",
    ];

    private static readonly string[] Code =
    [
        "Write a Python function that merges two sorted lists.", "Write a function in C# that reverses the words of a sentence.",
        "Write a SQL query that finds the second highest salary.", "Write a JavaScript debounce function.",
    ];

    private const string Filler = "The ship's log says the weather was calm and the crew checked the ropes and the sails at dawn. ";

    /// <summary>The prompt number <paramref name="number"/> of a set, about <paramref name="tokens"/> tokens long (about 4 characters a token).</summary>
    public static string Make(string set, int number, int tokens)
    {
        var from = set switch { "stories" => Stories, "code" => Code, _ => Questions };
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"[{number}] ");
        var chars = Math.Max(0, tokens * 4 - text.Length);
        var ask = from[number % from.Length];
        if (chars > ask.Length + Filler.Length)
        {
            text.Append("Background, which you may ignore: ");
            while (text.Length < tokens * 4 - ask.Length - 2)
            {
                text.Append(Filler);
            }
            text.Append('\n');
        }
        text.Append(ask);
        return text.ToString();
    }
}
