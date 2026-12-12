// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Core.Chat;

/// <summary>
/// A person's thumbs up or down on an answer (its last message), with a reason when
/// down. One per person per answer; changed by rating again. It goes with the answer.
/// </summary>
public sealed class AnswerFeedback
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid MessageId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid UserId { get; set; }
    public bool Up { get; set; }
    /// <summary>Down only: wrong, incomplete, too_long, unsafe, ignored_instructions or other.</summary>
    public string? Reason { get; set; }
    /// <summary>The person's own words with a down vote.</summary>
    public string? Comment { get; set; }
    /// <summary>Down only: the person shared the chat with the admins, who may then read it from the quality page.</summary>
    public bool Shared { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// An API request in the request log (Admin → Request log): the question it asked last and the answer, cut at
/// <see cref="MaxText"/> characters each; whose key, which model, the tokens. The chat's questions and answers are read from
/// the chats themselves; these are the requests with a key, which nothing else keeps. Kept Retention:RequestLogDays.
/// </summary>
public sealed class RequestLogEntry
{
    /// <summary>When the app answering it last said it still was (while it waits or runs): an abandoned line is ended by it.</summary>
    public DateTimeOffset? SeenAt { get; set; }

    public const int MaxText = 20_000;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    /// <summary>The key's hash at the gateway (never the key).</summary>
    public string? KeyToken { get; set; }
    public required string Model { get; set; }
    public required string Prompt { get; set; }
    public string? Answer { get; set; }
    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    /// <summary>The gateway's status for it (200 for an answer; 0 while it waits or runs).</summary>
    public int Status { get; set; }
    /// <summary>Where it is: <see cref="Waiting"/>, <see cref="Running"/>, <see cref="Done"/>, <see cref="Failed"/>, <see cref="Stopped"/> or <see cref="Refused"/>.</summary>
    public string State { get; set; } = Done;
    /// <summary>Why it failed or was refused, as the caller was told.</summary>
    public string? Error { get; set; }
    /// <summary>From its arrival to its end, the wait for its turn included.</summary>
    public int? DurationMs { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Its tags (review, security, …: Tags:Known), a reviewer's or the small model's.</summary>
    public List<string> Tags { get; set; } = [];
    /// <summary>What it asked and got in a sentence or two (Summarize and tag); null until summarized.</summary>
    public string? Brief { get; set; }
    /// <summary>The chat or Code Arena session it was a step of (its chat:ID tag), when it named one: its run.</summary>
    public Guid? ChatId { get; set; }
    /// <summary>
    /// Which thread of its run it was a step of: its first messages' print, the same for every step of one agent (the main
    /// one, or a sub-agent with its own start).
    /// </summary>
    public string? Thread { get; set; }
    /// <summary>Where its stored messages start (<see cref="RequestLogBody"/>): those before were the thread's step before's.</summary>
    public int? From { get; set; }

    /// <summary>In line for its turn (the key's, the model's).</summary>
    public const string Waiting = "waiting";
    /// <summary>With the model, being answered.</summary>
    public const string Running = "running";
    public const string Done = "done";
    /// <summary>The model or the gateway answered with an error, or could not be reached.</summary>
    public const string Failed = "failed";
    /// <summary>The caller went away before the answer was whole: what had come is kept.</summary>
    public const string Stopped = "stopped";
    /// <summary>Not let in: the line was full, or it waited past the limit.</summary>
    public const string Refused = "refused";
}

/// <summary>
/// An API request in full, kept with its line in the request log and gone with it: what it sent (the messages new since its
/// thread's step before, the tools it offered, its settings) and what it got (the thinking, the words, each tool call with
/// its arguments), each as gzipped JSON.
/// </summary>
public sealed class RequestLogBody
{
    /// <summary>The most of a request or an answer kept, before it is zipped.</summary>
    public const int MaxBytes = 8 * 1024 * 1024;

    public Guid EntryId { get; set; }
    public required byte[] Request { get; set; }
    public byte[]? Response { get; set; }
}

/// <summary>
/// A picture an API request's question carried (its image_url parts, as data), kept with its line in the request log and gone
/// with it (Retention:RequestLogDays).
/// </summary>
public sealed class RequestLogFile
{
    /// <summary>At most this many of a question's pictures are kept, each at most <see cref="MaxBytes"/>.</summary>
    public const int MaxFiles = 8;
    public const int MaxBytes = 10 * 1024 * 1024;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid EntryId { get; set; }
    public required string Name { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Data { get; set; }
}

/// <summary>
/// What a person said about Arena itself (Send feedback): an idea, a problem, praise or anything else, with the page it was
/// sent from; read, marked and answered on Admin → Feedback (the answer reaches their bell).
/// </summary>
public sealed class ProductFeedback
{
    public const string New = "new";
    public const string Read = "read";
    public const string Done = "done";
    public static readonly string[] Kinds = ["idea", "problem", "praise", "other"];
    public static readonly string[] Statuses = [New, Read, Done];

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    /// <summary>idea, problem, praise or other.</summary>
    public required string Kind { get; set; }
    public required string Text { get; set; }
    /// <summary>Where it was sent from: the page's path, or "Code Arena".</summary>
    public string? Page { get; set; }
    /// <summary>new, read or done.</summary>
    public string Status { get; set; } = New;
    /// <summary>An admin's answer, which the person gets in their bell.</summary>
    public string? Answer { get; set; }
    public Guid? AnsweredBy { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A screenshot sent with feedback (at most <c>ProductFeedbackEndpoints.MaxImages</c>): PNG, JPEG, GIF or WebP, read from its bytes.</summary>
public sealed class ProductFeedbackImage
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid FeedbackId { get; set; }
    /// <summary>Its place among the feedback's screenshots, from 0.</summary>
    public int Position { get; set; }
    public required string ContentType { get; set; }
    public required byte[] Data { get; set; }
}

/// <summary>
/// Arena: one question answered by two models, side by side and blind (Model A and
/// Model B), and the person's vote, after which the names are shown. Votes make the
/// leaderboard; they stay when the chat is deleted.
/// </summary>
public sealed class ArenaMatch
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public Guid? ConversationId { get; set; }
    public Guid QuestionId { get; set; }
    /// <summary>The first message of each answer (a child of the question), once it started.</summary>
    public Guid? AnswerA { get; set; }
    public Guid? AnswerB { get; set; }
    public required string ModelA { get; set; }
    public required string ModelB { get; set; }
    /// <summary>a, b, tie or bad (both bad); null until the person votes.</summary>
    public string? Vote { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? VotedAt { get; set; }
}

/// <summary>The tables of answer feedback and the arena.</summary>
public static class QualityModel
{
    public static void Configure(ModelBuilder builder)
    {
        builder.Entity<AnswerFeedback>(e =>
        {
            e.ToTable("answer_feedback");
            e.Property(f => f.Reason).HasMaxLength(30);
            e.Property(f => f.Comment).HasMaxLength(1000);
            e.HasIndex(f => new { f.MessageId, f.UserId }).IsUnique();
            e.HasIndex(f => f.UpdatedAt);
            e.HasIndex(f => f.ConversationId);
            e.HasOne<ChatMessage>().WithMany().HasForeignKey(f => f.MessageId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AppUser>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ArenaMatch>(e =>
        {
            e.ToTable("arena_matches");
            e.Property(m => m.ModelA).HasMaxLength(200);
            e.Property(m => m.ModelB).HasMaxLength(200);
            e.Property(m => m.Vote).HasMaxLength(10);
            e.HasIndex(m => m.ConversationId);
            e.HasIndex(m => m.VotedAt);
            e.HasOne<Conversation>().WithMany().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<AppUser>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        // The quality page counts answers by when they were written.
        builder.Entity<ChatMessage>().HasIndex(m => m.CreatedAt);
    }
}
