// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Cryptography;
using System.Text;
using Llm.Core.Data;
using Npgsql;

namespace Llm.Api;

public static partial class StartupDatabase
{
    public static async Task MigrateAsync(IServiceProvider services, ILogger logger, CancellationToken ct)
    {
        // Postgres can still be starting when the app does (a restart of the database alone, a first boot initialising
        // its volume, or a crash recovery that replays its log for many minutes after a big migration was cut off).
        // Only a connection that is not there yet is waited for; a real error (a full disk, a failed statement) stops
        // the start with its message rather than beginning a long migration again 30 times.
        var configuration = services.GetRequiredService<IConfiguration>();
        var wait = TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue("Database:StartWaitMinutes", 30)));
        var limit = configuration.GetValue("Database:MigrationTimeoutMinutes", 0);
        var deadline = DateTime.UtcNow + wait;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await DatabaseBootstrap.EnsureReadyAsync(db, logger, limit > 0 ? TimeSpan.FromMinutes(limit) : TimeSpan.Zero, ct);
                // The models there already are start with the level their family or template says (only where none is recorded).
                await Models.ThinkingFamilies.FillAsync(db, scope.ServiceProvider.GetService<Models.ModelLibrary>(), ct);
                LogReady(logger);
                return;
            }
            catch (NpgsqlException ex) when (Transient(ex) && DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                // Every attempt for the first minute, then one in ten: the log stays readable for half an hour.
                if (attempt <= 30 || attempt % 10 == 0)
                {
                    LogWaiting(logger, attempt, ex.Message);
                }
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    /// <summary>A connection that is not there (yet): not a statement that failed.</summary>
    public static bool Transient(NpgsqlException ex) =>
        ex is not PostgresException pg
        || pg.SqlState is "57P03" or "57P01" or "57P02" or "53300" || pg.SqlState.StartsWith("08", StringComparison.Ordinal);

    /// <summary>
    /// `dotnet Llm.Api.dll migrate`, run by the installer (in a container of its own, the app not started) so it can
    /// watch the database work: the same start lock and migrations as the app's start, no time limit. Exit 0 migrated,
    /// 1 failed (the message on stderr).
    /// </summary>
    public static async Task<int> MigrateCommandAsync(IServiceProvider services, string connectionString, ILogger logger, TextWriter error, CancellationToken ct = default)
    {
        try
        {
            await using (await OneAtATimeAsync(connectionString, logger, ct))
            {
                await MigrateAsync(services, logger, ct);
            }
            return 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await error.WriteLineAsync($"migrate: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// One replica at a time through the start (the database made, migrated, the first admin, the
    /// OIDC keys): replicas starting together on a new database would race for each. An advisory lock
    /// in the server's maintenance database ("postgres"), as the app's own may not exist yet; it is
    /// let go when the returned handle is disposed. Without that database (a managed server that
    /// keeps it from the app), the start goes on unlocked and says so.
    /// </summary>
    public static async Task<IAsyncDisposable> OneAtATimeAsync(string connectionString, ILogger logger, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        var key = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes("arena-start:" + builder.Database)), 0);
        builder.Database = "postgres";
        builder.Pooling = false;
        for (var attempt = 1; ; attempt++)
        {
            var conn = new NpgsqlConnection(builder.ConnectionString);
            try
            {
                await conn.OpenAsync(ct);
                await using var cmd = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", conn) { CommandTimeout = 0 };
                cmd.Parameters.AddWithValue("key", key);
                await cmd.ExecuteNonQueryAsync(ct);
                return conn;
            }
            catch (PostgresException ex)
            {
                await conn.DisposeAsync();
                LogUnlocked(logger, ex.MessageText);
                return conn;
            }
            catch (NpgsqlException ex) when (attempt < 30 && !ct.IsCancellationRequested)
            {
                await conn.DisposeAsync();
                LogWaiting(logger, attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch
            {
                await conn.DisposeAsync();
                throw;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Database is ready")]
    private static partial void LogReady(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Database not reachable yet (attempt {Attempt}): {Reason}")]
    private static partial void LogWaiting(ILogger logger, int attempt, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Starting without the start lock (the maintenance database said: {Reason}); start one replica at a time")]
    private static partial void LogUnlocked(ILogger logger, string reason);
}
