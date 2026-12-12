// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Gateway;

/// <summary>A live session: a model fed as things happen (lines, frames, sound) that keeps answering while it is open.</summary>
public sealed class LiveSession
{
    public const string Api = "api", Chat = "chat";

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    /// <summary>"api" (opened with a key) or "chat" (the person's own page).</summary>
    public string Surface { get; set; } = Api;
    public string? KeyHash { get; set; }
    public required string Model { get; set; }
    /// <summary>The model that writes down sound; null until one is needed.</summary>
    public string? Listener { get; set; }
    /// <summary>What to watch for.</summary>
    public required string Watch { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastInputAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>The last input a turn has seen.</summary>
    public long Seen { get; set; }
    public int Turns { get; set; }
    /// <summary>A reader is asking the model until then: no other starts a turn.</summary>
    public DateTimeOffset? ClaimedUntil { get; set; }
}

/// <summary>Something that went into a live session (text, a picture, sound written down) or came out (an answer, an error, its end).</summary>
public sealed class LiveItem
{
    public const string Text = "text", Image = "image", Heard = "heard", Answer = "answer", Error = "error", Closed = "closed";

    public long Seq { get; set; }
    public Guid SessionId { get; set; }
    public required string Type { get; set; }
    public string Body { get; set; } = "";
    /// <summary>A picture's bytes.</summary>
    public byte[]? Data { get; set; }
    public DateTimeOffset At { get; set; }
}
