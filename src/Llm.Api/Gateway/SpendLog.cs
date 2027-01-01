// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text.Json.Nodes;
using Llm.Api.Dashboards;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Llm.Api.Gateway;

/// <summary>Requests in a time range whose cost is worked out again: how many change, and their cost before and after.</summary>
/// <param name="Unpriced">Requests in the range that cannot be priced again: speech and transcriptions, whose length the log does not keep.</param>
public sealed record SpendChange(int Rows, decimal Before, decimal After, int Unpriced);

/// <summary>Whose call a booking is when not the chat's: a key's job (its surface, key and request log line).</summary>
public sealed record Booker(string Surface, string? KeyHash = null, string? KeyAlias = null, Guid? Line = null, string? Tag = null);

/// <summary>
/// Writes to the app's ledger of model requests (gateway.requests), where every page reads spend from (usage, credit, the
/// dashboards, chargeback): a video clip, and a picture or a sound the media studio has its servers make themselves, each
/// booked as the gateway books one; and past requests' cost worked out again at today's prices (CostRecalculation).
/// </summary>
public sealed partial class SpendLog(IConfiguration config, IServiceScopeFactory scopes, ILogger<SpendLog> logger)
{
    /// <summary>The call types of what the app booked itself (the names the ledger's import knows them by).</summary>
    public const string VideoCall = "avideo_generation";

    /// <summary>The call type of a picture the app booked (LiteLLM's own name for image generation).</summary>
    public const string PictureCall = "aimage_generation";

    /// <summary>Speech in a voice from a sample (LiteLLM's name for speech), and music (the app's own name), made by the studio server.</summary>
    public const string SpeechCall = "aspeech";
    public const string MusicCall = "amusic_generation";
    public const string ModelCall = "a3d_generation";

    /// <summary>
    /// A clip made for a person (in a chat or the media studio): in the ledger as the chat's request (its person), with its
    /// length kept so its cost can be worked out again. A ledger that cannot be written is logged and left: the clip is
    /// made, and its cost is still where it was made.
    /// </summary>
    public Task BookVideoAsync(string email, string model, double seconds, decimal cost, DateTimeOffset start, DateTimeOffset end, ModelSource source, CancellationToken ct, Booker? by = null) =>
        BookAsync(VideoCall, Models.MediaModels.VideoUrl, email, model, cost, start, end, new JsonObject { ["video_seconds"] = seconds }, source, by, ct);

    /// <summary>Pictures made for a person by the picture server itself (the media studio: changed, enlarged), as the gateway books one.</summary>
    public Task BookPicturesAsync(string email, string model, int count, decimal cost, DateTimeOffset start, DateTimeOffset end, ModelSource source, CancellationToken ct, Booker? by = null) =>
        BookAsync(PictureCall, Models.MediaModels.ImageUrl, email, model, cost, start, end, new JsonObject { ["pictures"] = count }, source, by, ct);

    /// <summary>A sound the studio server made for a person: speech (its characters kept) or music (its seconds kept).</summary>
    public Task Book3dAsync(string email, string model, decimal cost, DateTimeOffset start, DateTimeOffset end, ModelSource source, CancellationToken ct, Booker? by = null) =>
        BookAsync(ModelCall, Models.MediaModels.StudioUrl, email, model, cost, start, end, new JsonObject { ["models_3d"] = 1 }, source, by, ct);

    public Task BookSoundAsync(string call, string email, string model, double amount, decimal cost, DateTimeOffset start, DateTimeOffset end, ModelSource source, CancellationToken ct,
        Booker? by = null) =>
        BookAsync(call, Models.MediaModels.StudioUrl, email, model, cost, start, end,
            new JsonObject { [call == SpeechCall ? "characters" : "music_seconds"] = amount }, source, by, ct);

    private async Task BookAsync(string call, string apiBase, string email, string model, decimal cost, DateTimeOffset start, DateTimeOffset end,
        JsonObject metadata, ModelSource source, Booker? by, CancellationToken ct)
    {
        try
        {
            var id = $"arena-{call switch { VideoCall => "video", PictureCall => "picture", SpeechCall => "speech", ModelCall => "model", _ => "music" }}-{Guid.NewGuid():N}";
            await LedgerAsync(id, call, apiBase, email, model, cost, start, end, metadata, source, by, ct);
        }
        catch (Exception ex) when (ex is NpgsqlException or DbUpdateException)
        {
            LogNotBooked(logger, ex.Message);
        }
    }

    /// <summary>The booking in the ledger, at once (its credit counts it now).</summary>
    private async Task LedgerAsync(string id, string call, string apiBase, string email, string model, decimal cost, DateTimeOffset start, DateTimeOffset end,
        JsonObject metadata, ModelSource source, Booker? by, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Llm.Core.Data.AppDbContext>();
        var person = email.Trim().ToLowerInvariant();
        var normalized = person.ToUpperInvariant();
        var userId = await db.Users.Where(u => u.NormalizedEmail == normalized).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        var row = new Llm.Core.Gateway.GatewayRequest
        {
            Id = by?.Line ?? Guid.CreateVersion7(), StartedAt = start, EndedAt = end, DurationMs = (int)Math.Max(0, (end - start).TotalMilliseconds), Surface = by?.Surface ?? "media",
            Call = call switch { VideoCall => "video", PictureCall => "image", SpeechCall => "speech", ModelCall => "3d", _ => "music" }, Protocol = Llm.Core.Gateway.GatewayRequest.Internal,
            Tag = by?.Tag, SourceKind = source.Kind, SourceRef = source.Ref, SourceName = source.Name, CreditKind = call switch { VideoCall => "video", PictureCall => "pictures", ModelCall => "pictures", _ => "speech" }, UserId = userId, Person = person, KeyHash = by?.KeyHash, KeyAlias = by is null ? Chat.ChatKey.Alias : by.KeyAlias,
            Model = model, Deployment = Uri.TryCreate(apiBase, UriKind.Absolute, out var u) ? u.Authority : null, Cost = cost,
            Seconds = metadata["video_seconds"]?.GetValue<double>() ?? metadata["music_seconds"]?.GetValue<double>(),
            Pictures = metadata["pictures"]?.GetValue<int>(), Characters = metadata["characters"] is { } c ? (int)c.GetValue<double>() : null,
            Status = Llm.Core.Gateway.GatewayRequest.Done, HttpStatus = 200, SourceId = id,
        };
        var units = row.Seconds ?? row.Pictures ?? (double?)row.Characters;
        row.UnitPrice = units is > 0 ? cost / (decimal)units.Value : null;
        await scope.ServiceProvider.GetRequiredService<Billing>().ChargeAsync([row], ct);
        db.GatewayRequests.Add(row);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The requests of a time range at today's prices, in the ledger: chat completions by their tokens (cached ones at the
    /// cached price), clips by their length, pictures booked as free at one picture each; a sound (speech, music, a
    /// transcription), a 3D model and a clip of no known length keep what they cost. <paramref name="onlyFree"/>: only those booked at
    /// no cost. Applied, each changed row is written; otherwise only counted.
    /// </summary>
    public async Task<SpendChange> RepriceAsync(DateTimeOffset from, DateTimeOffset to, bool onlyFree, IReadOnlyDictionary<string, TokenPrice> models, PriceOptions defaults,
        bool apply, CancellationToken ct) => (await RepriceAsync(from, to, onlyFree, models, defaults, apply, breakdown: false, ct)).Change;

    /// <summary>The same, with what changed by month, model and person (before and after) when <paramref name="breakdown"/>.</summary>
    public async Task<(SpendChange Change, List<CostChange> By)> RepriceAsync(DateTimeOffset from, DateTimeOffset to, bool onlyFree, IReadOnlyDictionary<string, TokenPrice> models,
        PriceOptions defaults, bool apply, bool breakdown, CancellationToken ct)
    {
        var standard = TokenPrice.Of(null, null, null, defaults);
        const string Cte = """
            with p as (
              select * from unnest(@names::text[], @input::numeric[], @cached::numeric[], @output::numeric[]) as t(name, i, c, o)
            ), r as (
              select g.id, g.cost as old, g.started_at, g.model, g.person,
                case when g.call not in ('image', 'video', 'speech', 'transcription', 'music', '3d') and not (g.protocol = 'internal' and g.call in ('embedding', 'rerank', 'chat')) then coalesce(p.i, @di) end as pi,
                case when g.call not in ('image', 'video', 'speech', 'transcription', 'music', '3d') and not (g.protocol = 'internal' and g.call in ('embedding', 'rerank', 'chat')) then coalesce(p.c, @dc) end as pc,
                case when g.call not in ('image', 'video', 'speech', 'transcription', 'music', '3d') and not (g.protocol = 'internal' and g.call in ('embedding', 'rerank', 'chat')) then coalesce(p.o, @do) end as po,
                case g.call when 'image' then case when g.cost = 0 then @image end when 'video' then @video end as unit,
                case
                  -- An embedder, a reranker, a server under a load test: asked past the gateway, and never charged.
                  when g.protocol = 'internal' and g.call in ('embedding', 'rerank', 'chat') then g.cost
                  when g.call = 'image' then case when g.cost = 0 then @image else g.cost end
                  when g.call = 'video' and g.seconds is not null then g.seconds::numeric * @video
                  when g.call in ('speech', 'transcription', 'video', 'music', '3d') then null
                  else (greatest(g.prompt_tokens - least(g.cached_tokens, g.prompt_tokens), 0) * coalesce(p.i, @di)
                        + least(g.cached_tokens, g.prompt_tokens) * coalesce(p.c, @dc)
                        + g.completion_tokens * coalesce(p.o, @do)) / 1000000
                end as new
              from gateway.requests g left join p on p.name = g.model
              where g.started_at >= @from and g.started_at < @to and g.status in ('done', 'cached') and (not @onlyFree or g.cost = 0)
            )
            """;
        await using var conn = new NpgsqlConnection(DatabaseSettings.ConnectionString(config));
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        NpgsqlCommand Command(string sql)
        {
            var cmd = new NpgsqlCommand(sql, conn, tx);
            var names = models.Keys.ToArray();
            cmd.Parameters.AddWithValue("names", names);
            cmd.Parameters.AddWithValue("input", names.Select(n => models[n].Input).ToArray());
            cmd.Parameters.AddWithValue("cached", names.Select(n => models[n].CachedInput).ToArray());
            cmd.Parameters.AddWithValue("output", names.Select(n => models[n].Output).ToArray());
            cmd.Parameters.AddWithValue("di", standard.Input);
            cmd.Parameters.AddWithValue("dc", standard.CachedInput);
            cmd.Parameters.AddWithValue("do", standard.Output);
            cmd.Parameters.AddWithValue("image", defaults.PerImage);
            cmd.Parameters.AddWithValue("video", defaults.PerVideoSecond);
            cmd.Parameters.AddWithValue("from", from.ToUniversalTime());
            cmd.Parameters.AddWithValue("to", to.ToUniversalTime());
            cmd.Parameters.AddWithValue("onlyFree", onlyFree);
            return cmd;
        }
        SpendChange change;
        await using (var count = Command(Cte + """
            select count(*) filter (where new is not null and abs(new - old) > 1e-12),
                   coalesce(sum(old) filter (where new is not null and abs(new - old) > 1e-12), 0),
                   coalesce(sum(new) filter (where new is not null and abs(new - old) > 1e-12), 0),
                   count(*) filter (where new is null)
            from r
            """))
        await using (var reader = await count.ExecuteReaderAsync(ct))
        {
            await reader.ReadAsync(ct);
            change = new SpendChange((int)reader.GetInt64(0), reader.GetDecimal(1), reader.GetDecimal(2), (int)reader.GetInt64(3));
        }
        var by = new List<CostChange>();
        if (breakdown && change.Rows > 0)
        {
            await using var grouped = Command(Cte + """
                select to_char(started_at at time zone 'UTC', 'YYYY-MM'), coalesce(model, ''), coalesce(person, ''), count(*), sum(old), sum(new)
                from r where new is not null and abs(new - old) > 1e-12
                group by 1, 2, 3
                """);
            await using var reader = await grouped.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                by.Add(new CostChange(reader.GetString(0), reader.GetString(1), reader.GetString(2), (int)reader.GetInt64(3), reader.GetDecimal(4), reader.GetDecimal(5)));
            }
        }
        if (apply && change.Rows > 0)
        {
            await using var update = Command(Cte + """
                update gateway.requests g set cost = r.new, first_cost = coalesce(g.first_cost, g.cost),
                  price_input = case when r.pi is null then g.price_input else r.pi end,
                  price_cached = case when r.pi is null then g.price_cached else r.pc end,
                  price_output = case when r.pi is null then g.price_output else r.po end,
                  unit_price = coalesce(r.unit, g.unit_price)
                from r where g.id = r.id and r.new is not null and abs(r.new - r.old) > 1e-12
                """);
            await update.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return (change, by);
    }

    /// <summary>What changed in a month, for a model and a person: how many, and their cost before and after.</summary>
    public sealed record CostChange(string Month, string Model, string Person, int Rows, decimal Before, decimal After);

    public static string Money(decimal value) => value.ToString(value is > 0 and < 0.01m ? "$0.0000" : "$0.00", CultureInfo.InvariantCulture);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A clip's or picture's cost could not be booked in the ledger: {Reason}")]
    private static partial void LogNotBooked(ILogger logger, string reason);
}
