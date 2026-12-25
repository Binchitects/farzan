// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Identity;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Llm.Api.Retention;

/// <summary>What one sweep of the records removed, kind by kind.</summary>
public sealed record RecordsSwept(int Audit, int GatewayLog, int ToolCalls, int Notifications, int RequestLog, int Sessions)
{
    public int Total => Audit + GatewayLog + ToolCalls + Notifications + RequestLog + Sessions;
}

/// <summary>
/// The records kept for a set time, and no longer (GDPR's storage limitation): the audit log (six years unless set), the
/// gateway's request log, the record of tool calls, and people's bells. Removed by the hourly sweep, each removal audited with
/// counts. The audit log's chain starts again from its oldest entry kept; logs and metrics are their own services' (Loki, Prometheus).
/// </summary>
public sealed partial class RecordRetention(AppDbContext db, Audit audit, IOptionsMonitor<RetentionOptions> options, TimeProvider clock)
{
    public async Task<RecordsSwept> SweepAsync(CancellationToken ct)
    {
        var o = options.CurrentValue;
        var now = clock.GetUtcNow();
        var auditGone = o.AuditYears > 0 ? await AuditAsync(now.AddYears(-o.AuditYears), ct) : 0;
        var toolsGone = o.ToolCallDays > 0 ? await db.ToolCalls.Where(c => c.At < now.AddDays(-o.ToolCallDays)).ExecuteDeleteAsync(ct) : 0;
        var newsGone = o.NotificationDays > 0 ? await db.Notifications.Where(n => n.CreatedAt < now.AddDays(-o.NotificationDays)).ExecuteDeleteAsync(ct) : 0;
        var promptsGone = o.RequestLogDays > 0 ? await db.RequestLog.Where(p => p.At < now.AddDays(-o.RequestLogDays)).ExecuteDeleteAsync(ct) : 0;
        // Open sessions stay; an ended one (or one past its cap) goes after the time, address and browser with it.
        var sessionsGone = o.SessionDays > 0
            ? await db.UserSessions.Where(x => (x.EndedAt ?? x.ExpiresAt) < now.AddDays(-o.SessionDays) && (x.EndedAt != null || x.ExpiresAt < now)).ExecuteDeleteAsync(ct) : 0;
        var gatewayGone = 0;
        if (o.GatewayLogDays > 0)
        {
            var before = now.AddDays(-o.GatewayLogDays);
            gatewayGone = await LedgerAsync(before, ct);
        }
        await ApiResultsAsync(now - Gateway.KeyJobs.Kept, ct);
        await Gateway.LiveStreams.SweepAsync(db, now, ct);
        var swept = new RecordsSwept(auditGone, gatewayGone, toolsGone, newsGone, promptsGone, sessionsGone);
        if (swept.Total > 0)
        {
            await audit.WriteAsync("retention.records", detail:
                $"past their time: {auditGone} audit entries, {gatewayGone} gateway requests, {toolsGone} tool calls, {newsGone} notifications, {promptsGone} API requests in the request log, {sessionsGone} ended sessions");
        }
        return swept;
    }

    /// <summary>What keys' media jobs were sent and made, a day after: the request log keeps its own copy, for its own time.</summary>
    private async Task ApiResultsAsync(DateTimeOffset before, CancellationToken ct)
    {
        await db.ChatAttachments.Where(a => a.Origin == Llm.Core.Media.MediaJob.Api && a.CreatedAt < before
            && db.Users.Any(u => u.Id == a.UserId && u.LegalHoldSince == null)).ExecuteDeleteAsync(ct);
        await db.MediaJobs.Where(j => j.Surface == Llm.Core.Media.MediaJob.Api && j.CreatedAt < before && db.Users.Any(u => u.Id == j.OwnerId && u.LegalHoldSince == null))
            .ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// The ledger's lines past their time. What was charged to an account is carried into its entries in the same statement
    /// (a day and a model each), so no balance moves when a line goes.
    /// </summary>
    private async Task<int> LedgerAsync(DateTimeOffset before, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            with gone as (
                delete from gateway.requests where started_at < {before} returning account_id, started_at, model, cost
            ), carried as (
                insert into account_entries ("Id", "AccountId", "Kind", "Amount", "At", "Note", "ByName", "CreatedAt")
                select gen_random_uuid(), account_id, 'charges', -sum(cost), date_trunc('day', started_at, 'UTC') + interval '86399 seconds', model, '', now()
                from gone where account_id is not null
                group by account_id, date_trunc('day', started_at, 'UTC'), model
                having sum(cost) <> 0
            )
            select count(*)::int as "Value" from gone
            """).ToListAsync(ct))[0];

    /// <summary>
    /// The audit log's oldest entries, up to the first one still within its time: only ever the start of the chain (an entry made
    /// late for a call that ran long may be older than one before it), so what is kept is still one unbroken chain.
    /// </summary>
    private async Task<int> AuditAsync(DateTimeOffset before, CancellationToken ct)
    {
        var firstKept = await db.AuditEvents.Where(e => e.At >= before).MinAsync(e => (long?)e.Id, ct);
        return firstKept is { } id
            ? await db.AuditEvents.Where(e => e.Id < id).ExecuteDeleteAsync(ct)
            : await db.AuditEvents.ExecuteDeleteAsync(ct);
    }

}
