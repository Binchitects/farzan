// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Llm.Tests;

/// <summary>
/// Upgrading a stack that has data from 8.0–8.3 to 8.4: what was stored under code-intel (the chat tool id in chats,
/// projects and toolsets, the tool's settings and access, the permissions, the built-in role, the settings)
/// is stored under core-intel, what was not is left as it was, and a migration back puts code-intel back.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class V84MigrationTests(AppFixture app)
{
    [Fact]
    public async Task What_was_stored_under_code_intel_is_stored_under_core_intel_and_back_and_nothing_else_changes()
    {
        var cs = app.ConnectionStringFor("v84_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        var migrator = db.GetService<IMigrator>();
        var before = all[all.FindIndex(m => m.EndsWith("_CoreIntelNames", StringComparison.Ordinal)) - 1];
        await migrator.MigrateAsync(before);

        var (chat, project, toolset, role, rule, builtIn) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty);
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            var person = Guid.NewGuid();
            await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = person, ["UserName"] = "kim", ["NormalizedUserName"] = "KIM" });
            await V61MigrationTests.InsertAsync(conn, "conversations", new() { ["Id"] = chat, ["UserId"] = person, ["Tools"] = new[] { "code-intel", "web", "code-intel-like" } });
            await V61MigrationTests.InsertAsync(conn, "projects", new() { ["Id"] = project, ["UserId"] = person, ["Tools"] = new[] { "web", "code-intel" } });
            await V61MigrationTests.InsertAsync(conn, "toolsets", new() { ["Id"] = toolset, ["Name"] = "s", ["Tools"] = new[] { "code-intel", "calculator" } });
            await V61MigrationTests.InsertAsync(conn, "tool_settings", new() { ["ToolId"] = "code-intel", ["Enabled"] = false });
            await V61MigrationTests.InsertAsync(conn, "tool_settings", new() { ["ToolId"] = "web", ["Enabled"] = true });
            await V61MigrationTests.InsertAsync(conn, "access_roles", new()
            {
                ["Id"] = role, ["Key"] = "code-readers", ["Name"] = "Code readers",
                ["Permissions"] = new[] { "chat.use", "code-intel.read", "code-intel.repos", "settings.code-intel", "settings.branding" },
            });
            await using (var seeded = new NpgsqlCommand("select \"Id\" from access_roles where \"Key\" = 'code-intel-admin' and \"BuiltIn\"", conn))
            {
                builtIn = (Guid)(await seeded.ExecuteScalarAsync())!;
            }
            await V61MigrationTests.InsertAsync(conn, "access_rules", new() { ["Id"] = rule, ["ResourceKind"] = "tool", ["Resource"] = "code-intel" });
            await V61MigrationTests.InsertAsync(conn, "settings", new() { ["key"] = "config:CodeIntelIndex:Schedule", ["value"] = "0 3 * * *" });
            await V61MigrationTests.InsertAsync(conn, "settings", new() { ["key"] = "config:CodeIntel:ReviewModel", ["value"] = "m" });
            await V61MigrationTests.InsertAsync(conn, "settings", new() { ["key"] = "config:Chat:MaxToolRounds", ["value"] = "8" });
        }
        await db.Database.MigrateAsync();

        Assert.Equal(["core-intel", "web", "code-intel-like"], (await db.Conversations.AsNoTracking().SingleAsync(c => c.Id == chat)).Tools);
        Assert.Equal(["core-intel", "calculator"], (await db.Toolsets.AsNoTracking().SingleAsync(t => t.Id == toolset)).Tools);
        Assert.Equal(["core-intel", "web"], (await db.ToolSettings.AsNoTracking().OrderBy(t => t.ToolId).ToListAsync()).Select(t => t.ToolId));
        Assert.False((await db.ToolSettings.AsNoTracking().SingleAsync(t => t.ToolId == "core-intel")).Enabled);
        Assert.Equal(["chat.use", "core-intel.read", "core-intel.repos", "settings.core-intel", "settings.branding"],
            (await db.AccessRoles.AsNoTracking().SingleAsync(r => r.Id == role)).Permissions);
        Assert.Equal(Llm.Core.Access.BuiltInRoles.CoreIntelAdmin, (await db.AccessRoles.AsNoTracking().SingleAsync(r => r.Id == builtIn)).Key);
        Assert.Equal("core-intel", (await db.AccessRules.AsNoTracking().SingleAsync(r => r.Id == rule)).Resource);
        Assert.Equal(["config:Chat:MaxToolRounds", "config:CoreIntelIndex:Schedule", "config:CoreIntel:ReviewModel"],
            (await db.Settings.AsNoTracking().Where(s => s.Key.StartsWith("config:")).OrderBy(s => s.Key).ToListAsync()).Select(s => s.Key));
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await using var pr = new NpgsqlCommand("select \"Tools\" from projects where \"Id\" = @id", conn);
            pr.Parameters.AddWithValue("id", project);
            Assert.Equal(["web", "core-intel"], (string[])(await pr.ExecuteScalarAsync())!);
        }

        await migrator.MigrateAsync(before);
        await using var again = new NpgsqlConnection(cs);
        await again.OpenAsync();
        await using var read = new NpgsqlCommand("select \"Tools\" from conversations where \"Id\" = @id", again);
        read.Parameters.AddWithValue("id", chat);
        Assert.Equal(["code-intel", "web", "code-intel-like"], (string[])(await read.ExecuteScalarAsync())!);
        await using var key = new NpgsqlCommand("select \"Key\" from access_roles where \"Id\" = @id", again);
        key.Parameters.AddWithValue("id", builtIn);
        Assert.Equal("code-intel-admin", (string?)await key.ExecuteScalarAsync());
        await using var perms = new NpgsqlCommand("select \"Permissions\" from access_roles where \"Id\" = @id", again);
        perms.Parameters.AddWithValue("id", role);
        Assert.Equal(["chat.use", "code-intel.read", "code-intel.repos", "settings.code-intel", "settings.branding"], (string[])(await perms.ExecuteScalarAsync())!);
        await using var setting = new NpgsqlCommand("select count(*) from settings where \"key\" in ('config:CodeIntelIndex:Schedule', 'config:CodeIntel:ReviewModel')", again);
        Assert.Equal(2L, (long)(await setting.ExecuteScalarAsync())!);
    }
}
