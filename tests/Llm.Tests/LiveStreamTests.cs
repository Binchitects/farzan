// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Llm.Api.Gateway;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>Live sessions: fed lines, frames and sound while open; each turn a request of its own; answers read as events.</summary>
public sealed class LiveStreamTests(AppFixture app) : IClassFixture<AppFixture>
{
    private static Deployment Route(string name, string mode, bool vision = false) => new()
    {
        Name = name, Kind = mode == "chat" ? Deployment.LlamaCpp : Deployment.Audio, BaseUrl = "http://engine.test/v1", Model = name + "-there", Mode = mode,
        Price = mode == "chat" ? new TokenPrice(1m, 0.5m, 2m) : null, Info = new() { ["mode"] = mode, ["supports_vision"] = vision }, Params = new() { ["input_cost_per_token"] = 0.000001m, ["output_cost_per_token"] = 0.000002m, ["input_cost_per_second"] = 0.0001m },
        Fingerprint = "live:" + name,
    };

    private sealed class Given(params Deployment[] given) : IRoutesSource
    {
        public IEnumerable<Deployment> Routes() => given;
    }

    /// <summary>The events read until one holds the text (or the stream ends).</summary>
    private static async Task<string> ReadUntilAsync(StreamReader reader, string text)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var all = new StringBuilder();
        while (await reader.ReadLineAsync(limit.Token) is { } line)
        {
            all.AppendLine(line);
            if (line.StartsWith("data:", StringComparison.Ordinal) && line.Contains(text, StringComparison.Ordinal))
            {
                break;
            }
        }
        return all.ToString();
    }

    [Fact]
    public async Task A_session_answers_about_what_comes_in_each_turn_booked_and_logged_and_is_its_persons_alone()
    {
        await using var f = app.Create(app.ConnectionStringFor("live_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Gateway:KeyCacheSeconds"] = "0" },
            s => s.AddSingleton<IRoutesSource>(new Given(Route("test-watcher", "chat"), Route("test-ears", "audio_transcription"))));
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        async Task<(string Key, Guid Id, TestBrowser Browser)> Someone()
        {
            var name = "lv" + Guid.NewGuid().ToString("N")[..8];
            var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
            return (made.GetProperty("apiKey").GetString()!, made.GetProperty("id").GetGuid(),
                await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!));
        }
        var (key, id, browser) = await Someone();
        var (other, _, otherBrowser) = await Someone();
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
        async Task<HttpResponseMessage> Send(HttpMethod method, string path, HttpContent? content = null, string? with = null)
        {
            using var req = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = content };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", with ?? key);
            return await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        }
        static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");
        static async Task<JsonElement> Read(HttpResponseMessage res)
        {
            var text = await res.Content.ReadAsStringAsync();
            Assert.True(res.IsSuccessStatusCode, text);
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        var opened = await Read(await Send(HttpMethod.Post, "/v1/streams", Body("""{"model":"test-watcher","watch":"errors in the log"}""")));
        var session = opened.GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.NotFound, await Send(HttpMethod.Get, $"/v1/streams/{session}/events", with: other));
        await StatusAssert.Is(HttpStatusCode.NotFound, await Send(HttpMethod.Post, $"/v1/streams/{session}/input", Body("""{"text":"x"}"""), other));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await Send(HttpMethod.Post, $"/v1/streams/{session}/input", Body("""{"image":"data:image/png;base64,AAAA"}""")));

        using var events = await Send(HttpMethod.Get, $"/v1/streams/{session}/events");
        Assert.Equal("text/event-stream", events.Content.Headers.ContentType!.MediaType);
        using var reader = new StreamReader(await events.Content.ReadAsStreamAsync());
        await Read(await Send(HttpMethod.Post, $"/v1/streams/{session}/input", Body("""{"text":"10:00 ERROR disk full"}""")));
        Assert.Contains("event: stream.answer", await ReadUntilAsync(reader, "Seen: 10:00 ERROR disk full"), StringComparison.Ordinal);

        // Sound is written down as it comes, and a turn follows.
        var sound = new ByteArrayContent(new byte[3200]) { Headers = { ContentType = MediaTypeHeaderValue.Parse("audio/pcm;rate=16000") } };
        Assert.Equal("What is the capital of France?", (await Read(await Send(HttpMethod.Post, $"/v1/streams/{session}/input", sound))).GetProperty("heard").GetString());
        var heard = await ReadUntilAsync(reader, "Seen: [heard]");
        Assert.Contains("event: stream.heard", heard, StringComparison.Ordinal);

        // Closing ends the readers, and no more goes in.
        await Read(await Send(HttpMethod.Delete, $"/v1/streams/{session}"));
        Assert.Contains("stream.closed", await ReadUntilAsync(reader, "stream.closed"), StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.Conflict, await Send(HttpMethod.Post, $"/v1/streams/{session}/input", Body("""{"text":"late"}""")));

        // Each turn and each piece of sound is a request: booked to the key, its log line the ledger's by id.
        await f.Services.GetRequiredService<ModelGateway>().FlushAsync(default);
        await f.Services.GetRequiredService<RequestLogWriter>().FlushAsync();
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = (await db.GatewayRequests.AsNoTracking().Where(r => r.UserId == id).ToListAsync()).Where(r => r.Status == "done").ToList();
        Assert.Equal(["chat", "chat", "transcription"], rows.Select(r => r.Call).Order());
        Assert.All(rows, r => Assert.True(r.KeyHash != null && r.Surface == "api" && r.Cost > 0, $"{r.Call} {r.Surface} {r.Cost}"));
        var lines = await db.RequestLog.AsNoTracking().Where(l => l.UserId == id).Select(l => l.Id).ToListAsync();
        Assert.Equal(rows.Select(r => r.Id).Order(), lines.Order());
        Assert.Equal(0, await db.LiveItems.CountAsync(i => i.SessionId == session && i.Type != LiveItem.Answer));

        // The person's own page opens one without a key.
        var mine = await browser.JsonAsync(await browser.PostAsync("/api/streams", new { model = "test-watcher", watch = "errors" }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await otherBrowser.PostAsync($"/api/streams/{mine.GetProperty("id").GetGuid()}/input", new { text = "x" }));
        await StatusAssert.Is(HttpStatusCode.OK, await browser.PostAsync($"/api/streams/{mine.GetProperty("id").GetGuid()}/input", new { text = "ERROR here" }));

        // Three open at most.
        await StatusAssert.Is(HttpStatusCode.OK, await browser.PostAsync("/api/streams", new { model = "test-watcher", watch = "a" }));
        await StatusAssert.Is(HttpStatusCode.OK, await browser.PostAsync("/api/streams", new { model = "test-watcher", watch = "b" }));
        await StatusAssert.Is(HttpStatusCode.TooManyRequests, await browser.PostAsync("/api/streams", new { model = "test-watcher", watch = "c" }));
    }
}
