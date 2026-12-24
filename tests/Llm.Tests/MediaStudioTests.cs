// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Gateway;
using Llm.Api.Media;
using Llm.Api.Models;
using Llm.Core.Data;
using Llm.Core.Media;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Llm.Tests;

/// <summary>The media studio: pictures made, changed (all or where painted), varied, enlarged and set moving, each a job in the background.</summary>
[Collection(nameof(AppCollection))]
public sealed class MediaStudioTests(AppFixture app)
{
    private static Png.Image Solid(int w, int h, byte r, byte g, byte b)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i += 4)
        {
            (px[i], px[i + 1], px[i + 2], px[i + 3]) = (r, g, b, 255);
        }
        return new Png.Image(w, h, px);
    }

    private static string DataUrl(Png.Image image) => "data:image/png;base64," + Convert.ToBase64String(Png.Encode(image));

    [Fact]
    public void Pngs_read_back_what_was_written_blend_where_painted_and_thumbnails_are_jpegs()
    {
        var px = new byte[40 * 30 * 4];
        for (var i = 0; i < 40 * 30; i++)
        {
            (px[i * 4], px[i * 4 + 1], px[i * 4 + 2], px[i * 4 + 3]) = ((byte)(i % 40 * 6), (byte)(i / 40 * 8), (byte)(i * 7 % 256), 255);
        }
        var gradient = new Png.Image(40, 30, px);
        var png = Png.Encode(gradient);
        Assert.Equal(px, Png.Decode(png).Rgba);
        Assert.Equal((40, 30), Png.SizeOf(png));

        // Painted on the left half: the change there, the original elsewhere.
        var mask = Solid(4, 2, 0, 0, 0);
        mask.Rgba[0] = mask.Rgba[4] = mask.Rgba[16] = mask.Rgba[20] = 255;
        var blended = Png.Blend(Solid(4, 2, 255, 0, 0), Solid(4, 2, 0, 0, 255), mask);
        Assert.Equal([0, 0, 255, 255, 0, 0, 255, 255, 255, 0, 0, 255, 255, 0, 0, 255], blended.Rgba[..16]);
        Assert.Throws<InvalidDataException>(() => Png.Blend(Solid(4, 2, 0, 0, 0), Solid(2, 2, 0, 0, 0), mask));
        Assert.Throws<InvalidDataException>(() => Png.Decode([1, 2, 3]));

        var thumb = Jpeg.Encode(Jpeg.Smaller(Solid(1000, 500, 30, 120, 200), 384));
        Assert.Equal((384, 192), Png.SizeOf(thumb));
        Assert.Equal([0xFF, 0xD8], thumb[..2]);
        Assert.Equal([0xFF, 0xD9], thumb[^2..]);
        Assert.True(thumb.Length < 8000, $"{thumb.Length} bytes");
        Assert.Equal((10, 7), Png.SizeOf([.. "GIF89a"u8, 10, 0, 7, 0]));
        Assert.Null(Png.SizeOf([1, 2, 3, 4]));

        // A painted change: the painting with some around it, 256 pixels a side at least where the picture allows.
        var painted = Solid(1000, 600, 0, 0, 0);
        for (var y = 100; y < 140; y++)
        {
            for (var x = 700; x < 800; x++)
            {
                painted.Rgba[(y * 1000 + x) * 4] = 255;
            }
        }
        Assert.Equal(new Png.Area(622, 0, 256, 256), Png.AreaAround(painted, 256));
        Assert.Null(Png.AreaAround(Solid(10, 10, 0, 0, 0), 256));
        Assert.Equal(new Png.Area(0, 0, 10, 10), Png.AreaAround(Solid(10, 10, 255, 0, 0), 256));
        var part = Png.Crop(gradient, new Png.Area(5, 4, 10, 6));
        var at = (4 * 40 + 5) * 4;
        Assert.Equal(gradient.Rgba[at], part.Rgba[0]);
        var back = Png.Paste(Solid(40, 30, 0, 0, 0), part, 5, 4);
        Assert.Equal(part.Rgba[..4], back.Rgba[at..(at + 4)]);
        Assert.Equal((20, 15), (Png.Resize(gradient, 20, 15).Width, Png.Resize(gradient, 20, 15).Height));
        Assert.Equal(Solid(7, 5, 9, 8, 7).Rgba, Png.Resize(Solid(3, 2, 9, 8, 7), 7, 5).Rgba);
        Assert.Equal((768, 384), MediaJobs.DrawSize(64, 32));
        Assert.Equal((1024, 576), MediaJobs.DrawSize(1024, 576));

        Assert.Equal((1024, 672), MediaJobs.Fit(1536, 1024));
        Assert.Equal((496, 288), MediaJobs.Fit(500, 300));
        Assert.Equal((64, 64), MediaJobs.Fit(10, 10));
    }

    /// <summary>The picture and video servers: each job done at the first look, its pictures blue and of the size asked.</summary>
    internal sealed class FakeSd : HttpMessageHandler
    {
        public string Upscaler { get; set; } = MediaModels.Upscaler;
        public readonly ConcurrentQueue<(string Path, JsonObject Body)> Asked = new();
        private readonly ConcurrentDictionary<string, JsonObject> _jobs = new();
        private int _next;
        private readonly ConcurrentDictionary<string, bool> _drawing = new();
        private readonly ConcurrentDictionary<string, string> _enlarged = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? new JsonObject() : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)) as JsonObject ?? [];
            if (request.Method == HttpMethod.Post)
            {
                Asked.Enqueue((path, body));
            }
            JsonNode answer;
            switch (path)
            {
                case "/v1/models":
                    answer = new JsonObject { ["data"] = new JsonArray() };
                    break;
                case "/sdcpp/v1/img_gen" or "/sdcpp/v1/vid_gen":
                    var id = Interlocked.Increment(ref _next).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    _jobs[id] = body;
                    answer = new JsonObject { ["poll_url"] = $"/sdcpp/v1/jobs/{id}" };
                    break;
                case "/sdcpp/v1/dgl/jobs":
                    Assert.Contains($"load_upscaler(\"{MediaModels.UpscalerDir}/{Upscaler}\")", body["source"]!.GetValue<string>());
                    var sent = Png.Decode(Convert.FromBase64String(body["inputs"]!["input_image"]!["value"]!.GetValue<string>()));
                    var big = Jpeg.Encode(Solid(sent.Width * 4, sent.Height * 4, 0, 255, 0));
                    var script = "dgl" + Interlocked.Increment(ref _next).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    _enlarged[script] = Convert.ToBase64String(big);
                    answer = new JsonObject { ["poll_url"] = $"/sdcpp/v1/jobs/{script}" };
                    break;
                case var p when _enlarged.TryGetValue(p.Split('/')[^1], out var made):
                    answer = new JsonObject { ["status"] = "completed", ["result"] = new JsonObject { ["media"] = new JsonArray(new JsonObject { ["b64_json"] = made }) } };
                    break;
                default:
                    var asked = path.Split('/')[^1];
                    var job = _jobs[asked];
                    // Asked the first time, it is still drawing, and says how far.
                    if (_drawing.TryAdd(asked, true))
                    {
                        answer = new JsonObject
                        {
                            ["status"] = "generating",
                            ["progress"] = new JsonObject { ["stage"] = "sampling", ["completed"] = 1, ["total"] = 4 },
                        };
                        break;
                    }
                    JsonObject result;
                    if (job.ContainsKey("video_frames"))
                    {
                        result = new JsonObject { ["b64_json"] = Convert.ToBase64String([0x1A, 0x45, 0xDF, 0xA3]), ["mime_type"] = "video/webm" };
                    }
                    else
                    {
                        var picture = Convert.ToBase64String(Png.Encode(Solid(job["width"]!.GetValue<int>(), job["height"]!.GetValue<int>(), 0, 0, 255)));
                        var count = job["batch_count"]?.GetValue<int>() ?? 1;
                        result = new JsonObject { ["images"] = new JsonArray([.. Enumerable.Range(0, count).Select(_ => (JsonNode)new JsonObject { ["b64_json"] = picture })]) };
                    }
                    answer = new JsonObject { ["status"] = "completed", ["result"] = result };
                    break;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
        }
    }

    private async Task<(WebApplicationFactory<Program> App, FakeSd Server, DirectoryInfo Library)> NewAppAsync()
    {
        var library = Directory.CreateTempSubdirectory("media-studio-");
        Directory.CreateDirectory(Path.Combine(library.FullName, MediaModels.UpscalerDir));
        await File.WriteAllTextAsync(Path.Combine(library.FullName, MediaModels.UpscalerDir, MediaModels.Upscaler), "");
        var server = new FakeSd();
        var f = app.Create(app.ConnectionStringFor("media_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:videogen"] = "true", ["Engine:LibraryDir"] = library.FullName },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server));
        return (f, server, library);
    }

    internal static async Task<(TestBrowser Browser, Guid Id, string Email)> PersonAsync(WebApplicationFactory<Program> f)
    {
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var name = "ms" + Guid.NewGuid().ToString("N")[..10];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        return (await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!), made.GetProperty("id").GetGuid(), $"{name}@example.test");
    }

    internal static async Task<JsonElement> DoneAsync(WebApplicationFactory<Program> f, TestBrowser b, object request)
    {
        var res = await b.PostAsync("/api/media/jobs", request);
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var id = (await b.JsonAsync(res)).GetProperty("id").GetGuid();
        await f.Services.GetRequiredService<MediaJobs>().Finished(id).WaitAsync(TimeSpan.FromSeconds(60));
        var job = (await b.JsonAsync(await b.GetAsync("/api/media/jobs"))).EnumerateArray().Single(j => j.GetProperty("id").GetGuid() == id);
        Assert.True(job.GetProperty("status").GetString() == "done", job.GetProperty("error").ToString());
        return job;
    }

    internal static async Task<JsonElement> ItemAsync(TestBrowser b, Guid id) =>
        (await b.JsonAsync(await b.GetAsync("/api/media/items"))).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);

    private static async Task<Png.Image> PictureAsync(TestBrowser b, JsonElement item) =>
        Png.Decode(await (await b.GetAsync($"/api/chat/attachments/{item.GetProperty("attachmentId").GetGuid()}/content")).Content.ReadAsByteArrayAsync());

    [Fact]
    public async Task Pictures_are_made_changed_where_painted_varied_enlarged_and_set_moving_each_kept_with_where_it_came_from()
    {
        var (f, server, library) = await NewAppAsync();
        await using var _ = f;
        try
        {
            var (b, id, email) = await PersonAsync(f);
            var config = await b.JsonAsync(await b.GetAsync("/api/media"));
            Assert.Equal(MediaModels.ImageModel, config.GetProperty("picture").GetString());
            Assert.Equal(MediaModels.VideoModel, config.GetProperty("video").GetString());
            Assert.True(config.GetProperty("enlarge").GetBoolean());

            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "make" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "paint", prompt = "x" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "vary" }));

            // Two pictures from words, with thumbnails.
            var made = await DoneAsync(f, b, new { action = "make", prompt = "A red fox in the snow", count = 2, width = 768, height = 512 });
            var ids = made.GetProperty("items").EnumerateArray().Select(i => i.GetGuid()).ToList();
            Assert.Equal(2, ids.Count);
            var asked = server.Asked.Single(a => a.Path == "/sdcpp/v1/img_gen").Body;
            Assert.Equal("A red fox in the snow", asked["prompt"]!.GetValue<string>());
            Assert.Equal((768, 512, 2), (asked["width"]!.GetValue<int>(), asked["height"]!.GetValue<int>(), asked["batch_count"]!.GetValue<int>()));
            var first = await ItemAsync(b, ids[0]);
            Assert.Equal(("picture", "make", 768), (first.GetProperty("kind").GetString(), first.GetProperty("action").GetString(), first.GetProperty("width").GetInt32()));
            Assert.True(first.GetProperty("thumb").GetBoolean());
            var thumb = await b.GetAsync($"/api/media/items/{ids[0]}/thumb");
            Assert.Equal("image/jpeg", thumb.Content.Headers.ContentType?.MediaType);
            Assert.Equal((384, 256), Png.SizeOf(await thumb.Content.ReadAsByteArrayAsync()));

            // Changed where painted (the left half): the change there, the picture as it was elsewhere; from the first one.
            var red = Solid(64, 32, 255, 0, 0);
            var mask = Solid(64, 32, 0, 0, 0);
            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    mask.Rgba[(y * 64 + x) * 4] = 255;
                }
            }
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "edit", sourceId = ids[0], prompt = "Blue", picture = "data:image/jpeg;base64,AAAA", mask = DataUrl(mask) }));
            var edited = await DoneAsync(f, b, new { action = "edit", sourceId = ids[0], prompt = "Make it blue", picture = DataUrl(red), mask = DataUrl(mask) });
            var editId = edited.GetProperty("items")[0].GetGuid();
            var edit = await ItemAsync(b, editId);
            Assert.Equal(ids[0], edit.GetProperty("parentId").GetGuid());
            var pixels = await PictureAsync(b, edit);
            Assert.Equal((64, 32), (pixels.Width, pixels.Height));
            Assert.Equal([0, 0, 255], pixels.Rgba[..3]);
            Assert.Equal([255, 0, 0], pixels.Rgba[(63 * 4)..(63 * 4 + 3)]);
            var changed = server.Asked.Last(a => a.Path == "/sdcpp/v1/img_gen").Body;
            // The painted part with what is around it (here all of it, smaller than 256 pixels), drawn larger.
            Assert.Equal(DataUrl(red), changed["ref_images"]![0]!.GetValue<string>());
            Assert.Equal((768, 384), (changed["width"]!.GetValue<int>(), changed["height"]!.GetValue<int>()));

            // A little different, from the painted one; four times as large; and a clip that starts from it.
            await DoneAsync(f, b, new { action = "vary", sourceId = editId, strength = 0.4 });
            var varied = server.Asked.Last(a => a.Path == "/sdcpp/v1/img_gen").Body;
            Assert.Equal(0.4, varied["strength"]!.GetValue<double>());
            Assert.StartsWith("data:image/png;base64,", varied["init_image"]!.GetValue<string>(), StringComparison.Ordinal);
            var enlarged = await ItemAsync(b, (await DoneAsync(f, b, new { action = "enlarge", sourceId = editId })).GetProperty("items")[0].GetGuid());
            Assert.Equal((256, 128), (enlarged.GetProperty("width").GetInt32(), enlarged.GetProperty("height").GetInt32()));
            Assert.Equal(("image/jpeg", true), (enlarged.GetProperty("contentType").GetString(), enlarged.GetProperty("thumb").GetBoolean()));
            var clip = await ItemAsync(b, (await DoneAsync(f, b, new { action = "move", sourceId = editId, prompt = "The fox looks up", seconds = 2 })).GetProperty("items")[0].GetGuid());
            Assert.Equal(("video", 2.0, true), (clip.GetProperty("kind").GetString(), clip.GetProperty("seconds").GetDouble(), clip.GetProperty("thumb").GetBoolean()));
            var film = server.Asked.Single(a => a.Path == "/sdcpp/v1/vid_gen").Body;
            Assert.StartsWith("data:image/png;base64,", film["init_image"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.True(film["width"]!.GetValue<int>() > film["height"]!.GetValue<int>());
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "vary", sourceId = clip.GetProperty("id").GetGuid() }));

            // Booked in the ledger as the chat's: four picture requests (two pictures in one), one clip.
            Assert.Equal([("image", 4), ("video", 1)], await BookedAsync(f, email));

            // Another person sees none of it; taken out, a made picture's file goes with it.
            var (other, _, _) = await PersonAsync(f);
            await StatusAssert.Is(HttpStatusCode.NotFound, await other.GetAsync($"/api/media/items/{ids[0]}/thumb"));
            await StatusAssert.Is(HttpStatusCode.NotFound, await other.Http.DeleteAsync(new Uri($"/api/media/items/{ids[0]}", UriKind.Relative)));
            Assert.Empty((await other.JsonAsync(await other.GetAsync("/api/media/items"))).GetProperty("items").EnumerateArray());
            var second = (await ItemAsync(b, ids[1])).GetProperty("attachmentId").GetGuid();
            await StatusAssert.Is(HttpStatusCode.NoContent, await b.Http.DeleteAsync(new Uri($"/api/media/items/{ids[1]}", UriKind.Relative)));
            await StatusAssert.Is(HttpStatusCode.NotFound, await b.GetAsync($"/api/chat/attachments/{second}/content"));

            // Three pieces of work going: a fourth waits.
            using (var scope = f.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.MediaJobs.AddRange(Enumerable.Range(0, MediaJobs.MostGoing).Select(_ => new MediaJob { OwnerId = id, Action = MediaJob.Make, Prompt = "x" }));
                await db.SaveChangesAsync();
            }
            await StatusAssert.Is(HttpStatusCode.TooManyRequests, await b.PostAsync("/api/media/jobs", new { action = "make", prompt = "One more" }));
        }
        finally
        {
            library.Delete(true);
        }
    }

    /// <summary>The files of the studio's two 3D models (TripoSG, TripoSR) in the library, as the migration seeds them.</summary>
    internal static void Make3dFiles(DirectoryInfo library, params string[] engines)
    {
        foreach (var engine in engines.Length == 0 ? ["triposg", "triposr"] : engines)
        {
            foreach (var file in Models3d.Engine(engine)!.Files)
            {
                var path = Path.Combine(library.FullName, "studio", engine, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "x");
            }
        }
    }

    /// <summary>The studio server: a cut-out half see-through, speech and music as a few bytes of "MP3" with their length.</summary>
    internal sealed class FakeStudio : HttpMessageHandler
    {
        public readonly ConcurrentQueue<(string Path, JsonObject? Body)> Asked = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/health")
            {
                return Json(new JsonObject { ["models"] = new JsonObject { ["cutout"] = true, ["voice"] = true, ["music"] = true, } , ["engines3d"] = new JsonArray("triposr", "triposg", "detailgen3d") });
            }
            if (path == "/v1/cutout")
            {
                var picture = Png.Decode(await request.Content!.ReadAsByteArrayAsync(cancellationToken));
                Asked.Enqueue((path, null));
                for (var i = 3; i < picture.Rgba.Length / 2; i += 4)
                {
                    picture.Rgba[i] = 0;
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RgbaPng(picture)) };
            }
            Asked.Enqueue((path, JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)) as JsonObject));
            if (path == "/v1/segment")
            {
                return Json(new JsonObject { ["masks"] = new JsonArray(Convert.ToBase64String(Png.Encode(Solid(16, 16, 255, 255, 255)))), ["strength"] = new JsonArray(3) });
            }
            // A painted change's picture and mask: as the studio makes them, the same size, each side a multiple of 16.
            if (path == "/v1/pixels" && Asked.Last().Body!["op"]!.GetValue<string>() is "paint_picture" or "paint_mask" or "extend_picture" or "extend_mask")
            {
                var white = Asked.Last().Body!["op"]!.GetValue<string>().EndsWith("mask", StringComparison.Ordinal);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png.Encode(white ? Solid(64, 64, 255, 255, 255) : Solid(64, 64, 255, 0, 0))) };
            }
            if (path == "/v1/pixels")
            {
                // The first picture back, as the work's result.
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Convert.FromBase64String(Asked.Last().Body!["pictures"]![0]!.GetValue<string>())) };
            }
            if (Asked.Last().Body?["prompt"]?.ToString() == "break")
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("broken") };
            }
            if (path is "/v1/3d" or "/v1/3d/refine" or "/v1/3d/print")
            {
                var made = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(path == "/v1/3d" ? "glTF-fake"u8.ToArray() : path == "/v1/3d/refine" ? "glTF-finer"u8.ToArray() : "solid fake"u8.ToArray()) };
                made.Headers.Add("X-Faces", "4980");
                return made;
            }
            var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0xFF, 0xF3, 0x44, 0xC4]) };
            res.Headers.Add("X-Seconds", path == "/v1/music" ? "20.00" : "2.50");
            return res;
        }

        private static HttpResponseMessage Json(JsonNode body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
    }

    /// <summary>An RGBA PNG (Png.Encode writes RGB only), unfiltered.</summary>
    private static byte[] RgbaPng(Png.Image image)
    {
        using var raw = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(raw, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            for (var y = 0; y < image.Height; y++)
            {
                z.WriteByte(0);
                z.Write(image.Rgba, y * image.Width * 4, image.Width * 4);
            }
        }
        // The RGB writer's file, its header and data swapped for these.
        var rgb = Png.Encode(new Png.Image(1, 1, [0, 0, 0, 255]));
        using var o = new MemoryStream();
        o.Write(rgb, 0, 8);
        void Chunk(string type, byte[] body)
        {
            var len = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(len, body.Length);
            o.Write(len);
            var named = System.Text.Encoding.ASCII.GetBytes(type);
            o.Write(named);
            o.Write(body);
            o.Write(new byte[4]);
        }
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), image.Height);
        (header[8], header[9]) = (8, 6);
        Chunk("IHDR", header);
        Chunk("IDAT", raw.ToArray());
        Chunk("IEND", []);
        return o.ToArray();
    }

    [Fact]
    public async Task What_a_person_adds_beyond_the_words_reaches_the_servers_within_their_bounds()
    {
        var library = Directory.CreateTempSubdirectory("media-extra-");
        Make3dFiles(library);
        var server = new FakeSd();
        var studio = new FakeStudio();
        await using var f = app.Create(app.ConnectionStringFor("extra_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:videogen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studio));
        try
        {
            var (b, _, _) = await PersonAsync(f);
            var config = await b.JsonAsync(await b.GetAsync("/api/media"));
            Assert.True(config.GetProperty("videoSeconds").GetInt32() > 0);
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "make", prompt = "x", detail = "huge" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "make", prompt = "x", negative = new string('n', 1001) }));

            var picture = (await DoneAsync(f, b, new { action = "make", prompt = "A cup of tea", width = 64, height = 64, negative = "people", detail = "fine", seed = 7 })).GetProperty("items")[0].GetGuid();
            var drawn = server.Asked.Last(a => a.Path == "/sdcpp/v1/img_gen").Body;
            Assert.Equal(7, drawn["seed"]!.GetValue<long>());
            Assert.EndsWith("people", drawn["negative_prompt"]!.GetValue<string>());

            // Fine: half as many steps again as the model's own.
            var steps = drawn["sample_params"]!["sample_steps"]?.GetValue<int>();
            await DoneAsync(f, b, new { action = "make", prompt = "A cup of tea", width = 64, height = 64 });
            var usual = server.Asked.Last(a => a.Path == "/sdcpp/v1/img_gen").Body["sample_params"]!["sample_steps"]?.GetValue<int>();
            Assert.Equal(usual is { } n ? n + Math.Max(1, n / 2) : null, steps);

            await DoneAsync(f, b, new { action = "move", sourceId = picture, seconds = 2, negative = "flicker", detail = "draft" });
            var clip = server.Asked.Last(a => a.Path == "/sdcpp/v1/vid_gen").Body;
            Assert.EndsWith("flicker", clip["negative_prompt"]!.GetValue<string>());
            Assert.True(clip["sample_params"]!["sample_steps"]!.GetValue<int>() > 0);

            await DoneAsync(f, b, new { action = "model3d", sourceId = picture, faces = 500, seed = 11 });
            var shaped = studio.Asked.Last(a => a.Path == "/v1/3d").Body!;
            Assert.Equal((1000, 11L), (shaped["faces"]!.GetValue<int>(), shaped["seed"]!.GetValue<long>()));

            await DoneAsync(f, b, new { action = "speak", prompt = "Hello.", pace = 5.0, variation = 0.0 });
            var said = studio.Asked.Last(a => a.Path == "/v1/speak").Body!;
            Assert.Equal((1.0, 0.3), (said["cfg_weight"]!.GetValue<double>(), said["temperature"]!.GetValue<double>()));

            await DoneAsync(f, b, new { action = "music", prompt = "folk", detail = "draft", seed = 9 });
            var tune = studio.Asked.Last(a => a.Path == "/v1/music").Body!;
            Assert.Equal((40, 9L), (tune["steps"]!.GetValue<int>(), tune["seed"]!.GetValue<long>()));
        }
        finally
        {
            library.Delete(true);
        }
    }

    [Fact]
    public async Task The_studio_server_takes_a_background_away_speaks_in_a_voice_the_person_may_use_and_makes_music()
    {
        var library = Directory.CreateTempSubdirectory("media-studio-");
        Make3dFiles(library);
        var server = new FakeSd();
        var studio = new FakeStudio();
        await using var f = app.Create(app.ConnectionStringFor("studio_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studio));
        try
        {
            var (b, _, email) = await PersonAsync(f);
            var config = await b.JsonAsync(await b.GetAsync("/api/media"));
            Assert.True(config.GetProperty("cutout").GetBoolean() && config.GetProperty("voice").GetBoolean() && config.GetProperty("music").GetBoolean());

            var made = (await DoneAsync(f, b, new { action = "make", prompt = "A cup of tea", width = 64, height = 64 })).GetProperty("items")[0].GetGuid();
            var cut = await ItemAsync(b, (await DoneAsync(f, b, new { action = "cutout", sourceId = made })).GetProperty("items")[0].GetGuid());
            Assert.Equal(("picture", "cutout", made), (cut.GetProperty("kind").GetString(), cut.GetProperty("action").GetString(), cut.GetProperty("parentId").GetGuid()));
            Assert.Equal((64, 64), (cut.GetProperty("width").GetInt32(), cut.GetProperty("height").GetInt32()));
            var kept = Png.Decode(await (await b.GetAsync($"/api/chat/attachments/{cut.GetProperty("attachmentId").GetGuid()}/content")).Content.ReadAsByteArrayAsync());
            Assert.Equal(0, kept.Rgba[3]);
            Assert.Equal(255, kept.Rgba[^1]);
            Assert.Equal("image/jpeg", (await b.GetAsync($"/api/media/items/{cut.GetProperty("id").GetGuid()}/thumb")).Content.Headers.ContentType?.MediaType);

            // Its own voice; a person's sample only when they say they may use it.
            var spoken = await ItemAsync(b, (await DoneAsync(f, b, new { action = "speak", prompt = "Welcome to the lunch club." })).GetProperty("items")[0].GetGuid());
            Assert.Equal(("sound", "speak", 2.5, "audio/mpeg"), (spoken.GetProperty("kind").GetString(), spoken.GetProperty("action").GetString(),
                spoken.GetProperty("seconds").GetDouble(), spoken.GetProperty("contentType").GetString()));
            Assert.Null(studio.Asked.Single(a => a.Path == "/v1/speak").Body!["voice"]);
            Guid sample;
            using (var scope = f.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var me = db.Users.Single(u => u.Email == email).Id;
                var a = new Llm.Core.Chat.ChatAttachment { UserId = me, FileName = "me.mp3", ContentType = "audio/mpeg", Kind = "audio", Data = [1, 2, 3], Text = "" };
                db.ChatAttachments.Add(a);
                await db.SaveChangesAsync();
                sample = a.Id;
            }
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "speak", prompt = "Hello", voiceId = sample }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "speak", prompt = "Hello", voiceId = Guid.NewGuid(), consent = true }));
            await DoneAsync(f, b, new { action = "speak", prompt = "Hello from me.", voiceId = sample, consent = true, exaggeration = 0.7 });
            var asked = studio.Asked.Last(a => a.Path == "/v1/speak").Body!;
            Assert.Equal((Convert.ToBase64String([1, 2, 3]), 0.7), (asked["voice"]!.GetValue<string>(), asked["exaggeration"]!.GetValue<double>()));

            var song = await ItemAsync(b, (await DoneAsync(f, b, new { action = "music", prompt = "lo-fi piano, rain, calm", lyrics = "[verse]\nTea in the morning", seconds = 20 })).GetProperty("items")[0].GetGuid());
            Assert.Equal(("sound", "music", 20.0), (song.GetProperty("kind").GetString(), song.GetProperty("action").GetString(), song.GetProperty("seconds").GetDouble()));
            var music = studio.Asked.Single(a => a.Path == "/v1/music").Body!;
            Assert.Equal(("lo-fi piano, rain, calm", "[verse]\nTea in the morning", 20.0), (music["prompt"]!.GetValue<string>(), music["lyrics"]!.GetValue<string>(), music["seconds"]!.GetValue<double>()));

            Assert.Equal([("image", 2), ("music", 1), ("speech", 2)], await BookedAsync(f, email));
            // What the studio made is in the person's request log, each line the ledger's by its id, with what it made.
            await f.Services.GetRequiredService<RequestLogWriter>().FlushAsync();
            await using var logs = f.Services.CreateAsyncScope();
            var store = logs.ServiceProvider.GetRequiredService<AppDbContext>();
            var owner = await store.Users.AsNoTracking().Where(u => u.Email == email).Select(u => u.Id).SingleAsync();
            var lines = await store.RequestLog.AsNoTracking().Where(l => l.UserId == owner).ToListAsync();
            var booked = await store.GatewayRequests.AsNoTracking().Where(r => r.UserId == owner).Select(r => r.Id).ToListAsync();
            Assert.Equal(booked.Order(), lines.Select(l => l.Id).Order());
            Assert.All(lines, l => Assert.Equal("done", l.State));
            var tune = lines.First(l => l.Model == StudioServer.MusicModel);
            Assert.Equal("audio/mpeg", (await store.RequestLogFiles.AsNoTracking().SingleAsync(x => x.EntryId == tune.Id && x.Name.StartsWith("made-"))).ContentType);
        }
        finally
        {
            library.Delete(true);
        }
    }

    [Fact]
    public async Task A_key_makes_clips_and_music_as_jobs_and_changes_pictures_billed_to_it_logged_and_kept_out_of_the_gallery()
    {
        var library = Directory.CreateTempSubdirectory("media-api-");
        Make3dFiles(library);
        var server = new FakeSd();
        var studio = new FakeStudio();
        await using var f = app.Create(app.ConnectionStringFor("keyjobs_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:videogen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName, ["Gateway:KeyCacheSeconds"] = "0" },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studio));
        try
        {
            var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
            async Task<(string Key, Guid Id, TestBrowser Browser)> Someone()
            {
                var name = "kj" + Guid.NewGuid().ToString("N")[..8];
                var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
                return (made.GetProperty("apiKey").GetString()!, made.GetProperty("id").GetGuid(),
                    await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!));
            }
            var (key, id, browser) = await Someone();
            var (other, _, _) = await Someone();
            var client = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
            async Task<HttpResponseMessage> Send(HttpMethod method, string path, HttpContent? content = null, string? with = null)
            {
                using var req = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = content };
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", with ?? key);
                return await client.SendAsync(req);
            }
            static StringContent Body(string json) => new(json, System.Text.Encoding.UTF8, "application/json");
            static async Task<JsonElement> Read(HttpResponseMessage res)
            {
                var text = await res.Content.ReadAsStringAsync();
                Assert.True(res.IsSuccessStatusCode, text);
                return JsonDocument.Parse(text).RootElement.Clone();
            }

            var models = (await Read(await Send(HttpMethod.Get, "/v1/models"))).GetProperty("data").EnumerateArray().ToDictionary(m => m.GetProperty("id").GetString()!);
            Assert.Equal("/v1/videos", models[MediaModels.VideoModel].GetProperty("endpoints")[0].GetString());
            Assert.Equal("/v1/audio/music", models[StudioServer.MusicModel].GetProperty("endpoints")[0].GetString());

            // A clip from words: asked for, told as it goes, fetched.
            var asked = await Read(await Send(HttpMethod.Post, "/v1/videos", Body($$"""{"model":"{{MediaModels.VideoModel}}","prompt":"a wave","seconds":"2"}""")));
            var clip = asked.GetProperty("id").GetString()!;
            Assert.StartsWith("video_", clip, StringComparison.Ordinal);
            var events = await (await Send(HttpMethod.Get, $"/v1/videos/{clip}/events")).Content.ReadAsStringAsync();
            Assert.Contains("step 1 of 4", events, StringComparison.Ordinal);
            Assert.Contains("\"progress\":25", events, StringComparison.Ordinal);
            Assert.Contains("event: video.completed", events, StringComparison.Ordinal);
            var done = await Read(await Send(HttpMethod.Get, $"/v1/videos/{clip}"));
            Assert.Equal(("completed", "2"), (done.GetProperty("status").GetString(), done.GetProperty("seconds").GetString()));
            var content = await Send(HttpMethod.Get, $"/v1/videos/{clip}/content");
            Assert.Equal("video/webm", content.Content.Headers.ContentType!.MediaType);
            // Another person's key: there is no such job.
            await StatusAssert.Is(HttpStatusCode.NotFound, await Send(HttpMethod.Get, $"/v1/videos/{clip}", with: other));
            await StatusAssert.Is(HttpStatusCode.NotFound, await Send(HttpMethod.Get, $"/v1/videos/{clip}/content", with: other));
            await StatusAssert.Is(HttpStatusCode.Unauthorized, await Send(HttpMethod.Get, $"/v1/videos/{clip}", with: "sk-nobody"));

            // Music.
            var song = (await Read(await Send(HttpMethod.Post, "/v1/audio/music", Body("""{"prompt":"calm piano","seconds":20}""")))).GetProperty("id").GetString()!;
            await (await Send(HttpMethod.Get, $"/v1/audio/music/{song}/events")).Content.ReadAsStringAsync();
            Assert.Equal("audio/mpeg", (await Send(HttpMethod.Get, $"/v1/audio/music/{song}/content")).Content.Headers.ContentType!.MediaType);
            await StatusAssert.Is(HttpStatusCode.OK, await Send(HttpMethod.Delete, $"/v1/audio/music/{song}"));
            await StatusAssert.Is(HttpStatusCode.NotFound, await Send(HttpMethod.Get, $"/v1/audio/music/{song}"));

            // One that fails says so, and has its line in the ledger and the log as failed, costing nothing.
            var broken = (await Read(await Send(HttpMethod.Post, "/v1/audio/music", Body("""{"prompt":"break"}""")))).GetProperty("id").GetString()!;
            await (await Send(HttpMethod.Get, $"/v1/audio/music/{broken}/events")).Content.ReadAsStringAsync();
            Assert.Equal("failed", (await Read(await Send(HttpMethod.Get, $"/v1/audio/music/{broken}"))).GetProperty("status").GetString());

            // A picture changed where a mask says, one cut out, one enlarged: answered with the picture.
            var picture = Png.Encode(Solid(64, 64, 200, 0, 0));
            var mask = Solid(64, 64, 0, 0, 0);
            var holed = RgbaPng(new Png.Image(64, 64, [.. mask.Rgba.Select((v, i) => i % 4 == 3 && i < mask.Rgba.Length / 2 ? (byte)0 : v)]));
            MultipartFormDataContent Form(byte[] image, byte[]? withMask, params (string, string)[] fields)
            {
                var form = new MultipartFormDataContent { { new ByteArrayContent(image) { Headers = { ContentType = new("image/png") } }, "image", "in.png" } };
                if (withMask is not null)
                {
                    form.Add(new ByteArrayContent(withMask) { Headers = { ContentType = new("image/png") } }, "mask", "mask.png");
                }
                foreach (var (name, value) in fields)
                {
                    form.Add(new StringContent(value), name);
                }
                return form;
            }
            var edited = await Read(await Send(HttpMethod.Post, "/v1/images/edits", Form(picture, holed, ("model", MediaModels.ImageModel), ("prompt", "add a sail"))));
            Assert.Equal((64, 64), Png.SizeOf(Convert.FromBase64String(edited.GetProperty("data")[0].GetProperty("b64_json").GetString()!)) is { } e ? (e.Width, e.Height) : default);
            await Read(await Send(HttpMethod.Post, "/v1/images/cutout", Form(picture, null)));
            await Read(await Send(HttpMethod.Post, "/v1/images/upscale", Form(picture, null, ("model", MediaModels.ImageModel))));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await Send(HttpMethod.Post, "/v1/images/edits", Body("""{"prompt":"x"}""")));
            await StatusAssert.Is(HttpStatusCode.NotFound, await Send(HttpMethod.Post, "/v1/videos", Body("""{"model":"no-such","prompt":"x"}""")));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await Send(HttpMethod.Post, "/v1/videos", Body($$"""{"model":"{{MediaModels.ImageModel}}","prompt":"x"}""")));

            // A 3D model: from words (drawn first), and from a picture, quick and in colour.
            Assert.Equal("/v1/3d/generations", models["TripoSG"].GetProperty("endpoints")[0].GetString());
            async Task<string> ModelOf(HttpContent body)
            {
                var made = (await Read(await Send(HttpMethod.Post, "/v1/3d/generations", body))).GetProperty("id").GetString()!;
                Assert.StartsWith("model_", made, StringComparison.Ordinal);
                await (await Send(HttpMethod.Get, $"/v1/3d/generations/{made}/events")).Content.ReadAsStringAsync();
                var model = await Send(HttpMethod.Get, $"/v1/3d/generations/{made}/content");
                await StatusAssert.Is(HttpStatusCode.OK, model);
                Assert.Equal("model/gltf-binary", model.Content.Headers.ContentType!.MediaType);
                Assert.Equal("model/stl", (await Send(HttpMethod.Get, $"/v1/3d/generations/{made}/content?format=stl&millimetres=50")).Content.Headers.ContentType!.MediaType);
                return (await Read(await Send(HttpMethod.Get, $"/v1/3d/generations/{made}"))).GetProperty("model").GetString()!;
            }
            Assert.Equal("TripoSG", await ModelOf(Body("""{"prompt":"a mug"}""")));
            Assert.Equal("TripoSR", await ModelOf(Form(picture, null, ("model", "TripoSR"))));
            Assert.Equal(["triposg", "triposr"], studio.Asked.Where(a => a.Path == "/v1/3d").Select(a => a.Body!["engine"]!.ToString()));
            Assert.Equal(["studio/triposg", "studio/triposr"], studio.Asked.Where(a => a.Path == "/v1/3d").Select(a => a.Body!["folder"]!.ToString()));

            // Each booked to the key, its line in the request log the ledger's own; nothing of it in the gallery or the studio's jobs.
            await f.Services.GetRequiredService<RequestLogWriter>().FlushAsync();
            await f.Services.GetRequiredService<ModelGateway>().FlushAsync(default);
            await using var scope = f.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = await db.GatewayRequests.AsNoTracking().Where(r => r.UserId == id && r.Status == "done").ToListAsync();
            Assert.Equal(["3d", "3d", "image", "image", "image", "image", "music", "video"], rows.Select(r => r.Call).Order());
            Assert.All(rows, r => Assert.True(r.Surface == "api" && r.KeyHash != null && r.Cost > 0, $"{r.Call} {r.Surface} {r.KeyHash} {r.Cost}"));
            var lines = await db.RequestLog.AsNoTracking().Where(l => l.UserId == id && l.State == "done").ToListAsync();
            // (the picture drawn for a model of words too: a request of its own, with its line).
            Assert.Equal(rows.Select(r => r.Id).Order(), lines.Select(l => l.Id).Order());
            var unmade = await db.GatewayRequests.AsNoTracking().SingleAsync(r => r.UserId == id && r.Status == "failed");
            Assert.Equal(("music", 0m), (unmade.Call, unmade.Cost));
            Assert.Equal("failed", (await db.RequestLog.AsNoTracking().SingleAsync(l => l.Id == unmade.Id)).State);
            var clipLine = lines.Single(l => l.Model == MediaModels.VideoModel);
            Assert.Equal("a wave", clipLine.Prompt);
            Assert.Equal("video/webm", (await db.RequestLogFiles.AsNoTracking().SingleAsync(x => x.EntryId == clipLine.Id)).ContentType);
            Assert.Empty((await browser.JsonAsync(await browser.GetAsync("/api/media/items"))).GetProperty("items").EnumerateArray());
            Assert.Empty((await browser.JsonAsync(await browser.GetAsync("/api/media/jobs"))).EnumerateArray());
        }
        finally
        {
            library.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_3D_model_from_a_picture_is_kept_with_its_picture_prints_as_STL_and_is_booked()
    {
        var library = Directory.CreateTempSubdirectory("media-3d-");
        Make3dFiles(library);
        var server = new FakeSd();
        var studio = new FakeStudio();
        await using var f = app.Create(app.ConnectionStringFor("model3d_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studio));
        try
        {
            var (b, id3, email) = await PersonAsync(f);
            var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
            Task<HttpResponseMessage> RuleAsync(string effect) => admin.PostAsync("/api/admin/access/rules",
                new { effect, subjectKind = "Person", subjectId = id3, resourceKind = Llm.Core.Access.ResourceKinds.Feature, resource = Llm.Core.Access.Permissions.ThreeD });
            // Making 3D models can be taken from someone ("Make 3D models" under Access).
            var deny = await RuleAsync("Deny");
            await StatusAssert.Is(HttpStatusCode.Created, deny);
            Assert.False((await b.JsonAsync(await b.GetAsync("/api/media"))).GetProperty("model3d").GetBoolean());
            await StatusAssert.Is(HttpStatusCode.Forbidden, await b.PostAsync("/api/media/jobs", new { action = "model3d", prompt = "a mug" }));
            await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"/api/admin/access/rules/{(await admin.JsonAsync(deny)).GetProperty("id").GetGuid()}", UriKind.Relative)));
            Assert.True((await b.JsonAsync(await b.GetAsync("/api/media"))).GetProperty("model3d").GetBoolean());
            using var form = new MultipartFormDataContent { { new ByteArrayContent(Png.Encode(Solid(100, 100, 9, 9, 9))) { Headers = { ContentType = new("image/png") } }, "file", "mug.png" } };
            var attachment = (await b.JsonAsync(await b.Http.PostAsync(new Uri("/api/chat/attachments", UriKind.Relative), form))).GetProperty("id").GetGuid();
            var source = (await b.JsonAsync(await b.PostAsync("/api/media/items", new { attachmentId = attachment }))).GetProperty("id").GetGuid();
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "model3d" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "model3d", sourceId = source, model = "No-Such-Model" }));
            await StatusAssert.Is(HttpStatusCode.Accepted, await b.PostAsync("/api/media/jobs", new { action = "model3d", sourceId = source, model = "TripoSR" }));
            JsonElement made = default;
            for (var i = 0; i < 200 && made.ValueKind == JsonValueKind.Undefined; i++)
            {
                made = (await b.JsonAsync(await b.GetAsync("/api/media/items?kind=model"))).GetProperty("items").EnumerateArray().FirstOrDefault();
                if (made.ValueKind == JsonValueKind.Undefined)
                {
                    await Task.Delay(50);
                }
            }
            Assert.Equal(("model3d", "TripoSR", "model/gltf-binary"),
                (made.GetProperty("action").GetString(), made.GetProperty("model").GetString(), made.GetProperty("contentType").GetString()));
            var id = made.GetProperty("id").GetGuid();
            await StatusAssert.Is(HttpStatusCode.OK, await b.GetAsync($"/api/media/items/{id}/thumb"));
            // The model itself, as the viewer and a graph's result fetch it (it has no text: not an empty answer).
            var glb = await b.GetAsync($"/api/chat/attachments/{made.GetProperty("attachmentId").GetGuid()}/content");
            await StatusAssert.Is(HttpStatusCode.OK, glb);
            Assert.Equal("application/octet-stream", glb.Content.Headers.ContentType!.MediaType);
            Assert.NotEmpty(await glb.Content.ReadAsByteArrayAsync());
            var stl = await b.GetAsync($"/api/media/items/{id}/print?millimetres=50");
            Assert.Equal("model/stl", stl.Content.Headers.ContentType!.MediaType);
            Assert.EndsWith(".stl", stl.Content.Headers.ContentDisposition!.FileName!.Trim('"'), StringComparison.Ordinal);
            var (other, _, _) = await PersonAsync(f);
            await StatusAssert.Is(HttpStatusCode.NotFound, await other.GetAsync($"/api/media/items/{id}/print"));
            await f.Services.GetRequiredService<ModelGateway>().FlushAsync(default);
            Assert.Equal([("3d", 1)], await BookedAsync(f, email));
            await f.Services.GetRequiredService<RequestLogWriter>().FlushAsync();
            await using (var scope = f.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var row = await db.GatewayRequests.AsNoTracking().SingleAsync(r => r.Person == email);
                var line = await db.RequestLog.AsNoTracking().SingleAsync(l => l.Id == row.Id);
                Assert.Equal(("TripoSR", "done"), (line.Model, line.State));
                Assert.Contains("model/gltf-binary", await db.RequestLogFiles.AsNoTracking().Where(x => x.EntryId == line.Id).Select(x => x.ContentType).ToListAsync());
            }

            // In a chat, the tool makes one from a picture of theirs by its name, waits for it and shows it.
            var chat = (await b.JsonAsync(await b.PostAsync("/api/chat/conversations", new { tools = new[] { "model3d" } }))).GetProperty("id").GetGuid();
            var script = JsonSerializer.Serialize(new object[][] { [new { name = "make_3d_model", arguments = new { picture = "mug.png", model = "TripoSR" } }] });
            var sent = await (await b.PostAsync($"/api/chat/conversations/{chat}/messages", new { content = $"Make it 3D [script {script}]" })).Content.ReadAsStringAsync();
            var result = sent.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith("data: ", StringComparison.Ordinal))
                .Select(l => JsonDocument.Parse(l[6..]).RootElement).Single(e => e.GetProperty("type").GetString() == "tool_result");
            Assert.False(result.GetProperty("isError").GetBoolean(), result.GetProperty("text").GetString());
            Assert.Contains(".glb", result.GetProperty("text").GetString(), StringComparison.Ordinal);
            await f.Services.GetRequiredService<ModelGateway>().FlushAsync(default);
            Assert.Equal(2, (await BookedAsync(f, email)).Single(x => x.Item1 == "3d").Item2);
            Assert.Equal(0.10m, result.GetProperty("cost").GetDecimal());
        }
        finally
        {
            library.Delete(true);
        }
    }

    [Fact]
    public async Task A_3D_model_is_refined_from_its_picture_another_or_the_small_one_kept_and_the_refiner_never_makes_one()
    {
        var library = Directory.CreateTempSubdirectory("media-refine-");
        Make3dFiles(library, "triposg", "triposr", "detailgen3d");
        var server = new FakeSd();
        var studio = new FakeStudio();
        await using var f = app.Create(app.ConnectionStringFor("refine_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName },
            services => services.AddHttpClient(SdServer.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(MediaControl.Client).ConfigurePrimaryHttpMessageHandler(() => server)
                .Services.AddHttpClient(StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studio));
        try
        {
            var (b, _, _) = await PersonAsync(f);
            var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
            // None is added yet, though its files are there: nothing to refine with.
            Assert.Empty((await b.JsonAsync(await b.GetAsync("/api/media"))).GetProperty("refiners3d").EnumerateArray());
            // Named to come before every other: still never the one models are made with.
            await StatusAssert.Is(HttpStatusCode.Created, await admin.PostAsync("/api/admin/models/3d", new { name = "A-Refiner", engine = "detailgen3d", folder = "studio/detailgen3d" }));
            await StatusAssert.Is(HttpStatusCode.Conflict, await admin.PostAsync("/api/admin/models/3d/A-Refiner/default"));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.Http.PatchAsJsonAsync("/api/admin/models/3d/A-Refiner", new { engine = "triposg" }));
            var config = await b.JsonAsync(await b.GetAsync("/api/media"));
            Assert.Equal(["A-Refiner"], config.GetProperty("refiners3d").EnumerateArray().Select(m => m.GetProperty("name").GetString()));
            Assert.Equal(["TripoSG", "TripoSR"], config.GetProperty("models3d").EnumerateArray().Select(m => m.GetProperty("name").GetString()));

            async Task<Guid> PictureAsync(byte shade)
            {
                using var form = new MultipartFormDataContent { { new ByteArrayContent(Png.Encode(Solid(100, 100, shade, 9, 9))) { Headers = { ContentType = new("image/png") } }, "file", $"p{shade}.png" } };
                var attachment = (await b.JsonAsync(await b.Http.PostAsync(new Uri("/api/chat/attachments", UriKind.Relative), form))).GetProperty("id").GetGuid();
                return (await b.JsonAsync(await b.PostAsync("/api/media/items", new { attachmentId = attachment }))).GetProperty("id").GetGuid();
            }
            async Task<Guid> MadeAsync(object request) => (await DoneAsync(f, b, request)).GetProperty("items")[0].GetGuid();
            var (own, other) = (await PictureAsync(10), await PictureAsync(200));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "refine3d" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "refine3d", sourceId = own }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "model3d", sourceId = own, model = "A-Refiner" }));
            var shape = await MadeAsync( new { action = "model3d", sourceId = own });
            Assert.Equal("triposg", studio.Asked.Last(a => a.Path == "/v1/3d").Body!["engine"]!.ToString());
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "refine3d", sourceId = shape, model = "TripoSG" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await b.PostAsync("/api/media/jobs", new { action = "refine3d", sourceId = shape, more = new[] { own, other } }));

            JsonNode Sent() => studio.Asked.Last(a => a.Path == "/v1/3d/refine").Body!;
            byte Shade() => Png.Decode(Convert.FromBase64String(Sent()["image"]!.GetValue<string>())).Rgba[0];
            // The model as it was made, and the picture it was made of.
            var finer = await MadeAsync( new { action = "refine3d", sourceId = shape, seed = 7 });
            Assert.StartsWith("glTF-fake", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(Sent()["glb"]!.GetValue<string>())), StringComparison.Ordinal);
            Assert.Equal(("detailgen3d", "studio/detailgen3d", 500_000, 7, (byte)10), (Sent()["engine"]!.ToString(), Sent()["folder"]!.ToString(), Sent()["faces"]!.GetValue<int>(), Sent()["seed"]!.GetValue<int>(), Shade()));
            // Refined again: still from the picture the first one was made of. Another picture, when one is chosen.
            await MadeAsync( new { action = "refine3d", sourceId = finer });
            Assert.Equal(10, Shade());
            await MadeAsync( new { action = "refine3d", sourceId = finer, more = new[] { other } });
            Assert.Equal(200, Shade());
            // One made from words keeps no picture but the small one it is shown with.
            var said = await MadeAsync( new { action = "model3d", prompt = "a mug" });
            await MadeAsync( new { action = "refine3d", sourceId = said });
            Assert.Equal([0xFF, 0xD8], Convert.FromBase64String(Sent()["image"]!.GetValue<string>())[..2]);
            var kept = (await b.JsonAsync(await b.GetAsync("/api/media/items?kind=model"))).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == finer);
            Assert.Equal(("refine3d", "A-Refiner", shape), (kept.GetProperty("action").GetString(), kept.GetProperty("model").GetString(), kept.GetProperty("parentId").GetGuid()));

            // An admin's test sends it a real model file: twelve bytes that say so, and its whole length.
            Assert.True((await admin.JsonAsync(await admin.PostAsync("/api/admin/models/3d/A-Refiner/test"))).GetProperty("ok").GetBoolean());
            var ball = Convert.FromBase64String(Sent()["glb"]!.GetValue<string>());
            Assert.Equal(("glTF", ball.Length), (System.Text.Encoding.ASCII.GetString(ball, 0, 4), BitConverter.ToInt32(ball, 8)));
            // The default taken out: it goes to the other that makes models, not to the refiner.
            await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.DeleteAsync(new Uri("/api/admin/models/3d/TripoSG", UriKind.Relative)));
            Assert.Equal(["TripoSR"], (await admin.JsonAsync(await admin.GetAsync("/api/admin/models/3d"))).GetProperty("models").EnumerateArray()
                .Where(m => m.GetProperty("isDefault").GetBoolean()).Select(m => m.GetProperty("name").GetString()));
        }
        finally
        {
            library.Delete(true);
        }
    }

    [Fact]
    public async Task An_upload_goes_into_the_studio_and_stays_the_persons_when_taken_out()
    {
        var (f, _, library) = await NewAppAsync();
        await using var _f = f;
        try
        {
            var (b, _, _) = await PersonAsync(f);
            using var form = new MultipartFormDataContent { { new ByteArrayContent(Png.Encode(Solid(100, 50, 9, 9, 9))) { Headers = { ContentType = new("image/png") } }, "file", "mine.png" } };
            var upload = await b.JsonAsync(await b.Http.PostAsync(new Uri("/api/chat/attachments", UriKind.Relative), form));
            var attachment = upload.GetProperty("id").GetGuid();
            var added = (await b.JsonAsync(await b.PostAsync("/api/media/items", new { attachmentId = attachment }))).GetProperty("id").GetGuid();
            Assert.Equal(added, (await b.JsonAsync(await b.PostAsync("/api/media/items", new { attachmentId = attachment }))).GetProperty("id").GetGuid());
            var item = await ItemAsync(b, added);
            Assert.Equal(("upload", 100, 50), (item.GetProperty("action").GetString(), item.GetProperty("width").GetInt32(), item.GetProperty("height").GetInt32()));
            await StatusAssert.Is(HttpStatusCode.NoContent, await b.Http.DeleteAsync(new Uri($"/api/media/items/{added}", UriKind.Relative)));
            await StatusAssert.Is(HttpStatusCode.OK, await b.GetAsync($"/api/chat/attachments/{attachment}/content"));
            await StatusAssert.Is(HttpStatusCode.NotFound, await b.PostAsync("/api/media/items", new { attachmentId = Guid.NewGuid() }));
        }
        finally
        {
            library.Delete(true);
        }
    }

    /// <summary>What the ledger booked for a person: each kind of call and how many.</summary>
    private static async Task<List<(string, int)>> BookedAsync(WebApplicationFactory<Program> f, string email)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<Llm.Core.Data.AppDbContext>().GatewayRequests.AsNoTracking().Where(r => r.Person == email)
            .GroupBy(r => r.Call).Select(g => new { g.Key, Count = g.Count() }).OrderBy(g => g.Key).ToListAsync();
        return [.. rows.Select(r => (r.Key, r.Count))];
    }
}
