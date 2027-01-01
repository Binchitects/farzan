// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Llm.Api.Gateway;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// The ledger says what happened: an answer stopped or broken off, its tokens (the engine's own, else counted by its
/// tokenizer), the model that was asked, media as it was delivered, and no line lost to one bad one.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class LogAccuracyTests(AppFixture app)
{
    private static Deployment Route(string name, string kind, string host, string mode = "chat") => new()
    {
        Name = name, Kind = kind, BaseUrl = $"http://{host}/v1", Model = name + "-upstream", Mode = mode, Info = [], Fingerprint = name + host,
        Params = mode switch
        {
            "image_generation" => new JsonObject { ["input_cost_per_image"] = 0.5m },
            "audio_speech" => new JsonObject { ["input_cost_per_character"] = 0.01m },
            _ => [],
        },
        Price = new TokenPrice(1, 0.5m, 2),
    };

    private sealed class Given(params Deployment[] given) : IRoutesSource
    {
        public IEnumerable<Deployment> Routes() => given;
    }

    /// <summary>A model server whose answers go wrong in the ways real ones do, by the host asked; its tokenizer counts words.</summary>
    private sealed class Servers : HttpMessageHandler
    {
        public List<JsonObject> Asked { get; } = [];
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var (host, path) = (request.RequestUri!.Host, request.RequestUri.AbsolutePath);
            var body = request.Content is null ? [] : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct)) as JsonObject ?? [];
            static int Words(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            if (path == "/apply-template")
            {
                return Json(new JsonObject { ["prompt"] = string.Join(' ', body["messages"]!.AsArray().Select(m => m!["content"]!.ToString())) });
            }
            if (path == "/tokenize")
            {
                var text = (body["content"] ?? body["prompt"])?.ToString() ?? string.Join(' ', body["messages"]!.AsArray().Select(m => m!["content"]!.ToString()));
                return Json(new JsonObject { ["count"] = Words(text), ["tokens"] = new JsonArray([.. Enumerable.Range(0, Words(text)).Select(i => (JsonNode)i)]) });
            }
            lock (Asked)
            {
                Asked.Add(body);
            }
            if (path.EndsWith("/images/generations", StringComparison.Ordinal))
            {
                // Asked for three, one came.
                return Json(new JsonObject { ["data"] = new JsonArray(new JsonObject { ["b64_json"] = "AAAA" }) });
            }
            if (path.EndsWith("/audio/speech", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new Pieces([new string('a', 100), new string('b', 100)], host == "breaks.test" ? Then.Breaks : Then.Ends, Reading)),
                };
            }
            const string First = "data: {\"choices\":[{\"delta\":{\"content\":\"one two three\"}}]}\n\n";
            const string Timed = "data: {\"choices\":[{\"delta\":{\"content\":\"one two three\"}}],\"timings\":{\"cache_n\":40,\"prompt_n\":10,\"predicted_n\":7}}\n\n";
            var stream = host switch
            {
                "hangs.test" => new Pieces([First], Then.Waits, Reading),
                "timed.test" => new Pieces([Timed], Then.Waits, Reading),
                "breaks.test" => new Pieces([First], Then.Breaks, Reading),
                "closes.test" => new Pieces([First], Then.Ends, Reading),
                "thinks.test" => new Pieces([
                    "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"let me think now\"}}]}\n\n",
                    "data: {\"choices\":[{\"delta\":{\"content\":\"yes\"},\"finish_reason\":\"stop\"}]}\n\n",
                    "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":5,\"completion_tokens\":9}}\n\ndata: [DONE]\n\n"], Then.Ends, Reading),
                _ => null,
            };
            if (host == "deaf.test")
            {
                Reading.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            if (host == "refuses.test")
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":{\"message\":\"too long\"}}") };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream!) { Headers = { ContentType = new("text/event-stream") } } };
        }

        private static HttpResponseMessage Json(JsonNode body) => new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    private enum Then { Ends, Waits, Breaks }

    /// <summary>Its pieces, one a read; then it ends, waits to be given up on, or breaks.</summary>
    private sealed class Pieces(string[] pieces, Then then, TaskCompletionSource waiting) : Stream
    {
        private int _next;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_next < pieces.Length)
            {
                var bytes = Encoding.UTF8.GetBytes(pieces[_next++]);
                bytes.CopyTo(buffer);
                return bytes.Length;
            }
            if (then == Then.Breaks)
            {
                throw new IOException("the connection was reset");
            }
            if (then == Then.Waits)
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            return 0;
        }
    }

    private async Task<(WebApplicationFactory<Program> App, Servers Servers)> StartAsync()
    {
        var servers = new Servers();
        var f = app.Create(app.ConnectionStringFor("logacc_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), null, s =>
        {
            s.AddSingleton<IRoutesSource>(new Given(
                Route("hangs", "vllm", "hangs.test"), Route("timed", Deployment.LlamaCpp, "timed.test"), Route("breaks", "vllm", "breaks.test"),
                Route("closes", "vllm", "closes.test"), Route("thinks", Deployment.LlamaCpp, "thinks.test"), Route("deaf", "vllm", "deaf.test"),
                Route("refuses", "vllm", "refuses.test"), Route("draws", Deployment.Image, "draws.test", "image_generation"),
                Route("says", Deployment.Audio, "says.test", "audio_speech"), Route("chokes", Deployment.Audio, "breaks.test", "audio_speech")));
            s.AddHttpClient(ModelGateway.Upstream).ConfigurePrimaryHttpMessageHandler(() => servers);
        });
        await Task.CompletedTask;
        return (f, servers);
    }

    private static JsonObject Ask(string model) => new()
    {
        ["model"] = model, ["stream"] = true, ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "count to ten please now" }),
    };

    private static async Task<GatewayRequest> RowAsync(WebApplicationFactory<Program> f, string tag)
    {
        var gateway = f.Services.GetRequiredService<ModelGateway>();
        await gateway.FlushAsync(default);
        await using var scope = f.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().GatewayRequests.AsNoTracking().SingleAsync(r => r.Tag == tag);
    }

    private static GatewayCaller Caller(string tag) => new("acc@example.test", new ModelSource(SourceKind.ApiKey), "api", tag);

    /// <summary>The first piece read, then the caller gone.</summary>
    private static async Task ReadOnceAndLeaveAsync(HttpResponseMessage res)
    {
        await using (var stream = await res.Content.ReadAsStreamAsync())
        {
            Assert.True(await stream.ReadAsync(new byte[4096]) > 0);
        }
        res.Dispose();
    }

    [Fact]
    public async Task A_stopped_answer_is_charged_its_prompt_counted_by_the_tokenizer_and_marked_estimated()
    {
        var (f, _) = await StartAsync();
        await using var app_ = f;
        var gateway = f.Services.GetRequiredService<ModelGateway>();
        await ReadOnceAndLeaveAsync(await gateway.ChatAsync(Ask("hangs"), Caller("stopped"), [], default));
        var row = await RowAsync(f, "stopped");
        Assert.Equal((GatewayRequest.Stopped, 5, 3, true), (row.Status, row.PromptTokens, row.CompletionTokens, row.UsageEstimated));
        Assert.Equal((5 * 1m + 3 * 2m) / 1_000_000m, row.Cost);
    }

    [Fact]
    public async Task A_llama_cpp_answer_stopped_early_is_booked_with_the_engines_own_counts()
    {
        var (f, servers) = await StartAsync();
        await using var app_ = f;
        var gateway = f.Services.GetRequiredService<ModelGateway>();
        await ReadOnceAndLeaveAsync(await gateway.ChatAsync(Ask("timed"), Caller("timed"), [], default));
        var row = await RowAsync(f, "timed");
        Assert.Equal((GatewayRequest.Stopped, 50, 40, 7, false), (row.Status, row.PromptTokens, row.CachedTokens, row.CompletionTokens, row.UsageEstimated));
        Assert.True(servers.Asked.Single()["timings_per_token"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("breaks", "the connection was reset")]
    [InlineData("closes", "closed it before its end")]
    public async Task An_answer_the_server_breaks_off_is_a_failure_not_the_callers_stop(string model, string why)
    {
        var (f, _) = await StartAsync();
        await using var app_ = f;
        using (var res = await f.Services.GetRequiredService<ModelGateway>().ChatAsync(Ask(model), Caller(model), [], default))
        {
            try
            {
                await res.Content.ReadAsStringAsync();
            }
            catch (Exception e) when (e is IOException or HttpRequestException)
            {
                // The break reaches the caller too.
            }
        }
        var row = await RowAsync(f, model);
        Assert.Equal((GatewayRequest.Failed, (short)502), (row.Status, row.HttpStatus));
        Assert.Contains(why, row.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_caller_gone_before_the_answer_starts_is_in_the_ledger_as_stopped()
    {
        var (f, servers) = await StartAsync();
        await using var app_ = f;
        using var gone = new CancellationTokenSource();
        var asked = f.Services.GetRequiredService<ModelGateway>().ChatAsync(Ask("deaf"), Caller("deaf"), [], gone.Token);
        await servers.Reading.Task;
        await gone.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        var row = await RowAsync(f, "deaf");
        Assert.Equal((GatewayRequest.Stopped, 5, 0, "deaf.test"), (row.Status, row.PromptTokens, row.CompletionTokens, row.Deployment));
    }

    [Fact]
    public async Task Thinking_is_counted_and_a_refusing_server_is_named_in_its_line()
    {
        var (f, _) = await StartAsync();
        await using var app_ = f;
        var gateway = f.Services.GetRequiredService<ModelGateway>();
        using (var res = await gateway.ChatAsync(Ask("thinks"), Caller("thinks"), [], default))
        {
            await res.Content.ReadAsStringAsync();
        }
        var thought = await RowAsync(f, "thinks");
        Assert.Equal((GatewayRequest.Done, 4, 9, false), (thought.Status, thought.ReasoningTokens, thought.CompletionTokens, thought.UsageEstimated));
        await Assert.ThrowsAnyAsync<Exception>(() => gateway.ChatAsync(Ask("refuses"), Caller("refuses"), [], default));
        var refused = await RowAsync(f, "refuses");
        Assert.Equal((GatewayRequest.Failed, (short)400, "refuses.test", "too long"), (refused.Status, refused.HttpStatus, refused.Deployment, refused.Error));
    }

    [Fact]
    public async Task Pictures_are_counted_as_they_came_and_speech_is_booked_when_it_ends()
    {
        var (f, _) = await StartAsync();
        await using var app_ = f;
        var gateway = f.Services.GetRequiredService<ModelGateway>();
        Task<HttpResponseMessage> MediaAsync(string path, string model, string tag) => gateway.MediaAsync(path, model,
            () => new StringContent(new JsonObject { ["model"] = model }.ToJsonString(), Encoding.UTF8, "application/json"), "*/*", Caller(tag), default, pictures: 3, characters: 10);

        using (await MediaAsync("/v1/images/generations", "draws", "drawn"))
        {
        }
        var drawn = await RowAsync(f, "drawn");
        Assert.Equal((GatewayRequest.Done, 1, 0.5m), (drawn.Status, drawn.Pictures, drawn.Cost));

        using (var res = await MediaAsync("/v1/audio/speech", "says", "heard"))
        {
            Assert.Equal(200, (await res.Content.ReadAsByteArrayAsync()).Length);
        }
        Assert.Equal((GatewayRequest.Done, 0.1m), await RowAsync(f, "heard") is var heard ? (heard.Status, heard.Cost) : default);

        await ReadOnceAndLeaveAsync(await MediaAsync("/v1/audio/speech", "says", "left"));
        var left = await RowAsync(f, "left");
        Assert.Equal((GatewayRequest.Stopped, (short)499, 0.1m), (left.Status, left.HttpStatus, left.Cost));

        using (var res = await MediaAsync("/v1/audio/speech", "chokes", "choked"))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => res.Content.ReadAsByteArrayAsync());
        }
        var choked = await RowAsync(f, "choked");
        Assert.Equal((GatewayRequest.Failed, 0m), (choked.Status, choked.Cost));
    }

    [Fact]
    public async Task A_line_the_database_will_not_take_does_not_take_the_others_with_it()
    {
        var (f, _) = await StartAsync();
        await using var app_ = f;
        var gateway = f.Services.GetRequiredService<ModelGateway>();
        gateway.Refused(Caller("good-1"), "m", 403, "model_not_allowed", "No.");
        // A null character: PostgreSQL takes no text with one.
        gateway.Refused(Caller("bad"), "m\0", 403, "model", "No.");
        gateway.Refused(Caller("good-2"), "m", 403, "model", "No.");
        await gateway.FlushAsync(default);
        await using var scope = f.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<AppDbContext>().GatewayRequests.AsNoTracking().OrderBy(r => r.Tag).ToListAsync();
        Assert.Equal([("good-1", "model_not_allowed"), ("good-2", "model")], rows.Select(r => (r.Tag!, r.Refusal!)));
    }

    [Fact]
    public async Task A_request_log_line_no_app_is_answering_is_ended_and_one_being_answered_is_left()
    {
        var (f, _) = await StartAsync();
        await using var app_ = f;
        var log = f.Services.GetRequiredService<RequestLogWriter>();
        var sweep = f.Services.GetRequiredService<RequestLogSweep>();
        var person = Guid.NewGuid();
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Users.Add(new Llm.Core.Identity.AppUser { Id = person, UserName = "sweep", Email = "sweep@example.test" });
            await db.SaveChangesAsync();
            db.RequestLog.Add(new RequestLogEntry
            {
                UserId = person, Model = "m", Prompt = "left over", Status = 0, State = RequestLogEntry.Running, At = DateTimeOffset.UtcNow.AddHours(-1),
            });
            await db.SaveChangesAsync();
        }
        var mine = log.Begin(person, null, Ask("hangs"))!;
        await mine.Written;
        Assert.Equal(1, await sweep.RunAsync(default));
        await using var read = f.Services.CreateAsyncScope();
        var lines = await read.ServiceProvider.GetRequiredService<AppDbContext>().RequestLog.AsNoTracking().OrderBy(p => p.At).ToListAsync();
        Assert.Equal((RequestLogEntry.Failed, "The app stopped before this request ended."), (lines[0].State, lines[0].Error));
        Assert.Equal((RequestLogEntry.Waiting, true), (lines[1].State, lines[1].SeenAt is not null));
    }
}
