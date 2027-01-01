// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text.Json;
using Llm.Api.Media;
using Llm.Api.Models;
using Microsoft.EntityFrameworkCore;
using Llm.Core.Data;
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

            // A node that cannot run (nothing linked into a required input) fails the run and names the node; what follows from it is skipped.
            var broken = JsonDocument.Parse(Doc([Node("e", "enlarge"), Node("r", "result"), Node("s", "text", new { text = "still made" }), Node("t", "result")], [Link("e", "r"), Link("s", "t")])).RootElement;
            var bad = (await b.JsonAsync(await b.PostAsync("/api/media/graphs", new { name = "Broken", doc = broken }))).GetProperty("id").GetGuid();
            var failed = await RunAsync(f, b, bad);
            Assert.Equal("failed", failed.GetProperty("status").GetString());
            Assert.Contains("Enlarge (e) needs something linked to in", failed.GetProperty("error").GetString());
            Assert.Equal(("failed", "skipped"), (failed.GetProperty("nodes").GetProperty("e").GetProperty("state").GetString(), failed.GetProperty("nodes").GetProperty("r").GetProperty("state").GetString()));
            // What does not need it is made all the same.
            Assert.Equal(("done", "done"), (failed.GetProperty("nodes").GetProperty("s").GetProperty("state").GetString(), failed.GetProperty("nodes").GetProperty("t").GetProperty("state").GetString()));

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

    [Fact]
    public async Task A_3D_model_made_in_a_graph_is_refined_from_its_own_picture_or_the_one_linked_and_the_result_is_the_refined_one()
    {
        var library = Directory.CreateTempSubdirectory("graph-");
        MediaStudioTests.Make3dFiles(library, "triposg", "detailgen3d");
        var server = new MediaStudioTests.FakeSd();
        var studio = new MediaStudioTests.FakeStudio();
        await using var f = app.Create(app.ConnectionStringFor("graph_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studio));
        try
        {
            var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
            await StatusAssert.Is(HttpStatusCode.Created, await admin.PostAsync("/api/admin/models/3d", new { name = "Finer", engine = "detailgen3d", folder = "studio/detailgen3d" }));
            var (b, _, _) = await MediaStudioTests.PersonAsync(f);
            async Task<byte[]> BytesAsync(Guid item) => await (await b.GetAsync($"/api/chat/attachments/{(await MediaStudioTests.ItemAsync(b, item)).GetProperty("attachmentId").GetGuid()}/content")).Content.ReadAsByteArrayAsync();
            foreach (var linked in new[] { false, true })
            {
                List<object> nodes = [Node("m", "make", new { prompt = "a robot", width = "64", height = "64", seed = "7" }), Node("d", "model3d"), Node("f", "refine3d", new { faces = "300000" }), Node("r", "result")];
                List<object> links = [Link("m", "d"), Link("d", "f"), Link("f", "r")];
                if (linked)
                {
                    nodes.Add(Node("g", "cutout"));
                    nodes.Add(Node("n", "make", new { prompt = "its front", width = "64", height = "64", seed = "8" }));
                    links.AddRange([Link("n", "g"), Link("g", "f", "out", "also")]);
                }
                var doc = JsonDocument.Parse(Doc([.. nodes], [.. links])).RootElement;
                var id = (await b.JsonAsync(await b.PostAsync("/api/media/graphs", new { name = "Robot", doc }))).GetProperty("id").GetGuid();
                var run = await RunAsync(f, b, id);
                Assert.True(run.GetProperty("status").GetString() == "done", run.GetRawText());
                Guid Item(string n) => run.GetProperty("nodes").GetProperty(n).GetProperty("items")[0].GetGuid();
                var asked = studio.Asked.Last(a => a.Path == "/v1/3d/refine").Body!;
                Assert.Equal(300_000, asked["faces"]!.GetValue<int>());
                Assert.Equal(await BytesAsync(Item("d")), Convert.FromBase64String(asked["glb"]!.GetValue<string>()));
                Assert.Equal(await BytesAsync(Item(linked ? "g" : "m")), Convert.FromBase64String(asked["image"]!.GetValue<string>()));
                if (linked)
                {
                    Assert.NotEqual(await BytesAsync(Item("m")), await BytesAsync(Item("g")));
                }
                Assert.Equal(Item("f"), Item("r"));
                Assert.Equal("glTF-finer", System.Text.Encoding.UTF8.GetString(await BytesAsync(Item("r"))));
            }
        }
        finally
        {
            library.Delete(true);
        }
    }

    [Fact]
    public void A_graph_made_before_a_setting_was_added_makes_what_it_made_and_a_node_that_passes_on_keeps_the_type()
    {
        static GraphNode Make(params (string Key, string Value)[] settings) => new("m", "make", 0, 0, settings.ToDictionary(s => s.Key, s => s.Value));
        Assert.Equal(GraphModel.Hash(Make(("prompt", "tea")), []), GraphModel.Hash(Make(("prompt", "tea"), ("sampler", ""), ("steps", "")), []));
        Assert.NotEqual(GraphModel.Hash(Make(("prompt", "tea")), []), GraphModel.Hash(Make(("prompt", "tea"), ("steps", "8")), []));

        GraphModel.Parse(Doc([Node("g", "picture"), Node("p", "pass"), Node("q", "pass"), Node("e", "enlarge")], [Link("g", "p"), Link("p", "q"), Link("q", "e")]));
        var words = Assert.Throws<GraphException>(() =>
            GraphModel.Parse(Doc([Node("t", "text"), Node("p", "pass"), Node("e", "enlarge")], [Link("t", "p"), Link("p", "e")])));
        Assert.Contains("A text cannot go into a picture", words.Message);
        Assert.Contains("cannot go into", Assert.Throws<GraphException>(() => GraphModel.Parse(Doc([Node("l", "lora"), Node("r", "make")], [Link("l", "r", "out", "prompt")]))).Message);
        GraphModel.Parse(Doc([Node("m", "mask_paint", new { strokes = new string('1', GraphModel.MostStrokes) })], []));
        Assert.Contains("too detailed", Assert.Throws<GraphException>(() => GraphModel.Parse(Doc([Node("m", "mask_paint", new { strokes = new string('1', GraphModel.MostStrokes + 1) })], []))).Message);
    }

    [Fact]
    public void Every_template_of_the_page_is_a_graph_that_holds_with_each_required_input_and_setting_known()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src", "web")))
        {
            root = Path.GetDirectoryName(root) ?? throw new DirectoryNotFoundException("src/web");
        }
        var templates = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src/web/src/pages/media/graph-templates.json"))).RootElement;
        Assert.True(templates.GetArrayLength() >= 20);
        foreach (var t in templates.EnumerateArray())
        {
            var nodes = t.GetProperty("nodes").EnumerateArray().Select(n => new { id = n[0].GetString(), type = n[1].GetString(), x = n[2].GetInt32(), y = n[3].GetInt32(),
                @params = n.GetArrayLength() > 4 ? n[4] : JsonDocument.Parse("{}").RootElement }).ToArray();
            var links = t.GetProperty("links").EnumerateArray().Select(l => l.GetString()!.Split('>', '.')).Select(l => Link(l[0], l[1], "out", l.Length > 2 ? l[2] : "in")).ToArray();
            var doc = GraphModel.Parse(Doc(nodes, links));
            foreach (var node in doc.Nodes)
            {
                var kind = GraphModel.Kind(node.Type)!;
                Assert.All(kind.In.Where(p => p.Required && !GraphModel.SettingStands(kind, p)), p => Assert.True(doc.Links.Any(l => l.To == node.Id && l.In == p.Name), $"{t.GetProperty("name")}: {node.Id}.{p.Name}"));
                Assert.All(kind.Settings.Where(s => s.Choices is not null && node.Params.ContainsKey(s.Key)), s => Assert.Contains(node.Params[s.Key], s.Choices!));
            }
        }
    }

    [Fact]
    public async Task Describing_a_picture_where_no_chat_model_sees_says_what_is_missing()
    {
        await using var f = app.Create(app.ConnectionStringFor("graph_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway());
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var admin = await db.Users.FirstAsync(u => u.UserName == "admin");
        var ask = scope.ServiceProvider.GetRequiredService<Llm.Api.Chat.OneQuestion>();
        var (model, problem) = await ask.ModelAsync(admin, null, CancellationToken.None, sees: true);
        Assert.Null(model);
        Assert.Contains("No chat model you may use sees pictures", JsonSerializer.Serialize(Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IValueHttpResult>(problem).Value));
        Assert.Null((await ask.ModelAsync(admin, null, CancellationToken.None)).Problem);
    }

    [Fact]
    public async Task Loras_the_models_own_settings_masks_and_a_larger_second_pass_reach_the_engine_and_a_name_outside_the_library_does_not()
    {
        var library = Directory.CreateTempSubdirectory("graph-");
        foreach (var file in new[] { $"{MediaModels.LoraDir}/ink.safetensors", $"{MediaModels.LoraDir}/fox v2.safetensors", $"{MediaModels.LoraDir}/bad\"name.safetensors", $"{MediaModels.UpscalerDir}/{MediaModels.Upscaler}",
            $"{MediaModels.UpscalerDir}/anime.pth" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(library.FullName, file))!);
            await File.WriteAllTextAsync(Path.Combine(library.FullName, file), "x");
        }
        var server = new MediaStudioTests.FakeSd { Upscaler = "anime.pth" };
        var studio = new MediaStudioTests.FakeStudio();
        // The default model does not see pictures: describing one goes to the model that does.
        var gateway = new FakeGateway();
        gateway.Models.Add(new("Eyes", 32768, 8192, Vision: true, Tools: true, Thinking: false, 0.20m, 0.02m, 0.80m));
        await using var f = app.Create(app.ConnectionStringFor("graph_" + Guid.NewGuid().ToString("N")[..8]), gateway,
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studio));
        try
        {
            var (b, _, _) = await MediaStudioTests.PersonAsync(f);
            var config = await b.JsonAsync(await b.GetAsync("/api/media"));
            Assert.Equal(["fox v2.safetensors", "ink.safetensors"], config.GetProperty("loras").EnumerateArray().Select(l => l.GetString()));
            Assert.Equal(["anime.pth", MediaModels.Upscaler], config.GetProperty("upscalers").EnumerateArray().Select(l => l.GetString()));
            var model = config.GetProperty("pictures")[0].GetString()!;

            var doc = JsonDocument.Parse(Doc(
                [
                    Node("l", "lora", new { lora = "ink.safetensors", weight = "0.8" }), Node("k", "lora", new { lora = "fox v2.safetensors" }),
                    Node("m", "make", new { prompt = "a fox", width = "64", height = "64", model, steps = "9", cfg = "2.5", sampler = "heun", scheduler = "karras", negative = "people", refine = "1.5", upscaler = "anime.pth" }),
                    Node("p", "pass"), Node("w", "mask_words", new { words = "the sky" }), Node("i", "inpaint", new { prompt = "a storm" }), Node("x", "extend", new { right = "0.5" }),
                    Node("e", "edit", new { prompt = "put them together" }), Node("u", "enlarge", new { upscaler = "anime.pth" }), Node("d", "describe"), Node("c", "compare"),
                ],
                [
                    Link("l", "k"), Link("k", "m", "out", "lora"), Link("m", "p"), Link("p", "w"), Link("p", "i"), Link("w", "i", "out", "mask"), Link("i", "x"), Link("m", "e"), Link("x", "e", "out", "also"),
                    Link("m", "u"), Link("m", "d"), Link("m", "c", "out", "a"), Link("i", "c", "out", "b"),
                ])).RootElement;
            var id = (await b.JsonAsync(await b.PostAsync("/api/media/graphs", new { name = "Fox", doc }))).GetProperty("id").GetGuid();
            var run = await RunAsync(f, b, id);
            Assert.True(run.GetProperty("status").GetString() == "done", run.GetRawText());
            var nodes = run.GetProperty("nodes");
            Assert.Equal(2, nodes.GetProperty("c").GetProperty("items").GetArrayLength());
            Assert.NotEmpty(nodes.GetProperty("d").GetProperty("text").GetString()!);

            var drawn = server.Asked.Where(a => a.Path == "/sdcpp/v1/img_gen").Select(a => a.Body).ToList();
            var made = drawn[0];
            Assert.Equal(["ink.safetensors 0.8", "fox v2.safetensors 1"], made["lora"]!.AsArray().Select(l => $"{l!["path"]} {l["multiplier"]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
            Assert.Equal("people", made["negative_prompt"]!.GetValue<string>());
            Assert.Equal(("heun", "karras", 9), (made["sample_params"]!["sample_method"]!.GetValue<string>(), made["sample_params"]!["scheduler"]!.GetValue<string>(), made["sample_params"]!["sample_steps"]!.GetValue<int>()));
            Assert.Equal(("anime", 1.5), (made["hires"]!["upscaler"]!.GetValue<string>(), made["hires"]!["scale"]!.GetValue<double>()));
            Assert.All(drawn.Skip(1), d => Assert.Null(d["lora"]));
            Assert.Contains(drawn, d => d["ref_images"]?.AsArray().Count == 2);
            // What is beyond the edges is drawn by a mask, not by reference: a filler in a reference comes back as it is.
            var beyond = Assert.Single(drawn, d => d["mask_image"] is not null);
            Assert.Null(beyond["ref_images"]);
            Assert.NotNull(beyond["init_image"]);
            Assert.Equal((1.0, "the same scene goes on, natural and seamless"), (beyond["strength"]!.GetValue<double>(), beyond["prompt"]!.GetValue<string>()));
            Assert.Equal(["mask_found", "paint_picture", "paint_mask", "extend_picture", "extend_mask"], studio.Asked.Where(a => a.Path == "/v1/pixels").Select(a => a.Body!["op"]!.GetValue<string>()));
            Assert.Equal("the sky", studio.Asked.Single(a => a.Path == "/v1/segment").Body!["labels"]![0]!.GetValue<string>());
            // The finding is in Model use, as this run's.
            await f.Services.GetRequiredService<Llm.Api.Gateway.ModelGateway>().FlushAsync(default);
            var found = (await b.JsonAsync(await b.GetAsync("/api/usage/model-use?kind=media"))).GetProperty("items").EnumerateArray().Single(r => r.GetProperty("call").GetString() == "segment");
            Assert.Equal((run.GetProperty("id").GetString(), "Graph", "done", $"/media/graphs/{id}"),
                (found.GetProperty("ref").GetString(), found.GetProperty("name").GetString(), found.GetProperty("status").GetString(), found.GetProperty("link").GetProperty("to").GetString()));

            // A name that is no file of the library's folder goes no further, whatever it looks like.
            var asked = server.Asked.Count;
            foreach (var name in new[] { "../../secret.safetensors", "bad\"name.safetensors", "gone.safetensors" })
            {
                var bad = JsonDocument.Parse(Doc([Node("l", "lora", new { lora = name }), Node("m", "make", new { prompt = "a fox" })], [Link("l", "m", "out", "lora")])).RootElement;
                await b.PutAsync($"/api/media/graphs/{id}", new { doc = bad });
                Assert.Contains("There is no LoRA named", (await RunAsync(f, b, id)).GetProperty("error").GetString());
            }
            var script = JsonDocument.Parse(Doc([Node("m", "make", new { prompt = "a fox", width = "64", height = "64" }), Node("u", "enlarge", new { upscaler = "x\") evil(\"" })], [Link("m", "u")])).RootElement;
            await b.PutAsync($"/api/media/graphs/{id}", new { doc = script });
            Assert.Contains("There is no upscaler named", (await RunAsync(f, b, id)).GetProperty("error").GetString());
            Assert.Equal(asked + 1, server.Asked.Count);
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "make", prompt = "a fox", sampler = "nope" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "make", prompt = "a fox", loras = new[] { new { weight = 1 } } }));
        }
        finally
        {
            library.Delete(true);
        }
    }

    [Fact]
    public async Task A_graph_runs_several_times_in_a_row_and_each_run_keeps_the_graph_it_ran()
    {
        var library = Directory.CreateTempSubdirectory("graph-");
        var server = new MediaStudioTests.FakeSd();
        await using var f = app.Create(app.ConnectionStringFor("graph_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Engine:LibraryDir"] = library.FullName },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server));
        try
        {
            var (b, _, _) = await MediaStudioTests.PersonAsync(f);
            var doc = JsonDocument.Parse(Doc([Node("m", "make", new { prompt = "a fox", width = "64", height = "64" }), Node("r", "result")], [Link("m", "r")])).RootElement;
            var id = (await b.JsonAsync(await b.PostAsync("/api/media/graphs", new { name = "Fox", doc }))).GetProperty("id").GetGuid();
            var runs = f.Services.GetRequiredService<GraphRuns>();
            var at = await RunAsync(f, b, id, new { times = 3 });
            // Each run names the one that followed it, until the last.
            while (at.GetProperty("next").ValueKind != JsonValueKind.Null)
            {
                var next = at.GetProperty("next").GetGuid();
                await runs.Finished(next).WaitAsync(TimeSpan.FromSeconds(60));
                at = await b.JsonAsync(await b.GetAsync($"/api/media/graphs/{id}/runs/{next}"));
            }
            await b.PutAsync($"/api/media/graphs/{id}", new { doc = JsonDocument.Parse(GraphModel.Empty).RootElement });
            var past = (await b.JsonAsync(await b.GetAsync($"/api/media/graphs/{id}/runs"))).EnumerateArray().ToList();
            Assert.Equal(3, past.Count);
            Assert.All(past, r => Assert.Equal(("done", 1), (r.GetProperty("status").GetString(), r.GetProperty("made").GetArrayLength())));
            Assert.Equal(3, past.Select(r => r.GetProperty("made")[0].GetProperty("id").GetGuid()).Distinct().Count());
            var kept = await b.JsonAsync(await b.GetAsync($"/api/media/graphs/{id}/runs/{past[0].GetProperty("id").GetGuid()}/graph"));
            Assert.Equal(2, kept.GetProperty("nodes").GetArrayLength());
            var (other, _, _) = await MediaStudioTests.PersonAsync(f);
            await StatusAssert.Is(HttpStatusCode.NotFound, await other.GetAsync($"/api/media/graphs/{id}/runs"));
            await StatusAssert.Is(HttpStatusCode.NotFound, await other.GetAsync($"/api/media/graphs/{id}/runs/{past[0].GetProperty("id").GetGuid()}/graph"));
        }
        finally
        {
            library.Delete(true);
        }
    }
}
