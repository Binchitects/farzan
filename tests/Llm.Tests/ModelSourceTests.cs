// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Gateway;
using Llm.Core.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Llm.Tests;

/// <summary>What a key's request says it is for, in its headers: a few kinds, short, on one line, and never a secret.</summary>
public sealed class KeySourceTests
{
    private static ModelSource Of(params (string Header, string Value)[] headers)
    {
        var http = new DefaultHttpContext();
        foreach (var (header, value) in headers)
        {
            http.Request.Headers[header] = value;
        }
        return KeySource.Of(http.Request);
    }

    [Fact]
    public void It_names_its_kind_session_job_and_agent()
    {
        Assert.Equal(new ModelSource(SourceKind.CodeArena, "s-1/j-2", "explorer"),
            Of(("X-Arena-Source", "Code-Arena"), ("X-Arena-Session", "s-1"), ("X-Arena-Job", "j-2"), ("X-Arena-Agent", "explorer")));
        Assert.Equal(new ModelSource(SourceKind.SubAgent, "j-2"), Of(("X-Arena-Source", "sub-agent"), ("X-Arena-Job", "j-2")));
    }

    /// <summary>What Code Arena sends: its agents' kinds, a session of up to 128 printable characters, a job's id in a headless run.</summary>
    [Theory]
    [InlineData("main")]
    [InlineData("explore")]
    [InlineData("verify")]
    [InlineData("sub")]
    [InlineData("docs-writer")]
    [InlineData("compaction")]
    [InlineData("review")]
    [InlineData("commits")]
    [InlineData("memory")]
    [InlineData("quick")]
    [InlineData("inline")]
    [InlineData("completion")]
    public void Code_Arenas_own_values_are_kept_whole(string agent)
    {
        var session = string.Concat(Enumerable.Range(0, 128).Select(i => (char)('!' + (i * 7 % 94))));
        Assert.Equal(new ModelSource(SourceKind.CodeArena, session, agent), Of(("X-Arena-Source", "code-arena"), ("X-Arena-Session", session), ("X-Arena-Agent", agent)));
        var headless = Of(("X-Arena-Source", "code-arena"), ("X-Arena-Session", session), ("X-Arena-Agent", agent), ("X-Arena-Job", "nightly-" + new string('j', 120)));
        Assert.Equal($"{session}/nightly-{new string('j', 120)}", headless.Ref);
        var id = Guid.NewGuid().ToString();
        Assert.Equal(id, Of(("X-Arena-Source", "code-arena"), ("X-Arena-Session", id), ("X-Arena-Agent", agent)).Ref);
    }

    [Fact]
    public void Without_headers_it_is_an_API_keys_with_nothing_said() => Assert.Equal(new ModelSource(SourceKind.ApiKey), Of());

    [Theory]
    [InlineData("review")]
    [InlineData("benchmark")]
    [InlineData("chat")]
    [InlineData("unknown")]
    [InlineData("anything")]
    public void The_apps_own_kinds_are_not_a_callers_to_take(string kind) =>
        Assert.Equal(new ModelSource(SourceKind.ApiKey, "s-1"), Of(("X-Arena-Source", kind), ("X-Arena-Session", "s-1")));

    [Fact]
    public void Long_values_are_cut_and_control_characters_go()
    {
        var long_ = new string('x', 5000);
        var source = Of(("X-Arena-Source", "agent"), ("X-Arena-Session", long_), ("X-Arena-Job", long_), ("X-Arena-Agent", "a\r\nX-Evil: 1\u0000\u202e" + long_));
        Assert.Equal((KeySource.MostId * 2) + 1, source.Ref.Length);
        Assert.True(source.Ref.Length <= ModelSource.MostRef);
        Assert.Equal(ModelSource.MostName, source.Name.Length);
        Assert.StartsWith("aX-Evil: 1xxx", source.Name, StringComparison.Ordinal);
    }

    [Fact]
    public void A_secret_put_in_a_header_is_not_kept_nor_the_part_that_would_fit()
    {
        // Made here, so this file holds nothing that looks like one.
        var secret = "gh" + "p_" + string.Concat(Enumerable.Repeat("a1B2", 9));
        var source = Of(("X-Arena-Source", "agent"), ("X-Arena-Session", new string('z', KeySource.MostId - 12) + " " + secret), ("X-Arena-Agent", secret), ("X-Arena-Job", "j-2"));
        Assert.Equal(new ModelSource(SourceKind.Agent, "j-2"), source);
    }
}

/// <summary>Upgrading to 8.14: the ledger's lines are kept, and say that nobody said what they were for.</summary>
[Collection(nameof(AppCollection))]
public sealed class ModelSourceUpgradeTests(AppFixture app)
{
    [Fact]
    public async Task The_ledger_before_it_is_kept_as_unknown_and_a_new_line_is_kept_as_text()
    {
        var cs = app.ConnectionStringFor("sourceup_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        await db.GetService<IMigrator>().MigrateAsync(all[all.FindIndex(m => m.EndsWith("_ModelUseSource", StringComparison.Ordinal)) - 1]);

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
        Assert.Equal((1.25m, SourceKind.Unknown, "", ""), (row.Cost, row.SourceKind, row.SourceRef, row.SourceName));

        row.Id = Guid.NewGuid();
        (row.SourceKind, row.SourceRef, row.SourceName) = (SourceKind.SubAgent, "run", "Explorer");
        db.GatewayRequests.Add(row);
        await db.SaveChangesAsync();
        await using var read = new NpgsqlCommand("select source_kind || '|' || source_ref || '|' || source_name from gateway.requests where id = @id", conn);
        read.Parameters.AddWithValue("id", row.Id);
        Assert.Equal("sub-agent|run|Explorer", await read.ExecuteScalarAsync());
    }
}
