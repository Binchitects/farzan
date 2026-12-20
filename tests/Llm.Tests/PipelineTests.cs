// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Chat.Tools;
using Llm.Api.Pipelines;
using Llm.Core.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Llm.Tests;

/// <summary>Decision pipelines: lines read, queued, decided by rules and the triage cascade, counted, kept and reported.</summary>
[Collection(nameof(AppCollection))]
public sealed class PipelineTests(AppFixture app, ITestOutputHelper output) : IDisposable
{
    private readonly FakeLaya _laya = new();

    public void Dispose() => _laya.Dispose();

    private WebApplicationFactory<Program> NewApp(bool laya = true) =>
        app.Create(app.ConnectionStringFor("pipes_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Auth:DataKey"] = "a-data-key-for-pipeline-tests", ["Modules:laya"] = laya ? "true" : "false" },
            s => s.AddHttpClient(LayaClient.Client).ConfigurePrimaryHttpMessageHandler(() => _laya));

    private static object Spec(object? extra = null, Guid? workflow = null) => new
    {
        questions = new { severity = new { type = "choice", instructions = "How severe is it?", criteria = new[] { "low", "high" } } },
        rules = new object[]
        {
            new { name = "shadow file", action = "flag", pattern = "/etc/shadow" },
            new { name = "health checks", action = "drop", contains = "healthz" },
        },
        flagWhen = new { severity = new[] { "high" } },
        sample = 0,
        workflowId = workflow,
    };

    [Fact]
    public void Lines_of_the_usual_shapes_are_read_and_their_secrets_masked()
    {
        var json = LogReader.Read("""{"@timestamp":"2026-03-01T10:00:00Z","host":"web1","user":"ann","message":"login failed"}""")!;
        Assert.Equal(("login failed", "web1", "ann", 10), (json.Message, json.Host, json.User, json.At!.Value.Hour));
        var audit = LogReader.Read("""type=USER_AUTH msg=audit(1767261600.123:42): pid=1 uid=0 acct="root" res=failed""")!;
        Assert.Equal(("root", DateTimeOffset.FromUnixTimeSeconds(1767261600)), (audit.User, audit.At));
        var syslog = LogReader.Read("Mar  1 10:00:00 web1 sshd[9]: Failed password for invalid user eve from 10.0.0.9", now: new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero))!;
        Assert.Equal(("web1", "eve", 2026), (syslog.Host, syslog.User, syslog.At!.Value.Year));
        var secret = LogReader.Read("export AWS_ACCESS_KEY_ID=AKIAIOSFODNN7EXAMPLE")!;
        Assert.DoesNotContain("AKIAIOSFODNN7EXAMPLE", secret.Text, StringComparison.Ordinal);
        Assert.Null(LogReader.Read("   "));
        Assert.Equal(["a", "b \"c\", d", ""], LogReader.Csv("a,\"b \"\"c\"\", d\","));
        Assert.Equal(PipelineWorker.Shape("disk 91% on node-17"), PipelineWorker.Shape("disk 88% on node-04"));
    }

    [Fact]
    public void Only_findings_that_name_events_given_are_kept()
    {
        var (kept, left) = PipelineReports.Cited("Summary\n- eve failed to sign in [e1, e2]\n- invented [e9]\n- no ids", [1, 2]);
        Assert.Equal("- eve failed to sign in [e1, e2]", kept);
        Assert.Equal(3, left);
    }

    private static Task<HttpResponseMessage> UploadAsync(TestBrowser b, string path, string text, string type) =>
        b.Http.PostAsync(new Uri(path, UriKind.Relative), new StringContent(text, Encoding.UTF8, type));

    private static async Task<JsonElement> SettledAsync(TestBrowser admin, Guid id)
    {
        for (var i = 0; ; i++)
        {
            var p = await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{id}"));
            if (p.GetProperty("queued").GetInt64() == 0)
            {
                return p;
            }
            Assert.True(i < 300, "The queue did not empty: " + p);
            await Task.Delay(100);
        }
    }

    private static async Task<HttpResponseMessage> PushAsync(WebApplicationFactory<Program> f, Guid id, string token, string lines, string type = "application/x-ndjson")
    {
        var http = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{AppFixture.Domain}"), HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/pipelines/{id}/events") { Content = new StringContent(lines, Encoding.UTF8, type) };
        request.Headers.Add("X-Pipeline-Token", token);
        _ = request.Content.Headers.ContentLength;
        return await http.SendAsync(request);
    }

    [Fact]
    public async Task Pushed_events_are_decided_counted_kept_and_reported()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var created = await admin.PostAsync("/api/admin/pipelines", new { name = "Sign-ins", spec = Spec() });
        await StatusAssert.Is(HttpStatusCode.OK, created);
        var id = (await admin.JsonAsync(created)).GetProperty("id").GetGuid();
        var token = (await admin.JsonAsync(await admin.PostAsync($"/api/admin/pipelines/{id}/token"))).GetProperty("token").GetString()!;

        await StatusAssert.Is(HttpStatusCode.Unauthorized, await PushAsync(f, id, "plt-wrong", "x"));
        var lines = string.Join('\n',
            """{"host":"web1","user":"eve","message":"fail password for eve"}""",
            """{"host":"web1","user":"ann","message":"session opened"}""",
            """{"host":"web2","user":"bob","message":"odd thing happened"}""",
            "cat /etc/shadow", "GET /healthz 200", "read this one later");
        var pushed = await PushAsync(f, id, token, lines);
        await StatusAssert.Is(HttpStatusCode.Accepted, pushed);
        Assert.Equal(6, (await admin.JsonAsync(pushed)).GetProperty("queued").GetInt64());
        var pipeline = await SettledAsync(admin, id);
        Assert.Equal(JsonValueKind.Null, pipeline.GetProperty("problem").ValueKind);

        var kept = (await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{id}/events"))).EnumerateArray().ToList();
        Assert.Equal(["flagged", "flagged", "unsure"], kept.Select(e => e.GetProperty("status").GetString()!).Order().ToArray());
        var figures = await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{id}/figures?hours=0"));
        Assert.Equal((6, 2, 1, 1), (figures.GetProperty("events").GetInt64(), figures.GetProperty("flagged").GetInt64(), figures.GetProperty("unsure").GetInt64(), figures.GetProperty("dropped").GetInt64()));
        Assert.Contains(figures.GetProperty("hosts").EnumerateArray(), h => h.GetProperty("value").GetString() == "web1" && h.GetProperty("n").GetInt64() == 2);
        // The dropped one was never asked of the model.
        Assert.DoesNotContain(_laya.TriageCalls, c => c.Body!.Contains("healthz", StringComparison.Ordinal));

        var unsure = kept.Single(e => e.GetProperty("status").GetString() == "unsure").GetProperty("id").GetInt64();
        var reviewed = await admin.JsonAsync(await admin.PostAsync($"/api/admin/pipelines/{id}/events/{unsure}/review", new { answers = new { severity = "low" }, flag = false }));
        Assert.Equal("person", reviewed.GetProperty("event").GetProperty("decision").GetProperty("source").GetString());
        Assert.Contains(_laya.TriageCalls, c => c.Path == "/v1/triage/feedback");

        // The fake model names no events, so nothing of its answer is shown; the figures are.
        var report = await admin.JsonAsync(await admin.PostAsync($"/api/admin/pipelines/{id}/report", new { hours = 0 }));
        Assert.Equal(6, report.GetProperty("figures").GetProperty("events").GetInt64());
        Assert.Equal(JsonValueKind.Null, report.GetProperty("text").ValueKind);
        Assert.Contains("named no events", report.GetProperty("note").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_uploaded_csv_is_read_with_its_header_and_events_wait_while_the_model_is_off()
    {
        using var f = NewApp(laya: false);
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var id = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new { name = "Files", spec = new { rules = new[] { new { name = "root", field = "user", contains = "root" } } } }))).GetProperty("id").GetGuid();
        var csv = await UploadAsync(admin, $"/api/admin/pipelines/{id}/upload?format=csv", "time,user,message\n2026-03-01T10:00:00Z,root,su\n2026-03-01T10:00:01Z,ann,ls\n", "text/csv");
        await StatusAssert.Is(HttpStatusCode.OK, csv);
        Assert.Equal(2, (await admin.JsonAsync(csv)).GetProperty("queued").GetInt64());
        await SettledAsync(admin, id);
        var kept = (await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{id}/events"))).EnumerateArray().Single();
        Assert.Equal(("root", "2026-03-01T10:00:00"), (kept.GetProperty("user").GetString(), kept.GetProperty("at").GetString()![..19]));

        // With questions and no decision model, events stay queued and the pipeline says why.
        var asked = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new { name = "Asked", spec = Spec() }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, $"/api/admin/pipelines/{asked}/upload", "hello\n", "text/plain"));
        await f.Services.GetRequiredService<PipelineWorker>().OnceAsync(CancellationToken.None);
        var waiting = await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{asked}"));
        Assert.Equal(1, waiting.GetProperty("queued").GetInt64());

        var bad = await admin.PostAsync("/api/admin/pipelines", new { name = "Bad", spec = new { rules = new[] { new { name = "r", pattern = "(a)\\1" } } } });
        await StatusAssert.Is(HttpStatusCode.BadRequest, bad);
    }

    [Fact]
    public async Task Flagged_events_start_the_pipelines_workflow()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var flow = new { trigger = new { kind = "pipeline" }, steps = new[] { new { id = "note", kind = "text", text = "{{input.text}}" } } };
        var made = await admin.PostAsync("/api/studio", new { name = "Triage flagged", flow });
        await StatusAssert.Is(HttpStatusCode.Created, made);
        var workflow = (await admin.JsonAsync(made)).GetProperty("workflow").GetProperty("id").GetGuid();
        var id = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new { name = "Alerts", spec = Spec(workflow: workflow) }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, $"/api/admin/pipelines/{id}/upload", "cat /etc/shadow\n", "text/plain"));
        await SettledAsync(admin, id);
        await f.Services.GetRequiredService<PipelineChores>().OnceAsync(CancellationToken.None);
        var runs = (await admin.JsonAsync(await admin.GetAsync($"/api/studio/{workflow}/runs"))).EnumerateArray().ToList();
        Assert.Equal("pipeline", Assert.Single(runs).GetProperty("trigger").GetString());
    }

    [Fact]
    public async Task A_report_due_is_written_once_and_events_past_their_time_are_removed()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var id = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new { name = "Daily", spec = Spec() }))).GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, $"/api/admin/pipelines/{id}/upload", "cat /etc/shadow\n", "text/plain"));
        await SettledAsync(admin, id);
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Pipelines.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.NextReportAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }
        var chores = f.Services.GetRequiredService<PipelineChores>();
        await chores.OnceAsync(CancellationToken.None);
        await chores.OnceAsync(CancellationToken.None);
        var report = Assert.Single((await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{id}/reports"))).EnumerateArray().ToList());
        Assert.Equal(1, report.GetProperty("figures").GetProperty("flagged").GetInt64());

        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.PipelineEvents.Where(e => e.PipelineId == id).ExecuteUpdateAsync(s => s.SetProperty(e => e.ReceivedAt, DateTimeOffset.UtcNow.AddDays(-31)));
        }
        await chores.OnceAsync(CancellationToken.None);
        Assert.Empty((await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{id}/events"))).EnumerateArray());
    }

    /// <summary>
    /// What the queue, the reading and the counting carry on this machine, the decision model stubbed: run by
    /// <c>tools/dn test tests/Llm.Tests --filter Pipeline_load -e PIPELINE_LOAD=100000</c>.
    /// </summary>
    [PipelineLoadFact]
    public async Task Pipeline_load()
    {
        var count = int.Parse(Environment.GetEnvironmentVariable("PIPELINE_LOAD")!, System.Globalization.CultureInfo.InvariantCulture);
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        foreach (var (name, spec) in new (string, object)[] { ("rules only", new { rules = new[] { new { name = "shadow", pattern = "/etc/shadow" } } }), ("questions, the model stubbed", Spec()) })
        {
            var id = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new { name, spec }))).GetProperty("id").GetGuid();
            var text = new StringBuilder();
            for (var i = 0; i < count; i++)
            {
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"Mar  1 10:{i / 60 % 60:00}:{i % 60:00} web{i % 20} sshd[{i}]: Accepted password for user{i % 500} from 10.0.{i % 250}.{i % 200}\n");
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, $"/api/admin/pipelines/{id}/upload", text.ToString(), "text/plain"));
            var queued = watch.Elapsed;
            while ((await admin.JsonAsync(await admin.GetAsync($"/api/admin/pipelines/{id}"))).GetProperty("queued").GetInt64() > 0)
            {
                Assert.True(watch.Elapsed < TimeSpan.FromMinutes(10), "Not read in ten minutes.");
                await Task.Delay(100);
            }
            output.WriteLine($"{name}: {count} events queued in {queued.TotalSeconds:0.0} s ({count / queued.TotalSeconds:0} a second), all read after {watch.Elapsed.TotalSeconds:0.0} s ({count / watch.Elapsed.TotalSeconds:0} a second)");
        }
    }

    [Fact]
    public async Task Labelled_lines_teach_the_decision_model_as_their_events_will_be_read()
    {
        using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var id = (await admin.JsonAsync(await admin.PostAsync("/api/admin/pipelines", new
        {
            name = "Taught", spec = new { questions = new { bad = new { type = "noul", instructions = "Is it an attack?" } } },
        }))).GetProperty("id").GetGuid();
        async Task<HttpResponseMessage> TeachAsync(string text, string query) =>
            await admin.Http.PostAsync(new Uri($"/api/admin/pipelines/{id}/examples{query}", UriKind.Relative), new StringContent(text));
        var yes = "?answers=" + Uri.EscapeDataString("{\"bad\":true}");

        var taught = await TeachAsync("Mar  1 00:00:01 web1 sshd[7]: Accepted password for root TAUGHTLINE\n\n", yes);
        await StatusAssert.Is(HttpStatusCode.OK, taught);
        Assert.Equal(1, (await admin.JsonAsync(taught)).GetProperty("taught").GetInt32());
        var sent = _laya.TriageCalls.Where(c => c.Path == "/v1/triage/feedback" && c.Body!.Contains("TAUGHTLINE", StringComparison.Ordinal)).Select(c => JsonNode.Parse(c.Body!)!).Single();
        // The message of the syslog line, without its time and host: what the pipeline asks about.
        Assert.Equal("sshd[7]: Accepted password for root TAUGHTLINE", sent["items"]![0]!["state"]!.ToString());
        Assert.True(sent["items"]![0]!["answers"]!["bad"]!.GetValue<bool>());
        var workflow = "/v1/triage/workflows/" + sent["workflow"];
        Assert.Contains(_laya.TriageCalls, c => c.Method == "PUT" && c.Path == workflow);

        await StatusAssert.Is(HttpStatusCode.OK, await TeachAsync("{\"line\":\"ordinary OWNLINE\",\"answers\":{\"bad\":false}}\n", ""));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await TeachAsync("plain words\n", ""));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await TeachAsync("x\n", "?answers=" + Uri.EscapeDataString("{\"bad\":\"maybe\"}")));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await TeachAsync("\n", yes));
    }

}

public sealed class PipelineLoadFactAttribute : FactAttribute
{
    public PipelineLoadFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PIPELINE_LOAD") is null)
        {
            Skip = "The pipelines' load test: set PIPELINE_LOAD to a number of events.";
        }
    }
}
