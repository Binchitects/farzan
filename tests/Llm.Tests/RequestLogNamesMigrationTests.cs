// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Llm.Tests;

/// <summary>
/// Upgrading from 8.6, where the request log was the prompt log: its lines, their bodies and files are kept, and the roles,
/// settings and notifications that named it name it as it is now.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class RequestLogNamesMigrationTests(AppFixture app)
{
    [Fact]
    public async Task The_prompt_log_of_8_6_is_kept_as_the_request_log_with_its_reviewers_settings_and_links()
    {
        var cs = app.ConnectionStringFor("rlnames_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_RequestLogNames", StringComparison.Ordinal)) - 1]);

        var (user, line, file, role) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var at = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = user, ["UserName"] = "ana", ["Email"] = "ana@corp.test" });
        await V61MigrationTests.InsertAsync(conn, "prompt_log", new()
        {
            ["Id"] = line, ["UserId"] = user, ["Model"] = "Qwen3-4B", ["Prompt"] = "Name a prime.", ["Answer"] = "7", ["Status"] = 200, ["At"] = at,
        });
        await V61MigrationTests.InsertAsync(conn, "prompt_log_bodies", new() { ["EntryId"] = line, ["Request"] = new byte[] { 1, 2 } });
        await V61MigrationTests.InsertAsync(conn, "prompt_log_files", new()
        {
            ["Id"] = file, ["EntryId"] = line, ["Name"] = "picture-1.png", ["ContentType"] = "image/png", ["Data"] = new byte[] { 3 },
        });
        await V61MigrationTests.InsertAsync(conn, "access_roles", new()
        {
            ["Id"] = role, ["Key"] = "custom-reviewer", ["Name"] = "Reviewer", ["Permissions"] = new[] { "usage.read", "prompts.review" },
        });
        await V61MigrationTests.InsertAsync(conn, "settings", new() { ["key"] = "Retention:PromptLogDays", ["value"] = "30", ["updated_at"] = at });
        await V61MigrationTests.InsertAsync(conn, "settings", new() { ["key"] = "Gateway:LogPrompts", ["value"] = "false", ["updated_at"] = at });
        await V61MigrationTests.InsertAsync(conn, "notifications", new()
        {
            ["Id"] = Guid.NewGuid(), ["UserId"] = user, ["Title"] = "A report", ["Link"] = "/admin/prompts?person=ana", ["CreatedAt"] = at,
        });

        await db.Database.MigrateAsync();

        var kept = await db.RequestLog.AsNoTracking().SingleAsync(p => p.Id == line);
        Assert.Equal(("Name a prime.", "7"), (kept.Prompt, kept.Answer));
        Assert.Equal(line, (await db.RequestLogBodies.AsNoTracking().SingleAsync()).EntryId);
        Assert.Equal(line, (await db.RequestLogFiles.AsNoTracking().SingleAsync(f => f.Id == file)).EntryId);
        Assert.Equal(["usage.read", "requests.review"], (await db.AccessRoles.AsNoTracking().SingleAsync(r => r.Id == role)).Permissions);
        Assert.Equal(["Gateway:LogRequests=false", "Retention:RequestLogDays=30"],
            (await db.Settings.AsNoTracking().OrderBy(s => s.Key).ToListAsync()).Where(s => s.Key.Contains("Log", StringComparison.Ordinal)).Select(s => s.Key + "=" + s.Value));
        Assert.Equal("/admin/requests?person=ana", await db.Database.SqlQueryRaw<string>("select \"Link\" as \"Value\" from notifications").SingleAsync());
    }
}
