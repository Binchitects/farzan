// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.RegularExpressions;
using Llm.Api.Gateway;

namespace Llm.Tests;

/// <summary>
/// No model is asked without the ledger knowing what for (docs/design/model-use-history.md). The compiler holds the gateway's
/// callers to it: <see cref="GatewayCaller"/> takes a source and has no default for it. These tests hold the rest: a line of the
/// source that asks an engine's path by itself, or books a request as no kind at all, is in Resources/model-source-allow.txt
/// with a reason. Not counted: count_tokens and the engines' /tokenize, which run no model.
/// </summary>
public sealed partial class ModelSourceGuardTests
{
    /// <summary>A path engines answer on, in a text of the code: not Prometheus's or Loki's /api/v1, nor a well-known document.</summary>
    [GeneratedRegex("""
        "[^"]*((?<!/api)/v1/(?!\.well-known)|/chat/completions|/completions\b|/embeddings\b|/rerank\b)[^"]*"
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex EnginePath();

    [GeneratedRegex(@"\b(HttpClient|IHttpClientFactory|HttpRequestMessage)\b")]
    private static partial Regex AsksOverHttp();

    [GeneratedRegex(@"\bSourceKind\.(Unknown|Other)\b")]
    private static partial Regex NoKind();

    /// <summary>A path this app serves, not one it asks.</summary>
    [GeneratedRegex(@"\bMap(Get|Post|Put|Delete|Methods|Group|Fallback)?\(")]
    private static partial Regex Served();

    private sealed record Allowed(string File, string Text, string Why);

    private static IEnumerable<string> Suspects(string code)
    {
        var asks = AsksOverHttp().IsMatch(code);
        foreach (var raw in code.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("//", StringComparison.Ordinal) && (NoKind().IsMatch(line) || asks && EnginePath().IsMatch(line) && !Served().IsMatch(line)))
            {
                yield return line;
            }
        }
    }

    private static string Root()
    {
        var at = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(at, "LlmService.slnx")))
        {
            at = Path.GetDirectoryName(at) ?? throw new InvalidOperationException("The repository's root is above the tests.");
        }
        return at;
    }

    private static List<Allowed> Allow() =>
    [
        .. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Resources", "model-source-allow.txt")).Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').Select(l =>
        {
            var parts = l.Split(" | ", 3);
            Assert.True(parts.Length == 3 && parts[2].Trim().Length >= 15, $"An entry is file | text | why: {l}");
            return new Allowed(parts[0].Trim(), parts[1].Trim(), parts[2].Trim());
        }),
    ];

    [Fact]
    public void Every_line_that_asks_a_model_by_itself_or_names_no_kind_is_allowed_with_a_reason()
    {
        var root = Root();
        var allowed = Allow();
        var used = new HashSet<Allowed>();
        var found = new List<string>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var file = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (file.Contains("/obj/", StringComparison.Ordinal) || file.Contains("/bin/", StringComparison.Ordinal) || file.Contains("/Migrations/", StringComparison.Ordinal) || file.Contains("/node_modules/", StringComparison.Ordinal))
            {
                continue;
            }
            foreach (var line in Suspects(File.ReadAllText(path)))
            {
                var by = allowed.Where(a => a.File == file && line.Contains(a.Text, StringComparison.Ordinal)).ToList();
                used.UnionWith(by);
                if (by.Count == 0)
                {
                    found.Add($"{file}: {line}");
                }
            }
        }
        Assert.True(found.Count == 0, "These ask a model the ledger does not see, or say no kind. Ask through the gateway, write the line with IDirectLedger, name a kind, or add an entry " +
            $"with its reason to tests/Llm.Tests/Resources/model-source-allow.txt:\n{string.Join('\n', found)}");
        Assert.True(allowed.All(used.Contains), $"These entries match nothing any more, take them out:\n{string.Join('\n', allowed.Except(used))}");
    }

    [Theory]
    [InlineData("class A(IHttpClientFactory http) {\n  Task B() => http.CreateClient(\"x\").PostAsync(url + \"/v1/chat/completions\", body);\n}", 1)]
    [InlineData("class A(HttpClient http) {\n  Task B() => http.PostAsync($\"{url}/embeddings\", body);\n}", 1)]
    [InlineData("class A {\n  ModelSource S = new(SourceKind.Other);\n}", 1)]
    // Through the gateway: the path is the gateway's to ask.
    [InlineData("class A(ModelGateway own) {\n  Task B() => own.MediaAsync(\"/v1/audio/speech\", model);\n}", 0)]
    [InlineData("class A(HttpClient http) {\n  Task B() => http.GetAsync(prometheus + \"/api/v1/query\");\n}", 0)]
    [InlineData("class A(HttpClient http) {\n  void C() => app.MapPost(\"/v1/chat/completions\", D);\n}", 0)]
    public void The_scan_sees_a_call_past_the_gateway_and_leaves_the_rest(string code, int seen) => Assert.Equal(seen, Suspects(code).Count());

    [Fact]
    public void A_caller_cannot_leave_out_its_source()
    {
        var source = Assert.Single(typeof(GatewayCaller).GetConstructors(), c => c.GetParameters().Length > 1).GetParameters().Single(p => p.ParameterType == typeof(ModelSource));
        Assert.False(source.IsOptional);
        foreach (var method in typeof(Llm.Api.Chat.GatewayChat).GetMethods().Concat(typeof(Llm.Api.Chat.OneQuestion).GetMethods()).Concat(typeof(SpendLog).GetMethods()).SelectMany(m => m.GetParameters())
            .Where(p => p.ParameterType == typeof(ModelSource)))
        {
            Assert.False(method.IsOptional, $"{method.Member.Name} must be told its source");
        }
    }

    /// <summary>The pages say each kind in words: a new one is added to their list too.</summary>
    [Fact]
    public void Every_kind_and_status_has_its_words_on_the_pages()
    {
        var page = File.ReadAllText(Path.Combine(Root(), "src/web/src/lib/model-use.ts"));
        Assert.All(Llm.Core.Gateway.SourceKinds.All.Concat(Llm.Api.Quality.ModelUse.Statuses), word => Assert.Matches($@"[\s{{]'?{Regex.Escape(word)}'?: '[A-Z]", page));
    }
}
