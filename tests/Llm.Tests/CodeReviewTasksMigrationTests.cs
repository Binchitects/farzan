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

        await V61MigrationTests.InsertAsync(conn, "code_review_tasks", new() { ["Id"] = task, ["OwnerId"] = user, ["Name"] = "Nightly", ["Preset"] = "security", ["Mode"] = "together" });
        await V61MigrationTests.InsertAsync(conn, "code_review_runs", new() { ["Id"] = run, ["TaskId"] = task, ["UserId"] = user, ["Preset"] = "security", ["Mode"] = "together", ["Status"] = "done", ["Trigger"] = "manual", ["BatchId"] = batch });
        var made = await db.CodeReviewTasks.AsNoTracking().SingleAsync();
        Assert.Equal((0, 0, 0, ""), (made.SkillIds.Count, made.PackIds.Count, ReviewRepo.Read(made.Repos).Count, made.Prompt));
        // The review from before is a run of its own, with no task.
        Assert.Equal((batch, CodeReviewRun.Earlier), await db.CodeReviewRuns.AsNoTracking().Where(r => r.TaskId == null).Select(r => new ValueTuple<Guid, string>(r.Id, r.Trigger)).SingleAsync());
        // A task or a batch deleted leaves the run, of none.
        await db.CodeReviewTasks.ExecuteDeleteAsync();
        await db.SecurityBatches.ExecuteDeleteAsync();
        var kept = await db.CodeReviewRuns.AsNoTracking().SingleAsync(r => r.Id == run);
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

    /// <summary>A database as it was before a migration, and a connection to write its old rows with.</summary>
    private async Task<(AppDbContext Db, NpgsqlConnection Conn)> BeforeAsync(string migration)
    {
        var cs = app.ConnectionStringFor("before_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_" + migration, StringComparison.Ordinal)) - 1]);
        var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        return (db, conn);
    }

    /// <summary>Text into a column of another type (jsonb), which the insert of the other tests does not do.</summary>
    private static async Task SetAsync(NpgsqlConnection conn, string table, Guid id, string column, string type, string value)
    {
        await using var set = new NpgsqlCommand($"update {table} set \"{column}\" = @v::{type} where \"Id\" = @id", conn);
        set.Parameters.AddWithValue("v", value);
        set.Parameters.AddWithValue("id", id);
        Assert.Equal(1, await set.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task Tasks_lose_their_schedule_and_every_repository_that_is_not_gitlabs()
    {
        var (db, conn) = await BeforeAsync("ReviewTasksByHand");
        await using var _ = db;
        await using var __ = conn;
        var (user, mixed, foreign, run) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = user, ["UserName"] = "ana", ["Email"] = "ana@corp.test" });
        foreach (var (id, name) in new[] { (mixed, "Nightly"), (foreign, "Elsewhere") })
        {
            await V61MigrationTests.InsertAsync(conn, "code_review_tasks", new()
            {
                ["Id"] = id, ["OwnerId"] = user, ["Name"] = name, ["Preset"] = "security", ["Mode"] = "together", ["Enabled"] = true, ["Schedule"] = "0 2 * * *", ["NextRunAt"] = DateTimeOffset.UtcNow,
            });
        }
        await SetAsync(conn, "code_review_tasks", mixed, "Repos", "jsonb",
            """[{"host": "gitlab", "project": "g/shop", "refKind": "tag", "ref": "v1"}, {"host": "github", "project": "octo/app"}, {"host": "gitlab", "project": "g/pay"}, {"host": "url", "project": "https://git.example.com/a/b"}]""");
        await SetAsync(conn, "code_review_tasks", foreign, "Repos", "jsonb", """[{"host": "gitea", "project": "acme/app"}]""");
        await V61MigrationTests.InsertAsync(conn, "code_review_runs", new()
        {
            ["Id"] = run, ["TaskId"] = mixed, ["UserId"] = user, ["Preset"] = "security", ["Mode"] = "together", ["Status"] = "done", ["Trigger"] = "schedule", ["Summary"] = "All well",
        });
        await SetAsync(conn, "code_review_runs", run, "Repos", "jsonb", """[{"host": "github", "project": "octo/app", "commit": "abc"}]""");
        await conn.ReloadTypesAsync();
        await db.Database.MigrateAsync();

        var tasks = await db.CodeReviewTasks.AsNoTracking().ToDictionaryAsync(t => t.Id);
        Assert.Equal([new ReviewRepo("gitlab", "g/shop", "tag", "v1"), new ReviewRepo("gitlab", "g/pay")], ReviewRepo.Read(tasks[mixed].Repos));
        Assert.Empty(ReviewRepo.Read(tasks[foreign].Repos));
        // One that named no skills has them chosen for it from now on.
        Assert.Equal((CodeReviewTask.AutoSkills, CodeReviewTask.AutoSkills), (tasks[mixed].SkillMode, tasks[foreign].SkillMode));
        // What a run read stays as it was.
        var ran = await db.CodeReviewRuns.AsNoTracking().SingleAsync();
        Assert.Equal((CodeReviewRun.Manual, "All well", new ReviewRepo("github", "octo/app", Commit: "abc")), (ran.Trigger, ran.Summary, Assert.Single(ReviewRepo.Read(ran.Repos))));
    }

    [Fact]
    public async Task A_task_that_named_its_skills_keeps_to_them_and_its_runs_say_what_they_were()
    {
        var (db, conn) = await BeforeAsync("ReviewSkills");
        await using var _ = db;
        await using var __ = conn;
        var (user, named, open, run, loose) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = user, ["UserName"] = "ana", ["Email"] = "ana@corp.test" });
        await V61MigrationTests.InsertAsync(conn, "code_review_tasks", new() { ["Id"] = named, ["OwnerId"] = user, ["Name"] = "Retries", ["Preset"] = "custom", ["Prompt"] = "Look", ["Mode"] = "together", ["SkillIds"] = new[] { Guid.NewGuid() } });
        await V61MigrationTests.InsertAsync(conn, "code_review_tasks", new() { ["Id"] = open, ["OwnerId"] = user, ["Name"] = "Security", ["Preset"] = "security", ["Mode"] = "together" });
        await V61MigrationTests.InsertAsync(conn, "code_review_runs", new() { ["Id"] = run, ["TaskId"] = named, ["UserId"] = user, ["Preset"] = "custom", ["Mode"] = "together", ["Status"] = "done", ["Trigger"] = "manual" });
        await V61MigrationTests.InsertAsync(conn, "code_review_runs", new() { ["Id"] = loose, ["UserId"] = user, ["Preset"] = "security", ["Mode"] = "together", ["Status"] = "done", ["Trigger"] = "manual" });
        await conn.ReloadTypesAsync();
        await db.Database.MigrateAsync();

        var tasks = await db.CodeReviewTasks.AsNoTracking().ToDictionaryAsync(t => t.Id);
        Assert.Equal((CodeReviewTask.FixedSkills, CodeReviewTask.AutoSkills), (tasks[named].SkillMode, tasks[open].SkillMode));
        var runs = await db.CodeReviewRuns.AsNoTracking().ToDictionaryAsync(r => r.Id);
        Assert.Equal(("Retries", "Look"), (runs[run].Title, runs[run].Prompt));
        Assert.Equal((null, "", 0), (runs[loose].Title, runs[loose].Prompt, RunSkills.Read(runs[loose].Skills).Offered));
    }

    [Fact]
    public async Task Each_security_review_from_before_the_tasks_is_a_result_of_no_task_with_all_it_had()
    {
        var (db, conn) = await BeforeAsync("EarlierSecurityReviews");
        await using var _ = db;
        await using var __ = conn;
        var (user, alone, several, running, ofRun, run) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var at = new DateTimeOffset(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);
        await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = user, ["UserName"] = "ana", ["Email"] = "ana@corp.test" });
        async Task Scan(Guid id, Guid? batch, string project, string status, int minute, string? reference = null, string? commit = null, string? summary = null, string? error = null)
        {
            var row = new Dictionary<string, object?>
            {
                ["Id"] = id, ["UserId"] = user, ["Project"] = project, ["Status"] = status, ["PromptTokens"] = 100, ["CompletionTokens"] = 10, ["CreatedAt"] = at.AddMinutes(minute),
                ["Ref"] = reference, ["Commit"] = commit, ["Summary"] = summary, ["Error"] = error, ["BatchId"] = batch, ["Model"] = "qwen", ["FinishedAt"] = status == "running" ? null : at.AddMinutes(minute + 5),
            };
            await V61MigrationTests.InsertAsync(conn, "security_scans", row.Where(x => x.Value is not null).ToDictionary(x => x.Key, x => x.Value!));
        }
        foreach (var (id, title, cross, status) in new[] { (several, "Payments", true, "done"), (ofRun, "Nightly", false, "done") })
        {
            await V61MigrationTests.InsertAsync(conn, "security_batches", new() { ["Id"] = id, ["UserId"] = user, ["Title"] = title, ["Cross"] = cross, ["Status"] = status, ["PromptTokens"] = 7, ["CompletionTokens"] = 3, ["CreatedAt"] = at });
        }
        await Scan(alone, null, "github:octo/app", "done", 0, "main", "abc", "One weakness.");
        await Scan(running, null, "g/slow", "running", 1);
        await Scan(Guid.NewGuid(), several, "g/shop", "done", 0, "v1", "111", "Shop is well.");
        await Scan(Guid.NewGuid(), several, "g/pay", "failed", 1, error: "It could not be read.");
        await Scan(Guid.NewGuid(), several, "g/web", "done", 2, commit: "333", summary: "Web is not.");
        await Scan(Guid.NewGuid(), ofRun, "g/shop", "done", 0);
        await V61MigrationTests.InsertAsync(conn, "security_findings", new() { ["Id"] = Guid.NewGuid(), ["ScanId"] = alone, ["Path"] = "a.cs", ["Line"] = 3, ["Cwe"] = "CWE-89", ["Severity"] = "high", ["Title"] = "SQL", ["State"] = "open", ["FoundAt"] = at });
        await V61MigrationTests.InsertAsync(conn, "code_review_runs", new() { ["Id"] = run, ["UserId"] = user, ["Preset"] = "security", ["Mode"] = "separate", ["Status"] = "done", ["Trigger"] = "manual", ["BatchId"] = ofRun });
        await conn.ReloadTypesAsync();
        await db.Database.MigrateAsync();

        var runs = await db.CodeReviewRuns.AsNoTracking().ToDictionaryAsync(r => r.Id);
        // The run that had a batch already is the only one of it.
        Assert.Equal(new[] { alone, several, running, run }.Order(), runs.Keys.Order());
        Assert.Equal(CodeReviewRun.Manual, runs[run].Trigger);
        Assert.All(new[] { alone, several, running }, id => Assert.Equal((CodeReviewRun.Earlier, null, user, CodeReviewTask.Security, id), (runs[id].Trigger, runs[id].TaskId, runs[id].UserId, runs[id].Preset, runs[id].BatchId)));

        var one = runs[alone];
        Assert.Equal((CodeReviewRun.Done, "One weakness.", "qwen", 100, 10, at, at.AddMinutes(5)), (one.Status, one.Summary, one.Model, one.PromptTokens, one.CompletionTokens, one.CreatedAt, one.FinishedAt));
        Assert.Equal([new ReviewRepo("github", "octo/app", Ref: "main", Commit: "abc")], ReviewRepo.Read(one.Repos));
        Assert.Equal("SQL", (await db.SecurityScans.AsNoTracking().Include(s => s.Findings).SingleAsync(s => s.BatchId == alone)).Findings.Single().Title);

        var all = runs[several];
        Assert.Equal(("Payments", CodeReviewTask.Together, CodeReviewRun.Done, 307, 33), (all.Title, all.Mode, all.Status, all.PromptTokens, all.CompletionTokens));
        Assert.Equal("## g/shop@v1\n\nShop is well.\n\n## g/web\n\nWeb is not.", all.Summary);
        Assert.Equal([new("gitlab", "g/shop", Ref: "v1", Commit: "111"), new("gitlab", "g/pay"), new("gitlab", "g/web", Commit: "333")], ReviewRepo.Read(all.Repos));

        // One the upgrade cut short waits for nothing.
        Assert.Equal((CodeReviewRun.Failed, "The app was upgraded while it ran."), (runs[running].Status, runs[running].Error));

        // And back: the reviews are as they were.
        await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().Single(m => m.EndsWith("_ReviewSkills", StringComparison.Ordinal)));
        await using var left = new NpgsqlCommand("select (select count(*) from code_review_runs), (select count(*) from security_batches), (select count(*) from security_scans where \"BatchId\" is null), (select count(*) from security_findings)", conn);
        await using var read = await left.ExecuteReaderAsync();
        Assert.True(await read.ReadAsync());
        Assert.Equal((1L, 2L, 2L, 1L), (read.GetInt64(0), read.GetInt64(1), read.GetInt64(2), read.GetInt64(3)));
    }
}
