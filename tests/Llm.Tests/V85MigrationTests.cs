// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Llm.Tests;

/// <summary>
/// Upgrading a stack with 8.4's data to 8.5: Arena's own groups are made (a group of the same name taken over, its members
/// kept), Guests becomes where new people go only where the company had no default group, the people in no app group join
/// it, and a migration back takes the groups Arena made away.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class V85MigrationTests(AppFixture app)
{
    private async Task<(AppDbContext Db, IMigrator Migrator, string Before, string Cs)> AtAsync()
    {
        var cs = app.ConnectionStringFor("v85_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        var migrator = db.GetService<IMigrator>();
        var before = all[all.FindIndex(m => m.EndsWith("_BuiltInGroups", StringComparison.Ordinal)) - 1];
        await migrator.MigrateAsync(before);
        return (db, migrator, before, cs);
    }

    [Fact]
    public async Task People_in_no_app_group_join_guests_which_new_people_join_and_a_group_of_the_same_name_is_taken_over()
    {
        var (db, migrator, before, cs) = await AtAsync();
        await using var _ = db;
        var (ana, bo, cy) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (team, oldGuests, dir) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            foreach (var (id, name) in new[] { (ana, "ana"), (bo, "bo"), (cy, "cy") })
            {
                await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = id, ["UserName"] = name, ["NormalizedUserName"] = name.ToUpperInvariant() });
            }
            await V61MigrationTests.InsertAsync(conn, "groups", new() { ["Id"] = team, ["Name"] = "Team", ["CreatedAt"] = DateTimeOffset.UtcNow });
            await V61MigrationTests.InsertAsync(conn, "groups", new() { ["Id"] = oldGuests, ["Name"] = "Guests", ["CreatedAt"] = DateTimeOffset.UtcNow });
            await V61MigrationTests.InsertAsync(conn, "groups", new() { ["Id"] = dir, ["Name"] = "Staff", ["Directory"] = "cn=staff", ["CreatedAt"] = DateTimeOffset.UtcNow });
            await V61MigrationTests.InsertAsync(conn, "group_members", new() { ["GroupId"] = team, ["UserId"] = ana, ["AddedAt"] = DateTimeOffset.UtcNow });
            await V61MigrationTests.InsertAsync(conn, "group_members", new() { ["GroupId"] = dir, ["UserId"] = bo, ["AddedAt"] = DateTimeOffset.UtcNow });
        }
        await db.Database.MigrateAsync();

        var groups = await db.Groups.AsNoTracking().Where(g => g.BuiltIn != null).ToDictionaryAsync(g => g.BuiltIn!);
        Assert.Equal(["administrators", "api-users", "company-sign-in", "directory", "guests", "local", "windows"], groups.Keys.Order(StringComparer.Ordinal));
        // The existing Guests was taken over: its id kept; a default because no group was one.
        Assert.Equal(oldGuests, groups["guests"].Id);
        Assert.True(groups["guests"].JoinsNewPeople);
        // Bo is only in a directory group, Cy in none: both join Guests; Ana is in an app group.
        var guests = await db.GroupMembers.AsNoTracking().Where(m => m.GroupId == oldGuests).Select(m => m.UserId).ToListAsync();
        Assert.Equal(new[] { bo, cy }.Order(), guests.Order());
        Assert.Equal("Team", (await db.Groups.AsNoTracking().SingleAsync(g => g.Id == team)).Name);

        await migrator.MigrateAsync(before);
        await using var conn2 = new NpgsqlConnection(cs);
        await conn2.OpenAsync();
        await using var count = new NpgsqlCommand("select count(*) from groups", conn2);
        // Arena's six are gone; Team, Staff and the Guests that was there before are kept.
        Assert.Equal(3L, (long)(await count.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Where_the_company_had_a_default_group_guests_is_not_made_one()
    {
        var (db, _, _, cs) = await AtAsync();
        await using var _ = db;
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await V61MigrationTests.InsertAsync(conn, "groups", new() { ["Id"] = Guid.NewGuid(), ["Name"] = "Everyone", ["JoinsNewPeople"] = true, ["CreatedAt"] = DateTimeOffset.UtcNow });
        }
        await db.Database.MigrateAsync();
        Assert.False((await db.Groups.AsNoTracking().SingleAsync(g => g.BuiltIn == "guests")).JoinsNewPeople);
        Assert.Equal("Guests", (await db.Groups.AsNoTracking().SingleAsync(g => g.BuiltIn == "guests")).Name);
    }

    [Fact]
    public async Task Safeguard_levels_are_made_with_standard_the_default_and_rules_that_name_no_level_apply_as_before()
    {
        var cs = app.ConnectionStringFor("v85_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        var migrator = db.GetService<IMigrator>();
        var before = all[all.FindIndex(m => m.EndsWith("_SafeguardLevels", StringComparison.Ordinal)) - 1];
        await migrator.MigrateAsync(before);
        var rule = Guid.NewGuid();
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await V61MigrationTests.InsertAsync(conn, "safeguard_rules", new()
            {
                ["Id"] = rule, ["Name"] = "Old rule", ["Order"] = 10, ["Enabled"] = true, ["Monitor"] = false, ["Detector"] = "words", ["Stages"] = new[] { "question" },
                ["Groups"] = Array.Empty<Guid>(), ["People"] = Array.Empty<Guid>(), ["Models"] = Array.Empty<string>(), ["Action"] = "block", ["Strike"] = false,
                ["Kinds"] = Array.Empty<string>(), ["Categories"] = Array.Empty<string>(), ["Domains"] = Array.Empty<string>(), ["DomainsAllowed"] = false,
                ["Extensions"] = Array.Empty<string>(), ["ModelCheck"] = false, ["CreatedAt"] = DateTimeOffset.UtcNow, ["UpdatedAt"] = DateTimeOffset.UtcNow,
            });
        }
        await db.Database.MigrateAsync();

        var levels = await db.SafeguardLevels.AsNoTracking().OrderByDescending(l => l.Rank).ToListAsync();
        Assert.Equal(["Strict", "Standard", "Relaxed", "Off"], levels.Select(l => l.Name));
        Assert.Equal("Standard", levels.Single(l => l.Default).Name);
        Assert.Equal("Off", levels.Single(l => l.Off).Name);
        // The rule that was there names no level: it applies at every level but Off, as it applied to everyone before.
        var old = await db.SafeguardRules.AsNoTracking().SingleAsync(r => r.Id == rule);
        Assert.Empty(old.Levels);
        Assert.Equal([true, true, true, false], levels.Select(l => Llm.Api.Safeguards.LevelRules.AppliesAt(old, l)));
    }
}
