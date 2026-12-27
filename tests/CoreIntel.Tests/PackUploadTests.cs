// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Text.Json.Nodes;
using CoreIntel.Indexing;
using CoreIntel.Packs;
using CoreIntel.Packs.Sources;
using Microsoft.Data.Sqlite;

namespace CoreIntel.Tests;

/// <summary>Packs from the browser: staged, read, compared with what is installed, installed only for the ones chosen.</summary>
[Collection("process-state")]
public class PackUploadTests
{
    static string Build(string dir, string file, string version)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "packfixtures", "web");
        var path = Path.Combine(dir, file);
        PackBuilder.BuildPack(new WebDocs(), root, path, version, FakeEmbedder.Embed, sourceCommit: version, log: TextWriter.Null);
        return path;
    }

    static string Send(string packs, string? id, string name, byte[] bytes, long room = 1L << 30)
    {
        id ??= PackUploads.Begin(packs);
        PackUploads.AcceptAsync(packs, id, name, new MemoryStream(bytes), room).GetAwaiter().GetResult();
        return id;
    }

    static JsonObject Pack(JsonObject analysis, string file) => analysis["packs"]!.AsArray().OfType<JsonObject>().Single(p => p["file"]!.ToString() == file);

    [Fact]
    public void A_pack_is_read_compared_with_the_installed_one_and_installed_only_for_what_is_chosen()
    {
        using var dir = new TempDir();
        var packs = Path.Combine(dir.Path, "packs");
        var made = Path.Combine(dir.Path, "made");
        Directory.CreateDirectory(made);
        var v1 = Build(made, "web-1.kpack", "2026.11.5");
        var v2 = Build(made, "web-2.kpack", "2026.11.12");

        // New: nothing of its name is installed.
        var id = Send(packs, null, "web.kpack", File.ReadAllBytes(v2));
        var seen = PackUploads.Analyse(packs, id);
        Assert.Equal("pack", seen["kind"]!.ToString());
        var item = Pack(seen, "web.kpack");
        Assert.Equal("new", item["change"]!.ToString());
        Assert.Equal("web", item["name"]!.ToString());
        Assert.Equal("2026.11.12", item["version"]!.ToString());
        Assert.True(item["pages"]!.GetValue<long>() > 0);
        Assert.False(item["blocked"]!.GetValue<bool>());
        Assert.Empty(Directory.EnumerateFiles(packs, "*.kpack"));
        var done = PackUploads.Apply(packs, id, ["web"], false, false);
        Assert.Equal("new", done[0]!["change"]!.ToString());
        Assert.Equal("2026.11.12", Registry.ListInstalled(packs).Single().Version);
        PackUploads.Discard(packs, id);
        Assert.False(Directory.Exists(PackUploads.Folder(packs, id)));

        // The same file again: the same. An older week: held back until said yes to. A newer one: newer.
        var same = Pack(PackUploads.Analyse(packs, Send(packs, null, "again.kpack", File.ReadAllBytes(v2))), "again.kpack");
        Assert.Equal("same", same["change"]!.ToString());
        var oldId = Send(packs, null, "old.kpack", File.ReadAllBytes(v1));
        var old = Pack(PackUploads.Analyse(packs, oldId), "old.kpack");
        Assert.Equal("older", old["change"]!.ToString());
        Assert.True(old["blocked"]!.GetValue<bool>());
        Assert.Equal("2026.11.12", old["installed_version"]!.ToString());
        Assert.Throws<RegistryError>(() => PackUploads.Apply(packs, oldId, ["web"], false, false));
        Assert.Equal("2026.11.12", Registry.ListInstalled(packs).Single().Version);
        PackUploads.Apply(packs, oldId, ["web"], allowOlder: true, false);
        Assert.Equal("2026.11.5", Registry.ListInstalled(packs).Single().Version);
        var newer = Pack(PackUploads.Analyse(packs, Send(packs, null, "new.kpack", File.ReadAllBytes(v2))), "new.kpack");
        Assert.Equal("newer", newer["change"]!.ToString());
        Assert.False(newer["blocked"]!.GetValue<bool>());
    }

    [Fact]
    public void A_zip_of_packs_with_its_checksums_is_unpacked_and_a_damaged_pack_is_held_back()
    {
        using var dir = new TempDir();
        var packs = Path.Combine(dir.Path, "packs");
        var made = Path.Combine(dir.Path, "made");
        Directory.CreateDirectory(made);
        var good = Build(made, "web.kpack", "2026.11.12");
        var bytes = File.ReadAllBytes(good);
        var zipPath = Path.Combine(dir.Path, "bundle.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(good, "release/web.kpack");
            // A path out of the folder is never used as one; what is not a pack, a checksum list or an index is left out.
            using (var w = new StreamWriter(zip.CreateEntry("../../evil.kpack").Open())) w.Write("x");
            using (var w = new StreamWriter(zip.CreateEntry("notes.txt").Open())) w.Write("hello");
            using (var w = new StreamWriter(zip.CreateEntry("SHA256SUMS").Open())) w.Write($"{Registry.Sha256File(good)}  web.kpack\n{new string('a', 64)}  gone.kpack\n");
        }
        var id = Send(packs, null, "bundle.zip", File.ReadAllBytes(zipPath));
        var seen = PackUploads.Analyse(packs, id);
        Assert.Equal("ok", Pack(seen, "web.kpack")["checksum"]!.ToString());
        Assert.Contains(seen["warnings"]!.AsArray(), w => w!.ToString().Contains("gone.kpack", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(dir.Path, "evil.kpack")));
        Assert.DoesNotContain(Directory.EnumerateFiles(PackUploads.Folder(packs, id)), f => f.EndsWith("notes.txt", StringComparison.Ordinal));
        PackUploads.Apply(packs, id, ["web"], false, false);
        Assert.Single(Registry.ListInstalled(packs));

        // Its checksum is not the one listed: held back, and not installable by saying yes to something else.
        var bad = Send(packs, null, "web.kpack", [.. bytes.Take(bytes.Length - 1), (byte)(bytes[^1] ^ 1)]);
        Send(packs, bad, "SHA256SUMS", System.Text.Encoding.UTF8.GetBytes($"{Registry.Sha256File(good)}  web.kpack\n"));
        var damaged = Pack(PackUploads.Analyse(packs, bad), "web.kpack");
        Assert.Equal("mismatch", damaged["checksum"]!.ToString());
        Assert.True(damaged["blocked"]!.GetValue<bool>());
        Assert.Throws<RegistryError>(() => PackUploads.Apply(packs, bad, ["web"], true, true));
    }

    [Fact]
    public void An_index_lists_the_checksums_and_a_file_that_is_not_a_pack_or_is_too_big_is_refused()
    {
        using var dir = new TempDir();
        var packs = Path.Combine(dir.Path, "packs");
        var made = Path.Combine(dir.Path, "made");
        Directory.CreateDirectory(made);
        var good = Build(made, "web.kpack", "1.0");
        var index = new JsonObject { ["schema"] = 1, ["packs"] = new JsonArray(new JsonObject { ["name"] = "web", ["url"] = "https://example.test/releases/web.kpack", ["sha256"] = Registry.Sha256File(good) }) };
        var id = Send(packs, null, "web.kpack", File.ReadAllBytes(good));
        Send(packs, id, "index.json", System.Text.Encoding.UTF8.GetBytes(index.ToJsonString()));
        Assert.Equal("ok", Pack(PackUploads.Analyse(packs, id), "web.kpack")["checksum"]!.ToString());

        var junk = Pack(PackUploads.Analyse(packs, Send(packs, null, "junk.kpack", "not a pack at all"u8.ToArray())), "junk.kpack");
        Assert.Equal("unreadable", junk["change"]!.ToString());
        Assert.True(junk["blocked"]!.GetValue<bool>());
        var big = Assert.Throws<RegistryError>(() => Send(packs, null, "big.kpack", new byte[2048], room: 1024));
        Assert.StartsWith("too big", big.Message, StringComparison.Ordinal);
        Assert.Throws<RegistryError>(() => Send(packs, null, "x y?.kpack", [1]));
        Assert.Throws<RegistryError>(() => PackUploads.Analyse(packs, "../etc"));
        Assert.Throws<RegistryError>(() => Send(packs, null, "empty.kpack", []));
    }

    [Fact]
    public void A_pack_with_far_fewer_pages_than_the_installed_one_needs_a_yes()
    {
        using var dir = new TempDir();
        var packs = Path.Combine(dir.Path, "packs");
        var made = Path.Combine(dir.Path, "made");
        Directory.CreateDirectory(made);
        var full = Build(made, "full.kpack", "1.0");
        var thin = Build(made, "thin.kpack", "2.0");
        using (var conn = PackFormat.OpenPackWritable(thin))
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM chunks WHERE doc_id > (SELECT MIN(id) FROM docs); DELETE FROM api_symbols WHERE doc_id > (SELECT MIN(id) FROM docs); DELETE FROM docs WHERE id > (SELECT MIN(id) FROM docs)";
            cmd.ExecuteNonQuery();
        }
        Registry.Install(full, packs);
        Assert.True(Registry.PageCount(full) > 2);
        var id = Send(packs, null, "thin.kpack", File.ReadAllBytes(thin));
        var item = Pack(PackUploads.Analyse(packs, id), "thin.kpack");
        Assert.Equal("fewer-pages", item["change"]!.ToString());
        Assert.Throws<RegistryError>(() => PackUploads.Apply(packs, id, ["web"], allowOlder: true, allowFewerPages: false));
        PackUploads.Apply(packs, id, ["web"], false, allowFewerPages: true);
        Assert.Equal("2.0", Registry.ListInstalled(packs).Single().Version);
    }
}
