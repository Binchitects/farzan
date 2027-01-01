// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Core.Gateway;

/// <summary>
/// One request to a model, whatever became of it (done, failed, stopped, refused, answered from the cache): who asked, by
/// which way, which model and where it was answered, its tokens and cost, how long it took. The app's own ledger, in place of
/// LiteLLM's spend logs; pictures, videos, sound and music the app makes itself are booked here too.
/// </summary>
public sealed class GatewayRequest
{
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Stopped = "stopped";
    public const string Refused = "refused";
    public const string Cached = "cached";

    /// <summary>The same as the request log's line when the request is logged there.</summary>
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public DateTimeOffset StartedAt { get; set; }
    /// <summary>When its first word came: the time to first token.</summary>
    public DateTimeOffset? FirstTokenAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public int DurationMs { get; set; }
    /// <summary>chat (a conversation's turn), app (the app's side requests), api (people's keys), studio (a workspace's key), media (made by the app).</summary>
    public required string Surface { get; set; }
    /// <summary>chat, completion, embedding, image, image_edit, transcription, translation, speech, video, music, 3d, rerank.</summary>
    public required string Call { get; set; }
    /// <summary>A model asked by the app past its gateway: the studio's servers, an embedder, a reranker, a load test.</summary>
    public const string Internal = "internal";
    /// <summary>openai, anthropic, responses, completions or internal.</summary>
    public string Protocol { get; set; } = "openai";
    /// <summary>The credit it counts against: chat, api, pictures, video or speech.</summary>
    public required string CreditKind { get; set; }
    public Guid? UserId { get; set; }
    /// <summary>The person's email, lower case, as it was when they asked; null: no one; "erased" after their data was erased.</summary>
    public string? Person { get; set; }
    /// <summary>The API key's SHA-256 in hex; null for the app's own requests.</summary>
    public string? KeyHash { get; set; }
    public string? KeyAlias { get; set; }
    /// <summary>What part of the app asked (title, safeguards, deck, meetings…), for its side requests.</summary>
    public string? Tag { get; set; }
    /// <summary>Who or what asked (Admin → Request log → Model use): an agent, an automation, a review…</summary>
    public SourceKind SourceKind { get; set; }
    /// <summary>The id of the run, job, review or chat it is part of; empty: none.</summary>
    public string SourceRef { get; set; } = "";
    /// <summary>The agent's, automation's or feature's name as it was then; empty: none.</summary>
    public string SourceName { get; set; } = "";
    /// <summary>The company memories it was given (Llm.Core.Chat.CompanyMemory), by their ids: never their words.</summary>
    public string[] SourceMemories { get; set; } = [];
    public Guid? ConversationId { get; set; }
    /// <summary>The project it counts to (Llm.Core.Projects.Project): its chat's, or the one its caller tagged it with.</summary>
    public Guid? ProjectId { get; set; }
    /// <summary>How the request got its project: chat (its chat's), key (a project's key), header (X-Arena-Project), metadata (metadata.project), tag (Code Arena's project:ID), forced (one an admin put on the person), inferred (the judge read it as that project's); null: none.</summary>
    public string? ProjectSource { get; set; }
    /// <summary>The judge's reading of a request with no project (ProjectJudge): related (put in a project, inferred), unrelated (to every project of the person's), unjudged (its words are not kept), no-project (the person is in none).</summary>
    public string? ProjectFit { get; set; }
    /// <summary>Why, in a sentence: the judge's, or what kept it from judging.</summary>
    public string? ProjectFitReason { get; set; }
    /// <summary>The model's name as callers ask for it.</summary>
    public required string Model { get; set; }
    /// <summary>Where it was answered: llamacpp, vllm:flash@1, remote:gpu2, imagegen…</summary>
    public string? Deployment { get; set; }
    /// <summary>The model asked for, when its fallback answered.</summary>
    public string? FallbackFrom { get; set; }
    public short Attempts { get; set; } = 1;
    public int PromptTokens { get; set; }
    public int CachedTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int? ReasoningTokens { get; set; }
    /// <summary>Prompt and completion tokens together (stored by the database).</summary>
    public int TotalTokens { get; private set; }
    /// <summary>The tokens were estimated (a stream stopped before its usage came).</summary>
    public bool UsageEstimated { get; set; }
    public decimal Cost { get; set; }
    /// <summary>The prices it was charged at, per million tokens: prompt, prompt from the cache, written. Null before 8.7 and for media.</summary>
    public decimal? PriceInput { get; set; }
    public decimal? PriceCached { get; set; }
    public decimal? PriceOutput { get; set; }
    /// <summary>Media's price per unit it was charged at: a picture, a second of sound or video, a character read aloud.</summary>
    public decimal? UnitPrice { get; set; }
    /// <summary>What it was first charged, when its cost was since worked out again (the difference is shown as an adjustment).</summary>
    public decimal? FirstCost { get; set; }
    /// <summary>The account it is charged to (<see cref="BillingAccount"/>); null: none was open for its person when it was made.</summary>
    public Guid? AccountId { get; set; }
    /// <summary>The length of sound, video or music made or transcribed.</summary>
    public double? Seconds { get; set; }
    public int? Pictures { get; set; }
    public int? Characters { get; set; }
    /// <summary>done, failed, stopped, refused or cached.</summary>
    public required string Status { get; set; }
    public short HttpStatus { get; set; }
    /// <summary>Why it was refused: rpm, tpm, parallel, budget, credit, blocked, expired, disabled, api_off, model, safeguards, busy, too_long, room.</summary>
    public string? Refusal { get; set; }
    public string? Error { get; set; }
    /// <summary>LiteLLM's request id for a row brought over from its spend logs.</summary>
    public string? SourceId { get; set; }
}

/// <summary>
/// An API key, kept by the app (only its SHA-256, as LiteLLM kept it, so keys made before still work): a person's main key,
/// one of their own (named, with its own limits), or a Code workspace's.
/// </summary>
public sealed class ApiKey
{
    public const string Main = "main";
    public const string Own = "own";
    public const string Studio = "studio";
    /// <summary>One agentic code review's own key: made as it starts, for its model and budget alone, and revoked as it ends.</summary>
    public const string Run = "run";

    /// <summary>The key's SHA-256, in hex.</summary>
    public required string Hash { get; set; }
    public Guid UserId { get; set; }
    /// <summary>main, own, studio or run.</summary>
    public required string Kind { get; set; }
    /// <summary>app-{username}, app-{username}-own-xxxxxxxx, studio:{id}, run:{id}.</summary>
    public required string Alias { get; set; }
    /// <summary>An own key's name.</summary>
    public string? Name { get; set; }
    /// <summary>What may be shown of it: sk-…abcd.</summary>
    public required string Preview { get; set; }
    /// <summary>An own key's limits: requests and tokens a minute, at once.</summary>
    public int? RequestsPerMinute { get; set; }
    public int? TokensPerMinute { get; set; }
    public int? Parallel { get; set; }
    /// <summary>An own key's budget over 30 days.</summary>
    public decimal? MonthlyBudget { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>When it was last used (written at most once a minute).</summary>
    public DateTimeOffset? LastUsedAt { get; set; }
    /// <summary>What it has cost in all.</summary>
    public decimal Spend { get; set; }
    /// <summary>A project's key (an own key made for it): its requests that name no other project count to it.</summary>
    public Guid? ProjectId { get; set; }
    /// <summary>A run's key: the code review run it is for. Every request made with it is that run's in the ledger.</summary>
    public Guid? RunId { get; set; }
    /// <summary>A run's key: the one model it may ask.</summary>
    public string? Model { get; set; }
    /// <summary>A run's key: the tokens it may use in all.</summary>
    public long? TokenBudget { get; set; }
}
