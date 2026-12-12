// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Gateway;

/// <summary>
/// Lines of the request log that no one will end: each app marks the lines it is answering as seen every
/// <see cref="Every"/>, and a line waiting or running that no app has seen for <see cref="GoneAfter"/> (the app answering
/// it stopped) is ended as failed, saying so.
/// </summary>
public sealed partial class RequestLogSweep(RequestLogWriter log, IServiceScopeFactory scopes, TimeProvider clock, ILogger<RequestLogSweep> logger) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan GoneAfter = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Every, stoppingToken);
                await RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is Npgsql.NpgsqlException or DbUpdateException or InvalidOperationException)
            {
                LogFailed(logger, ex.Message);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    /// <summary>One round: this app's lines marked as seen, then the abandoned ones ended. How many were ended.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        var mine = log.Open;
        if (mine.Count > 0)
        {
            await db.RequestLog.Where(p => mine.Contains(p.Id)).ExecuteUpdateAsync(u => u.SetProperty(p => p.SeenAt, now), ct);
        }
        var before = now - GoneAfter;
        return await db.RequestLog
            .Where(p => (p.State == RequestLogEntry.Waiting || p.State == RequestLogEntry.Running) && (p.SeenAt ?? p.At) < before && !mine.Contains(p.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.State, RequestLogEntry.Failed).SetProperty(p => p.Status, 500)
                .SetProperty(p => p.Error, "The app stopped before this request ended."), ct);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Abandoned lines of the request log could not be ended: {Reason}")]
    private static partial void LogFailed(ILogger logger, string reason);
}
