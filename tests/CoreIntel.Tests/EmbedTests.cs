// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json.Nodes;
using CoreIntel.Indexing;

namespace CoreIntel.Tests;

public class EmbedTests
{
    /// <summary>A llama.cpp embedding server whose model takes 100 tokens (here, characters) at most.</summary>
    sealed class SmallWindow(int window, string refusal) : HttpMessageHandler
    {
        public List<List<string>> Requests { get; } = [];

        // The embedder sends synchronously.
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken ct) => Answer(request);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(Answer(request));

        private HttpResponseMessage Answer(HttpRequestMessage request)
        {
            var inputs = JsonNode.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult())!["input"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
            Requests.Add(inputs);
            if (inputs.FirstOrDefault(i => i.Length > window) is { } tooLong)
            {
                var message = string.Format(System.Globalization.CultureInfo.InvariantCulture, refusal, tooLong.Length, window);
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(new JsonObject { ["error"] = new JsonObject { ["message"] = message } }.ToJsonString()) };
            }
            var data = new JsonArray([.. inputs.Select((t, i) => (JsonNode)new JsonObject
            {
                ["index"] = i,
                ["embedding"] = new JsonArray([.. Enumerable.Range(0, Embed.Dim).Select(d => (JsonNode)(d == t.Length % Embed.Dim ? 1.0 : 0.01))]),
            })]);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["data"] = data }.ToJsonString()) };
        }
    }

    [Theory]
    [InlineData("input ({0} tokens) is larger than the max context size ({1} tokens). skipping")]
    [InlineData("input ({0} tokens) is too large to process. increase the physical batch size (current batch size: {1})")]
    public void A_text_longer_than_the_models_window_is_cut_to_fit_and_the_others_are_kept_whole(string refusal)
    {
        var server = new SmallWindow(100, refusal);
        using var client = new HttpClient(server);
        var texts = new List<string> { "short one", new('x', 500), "another short one" };

        var vectors = Embed.EmbedBatch(texts, client, "http://embed.test");

        Assert.Equal(3, vectors.Count);
        // The batch was refused, then sent item by item, and the long one shortened until it fit.
        var sent = server.Requests.Skip(1).SelectMany(r => r).ToList();
        Assert.Contains("short one", sent);
        Assert.Contains("another short one", sent);
        var cut = sent.Single(t => t.StartsWith('x') && t.Length <= 100);
        Assert.True(cut.Length >= 50, $"cut to {cut.Length} characters");
        Assert.Equal(cut.Length % Embed.Dim, Array.IndexOf(vectors[1], vectors[1].Max()));
    }

    [Fact]
    public void Another_refusal_is_still_an_error()
    {
        using var client = new HttpClient(new SmallWindow(100, "the model is not loaded ({0}, {1})"));
        var error = Assert.Throws<EmbeddingUnavailable>(() => Embed.EmbedBatch([new string('x', 500)], client, "http://embed.test"));
        Assert.Contains("400", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Arena, taking the lines: the status it answers with, and what it was told.</summary>
    sealed class Ledger : HttpMessageHandler
    {
        public HttpStatusCode Answer { get; set; } = HttpStatusCode.NoContent;
        public List<(string? Auth, string Url, string Body)> Told { get; } = [];

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken ct)
        {
            using var reader = new StreamReader(request.Content!.ReadAsStream(ct));
            Told.Add((request.Headers.Authorization?.ToString(), request.RequestUri!.ToString(), reader.ReadToEnd()));
            return new HttpResponseMessage(Answer);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(Send(request, ct));
    }

    [Fact]
    public void Each_request_is_told_to_Arena_with_its_numbers_and_none_of_its_words_and_kept_while_Arena_is_away()
    {
        using var client = new HttpClient(new SmallWindow(100, "input ({0} tokens) is larger than the max context size ({1} tokens)"));
        var arena = new Ledger { Answer = HttpStatusCode.ServiceUnavailable };
        using var use = new EmbedUse(new Uri("http://app.test/api/authz/embeddings"), "its-credential", new HttpClient(arena), alone: true);

        Embed.EmbedBatch(["a secret design", "another"], client, "http://embed.test", use);
        Assert.Throws<EmbeddingUnavailable>(() => Embed.EmbedBatch(["x"], new HttpClient(new Away()), "http://embed.test", use));
        use.Flush();
        Assert.Single(arena.Told);
        arena.Answer = HttpStatusCode.NoContent;
        use.Flush();
        // All told: nothing goes twice.
        use.Flush();
        Assert.Equal(2, arena.Told.Count);

        var (auth, url, body) = arena.Told[1];
        Assert.Equal(("Bearer its-credential", "http://app.test/api/authz/embeddings"), (auth, url));
        Assert.DoesNotContain("secret", body, StringComparison.Ordinal);
        var told = JsonNode.Parse(body)!;
        Assert.Equal(Embed.Model, told["model"]!.GetValue<string>());
        // The server said no usage: about four characters a token. One that could not be reached says so.
        Assert.Equal([(200, 5, true), (0, 0, true)], told["lines"]!.AsArray().Select(l => (l!["http"]!.GetValue<int>(), l["tokens"]!.GetValue<int>(), l["estimated"]!.GetValue<bool>())));
    }

    sealed class Away : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken ct) => throw new HttpRequestException("refused");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new HttpRequestException("refused");
    }
}
