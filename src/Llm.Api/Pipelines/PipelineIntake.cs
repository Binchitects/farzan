// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using System.Text.Json;
using Llm.Core.Data;
using Llm.Core.Pipelines;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Llm.Api.Pipelines;

/// <summary>Lines put in a pipeline's queue, in batches (Postgres COPY), as they are read: a file of any size is never held whole.</summary>
public sealed class PipelineIntake(AppDbContext db, TimeProvider clock)
{
    private const int Batch = 5_000;
    /// <summary>More than a line may hold of characters: a longer one is cut as it is read.</summary>
    private const int MostRead = 4 * LogReader.MostLine;

    /// <summary>The events queued. <paramref name="csv"/>: the first line names the columns.</summary>
    public async Task<long> AddAsync(Guid pipeline, Stream body, bool csv, CancellationToken ct, Guid? batchId = null)
    {
        using var reader = new StreamReader(body, Encoding.UTF8);
        var batch = new List<(LogEvent Event, DateTimeOffset At)>(Batch);
        List<string>? header = null;
        long added = 0;
        await foreach (var line in LinesAsync(reader, ct))
        {
            var now = clock.GetUtcNow();
            if (csv && header is null)
            {
                header = line.Trim().Length == 0 ? null : LogReader.Csv(line.Trim().TrimStart('\uFEFF'));
                continue;
            }
            // A CSV row is kept as a JSON object, so it reads the same later, without its header.
            var text = header is null ? line : AsJson(header, line);
            if (LogReader.Read(text, now: now) is not { } e)
            {
                continue;
            }
            batch.Add((e, e.At ?? now));
            if (batch.Count == Batch)
            {
                added += await WriteAsync(pipeline, batch, batchId, ct);
            }
        }
        return added + await WriteAsync(pipeline, batch, batchId, ct);
    }

    internal static string AsJson(List<string> header, string line)
    {
        if (line.Trim().Length == 0)
        {
            return "";
        }
        var cells = LogReader.Csv(line);
        var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Math.Min(header.Count, cells.Count); i++)
        {
            row.TryAdd(header[i].Trim(), cells[i]);
        }
        return JsonSerializer.Serialize(row);
    }

    private static async IAsyncEnumerable<string> LinesAsync(StreamReader reader, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var chunk = new char[32 * 1024];
        var line = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(chunk, ct)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                if (chunk[i] == '\n')
                {
                    yield return line.ToString();
                    line.Clear();
                }
                else if (line.Length < MostRead && chunk[i] != '\0')
                {
                    line.Append(chunk[i]);
                }
            }
        }
        if (line.Length > 0)
        {
            yield return line.ToString();
        }
    }

    private async Task<long> WriteAsync(Guid pipeline, List<(LogEvent Event, DateTimeOffset At)> batch, Guid? batchId, CancellationToken ct)
    {
        if (batch.Count == 0)
        {
            return 0;
        }
        var received = clock.GetUtcNow();
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var copy = await connection.BeginBinaryImportAsync(
                """COPY pipeline_events ("PipelineId", "Status", "At", "ReceivedAt", "Host", "User", "Text", "Waiting", "Batch") FROM STDIN (FORMAT BINARY)""", ct);
            foreach (var (e, at) in batch)
            {
                await copy.StartRowAsync(ct);
                await copy.WriteAsync(pipeline, NpgsqlDbType.Uuid, ct);
                await copy.WriteAsync(PipelineEvent.Queued, NpgsqlDbType.Varchar, ct);
                await copy.WriteAsync(at.ToUniversalTime(), NpgsqlDbType.TimestampTz, ct);
                await copy.WriteAsync(received, NpgsqlDbType.TimestampTz, ct);
                await WriteTextAsync(copy, e.Host, ct);
                await WriteTextAsync(copy, e.User, ct);
                await copy.WriteAsync(e.Text, NpgsqlDbType.Text, ct);
                await copy.WriteAsync(false, NpgsqlDbType.Boolean, ct);
                if (batchId is { } id)
                {
                    await copy.WriteAsync(id, NpgsqlDbType.Uuid, ct);
                }
                else
                {
                    await copy.WriteNullAsync(ct);
                }
            }
            await copy.CompleteAsync(ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
        var written = batch.Count;
        batch.Clear();
        return written;
    }

    private static Task WriteTextAsync(NpgsqlBinaryImporter copy, string? value, CancellationToken ct) =>
        value is null ? copy.WriteNullAsync(ct) : copy.WriteAsync(value.Replace("\0", "", StringComparison.Ordinal), NpgsqlDbType.Varchar, ct);
}
