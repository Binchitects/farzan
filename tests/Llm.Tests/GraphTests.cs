// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Api.Media;
using Llm.Api.Models;
using Microsoft.EntityFrameworkCore;
using Llm.Core.Media;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>The node studio: a graph's rules, and graphs saved, run node by node as media jobs, kept when unchanged and stopped.</summary>
[Collection(nameof(AppCollection))]
public sealed class GraphTests(AppFixture app)
{
    private static string Doc(object[] nodes, object[] links) => JsonSerializer.Serialize(new { version = 1, nodes, links });

    private static object Node(string id, string type, object? settings = null) => new { id, type, x = 0, y = 0, @params = settings ?? new { } };

    private static object Link(string from, string to, string output = "out", string input = "in") => new { from, @out = output, to, @in = input };

    [Fact]
    public void A_graph_is_refused_for_an_unknown_kind_a_wrong_type_two_links_into_one_input_or_a_circle()
    {
        static string Why(string json) => Assert.Throws<GraphException>(() => GraphModel.Parse(json)).Message;
        Assert.Contains("no kind of node", Why(Doc([Node("a", "nothing")], [])));
        Assert.Contains("Two nodes have the id", Why(Doc([Node("a", "text"), Node("a", "text")], [])));
        Assert.Contains("no setting named", Why(Doc([Node("a", "enlarge", new { speed = "1" })], [])));
        // Words cannot go into a picture's input; a picture cannot go into words.
        Assert.Contains("cannot go into", Why(Doc([Node("t", "text"), Node("e", "enlarge")], [Link("t", "e")])));
        Assert.Contains("cannot go into", Why(Doc([Node("g", "picture"), Node("m", "make")], [Link("g", "m", "out", "prompt")])));
        Assert.Contains("Two links go into", Why(Doc([Node("g", "picture"), Node("h", "picture"), Node("e", "enlarge")], [Link("g", "e"), Link("h", "e")])));
        Assert.Contains("round in a circle", Why(Doc([Node("a", "enlarge"), Node("b", "cutout")], [Link("a", "b"), Link("b", "a")])));
        Assert.Contains("linked to itself", Why(Doc([Node("a", "enlarge")], [Link("a", "a")])));
        Assert.Contains("version 2", Why("{\"version\":2,\"nodes\":[],\"links\":[]}"));
        Assert.Contains("not valid JSON", Why("{"));
    }

    [Fact]
    public void Nodes_run_after_what_they_take_from_and_a_hash_changes_with_the_settings_or_what_flows_in()
    {
        var doc = GraphModel.Parse(Doc([Node("r", "result"), Node("c", "cutout"), Node("m", "make", new { prompt = "tea" })], [Link("m", "c"), Link("c", "r", "out", "in")]));
        Assert.Equal(["m", "c", "r"], GraphModel.Order(doc).Select(n => n.Id));
        Assert.Equal(["m", "c"], GraphModel.Needed(doc, "c").Order(StringComparer.Ordinal).Reverse());
        var a = GraphModel.Hash(doc.Nodes.Single(n => n.Id == "m"), []);
        var b = GraphModel.Hash(new GraphNode("m", "make", 0, 0, new Dictionary<string, string> { ["prompt"] = "coffee" }), []);
        Assert.NotEqual(a, b);
        Assert.Equal(a, GraphModel.Hash(new GraphNode("other", "make", 99, 99, new Dictionary<string, string> { ["prompt"] = "tea" }), []));
        Assert.NotEqual(GraphModel.Hash(doc.Nodes.Single(n => n.Id == "c"), [("in", a)]), GraphModel.Hash(doc.Nodes.Single(n => n.Id == "c"), [("in", b)]));
    }

    private static async Task<JsonElement> RunAsync(WebApplicationFactory<Program> f, TestBrowser b, Guid graph, object? body = null)
    {
        var res = await b.PostAsync($"/api/media/graphs/{graph}/runs", body ?? new { });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var run = (await b.JsonAsync(res)).GetProperty("id").GetGuid();
        await f.Services.GetRequiredService<GraphRuns>().Finished(run).WaitAsync(TimeSpan.FromSeconds(90));
        return await b.JsonAsync(await b.GetAsync($"/api/media/graphs/{graph}/runs/{run}"));
    }

    [Fact]
    public async Task A_graph_is_saved_run_as_jobs_kept_where_nothing_changed_made_again_where_it_did_and_failed_with_its_node_named()
    {
        var library = Directory.CreateTempSubdirectory("graph-");
        var server = new MediaStudioTests.FakeSd();
        var studio = new MediaStudioTests.FakeStudio();
        await using var f = app.Create(app.ConnectionStringFor("graph_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studio));
        try
        {
            var (b, _, _) = await MediaStudioTests.PersonAsync(f);
            var kinds = await b.JsonAsync(await b.GetAsync("/api/media/graphs/nodes"));
            Assert.Contains(kinds.EnumerateArray(), k => k.GetProperty("type").GetString() == "make" && k.GetProperty("gpuMb").GetInt32() > 0);

            // Saved only as a graph that holds; the page's own errors name what is wrong.
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/graphs", new { name = "" }));
            var circle = JsonDocument.Parse(Doc([Node("a", "enlarge"), Node("b", "cutout")], [Link("a", "b"), Link("b", "a")])).RootElement;
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/graphs", new { name = "Circle", doc = circle }));

            var doc = JsonDocument.Parse(Doc([Node("t", "text", new { text = "A cup of tea" }), Node("m", "make", new { width = "64", height = "64" }), Node("c", "cutout"), Node("r", "result")],
                [Link("t", "m", "out", "prompt"), Link("m", "c"), Link("c", "r")])).RootElement;
            var made = await b.JsonAsync(await b.PostAsync("/api/media/graphs", new { name = "Tea", doc }));
            var id = made.GetProperty("id").GetGuid();
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/graphs", new { name = "x", doc = JsonDocument.Parse(Doc([Node("a", "text"), Node("a", "text")], [])).RootElement }));

            // A run makes each node by a job, in order; the words reach the picture model.
            var first = await RunAsync(f, b, id);
            Assert.Equal("done", first.GetProperty("status").GetString());
            var nodes = first.GetProperty("nodes");
            Assert.Equal(["done", "done", "done", "done"], new[] { "t", "m", "c", "r" }.Select(n => nodes.GetProperty(n).GetProperty("state").GetString()));
            var picture = nodes.GetProperty("c").GetProperty("items")[0].GetGuid();
            Assert.Equal(picture, nodes.GetProperty("r").GetProperty("items")[0].GetGuid());
            Assert.Equal("cutout", (await MediaStudioTests.ItemAsync(b, picture)).GetProperty("action").GetString());
            Assert.Contains(server.Asked, a => a.Body["prompt"]?.ToString() == "A cup of tea");
            var drawn = server.Asked.Count(a => a.Path == "/sdcpp/v1/img_gen");

            // Run again: nothing changed, so nothing is made again.
            var second = await RunAsync(f, b, id);
            Assert.Equal(["cached", "cached", "cached", "cached"], new[] { "t", "m", "c", "r" }.Select(n => second.GetProperty("nodes").GetProperty(n).GetProperty("state").GetString()));
            Assert.Equal(picture, second.GetProperty("nodes").GetProperty("c").GetProperty("items")[0].GetGuid());
            Assert.Equal(drawn, server.Asked.Count(a => a.Path == "/sdcpp/v1/img_gen"));

            // The words change: the picture and what follows it are made again; the words node, by hand, is the same.
            var again = JsonDocument.Parse(Doc([Node("t", "text", new { text = "A pot of coffee" }), Node("m", "make", new { width = "64", height = "64" }), Node("c", "cutout"), Node("r", "result")],
                [Link("t", "m", "out", "prompt"), Link("m", "c"), Link("c", "r")])).RootElement;
            await StatusAssert.Is(HttpStatusCode.OK, await b.PutAsync($"/api/media/graphs/{id}", new { doc = again }));
            var third = await RunAsync(f, b, id);
            Assert.Equal(["done", "done", "done", "done"], new[] { "t", "m", "c", "r" }.Select(n => third.GetProperty("nodes").GetProperty(n).GetProperty("state").GetString()));
            Assert.NotEqual(picture, third.GetProperty("nodes").GetProperty("c").GetProperty("items")[0].GetGuid());
            Assert.Equal(drawn + 1, server.Asked.Count(a => a.Path == "/sdcpp/v1/img_gen"));

            // Up to one node only runs what it needs; a fresh run ignores what was kept.
            var upTo = await RunAsync(f, b, id, new { node = "m", fresh = true });
            Assert.Equal(["m", "t"], upTo.GetProperty("nodes").EnumerateObject().Select(n => n.Name).Order(StringComparer.Ordinal));
            Assert.Equal(drawn + 2, server.Asked.Count(a => a.Path == "/sdcpp/v1/img_gen"));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync($"/api/media/graphs/{id}/runs", new { node = "nope" }));

            // A node that cannot run (nothing linked into a required input) fails the run and names the node; what follows is skipped.
            var broken = JsonDocument.Parse(Doc([Node("e", "enlarge"), Node("r", "result")], [Link("e", "r")])).RootElement;
            var bad = (await b.JsonAsync(await b.PostAsync("/api/media/graphs", new { name = "Broken", doc = broken }))).GetProperty("id").GetGuid();
            var failed = await RunAsync(f, b, bad);
            Assert.Equal("failed", failed.GetProperty("status").GetString());
            Assert.Contains("Enlarge (e) needs something linked to in", failed.GetProperty("error").GetString());
            Assert.Equal(("failed", "skipped"), (failed.GetProperty("nodes").GetProperty("e").GetProperty("state").GetString(), failed.GetProperty("nodes").GetProperty("r").GetProperty("state").GetString()));

            // A run stopped goes no further: the node it would make next is left alone (no new job), and it ends as stopped.
            var jobsBefore = server.Asked.Count;
            Guid stoppedRun;
            using (var scope = f.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<Llm.Core.Data.AppDbContext>();
                var owner = await db.MediaGraphs.Where(g => g.Id == id).Select(g => g.OwnerId).SingleAsync();
                var row = new MediaGraphRun { GraphId = id, OwnerId = owner, Status = MediaGraphRun.Stopped, Fresh = true };
                db.MediaGraphRuns.Add(row);
                await db.SaveChangesAsync();
                stoppedRun = row.Id;
            }
            f.Services.GetRequiredService<GraphRuns>().Go(stoppedRun);
            await f.Services.GetRequiredService<GraphRuns>().Finished(stoppedRun).WaitAsync(TimeSpan.FromSeconds(30));
            var halted = await b.JsonAsync(await b.GetAsync($"/api/media/graphs/{id}/runs/{stoppedRun}"));
            Assert.Equal("stopped", halted.GetProperty("status").GetString());
            Assert.Equal(jobsBefore, server.Asked.Count);
            await StatusAssert.Is(HttpStatusCode.NotFound, await b.PostAsync($"/api/media/graphs/{id}/runs/{stoppedRun}/stop"));

            // Another person's graph is not found; a graph is removed with its runs.
            var (other, _, _) = await MediaStudioTests.PersonAsync(f);
            await StatusAssert.Is(HttpStatusCode.NotFound, await other.GetAsync($"/api/media/graphs/{id}"));
            await StatusAssert.Is(HttpStatusCode.NotFound, await other.PostAsync($"/api/media/graphs/{id}/runs", new { }));
            await StatusAssert.Is(HttpStatusCode.NoContent, await b.Http.DeleteAsync(new Uri($"/api/media/graphs/{id}", UriKind.Relative)));
            await StatusAssert.Is(HttpStatusCode.NotFound, await b.GetAsync($"/api/media/graphs/{id}"));
        }
        finally
        {
            library.Delete(true);
        }
    }
}
