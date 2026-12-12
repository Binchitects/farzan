// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;

namespace Llm.Api.Plugins;

/// <summary>
/// How fast a plugin may call the host API, each replica its own (token buckets): any call 50 a second with a burst of 200;
/// the bell 20 a minute with a burst of 10, so a plugin cannot flood people; audit.write 60 a minute with a burst of 30, so it
/// cannot flood the audit log; media.start 20 a minute
/// with a burst of 10. A call past its budget is refused as rateLimited (-32003), which the plugin may wait out.
/// </summary>
public static class PluginBudgets
{
    public sealed record Budget(double PerSecond, int Burst);

    public static readonly Budget Calls = new(50, 200), Bell = new(20 / 60.0, 10), Audit = new(1, 30), Media = new(20 / 60.0, 10);

    private static readonly ConcurrentDictionary<(Guid, string), (double Tokens, DateTimeOffset At)> Buckets = new();

    /// <summary>The budgets a method spends from: every call's, and its own when it has one.</summary>
    public static IEnumerable<(string Name, Budget Budget)> For(string method)
    {
        yield return ("calls", Calls);
        if (method == "notify.bell")
        {
            yield return ("bell", Bell);
        }
        if (method == "media.start")
        {
            yield return ("media", Media);
        }
        if (method == "audit.write")
        {
            yield return ("audit", Audit);
        }
    }

    /// <summary>Takes one from the bucket; false when it is empty (nothing taken).</summary>
    public static bool Spend(Guid serverId, string name, Budget budget, DateTimeOffset now)
    {
        var ok = false;
        Buckets.AddOrUpdate((serverId, name), _ => { ok = true; return (budget.Burst - 1, now); }, (_, b) =>
        {
            var tokens = Math.Min(budget.Burst, b.Tokens + Math.Max(0, (now - b.At).TotalSeconds) * budget.PerSecond);
            ok = tokens >= 1;
            return (ok ? tokens - 1 : tokens, now);
        });
        return ok;
    }
}
