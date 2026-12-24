// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Llm.Tests;

/// <summary>Upgrading to the wiki-authors option: a source made before it keeps working and does not clone anything until an admin asks.</summary>
[Collection(nameof(AppCollection))]
public sealed class WikiAuthorsUpgradeTests(AppFixture app)
{
    [Fact]
    public async Task A_source_from_before_the_option_does_not_read_wiki_history()
    {
        var cs = app.ConnectionStringFor("wikiup_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_WikiAuthors", StringComparison.Ordinal)) - 1]);

        var id = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync();
        // Every column the table then required, with a value that fits its type.
        var columns = new List<(string Name, string Type)>();
        await using (var q = new NpgsqlCommand("select column_name, data_type from information_schema.columns where table_name = 'knowledge_sources' and is_nullable = 'NO' and column_default is null", conn))
        await using (var r = await q.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
            {
                columns.Add((r.GetString(0), r.GetString(1)));
            }
        }
        string Value((string Name, string Type) c) => c.Name == "Id" ? "@id" : c.Type switch
        {
            "boolean" => "false",
            "uuid" => "'" + Guid.NewGuid() + "'",
            "integer" or "bigint" or "smallint" => "0",
            "timestamp with time zone" => "now()",
            "ARRAY" => "'{}'",
            _ => "'x'",
        };
        await using (var insert = new NpgsqlCommand($"insert into knowledge_sources ({string.Join(", ", columns.Select(c => $"\"{c.Name}\""))}) values ({string.Join(", ", columns.Select(Value))})", conn))
        {
            insert.Parameters.AddWithValue("id", id);
            await insert.ExecuteNonQueryAsync();
        }

        await db.Database.MigrateAsync();

        Assert.False((await db.KnowledgeSources.AsNoTracking().SingleAsync(s => s.Id == id)).WikiAuthors);
    }
}
