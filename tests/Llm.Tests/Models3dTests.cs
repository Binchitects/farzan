// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Llm.Api.Gateway;
using Llm.Api.Media;
using Llm.Core.Data;
using Llm.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Llm.Tests;

/// <summary>The studio's 3D models as a library (Admin → Models → 3D models): added, tested, priced, made the default, and used by the studio.</summary>
[Collection(nameof(AppCollection))]
public sealed class Models3dTests(AppFixture app)
{
    private static JsonElement Row(JsonElement view, string name) => view.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("name").GetString() == name);

    [Fact]
    public async Task The_library_starts_with_the_two_models_the_studio_had_and_takes_more_with_their_price_a_default_and_a_test()
    {
        var library = Directory.CreateTempSubdirectory("models-3d-");
        MediaStudioTests.Make3dFiles(library, "triposg");
        var studio = new MediaStudioTests.FakeStudio();
        await using var f = app.Create(app.ConnectionStringFor("m3d_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Modules:imagegen"] = "true", ["Modules:studio"] = "true", ["Engine:LibraryDir"] = library.FullName, ["Gateway:KeyCacheSeconds"] = "0" },
            services => services.AddHttpClient(StudioServer.Client).ConfigurePrimaryHttpMessageHandler(() => studio));
        try
        {
            var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
            var view = await admin.JsonAsync(await admin.GetAsync("/api/admin/models/3d"));
            Assert.Equal("running", view.GetProperty("studio").GetString());
            // As the migration seeds them: TripoSG the default; TripoSR's files are not in the library, so it says so.
            Assert.Equal(["TripoSG", "TripoSR"], view.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()).Order());
            Assert.True(Row(view, "TripoSG").GetProperty("isDefault").GetBoolean());
            Assert.Empty(Row(view, "TripoSG").GetProperty("missing").EnumerateArray());
            Assert.NotEmpty(Row(view, "TripoSR").GetProperty("missing").EnumerateArray());

            // Not a model: an engine the studio has no code for, a folder out of studio/, a name taken, a negative price.
            await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/models/3d", new { name = "A", engine = "nope", folder = "studio/a" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/models/3d", new { name = "A", engine = "triposg", folder = "other/a" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/models/3d", new { name = "A", engine = "triposg", folder = "studio/../etc" }));
            await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/admin/models/3d", new { name = "A", engine = "triposg", folder = "studio/a", unitPrice = -1 }));
            await StatusAssert.Is(HttpStatusCode.Conflict, await admin.PostAsync("/api/admin/models/3d", new { name = "TripoSG", engine = "triposg", folder = "studio/a" }));

            // One more, with its own price and memory, over the same folder; it waits for files that are there.
            var added = await admin.PostAsync("/api/admin/models/3d", new { name = "Fine-Plus", engine = "triposg", folder = "studio/triposg", unitPrice = 0.5, gpuMb = 9000, seconds = 240 });
            await StatusAssert.Is(HttpStatusCode.Created, added);
            Assert.Equal(JsonValueKind.Null, (await admin.JsonAsync(added)).GetProperty("warning").ValueKind);
            var plus = Row(await admin.JsonAsync(await admin.GetAsync("/api/admin/models/3d")), "Fine-Plus");
            Assert.False(plus.GetProperty("isDefault").GetBoolean());
            Assert.Equal((0.5m, 9000), (plus.GetProperty("unitPrice").GetProperty("amount").GetDecimal(), plus.GetProperty("gpuMb").GetProperty("amount").GetInt32()));

            // At the gateway with its price; the others with Settings → Prices.
            var gateway = f.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
            var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = "p3d", email = "p3d@example.test" }));
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri("/v1/models", UriKind.Relative));
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", made.GetProperty("apiKey").GetString());
            var listed = JsonDocument.Parse(await (await gateway.SendAsync(req)).Content.ReadAsStringAsync()).RootElement.GetProperty("data").EnumerateArray()
                .ToDictionary(m => m.GetProperty("id").GetString()!);
            Assert.Equal(0.5m, decimal.Parse(listed["Fine-Plus"].GetProperty("pricing").GetProperty("model").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(0.1m, decimal.Parse(listed["TripoSG"].GetProperty("pricing").GetProperty("model").GetString()!, System.Globalization.CultureInfo.InvariantCulture));

            // The test needs the files; with them it asks the studio server for a small model by the model's engine, folder and memory.
            await StatusAssert.Is(HttpStatusCode.Conflict, await admin.PostAsync("/api/admin/models/3d/TripoSR/test"));
            var test = await admin.JsonAsync(await admin.PostAsync("/api/admin/models/3d/Fine-Plus/test"));
            Assert.True(test.GetProperty("ok").GetBoolean());
            Assert.Equal(4980, test.GetProperty("faces").GetInt32());
            var asked = studio.Asked.Single(a => a.Path == "/v1/3d").Body!;
            Assert.Equal(("triposg", "studio/triposg", 9000, 5000), (asked["engine"]!.ToString(), asked["folder"]!.ToString(), asked["gpu_mb"]!.GetValue<int>(), asked["faces"]!.GetValue<int>()));
            Assert.Equal(4980, Row(await admin.JsonAsync(await admin.GetAsync("/api/admin/models/3d")), "Fine-Plus").GetProperty("test").GetProperty("faces").GetInt32());

            // The default moves; removing the default hands it to the next by name; the files stay.
            await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync("/api/admin/models/3d/Fine-Plus/default"));
            Assert.Equal(["Fine-Plus"], (await admin.JsonAsync(await admin.GetAsync("/api/admin/models/3d"))).GetProperty("models").EnumerateArray()
                .Where(m => m.GetProperty("isDefault").GetBoolean()).Select(m => m.GetProperty("name").GetString()));
            await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.DeleteAsync(new Uri("/api/admin/models/3d/Fine-Plus", UriKind.Relative)));
            Assert.Equal(["TripoSG"], (await admin.JsonAsync(await admin.GetAsync("/api/admin/models/3d"))).GetProperty("models").EnumerateArray()
                .Where(m => m.GetProperty("isDefault").GetBoolean()).Select(m => m.GetProperty("name").GetString()));
            await StatusAssert.Is(HttpStatusCode.NotFound, await admin.Http.DeleteAsync(new Uri("/api/admin/models/3d/Fine-Plus", UriKind.Relative)));
            Assert.True(File.Exists(Path.Combine(library.FullName, "studio", "triposg", "model_index.json")));
        }
        finally
        {
            library.Delete(true);
        }
    }

    [Fact]
    public async Task A_stack_with_3D_models_made_before_the_library_keeps_their_names_and_gets_the_two_models()
    {
        var cs = app.ConnectionStringFor("v812_" + Guid.NewGuid().ToString("N")[..8]);
        var options = new DbContextOptionsBuilder<AppDbContext>();
        options.UseNpgsql(cs);
        options.UseOpenIddict<Guid>();
        await using var db = new AppDbContext(options.Options);
        var all = db.Database.GetMigrations().ToList();
        var before = all[all.FindIndex(m => m.EndsWith("_Model3dLibrary", StringComparison.Ordinal)) - 1];
        await db.GetService<IMigrator>().MigrateAsync(before);

        var (person, job) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await V61MigrationTests.InsertAsync(conn, "AspNetUsers", new() { ["Id"] = person, ["UserName"] = "kim", ["NormalizedUserName"] = "KIM" });
            // A 3D model made with TripoSR, before the library: its job names it.
            await V61MigrationTests.InsertAsync(conn, "media_jobs", new() { ["Id"] = job, ["OwnerId"] = person, ["Action"] = "model3d", ["Model"] = "TripoSR" });
        }
        await db.Database.MigrateAsync();

        var rows = await db.Models3d.AsNoTracking().OrderBy(m => m.Name).ToListAsync();
        Assert.Equal([("TripoSG", "triposg", "studio/triposg", true), ("TripoSR", "triposr", "studio/triposr", false)], rows.Select(m => (m.Name, m.Engine, m.Folder, m.IsDefault)));
        // The job still names a model of the library, so asking for it again runs the same weights.
        Assert.Equal("TripoSR", (await db.MediaJobs.AsNoTracking().SingleAsync(j => j.Id == job)).Model);
        Assert.Contains(rows, m => m.Name == "TripoSR");
    }
}
