// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Code;
using Llm.Core.Data;
using Llm.Core.Gateway;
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

    [Fact]
    public async Task Tasks_runs_and_keys_from_before_the_agentic_engine_are_quick_ones_and_kept()
    {
        var cs = app.ConnectionStringFor("agentic_up_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_AgenticReviews", StringComparison.Ordinal)) - 1]);

        var (user, task, run) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = user, ["UserName"] = "ana", ["Email"] = "ana@corp.test" });
        await V61MigrationTests.InsertAsync(conn, "code_review_tasks", new() { ["Id"] = task, ["OwnerId"] = user, ["Name"] = "Nightly", ["Preset"] = "security", ["Mode"] = "together", ["Enabled"] = true });
        await V61MigrationTests.InsertAsync(conn, "code_review_runs", new() { ["Id"] = run, ["TaskId"] = task, ["UserId"] = user, ["Preset"] = "security", ["Mode"] = "together", ["Status"] = "done", ["Trigger"] = "manual" });
        await using (var key = new NpgsqlCommand($"insert into gateway.api_keys (hash, user_id, kind, alias, preview, created_at, spend) values ('{new string('a', 64)}', '{user}', 'person', 'laptop', 'sk-...abcd', now(), 1.5)", conn))
        {
            await key.ExecuteNonQueryAsync();
        }
        await conn.ReloadTypesAsync();
        await db.Database.MigrateAsync();

        var made = await db.CodeReviewTasks.AsNoTracking().SingleAsync();
        Assert.Equal((CodeReviewTask.Quick, "Nightly", new AgentLimits()), (made.Engine, made.Name, AgentLimits.Read(made.Limits)));
        var ran = await db.CodeReviewRuns.AsNoTracking().SingleAsync();
        Assert.Equal((CodeReviewTask.Quick, CodeReviewRun.Done, null, null), (ran.Engine, ran.Status, ran.ExitReason, ran.Checklist));
        var kept = await db.ApiKeys.AsNoTracking().SingleAsync();
        Assert.Equal(("laptop", 1.5m, null, null, null), (kept.Alias, kept.Spend, kept.RunId, kept.Model, kept.TokenBudget));
        // A run deleted takes its transcript and any key of its own with it, and no other.
        db.CodeReviewTranscripts.Add(new() { RunId = run, Messages = "[]" });
        db.ApiKeys.Add(new() { Hash = new string('b', 64), UserId = user, Kind = ApiKey.Run, Alias = "run", Preview = "sk-...", RunId = run, CreatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await db.CodeReviewRuns.ExecuteDeleteAsync();
        Assert.Equal((0, "laptop"), (await db.CodeReviewTranscripts.CountAsync(), (await db.ApiKeys.AsNoTracking().SingleAsync()).Alias));
    }
}
