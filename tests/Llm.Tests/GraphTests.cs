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

    [Fact]
    public void A_models_graph_is_kept_only_when_it_is_one_that_runs_and_is_laid_out_in_the_order_it_runs()
    {
        var kinds = GraphMaker.Offered(m => m == "imagegen");
        Assert.DoesNotContain(kinds, k => k.Item is not null || k.Module is "studio" or "videogen");
        Assert.Contains("- make: A picture from words.", GraphMaker.System(kinds));
        string Why(string answer) => Assert.Throws<GraphException>(() => GraphMaker.Read(answer, kinds, "tea")).Message;
        Assert.Contains("not a JSON object", Why("I would love to."));
        Assert.Contains("There are no nodes", Why("{}"));
        Assert.Contains("no node type \"cutout\"", Why("""{"nodes": [{"id": "c", "type": "cutout"}]}"""));
        Assert.Equal("tea", GraphMaker.Read("""{"nodes": [{"id": "m", "type": "make"}]}""", kinds, "tea").Doc.Nodes.Single().Params["prompt"]);
        Assert.Contains("nothing linked", Why("""{"nodes": [{"id": "v", "type": "vary"}]}"""));
        var made = GraphMaker.Read("""
            ```json
            {"name": "Tea", "nodes": [{"id": "r", "type": "result"}, {"id": "m", "type": "make", "params": {"prompt": "tea", "width": 512, "speed": "9"}}],
             "links": [{"from": "m", "to": "r", "in": "in"},]}
            ```
            """, kinds, "tea");
        var make = made.Doc.Nodes.Single(n => n.Id == "m");
        Assert.Equal(("Tea", "prompt,width"), (made.Name, string.Join(",", make.Params.Keys)));
        Assert.True(make.X < made.Doc.Nodes.Single(n => n.Id == "r").X);
    }

    [Fact]
    public async Task A_graph_is_made_from_words_by_the_persons_model_asked_again_when_wrong_and_refused_when_it_stays_wrong()
    {
        await using var f = app.Create(app.ConnectionStringFor("maker_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:studio"] = "true" });
        var b = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/graphs/make", new { words = " " }));
        var res = await b.PostAsync("/api/media/graphs/make", new { words = "[wrong first] a fox sticker" });
        await StatusAssert.Is(HttpStatusCode.Created, res);
        var graph = await b.JsonAsync(res);
        Assert.Equal("A fox sticker", graph.GetProperty("name").GetString());
        Assert.Equal(3, graph.GetProperty("doc").GetProperty("nodes").GetArrayLength());
        Assert.Equal(1, (await b.JsonAsync(await b.GetAsync("/api/media/graphs"))).GetArrayLength());
        await StatusAssert.Is(HttpStatusCode.BadGateway, await b.PostAsync("/api/media/graphs/make", new { words = "[always wrong]" }));
        Assert.Equal(1, (await b.JsonAsync(await b.GetAsync("/api/media/graphs"))).GetArrayLength());
    }

    [Fact]
    public void What_a_model_leaves_out_of_a_graph_is_filled_where_only_one_thing_can_go()
    {
        var made = GraphMaker.Read("""
            {"name": "Lighthouse", "nodes": [
              {"id": "w", "type": "text", "params": {"prompt": "A lighthouse"}},
              {"id": "m", "kind": "make", "params": {"count": "4"}},
              {"id": "p", "type": "pick"},
              {"id": "e", "type": "enlarge"},
              {"id": "s", "type": "music"}],
             "links": [{"from": "w", "to": "m", "in": "prompt"}, {"from": "p", "to": "e", "in": "in"}]}
            """, GraphModel.Kinds, "a song about a lighthouse");
        var nodes = made.Doc.Nodes.ToDictionary(n => n.Id);
        Assert.Equal("A lighthouse", nodes["w"].Params["text"]);
        Assert.Equal("a song about a lighthouse", nodes["s"].Params["prompt"]);
        Assert.False(nodes["m"].Params.ContainsKey("prompt"));
        Assert.Contains(made.Doc.Links, l => (l.From, l.To, l.In) == ("m", "p", "in"));
        var none = Assert.Throws<GraphException>(() => GraphMaker.Read("""{"nodes": [{"id": "a"}]}""", GraphModel.Kinds, "x"));
        Assert.Contains("Node a has no \"type\"", none.Message);
        var two = """{"nodes": [{"id": "a", "type": "make"}, {"id": "b", "type": "make"}, {"id": "p", "type": "pick"}], "links": []}""";
        Assert.Throws<GraphException>(() => GraphMaker.Read(two, GraphModel.Kinds, "x"));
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

    [Fact]
    public async Task Words_are_worked_on_written_by_the_chat_model_pictures_worked_on_without_a_model_one_taken_of_many_and_a_node_switched_off_is_passed_by()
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
            var doc = JsonDocument.Parse(Doc(
                [
                    Node("t", "text", new { text = "a red fox", _title = "Subject" }), Node("o", "choose", new { lines = "in snow\nin grass", number = "2" }),
                    Node("j", "join"), Node("s", "style", new { medium = "watercolour", light = "any" }), Node("p", "template", new { template = "Poster: {a}" }),
                    Node("x", "replace", new { find = "poster", with = "Card" }), Node("w", "write"),
                    Node("m", "make", new { width = "64", height = "64", count = "2", seed = "7" }), Node("k", "pick", new { number = "2" }),
                    Node("g", "filter", new { filter = "sepia" }), Node("e", "enlarge", new { _off = "1" }), Node("c", "caption"), Node("n", "note", new { text = "why" }),
                    Node("r", "result"),
                ],
                [
                    Link("t", "j", "out", "a"), Link("o", "j", "out", "b"), Link("j", "s", "out", "prompt"), Link("s", "p", "out", "a"), Link("p", "x"), Link("x", "w"),
                    Link("s", "m", "out", "prompt"), Link("m", "k"), Link("k", "g"), Link("g", "e"), Link("e", "c"), Link("t", "c", "out", "words"), Link("c", "r"),
                ])).RootElement;
            var id = (await b.JsonAsync(await b.PostAsync("/api/media/graphs", new { name = "Fox", doc }))).GetProperty("id").GetGuid();

            var run = await RunAsync(f, b, id);
            Assert.True(run.GetProperty("status").GetString() == "done", run.GetRawText());
            var nodes = run.GetProperty("nodes");
            string Words(string n) => nodes.GetProperty(n).GetProperty("text").GetString()!;
            Guid Item(string n, int at = 0) => nodes.GetProperty(n).GetProperty("items")[at].GetGuid();
            Assert.Equal("a red fox, in grass, watercolour", Words("s"));
            Assert.Equal("Card: a red fox, in grass, watercolour", Words("x"));
            Assert.NotEmpty(Words("w"));
            Assert.Contains(server.Asked, a => a.Body["seed"]?.ToString() == "7");
            Assert.Equal(Item("m", 1), Item("k"));
            // The switched-off node passes the sepia picture on; the caption takes the linked words.
            Assert.Equal("skipped", nodes.GetProperty("e").GetProperty("state").GetString());
            Assert.Equal(Item("g"), Item("e"));
            var worked = studio.Asked.Where(a => a.Path == "/v1/pixels").Select(a => a.Body!).ToList();
            Assert.Equal(["filter", "caption"], worked.Select(a => a["op"]!.GetValue<string>()));
            Assert.Equal("sepia", worked[0]["params"]!["filter"]!.GetValue<string>());
            Assert.Equal("a red fox", worked[1]["params"]!["words"]!.GetValue<string>());
            var made = await MediaStudioTests.ItemAsync(b, Item("c"));
            Assert.Equal("process", made.GetProperty("action").GetString());

            var again = await RunAsync(f, b, id);
            Assert.Equal("cached", again.GetProperty("nodes").GetProperty("c").GetProperty("state").GetString());
        }
        finally
        {
            library.Delete(true);
        }
    }
}
