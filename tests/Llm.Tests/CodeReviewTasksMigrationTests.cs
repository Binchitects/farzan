// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Code;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Llm.Tests;

/// <summary>
/// Upgrading a stack that already has security reviews and audit entries to code review tasks: the reviews stay, the audit
/// entries keep the names they were written under, and a task and a run written without their lists have empty ones.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class CodeReviewTasksMigrationTests(AppFixture app)
{
    [Fact]
    public async Task Reviews_and_audit_entries_from_before_the_tasks_are_kept_as_they_were()
    {
        var cs = app.ConnectionStringFor("tasks_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_CodeReviewTasks", StringComparison.Ordinal)) - 1]);

        var (user, batch, scan, task, run) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = user, ["UserName"] = "ana", ["Email"] = "ana@corp.test" });
        await V61MigrationTests.InsertAsync(conn, "security_batches", new() { ["Id"] = batch, ["UserId"] = user, ["Status"] = "done", ["Cross"] = true, ["Report"] = "All of it" });
        await V61MigrationTests.InsertAsync(conn, "security_scans", new() { ["Id"] = scan, ["UserId"] = user, ["Project"] = "g/shop", ["Status"] = "done", ["BatchId"] = batch });
        await V61MigrationTests.InsertAsync(conn, "audit_events", new() { ["Action"] = "security.review.start", ["Target"] = "g/shop", ["Success"] = true });
        await conn.ReloadTypesAsync();
        await db.Database.MigrateAsync();

        Assert.Equal("All of it", (await db.SecurityBatches.AsNoTracking().SingleAsync()).Report);
        Assert.Equal(batch, (await db.SecurityScans.AsNoTracking().SingleAsync()).BatchId);
        Assert.Equal("security.review.start", (await db.AuditEvents.AsNoTracking().SingleAsync()).Action);

        await V61MigrationTests.InsertAsync(conn, "code_review_tasks", new() { ["Id"] = task, ["OwnerId"] = user, ["Name"] = "Nightly", ["Preset"] = "security", ["Mode"] = "together", ["Enabled"] = true });
        await V61MigrationTests.InsertAsync(conn, "code_review_runs", new() { ["Id"] = run, ["TaskId"] = task, ["UserId"] = user, ["Preset"] = "security", ["Mode"] = "together", ["Status"] = "done", ["Trigger"] = "manual", ["BatchId"] = batch });
        var made = await db.CodeReviewTasks.AsNoTracking().SingleAsync();
        Assert.Equal((0, 0, 0, ""), (made.SkillIds.Count, made.PackIds.Count, ReviewRepo.Read(made.Repos).Count, made.Prompt));
        // A task or a batch deleted leaves the run, of none.
        await db.CodeReviewTasks.ExecuteDeleteAsync();
        await db.SecurityBatches.ExecuteDeleteAsync();
        var kept = await db.CodeReviewRuns.AsNoTracking().SingleAsync();
        Assert.Equal((null, null), (kept.TaskId, kept.BatchId));
    }
}
