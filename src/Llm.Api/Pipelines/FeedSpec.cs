// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Llm.Core.Pipelines;

namespace Llm.Api.Pipelines;

/// <summary>How a feed reads: what it is read from, in what format, how often, and where the last read stopped.</summary>
public sealed partial class FeedSpec
{
    public static readonly string[] Formats = ["lines", "json", "csv"];
    public const int LeastSeconds = 10;
    public const int MostSeconds = 86_400;
    public const int MostTargets = 20;

    /// <summary>lines (one event a line), json (an array, an object, or one object a line) or csv (a header, then rows).</summary>
    public string Format { get; set; } = "lines";
    /// <summary>json: where the events are in the answer, "data.events" (empty: the answer itself).</summary>
    public string? Path { get; set; }
    /// <summary>Seconds between reads (http, db).</summary>
    public int EverySeconds { get; set; } = 60;
    /// <summary>The field of each event (json, csv, db) that grows with time or order: the next read takes what is after the largest seen.</summary>
    public string? CursorField { get; set; }
    /// <summary>What {cursor} stands for before anything is read (a time, a number).</summary>
    public string? StartAt { get; set; }

    // http
    public string? Url { get; set; }
    /// <summary>GET (default) or POST.</summary>
    public string? Method { get; set; }
    /// <summary>POST: the JSON body, with {cursor} where the last value goes (an Elasticsearch search, a Loki query).</summary>
    public string? Body { get; set; }
    /// <summary>Every read's events are new, with nothing followed (a Prometheus query answers the same series each time).</summary>
    public bool Fresh { get; set; }
    /// <summary>The header the secret is sent in (Authorization, X-Api-Key).</summary>
    public string? SecretHeader { get; set; }
    /// <summary>The secret's start, such as "Bearer ": put before the secret when sent.</summary>
    public string? SecretPrefix { get; set; }

    // db
    public Guid? SourceId { get; set; }
    /// <summary>One SELECT, with {cursor} where the last value goes, ordered by the cursor column.</summary>
    public string? Query { get; set; }

    // syslog
    /// <summary>Addresses or networks (10.0.0.0/8) whose messages are this feed's.</summary>
    public List<string> From { get; set; } = [];

    [GeneratedRegex("^[A-Za-z@_][A-Za-z0-9_.@-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex Field();

    [GeneratedRegex("^[A-Za-z0-9-]{1,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderName();

    public static FeedSpec Read(string json) => JsonSerializer.Deserialize<FeedSpec>(json, PipelineSpec.Json) ?? new();

    public string Write() => JsonSerializer.Serialize(this, PipelineSpec.Json);

    /// <summary>Why these settings cannot be used for a feed of this kind, or null.</summary>
    public string? Problem(string kind)
    {
        if (!Formats.Contains(Format))
        {
            return $"The format is one of {string.Join(", ", Formats)}.";
        }
        if (Path is { Length: > 0 } path && !Regex.IsMatch(path, "^[A-Za-z0-9_.-]{1,200}$", RegexOptions.CultureInvariant))
        {
            return "Where the events are is names joined by dots (data.events).";
        }
        if (CursorField is { Length: > 0 } f && !Field().IsMatch(f))
        {
            return "The field to follow is a name (timestamp, id).";
        }
        if (StartAt is { Length: > 64 } || StartAt?.Any(char.IsControl) == true)
        {
            return "Where to start is a short value: a time or a number.";
        }
        switch (kind)
        {
            case Feed.Http:
                if (EverySeconds is < LeastSeconds or > MostSeconds)
                {
                    return $"Read every {LeastSeconds} to {MostSeconds} seconds.";
                }
                if (!Uri.TryCreate(Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.UserInfo.Length > 0)
                {
                    return "The address is an http:// or https:// URL, without a user name or password (the secret goes in a header).";
                }
                if (Method is not (null or "GET" or "POST") || Body is { Length: > 4000 } || (Method != "POST" && Body is { Length: > 0 }))
                {
                    return "An address is read with GET, or POST with a JSON body of at most 4,000 characters.";
                }
                if (Fresh && CursorField is { Length: > 0 })
                {
                    return "Either every read is new, or a field is followed.";
                }
                if (SecretHeader is { Length: > 0 } h && !HeaderName().IsMatch(h) || SecretPrefix is { Length: > 40 })
                {
                    return "The secret's header is a name such as Authorization.";
                }
                return null;
            case Feed.Database:
                if (EverySeconds is < LeastSeconds or > MostSeconds)
                {
                    return $"Read every {LeastSeconds} to {MostSeconds} seconds.";
                }
                if (SourceId is null)
                {
                    return "Choose a data source.";
                }
                if (string.IsNullOrWhiteSpace(Query) || Query.Length > 4000)
                {
                    return "Write the query (one SELECT, at most 4,000 characters).";
                }
                if (CursorField is not { Length: > 0 } || !Query.Contains("{cursor}", StringComparison.Ordinal))
                {
                    return "Name the column to follow, and put {cursor} in the query where its last value goes (WHERE id > {cursor} ORDER BY id).";
                }
                return null;
            case Feed.Syslog:
                return From.Count is 0 or > 50 || From.Any(a => !Network(a))
                    ? "List the addresses or networks (10.0.0.5, 10.1.0.0/16) whose messages this feed takes, at most 50."
                    : null;
            case Feed.Push:
                return null;
            default:
                return "A feed is read from an address (http), a database (db), pushed to (push) or heard on a port (syslog).";
        }
    }

    /// <summary>An address, or a network as address/bits.</summary>
    public static bool Network(string text)
    {
        var parts = text.Trim().Split('/');
        return parts.Length is 1 or 2 && IPAddress.TryParse(parts[0], out var ip)
            && (parts.Length == 1 || (int.TryParse(parts[1], out var bits) && bits >= 0 && bits <= (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128)));
    }

    /// <summary>Whether this address is in one of the networks.</summary>
    public static bool Within(IPAddress ip, IEnumerable<string> networks)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }
        foreach (var n in networks)
        {
            var parts = n.Trim().Split('/');
            if (!IPAddress.TryParse(parts[0], out var net))
            {
                continue;
            }
            if (net.IsIPv4MappedToIPv6)
            {
                net = net.MapToIPv4();
            }
            if (net.AddressFamily != ip.AddressFamily)
            {
                continue;
            }
            var a = ip.GetAddressBytes();
            var b = net.GetAddressBytes();
            var bits = parts.Length == 2 ? int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : a.Length * 8;
            var same = true;
            for (var i = 0; i < bits && same; i++)
            {
                same = (a[i / 8] >> (7 - i % 8) & 1) == (b[i / 8] >> (7 - i % 8) & 1);
            }
            if (same)
            {
                return true;
            }
        }
        return false;
    }
}
