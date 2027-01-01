// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;

namespace Llm.Core.Code;

/// <summary>A repository a code review reads, and where in it.</summary>
/// <param name="Host">gitlab: a task reads the connected GitLab alone. A report from before the tasks may name another (github, gitea).</param>
/// <param name="Project">Its path there (group/project).</param>
/// <param name="RefKind">branch, tag or commit; null with no ref of its own.</param>
/// <param name="Ref">The branch, tag or commit; null: the task's default ref, else the repository's default branch.</param>
/// <param name="Commit">In a run: the commit that ref was when the run started, once it is known.</param>
/// <param name="FromKind">tag or commit; null with no boundary of its own.</param>
/// <param name="From">A change report's boundary in this repository: what came after this tag or commit, up to its ref, is read. Null: the task's period.</param>
/// <param name="FromCommit">In a run: the commit that boundary was, once its history is read.</param>
public sealed record ReviewRepo(string Host, string Project, string? RefKind = null, string? Ref = null, string? Commit = null, string? FromKind = null, string? From = null,
    string? FromCommit = null)
{
    public const string GitLab = "gitlab";

    public const string Branch = "branch";
    public const string Tag = "tag";
    public const string CommitId = "commit";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>As the tables keep them (jsonb).</summary>
    public static string Write(IEnumerable<ReviewRepo> repos) => JsonSerializer.Serialize(repos, Json);

    public static List<ReviewRepo> Read(string json) => JsonSerializer.Deserialize<List<ReviewRepo>>(json, Json) ?? [];
}

/// <summary>
/// How far an agentic review may go, and how much of the machine its sandbox gives it. The run ends at the first limit it
/// reaches and keeps what it had found by then.
/// </summary>
/// <param name="MaxTurns">The model's turns.</param>
/// <param name="MaxSeconds">The agent's own time, in seconds.</param>
/// <param name="MaxCost">What its model calls may cost, at the models' prices; null: no limit of its own.</param>
/// <param name="MaxTokens">The tokens of its model calls in all, read and written.</param>
/// <param name="Cpus">The processors it may use.</param>
/// <param name="MemoryMb">The memory, in MB.</param>
/// <param name="DiskMb">What it may write, in MB.</param>
/// <param name="WallSeconds">The sandbox's own clock: whatever still runs then is killed.</param>
public sealed record AgentLimits(int MaxTurns = 60, int MaxSeconds = 1_800, decimal? MaxCost = null, long MaxTokens = 1_000_000, int Cpus = 2, int MemoryMb = 2_048, int DiskMb = 1_024,
    int WallSeconds = 2_100)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>As the tables keep them (jsonb): one not said is at its default.</summary>
    public string Write() => JsonSerializer.Serialize(this, Json);

    public static AgentLimits Read(string json) => JsonSerializer.Deserialize<AgentLimits>(json, Json) ?? new();
}

/// <summary>
/// A code review kept to run again: what to look for (its preset), which repositories at which refs, together or each by
/// itself. It runs when someone runs it. Its owner's; when <see cref="Shared"/>, everyone who may run reviews sees it and runs it as themselves.
/// </summary>
public sealed class CodeReviewTask
{
    /// <summary>The security review: packages, scanners, and the places data reaches a dangerous call.</summary>
    public const string Security = "security";
    /// <summary>What changed between two points, as a report.</summary>
    public const string ChangeReport = "change-report";
    /// <summary>The person's own question, with skills and knowledge packs.</summary>
    public const string Custom = "custom";

    /// <summary>Arena asks the model about the places worth a look: one question each, no tools.</summary>
    public const string Quick = "quick";
    /// <summary>Code Arena works through a copy of the code in a sandbox of its own, within the task's limits.</summary>
    public const string Agentic = "agentic";

    /// <summary>One look across the repositories as well as into each.</summary>
    public const string Together = "together";
    /// <summary>Each repository by itself, then one report of them all.</summary>
    public const string Separate = "separate";

    public const string AutoSkills = "auto";
    public const string FixedSkills = "fixed";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OwnerId { get; set; }
    public required string Name { get; set; }
    public string Preset { get; set; } = Security;
    /// <summary>What to look for: the custom preset's whole question; for the others, what is asked besides their own.</summary>
    public string Prompt { get; set; } = "";
    /// <summary>auto: the model chooses skills for each repository, beside those of <see cref="SkillIds"/>; fixed: those alone.</summary>
    public string SkillMode { get; set; } = AutoSkills;
    /// <summary>The skills used in any case, in order.</summary>
    public List<Guid> SkillIds { get; set; } = [];
    /// <summary>The knowledge packs it may quote, by name.</summary>
    public List<string> PackIds { get; set; } = [];
    /// <summary>The Core Intel scope its reading is locked to; null: whatever its person may read. One deleted since stops its runs, and never widens them.</summary>
    public Guid? ScopeId { get; set; }
    /// <summary>The model; null: the default of whoever runs it.</summary>
    public string? Model { get; set; }
    /// <summary>Its repositories, a JSON list of <see cref="ReviewRepo"/>.</summary>
    public string Repos { get; set; } = "[]";
    /// <summary>The branch, tag or commit of each repository that names none; null: each one's default branch.</summary>
    public string? DefaultRef { get; set; }
    public string Mode { get; set; } = Together;
    /// <summary>What a change report covers (a <see cref="ReviewPeriod"/>, JSON); null for the other presets.</summary>
    public string? Period { get; set; }
    /// <summary>quick or agentic.</summary>
    public string Engine { get; set; } = Quick;
    /// <summary>An agentic run's limits: JSON of <see cref="AgentLimits"/>.</summary>
    public string Limits { get; set; } = "{}";
    public bool Shared { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// One run of a code review, as the person who ran it: the code read with their own access, its cost theirs, its results theirs (and the reviews admins') to see.
/// </summary>
public sealed class CodeReviewRun
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
    /// <summary>An agentic run that ended before its work did (a limit, a question only a person answers, nothing more it could do): what it found is kept, and <see cref="Error"/> says why.</summary>
    public const string Stopped = "stopped";

    public const string Manual = "manual";
    /// <summary>An automation's flow asked for it.</summary>
    public const string ByApi = "api";
    /// <summary>A security review from before there were tasks: its result alone is kept.</summary>
    public const string Earlier = "earlier";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The task it is a run of; null: an automation asked for it, it is from before the tasks, or its task was deleted.</summary>
    public Guid? TaskId { get; set; }
    public Guid UserId { get; set; }
    /// <summary>What it is called: its task's name as it was then; null: nobody named it.</summary>
    public string? Title { get; set; }
    public string Preset { get; set; } = CodeReviewTask.Security;
    /// <summary>What was asked, as its task had it then.</summary>
    public string Prompt { get; set; } = "";
    /// <summary>The skills it used and how they were chosen: JSON of <see cref="RunSkills"/>.</summary>
    public string Skills { get; set; } = "{}";
    public string Status { get; set; } = Queued;
    public string? Step { get; set; }
    public string? Model { get; set; }
    public string Mode { get; set; } = CodeReviewTask.Together;
    /// <summary>What a change report covers (a <see cref="ReviewPeriod"/>, JSON), as its task had it then.</summary>
    public string? Period { get; set; }
    public string Engine { get; set; } = CodeReviewTask.Quick;
    /// <summary>An agentic run's limits, as they were when it was asked for.</summary>
    public string Limits { get; set; } = "{}";
    /// <summary>The repositories as they were asked for, each with the commit read once it is known: a JSON list of <see cref="ReviewRepo"/>.</summary>
    public string Repos { get; set; } = "[]";
    /// <summary>The security review's batch: its scans are the repositories' own reviews.</summary>
    public Guid? BatchId { get; set; }
    /// <summary>The change report it wrote.</summary>
    public Guid? ReportId { get; set; }
    /// <summary>The combined report, as Markdown.</summary>
    public string? Summary { get; set; }
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    /// <summary>Why it failed; on one that is done, the repositories that could not be read and why.</summary>
    public string? Error { get; set; }
    /// <summary>Why the agent ended, in its own word (completed, max_turns, needs_decision…); null: not an agentic run, or the agent said nothing.</summary>
    public string? ExitReason { get; set; }
    /// <summary>The agent's checklist as it ended: JSON, a list of {repo, id, text, status}.</summary>
    public string? Checklist { get; set; }
    public string Trigger { get; set; } = Manual;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>What the agent of an agentic run did, message by message: kept beside the run, so a list of runs never reads it.</summary>
public sealed class CodeReviewTranscript
{
    public Guid RunId { get; set; }
    /// <summary>A JSON list of the agent's sessions: {repo, messages}. Text, not jsonb: it is shown, never searched.</summary>
    public string Messages { get; set; } = "[]";
    /// <summary>It was longer than is kept: its oldest messages are gone.</summary>
    public bool Cut { get; set; }
}
