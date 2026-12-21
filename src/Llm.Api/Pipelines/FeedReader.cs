// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Llm.Api.Pipelines;

/// <summary>What one read of a feed brought that is new: the events as lines, and where the next read starts.</summary>
public sealed record FeedBatch(List<string> Lines, string? Cursor);

/// <summary>Turns what a source answered into events (lines of text or JSON) and finds, by the cursor, which are new.</summary>
public static class FeedReader
{
    /// <summary>The events of an answer in the format the feed says, only those after <paramref name="cursor"/>.</summary>
    public static FeedBatch Parse(string body, FeedSpec spec, string? cursor)
    {
        switch (spec.Format)
        {
            case "csv":
            {
                var lines = body.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                var header = lines.FirstOrDefault(l => l.Trim().Length > 0);
                if (header is null)
                {
                    return new FeedBatch([], cursor);
                }
                var names = LogReader.Csv(header.Trim().TrimStart('\uFEFF'));
                var records = new List<JsonObject>();
                foreach (var line in lines.SkipWhile(l => !ReferenceEquals(l, header)).Skip(1).Where(l => l.Trim().Length > 0))
                {
                    var cells = LogReader.Csv(line);
                    var row = new JsonObject();
                    for (var i = 0; i < Math.Min(names.Count, cells.Count); i++)
                    {
                        row[names[i].Trim()] = cells[i];
                    }
                    records.Add(row);
                }
                return After(records, spec, cursor);
            }
            case "json":
                return spec.Fresh
                    ? new FeedBatch([.. Records(body, spec.Path).Select(r => r.ToJsonString())], null)
                    : After(Records(body, spec.Path), spec, cursor);
            default:
            {
                var lines = body.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0).ToList();
                return Tail(lines, cursor);
            }
        }
    }

    /// <summary>Rows a query brought, each a JSON object by column, only those after the cursor (the query already asked for them; this follows the largest).</summary>
    public static FeedBatch Rows(IEnumerable<JsonObject> rows, FeedSpec spec, string? cursor) => After([.. rows], spec, cursor, filter: false);

    /// <summary>The events in what an automation step was given: a JSON list (each item one event) or one event a line.</summary>
    public static List<string> Lines(string input)
    {
        var text = input.Trim();
        if (text.StartsWith('['))
        {
            try
            {
                if (JsonNode.Parse(text) is JsonArray list)
                {
                    return [.. list.Select(i => i is JsonValue v && v.TryGetValue<string>(out var s) ? s : i?.ToJsonString() ?? "").Where(l => l.Trim().Length > 0)];
                }
            }
            catch (JsonException)
            {
            }
        }
        return [.. text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0)];
    }

    /// <summary>The objects of a JSON answer: an array (at <paramref name="path"/>), one object, or one object a line.</summary>
    internal static List<JsonObject> Records(string body, string? path)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            var each = new List<JsonObject>();
            foreach (var line in body.Split('\n').Where(l => l.Trim().Length > 0))
            {
                try
                {
                    each.Add(Wrap(JsonNode.Parse(line)));
                }
                catch (JsonException)
                {
                    each.Add(new JsonObject { ["message"] = line.TrimEnd('\r') });
                }
            }
            return each;
        }
        foreach (var name in (path ?? "").Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            root = root is JsonObject o && o.TryGetPropertyValue(name, out var next) ? next : null;
        }
        return root switch
        {
            JsonArray a => [.. a.Select(Wrap)],
            null => [],
            var one => [Wrap(one)],
        };
    }

    /// <summary>A field of an event, a dotted path reaching into objects (_source.@timestamp); a name with a dot of its own is tried first.</summary>
    private static JsonNode? Dig(JsonObject o, string path)
    {
        if (o.TryGetPropertyValue(path, out var whole))
        {
            return whole;
        }
        JsonNode? node = o;
        foreach (var part in path.Split('.'))
        {
            node = node is JsonObject n && n.TryGetPropertyValue(part, out var next) ? next : null;
        }
        return node;
    }

    private static JsonObject Wrap(JsonNode? node) => node is JsonObject o ? (JsonObject)o.DeepClone() : new JsonObject { ["value"] = node?.DeepClone() };

    private static FeedBatch After(List<JsonObject> records, FeedSpec spec, string? cursor, bool filter = true)
    {
        if (spec.CursorField is not { Length: > 0 } field)
        {
            return Tail([.. records.Select(r => r.ToJsonString())], cursor);
        }
        var fresh = new List<JsonObject>();
        var largest = cursor;
        foreach (var r in records)
        {
            var value = Text(Dig(r, field));
            if (value is null)
            {
                fresh.Add(r);
                continue;
            }
            if (filter && cursor is not null && Compare(value, cursor) <= 0)
            {
                continue;
            }
            fresh.Add(r);
            if (largest is null || Compare(value, largest) > 0)
            {
                largest = value;
            }
        }
        return new FeedBatch([.. fresh.Select(r => r.ToJsonString())], largest);
    }

    /// <summary>The lines after the one the last read ended on (found by its hash); all of them when it is not there.</summary>
    private static FeedBatch Tail(List<string> lines, string? cursor)
    {
        if (lines.Count == 0)
        {
            return new FeedBatch([], cursor);
        }
        var hashes = lines.Select(Hash).ToList();
        var seen = cursor is { } c && c.StartsWith("h:", StringComparison.Ordinal) ? hashes.LastIndexOf(c[2..]) : -1;
        return new FeedBatch(lines.Skip(seen + 1).ToList(), "h:" + hashes[^1]);
    }

    private static string Hash(string line) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(line)))[..16];

    internal static string? Text(JsonNode? value) => value switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v => v.ToJsonString().Trim('"'),
        _ => null,
    };

    /// <summary>Numbers by value, anything else by its text (times as ISO 8601 sort as text).</summary>
    internal static int Compare(string a, string b) =>
        decimal.TryParse(a, NumberStyles.Number, CultureInfo.InvariantCulture, out var x) && decimal.TryParse(b, NumberStyles.Number, CultureInfo.InvariantCulture, out var y)
            ? x.CompareTo(y)
            : string.CompareOrdinal(a, b);
}
