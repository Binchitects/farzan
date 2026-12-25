// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api.Load;

/// <summary>What a load test would take, said before it starts: its size, the limits that hold it, and whether it needs a yes.</summary>
public sealed record LoadEstimate
{
    /// <summary>A test this big, or this long, is not started without a confirm.</summary>
    public const int ConfirmUsers = 32;
    public const int ConfirmSeconds = 600;
    public const long ConfirmTokens = 2_000_000;

    public IReadOnlyList<int> Steps { get; init; } = [];
    public int PeakUsers { get; init; }
    public int Seconds { get; init; }
    /// <summary>At most about: each answer taken to last a second at the least.</summary>
    public long Requests { get; init; }
    public long OutputTokens { get; init; }
    public long? FilesSoft { get; init; }
    public int? FilesOpen { get; init; }
    public long FilesNeeded { get; init; }
    /// <summary>The connections the test opens at most: one to each user.</summary>
    public int Connections { get; init; }
    public bool NeedsConfirm { get; init; }
    public IReadOnlyList<string> Reasons { get; init; } = [];
    /// <summary>What stops the test from starting (the open-files limit); empty when nothing does.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    public static LoadEstimate Of(LoadParams p, FileLimits files)
    {
        var steps = p.Steps();
        var seconds = steps.Count * p.StepSeconds;
        // A user asks, waits for the answer (a second at the least) and thinks: that is as often as it can ask.
        var requests = steps.Sum(u => (long)u * (long)Math.Ceiling(p.StepSeconds / (p.ThinkSeconds + 1)));
        var tokens = requests * p.MaxTokens;
        var peak = steps.Count == 0 ? 0 : steps[^1];
        var reasons = new List<string>();
        if (peak >= ConfirmUsers)
        {
            reasons.Add($"{peak} users ask at once.");
        }
        if (seconds > ConfirmSeconds)
        {
            reasons.Add($"It takes {seconds / 60} minutes.");
        }
        if (tokens > ConfirmTokens)
        {
            reasons.Add($"Its answers may be {tokens:N0} tokens.");
        }
        var problems = new List<string>();
        if (files.Problem(peak) is { } problem)
        {
            problems.Add(problem);
        }
        return new LoadEstimate
        {
            Steps = steps, PeakUsers = peak, Seconds = seconds, Requests = requests, OutputTokens = tokens, FilesSoft = files.Soft, FilesOpen = files.Open,
            FilesNeeded = FileLimits.Needed(peak, files.Open ?? 64), Connections = peak, NeedsConfirm = reasons.Count > 0, Reasons = reasons, Problems = problems,
        };
    }
}
