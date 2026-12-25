// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Llm.Tests;

/// <summary>Upgrading a stack that has people to the session record: they keep their accounts, start with no session (everyone signs in again once), and a deleted person takes theirs along.</summary>
[Collection(nameof(AppCollection))]
public sealed class UserSessionsUpgradeTests(AppFixture app)
{
    [Fact]
    public async Task People_from_before_the_session_record_keep_their_accounts_and_have_no_sessions()
    {
        var cs = app.ConnectionStringFor("sessup_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_UserSessions", StringComparison.Ordinal)) - 1]);
        var person = Guid.NewGuid();
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = person, ["UserName"] = "kim", ["NormalizedUserName"] = "KIM" });
        }

        await db.GetService<IMigrator>().MigrateAsync();

        Assert.True(await db.Users.AnyAsync(u => u.Id == person));
        Assert.False(await db.UserSessions.AnyAsync());
        db.UserSessions.Add(new Llm.Core.Identity.UserSession { UserId = person, Method = "local", CreatedAt = DateTimeOffset.UtcNow, LastSeenAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddHours(12) });
        await db.SaveChangesAsync();
        await db.Users.Where(u => u.Id == person).ExecuteDeleteAsync();
        Assert.False(await db.UserSessions.AnyAsync());
    }
}
