// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;

namespace Llm.Core.Code;

/// <summary>A repository a code review reads, and where in it.</summary>
/// <param name="Host">gitlab, github or gitea (the code hosts Core Intel knows), or url (one named by its address, in <paramref name="Project"/>).</param>
/// <param name="Project">Its path on the host (group/project, owner/repo); for url, its https address.</param>
/// <param name="RefKind">branch, tag or commit; null with no ref of its own.</param>
/// <param name="Ref">The branch, tag or commit; null: the task's default ref, else the repository's default branch.</param>
/// <param name="Commit">In a run: the commit that ref was when the run started, once it is known.</param>
public sealed record ReviewRepo(string Host, string Project, string? RefKind = null, string? Ref = null, string? Commit = null)
{
    public const string GitLab = "gitlab";
    public const string GitHub = "github";
    public const string Gitea = "gitea";
    public const string Url = "url";

    public const string Branch = "branch";
    public const string Tag = "tag";
    public const string CommitId = "commit";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>As the tables keep them (jsonb).</summary>
    public static string Write(IEnumerable<ReviewRepo> repos) => JsonSerializer.Serialize(repos, Json);

    public static List<ReviewRepo> Read(string json) => JsonSerializer.Deserialize<List<ReviewRepo>>(json, Json) ?? [];
}

/// <summary>
/// A code review kept to run again: what to look for (its preset), which repositories at which refs, together or each by
/// itself, and when. Its owner's; when <see cref="Shared"/>, everyone who may run reviews sees it and runs it as themselves.
/// </summary>
public sealed class CodeReviewTask
{
    /// <summary>The security review: packages, scanners, and the places data reaches a dangerous call.</summary>
    public const string Security = "security";
    /// <summary>What changed between two points, as a report.</summary>
    public const string ChangeReport = "change-report";
    /// <summary>The person's own question, with skills and knowledge packs.</summary>
    public const string Custom = "custom";

    /// <summary>One look across the repositories as well as into each.</summary>
    public const string Together = "together";
    /// <summary>Each repository by itself, then one report of them all.</summary>
    public const string Separate = "separate";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid OwnerId { get; set; }
    public required string Name { get; set; }
    public string Preset { get; set; } = Security;
    /// <summary>What to look for, for the custom preset.</summary>
    public string Prompt { get; set; } = "";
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
    /// <summary>When it runs by itself: five-field cron, in UTC; null: only when asked.</summary>
    public string? Schedule { get; set; }
    /// <summary>Its next scheduled run. Moving it on is how one replica claims the run, so a schedule never starts twice.</summary>
    public DateTimeOffset? NextRunAt { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Shared { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// One run of a code review, as the person who ran it (a scheduled one: the task's owner): the code read with their own
/// access, its cost theirs, its results theirs (and the reviews admins') to see.
/// </summary>
public sealed class CodeReviewRun
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";

    public const string Manual = "manual";
    public const string BySchedule = "schedule";
    public const string ByApi = "api";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The task it is a run of; null: a one-off, or its task was deleted.</summary>
    public Guid? TaskId { get; set; }
    public Guid UserId { get; set; }
    public string Preset { get; set; } = CodeReviewTask.Security;
    public string Status { get; set; } = Queued;
    public string? Step { get; set; }
    public string? Model { get; set; }
    public string Mode { get; set; } = CodeReviewTask.Together;
    /// <summary>What a change report covers (a <see cref="ReviewPeriod"/>, JSON), as its task had it then.</summary>
    public string? Period { get; set; }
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
    public string Trigger { get; set; } = Manual;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
}
