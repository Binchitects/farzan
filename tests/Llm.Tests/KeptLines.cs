// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using Llm.Api.Gateway;

namespace Llm.Tests;

/// <summary>The ledger of a client that is made by hand: what it booked, in order.</summary>
public sealed class KeptLines : IDirectLedger
{
    private readonly ConcurrentQueue<(GatewayCaller Caller, DirectUse Use)> _lines = new();

    public IReadOnlyList<(GatewayCaller Caller, DirectUse Use)> All => [.. _lines];

    public void Direct(GatewayCaller caller, DirectUse use) => _lines.Enqueue((caller, use));
}
