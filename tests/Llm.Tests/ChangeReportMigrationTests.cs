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
/// Upgrading a stack that already has code review tasks and runs to change reports: they stay, with no period, and a report
/// and a person written without their content have empty ones.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class ChangeReportMigrationTests(AppFixture app)
{
    [Fact]
    public async Task Tasks_and_runs_from_before_change_reports_are_kept_with_no_period()
    {
        var cs = app.ConnectionStringFor("reports_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_ChangeReports", StringComparison.Ordinal)) - 1]);

        var (user, task, run, report) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = user, ["UserName"] = "ana", ["Email"] = "ana@corp.test" });
        await V61MigrationTests.InsertAsync(conn, "code_review_tasks", new() { ["Id"] = task, ["OwnerId"] = user, ["Name"] = "Nightly", ["Preset"] = "security", ["Mode"] = "together", ["Enabled"] = true });
        await V61MigrationTests.InsertAsync(conn, "code_review_runs", new() { ["Id"] = run, ["TaskId"] = task, ["UserId"] = user, ["Preset"] = "security", ["Mode"] = "together", ["Status"] = "done", ["Trigger"] = "manual", ["Summary"] = "All well" });
        await conn.ReloadTypesAsync();
        await db.Database.MigrateAsync();

        Assert.Null((await db.CodeReviewTasks.AsNoTracking().SingleAsync()).Period);
        var kept = await db.CodeReviewRuns.AsNoTracking().SingleAsync();
        Assert.Equal((null, "All well"), (kept.Period, kept.Summary));

        await V61MigrationTests.InsertAsync(conn, "change_reports", new() { ["Id"] = report, ["RunId"] = run, ["UserId"] = user });
        await V61MigrationTests.InsertAsync(conn, "change_report_people", new() { ["Id"] = Guid.NewGuid(), ["ReportId"] = report, ["Name"] = "Bob", ["Email"] = "bob@corp.test" });
        var made = await db.Set<ChangeReport>().AsNoTracking().Include(r => r.People).SingleAsync();
        Assert.Equal(("{}", "{}", null), (made.Content, Assert.Single(made.People).Content, made.People[0].UserId));
        // A run deleted takes its report, and the people in it, along.
        await db.CodeReviewRuns.ExecuteDeleteAsync();
        Assert.Equal((0, 0), (await db.Set<ChangeReport>().CountAsync(), await db.Set<ChangeReportPerson>().CountAsync()));
    }
}
