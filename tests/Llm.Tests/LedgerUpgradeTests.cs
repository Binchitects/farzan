// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Llm.Tests;

/// <summary>Upgrading from 8.6: the ledger's lines are kept as they were booked, with no price made up for them and no account.</summary>
[Collection(nameof(AppCollection))]
public sealed class LedgerUpgradeTests(AppFixture app)
{
    [Fact]
    public async Task The_ledger_of_8_6_is_kept_with_no_prices_or_accounts_invented_for_it()
    {
        var cs = app.ConnectionStringFor("ledgerup_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_LedgerAccuracy", StringComparison.Ordinal)) - 1]);

        var id = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        await using (var insert = new NpgsqlCommand("""
            insert into gateway.requests (id, started_at, ended_at, duration_ms, surface, call, protocol, credit_kind, person, model, prompt_tokens, cached_tokens,
              completion_tokens, reasoning_tokens, cost, status, http_status, usage_estimated)
            values (@id, '2026-12-01T10:00:00Z', '2026-12-01T10:00:01Z', 1000, 'api', 'chat', 'openai', 'api', 'ana@corp.test', 'qwen', 10, 0, 5, 0, 1.25, 'done', 200, false)
            """, conn))
        {
            insert.Parameters.AddWithValue("id", id);
            await insert.ExecuteNonQueryAsync();
        }

        await db.Database.MigrateAsync();

        var row = await db.GatewayRequests.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.Equal((1.25m, 10L, (decimal?)null, (decimal?)null, (decimal?)null, (Guid?)null),
            (row.Cost, (long)row.PromptTokens, row.PriceInput, row.UnitPrice, row.FirstCost, row.AccountId));
        Assert.Empty(await db.BillingAccounts.ToListAsync());
    }
}
