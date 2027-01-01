// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Gateway;

namespace Llm.Api.Gateway;

/// <summary>A model asked straight, not through the gateway: an embedder, a reranker, a server under a load test, the studio's small models.</summary>
/// <param name="Call">embedding, rerank, chat, segment or speakers.</param>
/// <param name="Address">Where it was asked; the ledger keeps its host.</param>
public sealed record DirectUse(string Call, string Model, string Address, DateTimeOffset Started)
{
    public DateTimeOffset? FirstToken { get; init; }
    /// <summary>When it ended, for one told of later; else now.</summary>
    public DateTimeOffset? Ended { get; init; }
    public int PromptTokens { get; init; }
    public int CompletionTokens { get; init; }
    /// <summary>The server said no usage: the tokens are a guess from the characters.</summary>
    public bool Estimated { get; init; }
    public string Status { get; init; } = GatewayRequest.Done;
    public int HttpStatus { get; init; } = 200;
    /// <summary>What kind of failure it was (<see cref="Load.LoadErrors"/>, "unreachable"): never what the server said, which may repeat a person's words.</summary>
    public string? Failure { get; init; }
    /// <summary>Whose it is, where only their id is at hand (a memory kept): the line gets their email as it is written.</summary>
    public Guid? UserId { get; init; }
}

/// <summary>Where a call that does not pass the gateway gets its line: the gateway itself (<see cref="ModelGateway.Direct"/>).</summary>
public interface IDirectLedger
{
    void Direct(GatewayCaller caller, DirectUse use);
}

public sealed partial class ModelGateway : IDirectLedger
{
    /// <summary>
    /// The one way a call that does not pass the gateway gets its line in the ledger: written behind the call, as the gateway's
    /// own are, so a search or a load test never waits for the database. It costs nothing (these models have no price), and the
    /// project judge leaves it: it asks nothing to read.
    /// </summary>
    public void Direct(GatewayCaller caller, DirectUse use)
    {
        EnsureWriter();
        var row = Row(caller, use.Model, null, null, 1, use.Started);
        (row.Call, row.Protocol, row.Status, row.HttpStatus, row.Error) = (use.Call, GatewayRequest.Internal, use.Status, (short)use.HttpStatus, use.Failure);
        row.Person = row.Person is { Length: > 0 } person ? person : null;
        row.UserId = row.Person is null ? use.UserId : null;
        row.Deployment = Uri.TryCreate(use.Address, UriKind.Absolute, out var at) ? at.Authority : null;
        (row.PromptTokens, row.CompletionTokens, row.UsageEstimated, row.FirstTokenAt) = (use.PromptTokens, use.CompletionTokens, use.Estimated, use.FirstToken);
        row.EndedAt = use.Ended ?? clock.GetUtcNow();
        row.DurationMs = (int)Math.Max(0, (row.EndedAt - use.Started).TotalMilliseconds);
        (row.ProjectFit, row.ProjectFitReason) = (Projects.ProjectJudge.Unjudged, $"The app's own {use.Call} request: only questions are read.");
        Write(row);
    }

    /// <summary>A guess of a text's tokens, where the server does not count them.</summary>
    public static int RoughTokens(long characters) => Rough(characters);
}
