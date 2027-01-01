// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Chat;

/// <summary>
/// One memory a person or their agent shares with the company. It is no <see cref="Memory"/>: those are a person's own (or an
/// admin's notes for everyone) in a table of their own, so no query over people's memories reaches this one, nor the reverse.
/// Nobody but its author reads it until an admin approves it; then those of its scope do.
/// </summary>
public sealed class CompanyMemory
{
    /// <summary>Taken back by its author: only they see it, admins included.</summary>
    public const string Private = "private";
    public const string Proposed = "proposed";
    public const string Approved = "approved";
    public const string Rejected = "rejected";

    /// <summary>About no project: for everyone who may read the company's memory (Code Arena's word for such a memory).</summary>
    public const string Person = "person";
    /// <summary>For a group's members.</summary>
    public const string Team = "team";
    /// <summary>For who may open its project here, or read its repository on the code host.</summary>
    public const string Project = "project";
    public static readonly string[] Scopes = [Person, Team, Project];

    public const string FromCodeArena = "code-arena";
    public const string FromChat = "chat";
    public const string FromWeb = "web";

    /// <summary>Short: nine of them, with their commas, fit in the 128 characters of Code Arena's X-Arena-Memory header.</summary>
    public const int IdLength = 12;
    public const int MostTags = 10;
    public const int MostTag = 40;
    public const int MostRepository = 400;
    public const int MostSourceId = 128;
    public const int MostReason = 300;

    /// <summary>The words' language for the search's index.</summary>
    public const string SearchWords = "english";

    public required string Id { get; set; }
    /// <summary>Whose it is; null: they were deleted, and only an approved one is left.</summary>
    public Guid? AuthorId { get; set; }
    public required string Text { get; set; }
    public string[] Tags { get; set; } = [];
    public string Scope { get; set; } = Person;
    public Guid? GroupId { get; set; }
    public Guid? ProjectId { get; set; }
    /// <summary>host/group/name; empty: none.</summary>
    public string Repository { get; set; } = "";
    /// <summary>The id the memory has where it came from: told to its author only.</summary>
    public string SourceId { get; set; } = "";
    /// <summary>code-arena, chat or web.</summary>
    public string From { get; set; } = FromWeb;
    /// <summary>The agent that shared it; empty: the person did.</summary>
    public string Agent { get; set; } = "";
    public string State { get; set; } = Proposed;
    /// <summary>Goes up with each change of its words: an approval names the one that was read.</summary>
    public int Version { get; set; } = 1;
    public DateTimeOffset ProposedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedById { get; set; }
    /// <summary>Why it was rejected, for its author.</summary>
    public string Reason { get; set; } = "";
}

/// <summary>What the company shares of its people's and agents' memories: one row, the admins' (Admin → Company memory).</summary>
public sealed class CompanyMemoryPolicy
{
    public const int TheOne = 1;

    public const string Off = "off";
    /// <summary>Only what the lists below name is taken and served.</summary>
    public const string Limited = "limited";
    /// <summary>Every scope and tag.</summary>
    public const string Approval = "approval";
    public static readonly string[] Modes = [Off, Limited, Approval];

    public const int MostChars = 8000;

    public int Id { get; set; } = TheOne;
    public string Mode { get; set; } = Off;
    /// <summary>In limited: the scopes; none named, none is taken.</summary>
    public string[] Scopes { get; set; } = [];
    /// <summary>In limited: the groups (of scope team), projects and repositories (of scope project), and tags. Empty: any.</summary>
    public Guid[] Groups { get; set; } = [];
    public Guid[] Projects { get; set; } = [];
    public string[] Repositories { get; set; } = [];
    public string[] Tags { get; set; } = [];
    /// <summary>Agents that may neither read nor share, by name.</summary>
    public string[] AgentsOff { get; set; } = [];
    public int MaxChars { get; set; } = 1000;
    /// <summary>Days an approved one is kept; 0: until someone removes it.</summary>
    public int KeepDays { get; set; }
    /// <summary>Days an undecided or a rejected one is kept; 0: until its author removes it.</summary>
    public int UndecidedDays { get; set; } = 90;
    public DateTimeOffset UpdatedAt { get; set; }
}
