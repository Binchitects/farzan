// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api;
using Npgsql;

namespace Llm.Tests;

/// <summary>
/// What the app's start retries: a connection that is not there yet (a server starting, in recovery, shutting down),
/// never a statement that failed. A full disk met by a long migration must stop the start with its message, not begin
/// the same table rewrite again 30 times.
/// </summary>
public class StartupDatabaseTests
{
    [Theory]
    [InlineData("57P03")]   // cannot_connect_now: starting up, or in recovery
    [InlineData("57P01")]   // admin_shutdown
    [InlineData("08006")]   // connection_failure
    [InlineData("53300")]   // too_many_connections
    public void A_connection_that_is_not_there_yet_is_waited_for(string sqlState)
    {
        Assert.True(StartupDatabase.Transient(new PostgresException("x", "FATAL", "FATAL", sqlState)));
    }

    [Theory]
    [InlineData("53100")]   // disk_full
    [InlineData("42P01")]   // undefined_table
    [InlineData("23502")]   // not_null_violation
    [InlineData("57014")]   // query_canceled (a statement timeout)
    public void A_statement_that_failed_is_not_tried_again(string sqlState)
    {
        Assert.False(StartupDatabase.Transient(new PostgresException("x", "ERROR", "ERROR", sqlState)));
    }

    [Fact]
    public void A_socket_that_went_away_is_waited_for()
    {
        Assert.True(StartupDatabase.Transient(new NpgsqlException("connection refused", new IOException("refused"))));
    }
}
