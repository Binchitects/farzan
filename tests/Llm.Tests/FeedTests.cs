// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text;
using System.Text.Json;
using Llm.Api.Chat.Tools;
using Llm.Api.Pipelines;
using Llm.Api.Studio;
using Llm.Core.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Llm.Tests;

/// <summary>Data feeds: what a source brings is read, only the new is handed on, and each pipeline a feed feeds runs on it.</summary>
[Collection(nameof(AppCollection))]
public sealed class FeedTests(AppFixture app, ITestOutputHelper output) : IDisposable
{
    private readonly FakeLaya _laya = new();

    public void Dispose() => _laya.Dispose();

    private WebApplicationFactory<Program> NewApp(string? hosts = null, int syslog = 0) =>
        app.Create(app.ConnectionStringFor("feeds_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Auth:DataKey"] = "a-data-key-for-feed-tests", ["Modules:laya"] = "true", ["Feeds:Hosts"] = hosts, ["Feeds:SyslogPort"] = syslog.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            s => s.AddHttpClient(LayaClient.Client).ConfigurePrimaryHttpMessageHandler(() => _laya));

    private static object Rules() => new
    {
        rules = new object[] { new { name = "shadow file", action = "flag", pattern = "/etc/shadow" }, new { name = "health checks", action = "drop", contains = "healthz" } },
        sample = 0,
    };

    [Fact]
    public void A_feeds_lines_after_the_last_one_read_are_the_new_ones_and_json_follows_its_field()
    {
        var spec = new FeedSpec();
        var first = FeedReader.Parse("a\nb\n\nc\n", spec, null);
        Assert.Equal(["a", "b", "c"], first.Lines);
        Assert.Empty(FeedReader.Parse("a\nb\nc\n", spec, first.Cursor).Lines);
        Assert.Equal(["d"], FeedReader.Parse("b\nc\nd\n", spec, first.Cursor).Lines);
        // The last line has gone from the source: everything is new rather than lost.
        Assert.Equal(["x", "y"], FeedReader.Parse("x\ny\n", spec, first.Cursor).Lines);

        var json = new FeedSpec { Format = "json", Path = "data.events", CursorField = "id" };
        var body = """{"data":{"events":[{"id":9,"m":"a"},{"id":10,"m":"b"},{"id":100,"m":"c"}]}}""";
        var batch = FeedReader.Parse(body, json, null);
        Assert.Equal(3, batch.Lines.Count);
        Assert.Equal("100", batch.Cursor);
        Assert.Empty(FeedReader.Parse(body, json, batch.Cursor).Lines);
        Assert.Single(FeedReader.Parse("""{"data":{"events":[{"id":100},{"id":101,"m":"z"}]}}""", json, batch.Cursor).Lines);

        var csv = new FeedSpec { Format = "csv", CursorField = "at" };
        var rows = FeedReader.Parse("at,user,message\n2026-03-01T10:00:00Z,ann,ls\n2026-03-01T10:00:05Z,root,su\n", csv, "2026-03-01T10:00:00Z");
        Assert.Equal("2026-03-01T10:00:05Z", rows.Cursor);
        Assert.Equal("""{"at":"2026-03-01T10:00:05Z","user":"root","message":"su"}""", Assert.Single(rows.Lines));

        Assert.Equal(["one", "{\"a\":1}"], FeedReader.Lines("[\"one\", {\"a\":1}]"));
        Assert.Equal(["x", "y"], FeedReader.Lines("x\r\n\r\ny\n"));
    }

    [Fact]
    public void A_feed_is_checked_for_what_it_reads_from_and_a_cursor_is_never_put_in_a_query_unsafely()
    {
        Assert.Null(new FeedSpec { Url = "https://siem.example.com/api/events?after={cursor}" }.Problem("http"));
        Assert.NotNull(new FeedSpec { Url = "https://user:pw@siem.example.com/" }.Problem("http"));
        Assert.NotNull(new FeedSpec { Url = "ftp://siem.example.com/" }.Problem("http"));
        Assert.NotNull(new FeedSpec { Url = "https://siem.example.com/", EverySeconds = 1 }.Problem("http"));
        Assert.NotNull(new FeedSpec { SourceId = Guid.NewGuid(), Query = "SELECT * FROM t" }.Problem("db"));
        Assert.Null(new FeedSpec { SourceId = Guid.NewGuid(), Query = "SELECT * FROM t WHERE id > {cursor} ORDER BY id", CursorField = "id" }.Problem("db"));
        Assert.NotNull(new FeedSpec().Problem("syslog"));
        Assert.Null(new FeedSpec { From = ["10.0.0.0/8", "fd00::/8"] }.Problem("syslog"));
        Assert.NotNull(new FeedSpec { From = ["10.0.0.0/40"] }.Problem("syslog"));
        Assert.True(FeedSpec.Within(IPAddress.Parse("10.4.5.6"), ["10.0.0.0/8"]));
        Assert.False(FeedSpec.Within(IPAddress.Parse("11.4.5.6"), ["10.0.0.0/8"]));
        Assert.True(FeedSpec.Within(IPAddress.Parse("::ffff:192.168.1.9"), ["192.168.1.9"]));

        Assert.Equal("42", FeedPuller.Literal("42"));
        Assert.Equal("'2026-03-01T10:00:00Z'", FeedPuller.Literal("2026-03-01T10:00:00Z"));
        Assert.Throws<FeedException>(() => FeedPuller.Literal("1'; DROP TABLE t; --"));
        Assert.Throws<FeedException>(() => FeedPuller.Literal("a\\b"));
    }

    [Fact]
    public async Task Events_pushed_to_a_feed_run_through_each_pipeline_it_feeds_and_only_with_its_token()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var a = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new { name = "A", spec = Rules() }))).GetProperty("id").GetGuid();
        var b = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new { name = "B", spec = Rules() }))).GetProperty("id").GetGuid();
        var made = await admin.PostAsync("/api/admin/feeds", new { name = "Firewall", kind = "push", spec = new { format = "lines" }, targets = new[] { a, b } });
        await StatusAssert.Is(HttpStatusCode.OK, made);
        var id = (await admin.JsonAsync(made)).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.Conflict, await admin.PostAsync("/api/admin/feeds", new { name = "Firewall", kind = "push", spec = new { }, targets = Array.Empty<Guid>() }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/feeds", new { name = "Gone", kind = "push", spec = new { }, targets = new[] { Guid.NewGuid() } }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/feeds", new { name = "Odd", kind = "carrier-pigeon", spec = new { }, targets = Array.Empty<Guid>() }));
        var token = (await admin.JsonAsync(await admin.PostAsync($"/api/admin/feeds/{id}/token"))).GetProperty("token").GetString()!;

        async Task<HttpResponseMessage> Send(string t, string text)
        {
            var http = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{AppFixture.Domain}"), HandleCookies = false });
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/feeds/{id}/events") { Content = new StringContent(text, Encoding.UTF8, "text/plain") };
            request.Headers.Add("X-Feed-Token", t);
            _ = request.Content.Headers.ContentLength;
            return await http.SendAsync(request);
        }

        await StatusAssert.Is(HttpStatusCode.Unauthorized, await Send("fdt-wrong", "x"));
        var sent = await Send(token, "cat /etc/shadow\nGET /healthz 200\nsession opened\n");
        await StatusAssert.Is(HttpStatusCode.Accepted, sent);
        Assert.Equal(3, (await admin.JsonAsync(sent)).GetProperty("queued").GetInt64());
        foreach (var p in new[] { a, b })
        {
            for (var i = 0; ; i++)
            {
                var view = await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{p}"));
                if (view.GetProperty("queued").GetInt64() == 0)
                {
                    break;
                }
                Assert.True(i < 300, "The queue did not empty: " + view);
                await Task.Delay(100);
            }
            var kept = (await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{p}/events"))).EnumerateArray().ToList();
            Assert.Equal("cat /etc/shadow", Assert.Single(kept).GetProperty("text").GetString());
        }
        var feed = await admin.JsonAsync(await admin.GetAsync($"/api/admin/feeds/{id}"));
        Assert.Equal((3, 3), (feed.GetProperty("lastLines").GetInt64(), feed.GetProperty("totalLines").GetInt64()));

        // Off, it takes nothing.
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PutAsync($"/api/admin/feeds/{id}", new { enabled = false }));
        await StatusAssert.Is(HttpStatusCode.Conflict, await Send(token, "more"));
        output.WriteLine("push feed ok");
    }

    [Fact]
    public async Task A_feed_reads_only_hosts_an_admin_listed_and_never_this_machine()
    {
        using var none = NewApp();
        var puller = none.Services.CreateScope().ServiceProvider.GetRequiredService<FeedPuller>();
        Assert.Contains("No host is allowed", await puller.RefusalAsync(new Uri("https://siem.example.com/x"), CancellationToken.None), StringComparison.Ordinal);
        using var listed = NewApp("localhost, *.corp.example.com");
        puller = listed.Services.CreateScope().ServiceProvider.GetRequiredService<FeedPuller>();
        Assert.Contains("not a host an admin allowed", await puller.RefusalAsync(new Uri("https://other.example.com/x"), CancellationToken.None), StringComparison.Ordinal);
        Assert.Contains("this machine's own address", await puller.RefusalAsync(new Uri("http://localhost:9/x"), CancellationToken.None), StringComparison.Ordinal);
        var admin = await new TestBrowser(listed).SignedInAsync("admin", AppFixture.AdminPassword);
        var id = (await admin.JsonAsync(await admin.PostAsync("/api/admin/feeds", new { name = "Local", kind = "http", spec = new { url = "http://localhost:9/x" }, targets = Array.Empty<Guid>() }))).GetProperty("id").GetGuid();
        var tested = await admin.JsonAsync(await admin.PostAsync($"/api/admin/feeds/{id}/test"));
        Assert.Contains("this machine's own address", tested.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_automation_step_runs_events_through_a_pipeline_and_gives_back_the_flagged_ones()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var pipeline = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new { name = "Steps", spec = Rules() }))).GetProperty("id").GetGuid();
        var flow = new
        {
            trigger = new { kind = "manual" },
            steps = new object[]
            {
                new { id = "check", kind = "pipeline", pipelineId = pipeline, text = "{{input.text}}" },
                new { id = "say", kind = "text", text = "flagged: {{check.json.flagged.0.text}} of {{check.json.events}}" },
            },
        };
        var made = await admin.PostAsync("/api/studio", new { name = "Check lines", flow });
        await StatusAssert.Is(HttpStatusCode.Created, made);
        var workflow = (await admin.JsonAsync(made)).GetProperty("workflow").GetProperty("id").GetGuid();
        var started = await admin.JsonAsync(await admin.PostAsync($"/api/studio/{workflow}/run", new { text = "cat /etc/shadow\nGET /healthz 200\nhello" }));
        var run = started.GetProperty("id").GetGuid();
        await f.Services.GetRequiredService<StudioRuns>().Finished(run).WaitAsync(TimeSpan.FromSeconds(60));
        var ended = await admin.JsonAsync(await admin.GetAsync($"/api/studio/runs/{run}"));
        Assert.Equal("done", ended.GetProperty("status").GetString());
        var steps = ended.GetProperty("steps").EnumerateArray().ToDictionary(s => s.GetProperty("path").GetString()!, s => s.GetProperty("output").GetString() ?? "");
        Assert.Contains("3 events through Steps: 1 flagged", steps["check"], StringComparison.Ordinal);
        Assert.Equal("flagged: cat /etc/shadow of 3", steps["say"]);
        // The events of the step are not left in the pipeline's table except the flagged one.
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.PipelineEvents.CountAsync(e => e.PipelineId == pipeline && e.Batch != null));

        // A step that names no pipeline is refused when saved.
        var bad = new { trigger = new { kind = "manual" }, steps = new object[] { new { id = "check", kind = "pipeline", text = "x" } } };
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/studio", new { name = "Bad", flow = bad }));
    }

    /// <summary>A port free for UDP and TCP, as the listener needs both; below those the system gives to outgoing connections, so no other test's takes it meanwhile.</summary>
    private static int FreePort()
    {
        while (true)
        {
            var port = Random.Shared.Next(20_000, 32_000);
            try
            {
                using var udp = new System.Net.Sockets.UdpClient(port);
                using var tcp = new System.Net.Sockets.TcpListener(IPAddress.Any, port);
                tcp.Start();
                return port;
            }
            catch (System.Net.Sockets.SocketException)
            {
                // Taken: another one.
            }
        }
    }

    [Fact]
    public async Task Syslog_from_a_listed_sender_reaches_the_pipelines_and_from_others_is_dropped()
    {
        var port = FreePort();
        using var f = NewApp(syslog: port);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var pipeline = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new { name = "Syslog", spec = Rules() }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync("/api/admin/feeds", new { name = "Switches", kind = "syslog", spec = new { from = new[] { "127.0.0.0/8", "::1" } }, targets = new[] { pipeline } }));
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync("/api/admin/feeds", new { name = "Elsewhere", kind = "syslog", spec = new { from = new[] { "203.0.113.0/24" } }, targets = new[] { pipeline } }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/feeds", new { name = "Nobody", kind = "syslog", spec = new { }, targets = new[] { pipeline } }));

        using var udp = new System.Net.Sockets.UdpClient();
        var message = Encoding.UTF8.GetBytes("<34>Mar  1 10:00:00 sw1 sudo: cat /etc/shadow\n");
        for (var i = 0; ; i++)
        {
            await udp.SendAsync(message, new IPEndPoint(IPAddress.Loopback, port));
            await Task.Delay(300);
            var kept = (await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{pipeline}/events"))).EnumerateArray().ToList();
            if (kept.Count > 0)
            {
                Assert.Contains("/etc/shadow", kept[0].GetProperty("text").GetString(), StringComparison.Ordinal);
                break;
            }
            Assert.True(i < 40, "Nothing was heard on the syslog port.");
        }
        var feeds = (await admin.JsonAsync(await admin.GetAsync("/api/admin/feeds"))).EnumerateArray().ToDictionary(x => x.GetProperty("name").GetString()!);
        Assert.True(feeds["Switches"].GetProperty("totalLines").GetInt64() > 0);
        Assert.Equal(0, feeds["Elsewhere"].GetProperty("totalLines").GetInt64());
    }

    [Fact]
    public void Elasticsearch_hits_follow_a_nested_field_and_a_prometheus_answer_is_new_every_read()
    {
        var elastic = new FeedSpec { Url = "https://es.example.com/logs/_search", Format = "json", Path = "hits.hits", CursorField = "_source.@timestamp", Method = "POST", Body = """{"query":{"range":{"@timestamp":{"gt":"{cursor}"}}}}""" };
        Assert.Null(elastic.Problem("http"));
        var body = """{"hits":{"hits":[{"_id":"1","_source":{"@timestamp":"2026-03-01T10:00:00Z","message":"a"}},{"_id":"2","_source":{"@timestamp":"2026-03-01T10:00:09Z","message":"b"}}]}}""";
        var first = FeedReader.Parse(body, elastic, null);
        Assert.Equal((2, "2026-03-01T10:00:09Z"), (first.Lines.Count, first.Cursor));
        Assert.Empty(FeedReader.Parse(body, elastic, first.Cursor).Lines);
        Assert.Throws<FeedException>(() => FeedPuller.BodyValue("a\"b"));
        Assert.Equal("2026-03-01T10:00:09Z", FeedPuller.BodyValue("2026-03-01T10:00:09Z"));

        var prom = new FeedSpec { Format = "json", Path = "data.result", Fresh = true };
        var answer = """{"status":"success","data":{"resultType":"vector","result":[{"metric":{"job":"api"},"value":[1767261600,"1"]},{"metric":{"job":"db"},"value":[1767261600,"0"]}]}}""";
        Assert.Equal(2, FeedReader.Parse(answer, prom, null).Lines.Count);
        Assert.Equal(2, FeedReader.Parse(answer, prom, "anything").Lines.Count);
        Assert.NotNull(new FeedSpec { Url = "https://p.example.com/", Fresh = true, CursorField = "x" }.Problem("http"));
        Assert.NotNull(new FeedSpec { Url = "https://p.example.com/", Body = "{}" }.Problem("http"));
    }

    [Fact]
    public async Task A_workflow_whose_trigger_is_a_feed_runs_on_every_batch_it_brings_and_only_as_often_as_it_may()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var feed = (await admin.JsonAsync(await admin.PostAsync("/api/admin/feeds", new { name = "Metrics", kind = "push", spec = new { }, targets = Array.Empty<Guid>() }))).GetProperty("id").GetGuid();
        var token = (await admin.JsonAsync(await admin.PostAsync($"/api/admin/feeds/{feed}/token"))).GetProperty("token").GetString()!;
        var flow = new
        {
            trigger = new { kind = "feed", feedId = feed, perRun = 2, mostRunsPerHour = 2 },
            steps = new object[] { new { id = "say", kind = "text", text = "{{input.count}} from {{input.feed}}: {{input.text}}" } },
        };
        var made = await admin.PostAsync("/api/studio", new { name = "Always on", flow });
        await StatusAssert.Is(HttpStatusCode.Created, made);
        var workflow = (await admin.JsonAsync(made)).GetProperty("workflow").GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/studio", new { name = "No feed", flow = new { trigger = new { kind = "feed" }, steps = new object[] { new { id = "say", kind = "text", text = "x" } } } }));

        var http = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{AppFixture.Domain}"), HandleCookies = false });
        async Task<HttpResponseMessage> Send(string text)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/feeds/{feed}/events") { Content = new StringContent(text, Encoding.UTF8, "text/plain") };
            request.Headers.Add("X-Feed-Token", token);
            _ = request.Content.Headers.ContentLength;
            return await http.SendAsync(request);
        }
        // Five events, two to a run, two runs an hour: two runs, and the rest is said not to be run.
        var sent = await Send("a\nb\nc\nd\ne\n");
        await StatusAssert.Is(HttpStatusCode.Accepted, sent);
        Assert.Contains("ran as often as it may", (await admin.JsonAsync(sent)).GetProperty("note").GetString(), StringComparison.Ordinal);
        List<JsonElement> runs = [];
        for (var i = 0; i < 100 && runs.Count < 2; i++)
        {
            runs = [.. (await admin.JsonAsync(await admin.GetAsync($"/api/studio/{workflow}/runs"))).EnumerateArray()];
            await Task.Delay(100);
        }
        Assert.Equal(2, runs.Count);
        Assert.All(runs, r => Assert.Equal("feed", r.GetProperty("trigger").GetString()));
        await StatusAssert.Is(HttpStatusCode.Accepted, await Send("f\n"));
        await Task.Delay(500);
        Assert.Equal(2, (await admin.JsonAsync(await admin.GetAsync($"/api/studio/{workflow}/runs"))).GetArrayLength());
    }
}
