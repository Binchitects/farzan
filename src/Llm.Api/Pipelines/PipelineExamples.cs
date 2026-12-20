// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Llm.Api.Pipelines;

/// <summary>
/// Log lines whose answers are known, read from a file to teach the decision model: either every line has the same
/// answers (a file of attacks, a file of routine), or each line is JSON <c>{"line":"…","answers":{…}}</c>. A line is
/// read and its secrets masked exactly as an event of the pipeline is, so what is taught is what will be asked.
/// </summary>
public static class PipelineExamples
{
    public const int Most = 50_000;

    public sealed record Example(string State, JsonObject Answers);

    /// <summary>The answers, or what is wrong with them: each to one of the pipeline's questions, of its kind.</summary>
    public static string? Check(JsonObject questions, JsonObject answers)
    {
        if (answers.Count == 0)
        {
            return "give at least one answer";
        }
        foreach (var (name, value) in answers)
        {
            if (questions[name] is not JsonObject question)
            {
                return $"the pipeline asks no question {name}";
            }
            var type = question["type"]?.ToString();
            if (type == "score")
            {
                return $"{name} is a score, which is not taught";
            }
            if (type == "noul" && value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            {
                return $"{name} is true or false";
            }
            if (type == "choice" && !(question["criteria"] switch
            {
                JsonArray list => list.Any(o => o?.ToString() == value?.ToString()),
                JsonObject map => map.ContainsKey(value?.ToString() ?? ""),
                _ => false,
            }))
            {
                return $"{name} is not one of its options";
            }
        }
        return null;
    }

    /// <summary>The file's examples, or what is wrong with it (the first line that cannot be read, by number).</summary>
    public static (List<Example> Examples, string? Problem) Read(string text, bool csv, JsonObject? forAll, JsonObject questions)
    {
        var examples = new List<Example>();
        if (forAll is not null && Check(questions, forAll) is { } refused)
        {
            return (examples, char.ToUpperInvariant(refused[0]) + refused[1..] + ".");
        }
        if (csv && forAll is null)
        {
            return (examples, "A CSV file needs one answer for all of its lines.");
        }
        List<string>? header = null;
        var number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0)
            {
                continue;
            }
            if (csv && header is null)
            {
                header = LogReader.Csv(line);
                continue;
            }
            var answers = forAll;
            if (forAll is null)
            {
                JsonObject? said;
                try
                {
                    said = JsonNode.Parse(line) as JsonObject;
                }
                catch (JsonException)
                {
                    said = null;
                }
                if (said?["line"] is not JsonValue own || !own.TryGetValue(out string? words) || said["answers"] is not JsonObject its)
                {
                    return (examples, $"Line {number} is not {{\"line\":\"…\",\"answers\":{{…}}}}; or choose one answer for all lines.");
                }
                if (Check(questions, its) is { } wrong)
                {
                    return (examples, $"Line {number}: {wrong}.");
                }
                (line, answers) = (words, its);
            }
            if (LogReader.Read(header is null ? line : PipelineIntake.AsJson(header, line)) is not { } e)
            {
                continue;
            }
            if (examples.Count == Most)
            {
                return (examples, $"At most {Most:N0} examples a file: split it.");
            }
            examples.Add(new(e.Message, answers!));
        }
        return (examples, examples.Count == 0 ? "The file holds no lines." : null);
    }
}
