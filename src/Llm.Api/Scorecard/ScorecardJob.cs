// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api.Scorecard;

/// <summary>Measures each week soon after it ends. Looking again costs one question to the database when it is done.</summary>
public sealed partial class ScorecardJob(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ScorecardJob> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // The stack's services need a while after a start: monitoring answers by then.
            await Task.Delay(TimeSpan.FromMinutes(5), clock, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<ScorecardService>().MeasureLastWeekAsync(stoppingToken);
                    await scope.ServiceProvider.GetRequiredService<PeopleSkills>().MeasureLastWeekAsync(stoppingToken);
                    await scope.ServiceProvider.GetRequiredService<PersonMetrics>().MeasureDailyAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    NotMeasured(logger, e);
                }
                await Task.Delay(TimeSpan.FromHours(1), clock, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The week's scorecard could not be measured")]
    private static partial void NotMeasured(ILogger logger, Exception e);
}
