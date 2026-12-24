// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;

namespace Llm.Api.Compliance.Questionnaires;

/// <summary>
/// Drafts a questionnaire's answers in the background (a long one has hundreds of questions) as the person who asked, one run
/// per questionnaire at a time. A run that the app's restart cuts short leaves the rest pending: ask again.
/// </summary>
public sealed partial class QuestionnaireDrafter(IServiceScopeFactory scopes, ILogger<QuestionnaireDrafter> logger)
{
    private readonly ConcurrentDictionary<Guid, Task> _running = new();

    public bool IsRunning(Guid id) => _running.ContainsKey(id);

    /// <summary>Starts a run; false when one is running already. The task is returned for tests to wait on.</summary>
    public bool Start(Guid id, Guid userId, bool redo, out Task run)
    {
        var task = new TaskCompletionSource();
        if (!_running.TryAdd(id, task.Task))
        {
            run = _running[id];
            return false;
        }
        run = task.Task;
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopes.CreateScope();
                var me = await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByIdAsync(userId.ToString());
                if (me is not null)
                {
                    await scope.ServiceProvider.GetRequiredService<Questionnaires>().DraftAsync(id, me, redo, CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Failed(logger, id, ex.Message);
            }
            finally
            {
                _running.TryRemove(id, out _);
                task.SetResult();
            }
        });
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Drafting the answers of questionnaire {Id} stopped: {Reason}")]
    private static partial void Failed(ILogger logger, Guid id, string reason);
}
