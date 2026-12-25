// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Llm.Core.Data;

public static partial class DatabaseBootstrap
{
    /// <summary>
    /// Creates the app's database if it is missing, then applies migrations.
    /// The shared Postgres only runs its init scripts on an empty volume, so an
    /// existing install would never get a new database from there.
    /// </summary>
    public static async Task EnsureReadyAsync(AppDbContext db, ILogger logger, TimeSpan? commandTimeout = null, CancellationToken ct = default)
    {
        var cs = new NpgsqlConnectionStringBuilder(db.Database.GetConnectionString());
        var name = cs.Database ?? throw new InvalidOperationException("The connection string names no database.");
        cs.Database = "postgres";
        await using (var conn = new NpgsqlConnection(cs.ConnectionString))
        {
            await conn.OpenAsync(ct);
            await using var exists = new NpgsqlCommand("select 1 from pg_database where datname = @n", conn);
            exists.Parameters.AddWithValue("n", name);
            if (await exists.ExecuteScalarAsync(ct) is null)
            {
                LogCreatingDatabase(logger, name);
                // Identifiers cannot be parameters; the name is quoted and comes from our own config.
                await using var create = new NpgsqlCommand($"create database \"{name.Replace("\"", "\"\"")}\"", conn);
                try
                {
                    await create.ExecuteNonQueryAsync(ct);
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DuplicateDatabase)
                {
                    // Another replica, starting at the same moment, made it first.
                }
            }
        }
        // Npgsql's default is 30 s a command: a migration that rewrites a big table (a stored generated column) takes
        // far longer, was cancelled and rolled back, and began again for ever. None by default: the installer watches
        // the database's progress instead (TimeSpan.Zero = no limit).
        db.Database.SetCommandTimeout((int)(commandTimeout ?? TimeSpan.Zero).TotalSeconds);
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        if (pending.Count == 0)
        {
            return;
        }
        LogMigrating(logger, pending.Count, pending.Count <= 20 ? string.Join(", ", pending) : $"{pending[0]} ... {pending[^1]}");
        var started = DateTime.UtcNow;
        await db.Database.MigrateAsync(ct);
        LogMigrated(logger, pending.Count, (DateTime.UtcNow - started).TotalSeconds);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying {Count} migration(s), no time limit; a big table takes a while: {Names}")]
    private static partial void LogMigrating(ILogger logger, int count, string names);

    [LoggerMessage(Level = LogLevel.Information, Message = "Applied {Count} migration(s) in {Seconds:F0} s")]
    private static partial void LogMigrated(ILogger logger, int count, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Creating database {Database}")]
    private static partial void LogCreatingDatabase(ILogger logger, string database);
}
