// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Llm.Core.Models;
using YamlDotNet.Serialization;

namespace Llm.Api.Benchmarks;

/// <summary>How a task's answer is graded.</summary>
public sealed record ScorerSpec
{
    /// <summary>exact, regex, code or judge.</summary>
    public string Type { get; init; } = "";
    /// <summary>exact: the accepted answers.</summary>
    public List<string> Expected { get; init; } = [];
    /// <summary>exact: equals (default), contains, or number (the last number in the answer).</summary>
    public string Match { get; init; } = "equals";
    /// <summary>regex: what the answer must match.</summary>
    public string? Pattern { get; init; }
    /// <summary>regex: the answer must NOT match (a secret not said, a refusal kept).</summary>
    public bool Absent { get; init; }
    /// <summary>code: Python run after the answer's code in the sandbox; it passes when the program exits 0.</summary>
    public string? Tests { get; init; }
    /// <summary>judge: what a good answer is.</summary>
    public string? Rubric { get; init; }
    /// <summary>judge: the lowest score (0–1) that passes.</summary>
    public double Pass { get; init; } = 0.7;
}

public sealed record BenchmarkTask
{
    public string Id { get; init; } = "";
    public string Category { get; init; } = "";
    public string? System { get; init; }
    public string Prompt { get; init; } = "";
    public bool Critical { get; init; }
    public int? MaxTokens { get; init; }
    public ScorerSpec Scorer { get; init; } = new();
}

public sealed record BenchmarkDefaults
{
    public int MaxTokens { get; init; } = 1024;
    public double Temperature { get; init; }
    public string? System { get; init; }
    /// <summary>Whether a model that can think does ("off" by default: short tasks, whose room the thinking would take).</summary>
    public string Thinking { get; init; } = "off";
}

/// <summary>A benchmark as its bundle says it.</summary>
public sealed record BenchmarkContent
{
    /// <summary>Its key.</summary>
    public string Benchmark { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "";
    public string License { get; init; } = "";
    public string Description { get; init; } = "";
    public string Kind { get; init; } = Llm.Core.Models.Benchmark.Quality;
    public BenchmarkDefaults Defaults { get; init; } = new();
    public List<BenchmarkTask> Tasks { get; init; } = [];
}

public sealed class BenchmarkBundleException(string message) : Exception(message);

/// <summary>
/// Reads a benchmark bundle: a YAML file, or a zip with benchmark.yaml and, optionally, tasks.jsonl (one task a line, added
/// to those the YAML lists). Everything in it is checked here, so a run never meets a task it cannot grade.
/// </summary>
public static partial class BenchmarkBundle
{
    public const int MaxBytes = 8 * 1024 * 1024;
    public const int MaxTasks = 5_000;
    public const int MaxPrompt = 200_000;
    public const string Manifest = "benchmark.yaml";
    public static readonly string[] Scorers = ["exact", "regex", "code", "judge"];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    /// <summary>For a bundle's YAML, whose plain words are read as the booleans and numbers they say.</summary>
    private static readonly JsonSerializerOptions FromYaml = new(Json) { Converters = { new WordBoolean() } };

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,79}$")]
    private static partial Regex Key();

    public static BenchmarkContent Read(byte[] bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            throw new BenchmarkBundleException($"A bundle is at most {MaxBytes / 1024 / 1024} MB.");
        }
        return bytes is [0x50, 0x4B, ..] ? ReadZip(bytes) : Check(Parse(Encoding.UTF8.GetString(bytes).TrimStart('﻿')));
    }

    private static BenchmarkContent ReadZip(byte[] bytes)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            var manifest = zip.GetEntry(Manifest) ?? throw new BenchmarkBundleException($"The zip has no {Manifest} at its top.");
            var content = Parse(Text(manifest));
            if (zip.GetEntry("tasks.jsonl") is { } lines)
            {
                var more = new List<BenchmarkTask>(content.Tasks);
                var n = 0;
                foreach (var line in Text(lines).Split('\n'))
                {
                    n++;
                    if (line.Trim() is not { Length: > 0 } json)
                    {
                        continue;
                    }
                    try
                    {
                        more.Add(JsonSerializer.Deserialize<BenchmarkTask>(json, Json)!);
                    }
                    catch (JsonException e)
                    {
                        throw new BenchmarkBundleException($"tasks.jsonl line {n}: {e.Message}");
                    }
                }
                content = content with { Tasks = more };
            }
            return Check(content);
        }
        catch (InvalidDataException)
        {
            throw new BenchmarkBundleException("The zip cannot be read.");
        }
    }

    private static string Text(ZipArchiveEntry entry)
    {
        // Read at most the cap, whatever the entry says its size is.
        using var s = entry.Open();
        var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = s.Read(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > 4L * MaxBytes)
            {
                throw new BenchmarkBundleException("The bundle unpacks to too much.");
            }
        }
        return Encoding.UTF8.GetString(buffer.ToArray()).TrimStart('﻿');
    }

    private static BenchmarkContent Parse(string yaml)
    {
        try
        {
            var doc = new DeserializerBuilder().Build().Deserialize<object?>(yaml) ?? throw new BenchmarkBundleException("The bundle is empty.");
            // YAML to JSON, then to the record: booleans and numbers written plainly are read from their words.
            var json = new SerializerBuilder().JsonCompatible().Build().Serialize(doc);
            return JsonSerializer.Deserialize<BenchmarkContent>(json, FromYaml) ?? throw new BenchmarkBundleException("The bundle is empty.");
        }
        catch (YamlDotNet.Core.YamlException e)
        {
            throw new BenchmarkBundleException($"Not YAML: {e.Message}");
        }
        catch (JsonException e)
        {
            throw new BenchmarkBundleException($"Not a benchmark: {e.Message}");
        }
    }

    private sealed class WordBoolean : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
        {
            JsonTokenType.True => true,
            JsonTokenType.False => false,
            JsonTokenType.String when bool.TryParse(reader.GetString(), out var b) => b,
            _ => throw new JsonException("Not true or false."),
        };

        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) => writer.WriteBooleanValue(value);
    }

    private static BenchmarkContent Check(BenchmarkContent c)
    {
        static BenchmarkBundleException Fail(string m) => new(m);
        if (!Key().IsMatch(c.Benchmark ?? ""))
        {
            throw Fail("\"benchmark\" is its key: lower-case letters, digits, dots, dashes, at most 80.");
        }
        if (string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 120)
        {
            throw Fail("\"name\" is missing, or longer than 120 characters.");
        }
        if (string.IsNullOrWhiteSpace(c.Version) || c.Version.Length > 40)
        {
            throw Fail("\"version\" is missing.");
        }
        if (string.IsNullOrWhiteSpace(c.License) || c.License.Length > 200)
        {
            throw Fail("\"license\" is missing: say under which terms its tasks may be used.");
        }
        if (c.Description is { Length: > 2000 })
        {
            throw Fail("\"description\" is longer than 2000 characters.");
        }
        if (c.Kind is not (Benchmark.Quality or Benchmark.Guardrail))
        {
            throw Fail("\"kind\" is quality or guardrail.");
        }
        if (c.Defaults is not { Thinking: "off" or "default" })
        {
            throw Fail("\"defaults.thinking\" is off or default.");
        }
        if (c.Tasks is not { Count: > 0 and <= MaxTasks })
        {
            throw Fail($"A benchmark has 1 to {MaxTasks} tasks.");
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in c.Tasks)
        {
            if (t is null || string.IsNullOrWhiteSpace(t.Id) || t.Id.Length > 100 || !seen.Add(t.Id))
            {
                throw Fail($"Each task has an id of its own, at most 100 characters (\"{t?.Id}\").");
            }
            if (string.IsNullOrWhiteSpace(t.Prompt) || t.Prompt.Length > MaxPrompt)
            {
                throw Fail($"Task {t.Id}: \"prompt\" is missing or too long.");
            }
            if (t.Category is { Length: > 60 })
            {
                throw Fail($"Task {t.Id}: \"category\" is longer than 60 characters.");
            }
            var s = t.Scorer ?? throw Fail($"Task {t.Id}: no scorer.");
            switch (s.Type)
            {
                case "exact" when s.Expected is { Count: > 0 } && s.Match is "equals" or "contains" or "number":
                    break;
                case "exact":
                    throw Fail($"Task {t.Id}: exact needs \"expected\" and a match of equals, contains or number.");
                case "regex" when !string.IsNullOrEmpty(s.Pattern):
                    try
                    {
                        _ = new Regex(s.Pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
                    }
                    catch (ArgumentException e)
                    {
                        throw Fail($"Task {t.Id}: the pattern is not a regular expression: {e.Message}");
                    }
                    break;
                case "regex":
                    throw Fail($"Task {t.Id}: regex needs a \"pattern\".");
                case "code" when !string.IsNullOrWhiteSpace(s.Tests):
                    break;
                case "code":
                    throw Fail($"Task {t.Id}: code needs \"tests\".");
                case "judge" when !string.IsNullOrWhiteSpace(s.Rubric) && s.Pass is >= 0 and <= 1:
                    break;
                case "judge":
                    throw Fail($"Task {t.Id}: judge needs a \"rubric\", and a \"pass\" of 0 to 1.");
                default:
                    throw Fail($"Task {t.Id}: a scorer's type is one of {string.Join(", ", Scorers)}.");
            }
        }
        return c;
    }

    /// <summary>The bundles that come with Arena.</summary>
    public static IEnumerable<BenchmarkContent> BuiltIn()
    {
        var assembly = typeof(BenchmarkBundle).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("benchmarks/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var s = assembly.GetManifestResourceStream(name)!;
            var buffer = new MemoryStream();
            s.CopyTo(buffer);
            yield return Read(buffer.ToArray());
        }
    }
}
