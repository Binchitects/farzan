// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Pipelines;

/// <summary>A decision pipeline: a stream of log lines or tasks, the questions asked of each, what flags one, and its report.</summary>
public sealed class Pipeline
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    /// <summary>Who made it: its report is written, and its flagged events' workflow run, as that person.</summary>
    public Guid? OwnerId { get; set; }
    /// <summary>Its settings (questions, rules, what flags, report), as JSON.</summary>
    public string Spec { get; set; } = "{}";
    public bool Enabled { get; set; } = true;
    /// <summary>SHA-256 of the token events are pushed with.</summary>
    public string? TokenHash { get; set; }
    /// <summary>Why the events waiting are not being read, or null.</summary>
    public string? Problem { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? NextReportAt { get; set; }
}

/// <summary>An event: waiting to be read, or kept because it was flagged, unsure or sampled. The others are only counted.</summary>
public sealed class PipelineEvent
{
    public const string Queued = "queued";
    public const string Flagged = "flagged";
    public const string Unsure = "unsure";
    public const string Sampled = "sampled";

    public long Id { get; set; }
    public Guid PipelineId { get; set; }
    public string Status { get; set; } = Queued;
    /// <summary>The event's own time, else when it came.</summary>
    public DateTimeOffset At { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    /// <summary>Not read before this (the decision model had not got to it).</summary>
    public DateTimeOffset? NotBefore { get; set; }
    public string? Host { get; set; }
    public string? User { get; set; }
    /// <summary>The line as it came, secrets masked.</summary>
    public required string Text { get; set; }
    /// <summary>The answers and the rules that matched, as JSON.</summary>
    public string? Decision { get; set; }
    /// <summary>A flagged event the pipeline's workflow has not been given yet.</summary>
    public bool Waiting { get; set; }
    /// <summary>The automation step run that sent it (and waits for its answer), or null.</summary>
    public Guid? Batch { get; set; }
}

/// <summary>
/// A data feed: a stream a person defines (pulled from an address, read from a database, pushed to, or heard on a port)
/// that one or more pipelines run on. The data is the person's own, not Arena's.
/// </summary>
public sealed class Feed
{
    public const string Http = "http";
    public const string Database = "db";
    public const string Push = "push";
    public const string Syslog = "syslog";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public Guid? OwnerId { get; set; }
    public required string Kind { get; set; }
    /// <summary>Where and how it reads (address, query, format, interval), as JSON.</summary>
    public string Spec { get; set; } = "{}";
    /// <summary>A header value or password it reads with, protected; never shown.</summary>
    public string? SecretProtected { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>The pipelines it feeds, as a JSON array of ids.</summary>
    public string Targets { get; set; } = "[]";
    /// <summary>Where the last read stopped (a time, an id, the last line), so the next read takes only what is new.</summary>
    public string? Cursor { get; set; }
    public DateTimeOffset? NextRunAt { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
    public string? LastError { get; set; }
    public long LastLines { get; set; }
    public long TotalLines { get; set; }
    /// <summary>SHA-256 of the token a push feed is sent with.</summary>
    public string? TokenHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>How many events of an hour had a value: the total, a host, a user, a tag, a rule, a message's shape.</summary>
public sealed class PipelineCount
{
    public Guid PipelineId { get; set; }
    public DateTimeOffset Hour { get; set; }
    public required string Dim { get; set; }
    public required string Value { get; set; }
    public long N { get; set; }
}

public sealed class PipelineReport
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid PipelineId { get; set; }
    public DateTimeOffset From { get; set; }
    public DateTimeOffset To { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>What the code counted, as JSON.</summary>
    public required string Figures { get; set; }
    /// <summary>The model's findings, each naming events it rests on; null when no model wrote one.</summary>
    public string? Text { get; set; }
    /// <summary>Why there is no text, or what was not delivered.</summary>
    public string? Note { get; set; }
}
