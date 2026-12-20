// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Llm.Api.Safeguards;

namespace Llm.Api.Pipelines;

/// <summary>A line read: its time, host, user and message when they could be told, and the line itself (secrets masked).</summary>
public sealed record LogEvent(string Text, string Message, DateTimeOffset? At, string? Host, string? User);

/// <summary>
/// One event a line: a JSON object, auditd's key=value records, syslog (RFC 3164 and 5424), a CSV row (with its header),
/// else plain text. What cannot be told is left null; a line is never refused for its shape.
/// </summary>
public static partial class LogReader
{
    public const int MostLine = 4_000;
    private const int MostName = 200;

    private static readonly string[] TimeKeys = ["time", "@timestamp", "timestamp", "ts", "datetime", "date", "eventtime", "timecreated"];
    private static readonly string[] HostKeys = ["host", "hostname", "computer", "computername", "node", "device"];
    private static readonly string[] UserKeys = ["user", "username", "user_name", "account", "accountname", "targetusername", "subjectusername", "acct", "uid"];
    private static readonly string[] MessageKeys = ["message", "msg", "log", "event", "description", "task", "text"];

    /// <summary>The line's event, or null for an empty line. <paramref name="header"/>: a CSV file's column names.</summary>
    public static LogEvent? Read(string line, IReadOnlyList<string>? header = null, DateTimeOffset? now = null)
    {
        line = line.Trim();
        if (line.Length == 0)
        {
            return null;
        }
        if (line.Length > MostLine)
        {
            line = line[..MostLine];
        }
        if (Secrets.Find(line) is { Count: > 0 } secrets)
        {
            line = Secrets.Mask(line, secrets);
        }
        if (header is not null)
        {
            var cells = Csv(line);
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < Math.Min(header.Count, cells.Count); i++)
            {
                row.TryAdd(header[i].Trim(), cells[i]);
            }
            return From(line, row);
        }
        if (line[0] == '{' && Json(line) is { } fields)
        {
            return From(line, fields);
        }
        if (Audit().Match(line) is { Success: true } audit)
        {
            var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Pair().Matches(line))
            {
                pairs.TryAdd(m.Groups["k"].Value, m.Groups["v"].Value.Trim('"', '\''));
            }
            var at = long.TryParse(audit.Groups["s"].Value, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and < 100_000_000_000
                ? DateTimeOffset.FromUnixTimeSeconds(seconds) : (DateTimeOffset?)null;
            return new(line, audit.Groups["rest"].Value is { Length: > 0 } rest ? $"{audit.Groups["type"].Value} {rest}" : line, at,
                Name(pairs, ["node", "hostname"]), Name(pairs, ["acct", "auid", "uid"]));
        }
        if (Syslog().Match(line) is { Success: true } syslog)
        {
            var message = syslog.Groups["msg"].Value;
            var who = SyslogUser().Match(message);
            return new(line, message, Time(syslog.Groups["time"].Value, now ?? DateTimeOffset.UtcNow), Cut(syslog.Groups["host"].Value),
                who.Success ? Cut(who.Groups["u"].Value) : null);
        }
        return new(line, line, Leading().Match(line) is { Success: true } lead ? Time(lead.Value, now ?? DateTimeOffset.UtcNow) : null, null, null);
    }

    private static LogEvent From(string line, Dictionary<string, string> fields)
    {
        var time = Name(fields, TimeKeys);
        return new(line, First(fields, MessageKeys) ?? line, time is null ? null : Time(time, DateTimeOffset.UtcNow), Name(fields, HostKeys), Name(fields, UserKeys));
    }

    private static string? First(Dictionary<string, string> fields, string[] keys) =>
        keys.Select(k => fields.GetValueOrDefault(k)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static string? Name(Dictionary<string, string> fields, string[] keys) => First(fields, keys) is { } v ? Cut(v) : null;

    private static string Cut(string v) => v.Length > MostName ? v[..MostName] : v;

    private static Dictionary<string, string>? Json(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                fields.TryAdd(p.Name, p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText());
            }
            return fields;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static DateTimeOffset? Time(string text, DateTimeOffset now)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            var seconds = number > 100_000_000_000 ? number / 1000 : number;
            return seconds is > 0 and < 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)) : null;
        }
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
        {
            return at.ToUniversalTime();
        }
        // RFC 3164 names no year: this one, or the last when that would be ahead of now.
        var spaced = Spaces().Replace(text, " ");
        if (DateTimeOffset.TryParseExact($"{now.Year} {spaced}", "yyyy MMM d HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var old))
        {
            return old > now.AddDays(2) ? old.AddYears(-1) : old;
        }
        return null;
    }

    /// <summary>A CSV line's cells (quotes doubled inside quotes; a record does not span lines).</summary>
    public static List<string> Csv(string line)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted && c == '"' && i + 1 < line.Length && line[i + 1] == '"')
            {
                cell.Append('"');
                i++;
            }
            else if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }
        cells.Add(cell.ToString());
        return cells;
    }

    [GeneratedRegex(@"^(?:node=\S+ )?type=(?<type>[A-Z0-9_]+) msg=audit\((?<s>\d+)\.\d+:\d+\):\s*(?<rest>.*)$", RegexOptions.CultureInvariant, 500)]
    private static partial Regex Audit();

    [GeneratedRegex(@"(?<![\w-])(?<k>[\w-]+)=(?<v>""[^""]*""|'[^']*'|[^\s']+)", RegexOptions.CultureInvariant, 500)]
    private static partial Regex Pair();

    [GeneratedRegex(@"^(?:<\d{1,3}>)?(?:1 )?(?<time>\d{4}-\d\d-\d\dT[\d:.]+(?:Z|[+-]\d\d:\d\d)?|[A-Z][a-z]{2} {1,2}\d{1,2} \d\d:\d\d:\d\d) (?<host>[\w.-]+) (?<msg>\S.*)$", RegexOptions.CultureInvariant, 500)]
    private static partial Regex Syslog();

    [GeneratedRegex(@"\b(?:for(?: invalid user)?|user[= ]|USER=)\s*(?<u>[A-Za-z_][\w.$-]*)", RegexOptions.CultureInvariant, 500)]
    private static partial Regex SyslogUser();

    [GeneratedRegex(@"^\d{4}-\d\d-\d\d[T ]\d\d:\d\d:\d\d(?:\.\d+)?(?:Z|[+-]\d\d:?\d\d)?", RegexOptions.CultureInvariant, 500)]
    private static partial Regex Leading();

    [GeneratedRegex(" +", RegexOptions.CultureInvariant, 500)]
    private static partial Regex Spaces();
}
