// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CoreIntel.Util;

namespace CoreIntel.Packs;

/// <summary>
/// Packs brought from the browser: a .kpack, a zip of packs (with the SHA256SUMS and index.json a release lists them in), or those
/// files one by one. They are staged in the packs folder (never searched there), read for what they are, compared with what is
/// installed (new, newer, the same, older), and only then installed through <see cref="Registry.Install"/>, the same code
/// that installs from a link. An upload that is not applied is taken away after a day.
/// </summary>
public static partial class PackUploads
{
    public const string FolderName = ".uploads";
    /// <summary>The most a zip may hold: entries, and bytes in all (a zip of packs is not a bomb).</summary>
    public const int MostEntries = 500;
    const long SmallFile = 8L << 20;
    /// <summary>A pack with fewer than this share of the pages of the installed one is held back unless the person says so.</summary>
    public const double FewerPagesBelow = 0.5;
    static readonly TimeSpan Keeps = TimeSpan.FromDays(1);

    [GeneratedRegex(@"^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Hex64();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._ +()-]{0,199}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeName();
    [GeneratedRegex(@"^[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex UploadId();

    public static string Folder(string packsDir, string id) => Path.Combine(packsDir, FolderName, id);

    public static bool ValidId(string id) => UploadId().IsMatch(id ?? "");

    /// <summary>A new upload's id, its folder made; older ones nobody applied are taken away first.</summary>
    public static string Begin(string packsDir)
    {
        Sweep(packsDir);
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(Folder(packsDir, id));
        return id;
    }

    static void Sweep(string packsDir)
    {
        var root = Path.Combine(packsDir, FolderName);
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > Keeps) Directory.Delete(dir, recursive: true);
            }
            catch (IOException) { }
        }
    }

    /// <summary>
    /// Takes one uploaded file into the upload: a pack, the checksums or the index as they are, a zip unpacked to the files it
    /// holds of those kinds. <paramref name="room"/> is what the upload may still take, in bytes. Returns the names kept.
    /// </summary>
    public static async Task<List<string>> AcceptAsync(string packsDir, string id, string filename, Stream body, long room, CancellationToken ct = default)
    {
        if (!ValidId(id)) throw new RegistryError("no such upload");
        var dir = Folder(packsDir, id);
        if (!Directory.Exists(dir)) throw new RegistryError("no such upload (it may have been applied or taken away)");
        var name = Path.GetFileName((filename ?? "").Replace('\\', '/'));
        if (!SafeName().IsMatch(name)) throw new RegistryError($"the file name {PyStr.Repr(name)} is not one to keep: letters, digits and . _ - + ( ) only");
        var tmp = Path.Combine(dir, $".part-{Guid.NewGuid():N}");
        long size;
        try
        {
            await using (var dst = File.Create(tmp)) size = await CopyCappedAsync(body, dst, room, ct);
            if (size == 0) throw new RegistryError("the file is empty");
            var kept = new List<string>();
            if (IsZip(tmp))
            {
                kept.AddRange(Unzip(tmp, dir, room - size));
            }
            else
            {
                var final = Path.Combine(dir, name);
                if (File.Exists(final)) File.Delete(final);
                File.Move(tmp, final);
                tmp = "";
                kept.Add(name);
            }
            Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow);
            return kept;
        }
        finally
        {
            if (tmp.Length > 0) try { File.Delete(tmp); } catch (IOException) { }
        }
    }

    static async Task<long> CopyCappedAsync(Stream src, Stream dst, long room, CancellationToken ct)
    {
        var buffer = new byte[1 << 20];
        long total = 0;
        int n;
        while ((n = await src.ReadAsync(buffer, ct)) > 0)
        {
            total += n;
            if (total > room) throw new RegistryError($"too big: an upload takes {Math.Max(0, room) >> 20} MB at most (CORE_INTEL_PACK_UPLOAD_MAX_MB)");
            await dst.WriteAsync(buffer.AsMemory(0, n), ct);
        }
        return total;
    }

    /// <summary>A zip's entry copied with the same cap; the zip is a file here already, so its reading is not the request's.</summary>
    static long CopyCapped(Stream src, Stream dst, long room)
    {
        var buffer = new byte[1 << 20];
        long total = 0;
        int n;
        while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += n;
            if (total > room) throw new RegistryError($"too big: an upload takes {Math.Max(0, room) >> 20} MB at most (CORE_INTEL_PACK_UPLOAD_MAX_MB)");
            dst.Write(buffer, 0, n);
        }
        return total;
    }

    static bool IsZip(string path)
    {
        Span<byte> head = stackalloc byte[4];
        using var f = File.OpenRead(path);
        return f.Read(head) == 4 && head[0] == 0x50 && head[1] == 0x4B && head[2] == 3 && head[3] == 4;
    }

    static bool IsSqlite(string path)
    {
        Span<byte> head = stackalloc byte[15];
        using var f = File.OpenRead(path);
        return f.Read(head) == 15 && System.Text.Encoding.ASCII.GetString(head) == "SQLite format 3";
    }

    /// <summary>The packs, the checksums and the index of a zip, each by its base name (a path in it is never used); the rest is ignored.</summary>
    static List<string> Unzip(string zip, string dir, long room)
    {
        var kept = new List<string>();
        ZipArchive archive;
        try { archive = ZipFile.OpenRead(zip); }
        catch (InvalidDataException exc) { throw new RegistryError($"not a readable zip: {exc.Message}", exc); }
        using (archive)
        {
            if (archive.Entries.Count > MostEntries) throw new RegistryError($"a zip of more than {MostEntries} files is not a bundle of packs");
            foreach (var entry in archive.Entries)
            {
                var name = entry.Name;
                if (name.Length == 0 || !SafeName().IsMatch(name)) continue;
                var pack = name.EndsWith(Registry.PackSuffix, StringComparison.Ordinal);
                var small = name is "SHA256SUMS" or "index.json" or "sha256sums.txt";
                if (!pack && !small) continue;
                if (small && entry.Length > SmallFile) throw new RegistryError($"{name} is larger than {SmallFile >> 20} MB: not a list of packs");
                var target = Path.Combine(dir, name);
                using var src = entry.Open();
                // Counted as it is read: what a zip says of its entry's size is not trusted.
                using var dst = File.Create(target);
                room -= CopyCapped(src, dst, room);
                kept.Add(name);
            }
        }
        if (kept.Count == 0) throw new RegistryError("the zip holds no .kpack, no SHA256SUMS and no index.json");
        return kept;
    }

    /// <summary>What an upload holds, and what applying each pack would do to what is installed.</summary>
    public static JsonObject Analyse(string packsDir, string id)
    {
        if (!ValidId(id)) throw new RegistryError("no such upload");
        var dir = Folder(packsDir, id);
        if (!Directory.Exists(dir)) throw new RegistryError("no such upload (it may have been applied or taken away)");
        var warnings = new List<string>();
        var sums = new Dictionary<string, string>(StringComparer.Ordinal);
        var kinds = new JsonArray();
        var files = Directory.EnumerateFiles(dir).Where(f => !Path.GetFileName(f).StartsWith('.')).OrderBy(f => f, StringComparer.Ordinal).ToList();
        foreach (var f in files)
        {
            var name = Path.GetFileName(f);
            if (name.EndsWith(Registry.PackSuffix, StringComparison.Ordinal)) continue;
            var kind = ReadList(f, sums, warnings);
            kinds.Add(new JsonObject { ["file"] = name, ["kind"] = kind });
        }
        var installed = Registry.ListInstalled(packsDir).GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var packs = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in files.Where(f => f.EndsWith(Registry.PackSuffix, StringComparison.Ordinal)))
        {
            var file = Path.GetFileName(f);
            var item = new JsonObject { ["file"] = file, ["size_bytes"] = new FileInfo(f).Length };
            var digest = Registry.Sha256File(f);
            item["sha256"] = digest;
            item["checksum"] = !sums.TryGetValue(file, out var want) ? "none" : want == digest ? "ok" : "mismatch";
            if (!IsSqlite(f))
            {
                item["change"] = "unreadable";
                item["reason"] = "not a pack (not a SQLite file)";
                item["blocked"] = true;
                packs.Add(item);
                continue;
            }
            InstalledPack pack;
            try { pack = Registry.Inspect(f); }
            catch (RegistryError exc)
            {
                item["change"] = "unreadable";
                item["reason"] = exc.Message;
                item["blocked"] = true;
                packs.Add(item);
                continue;
            }
            var pages = Registry.PageCount(f);
            item["name"] = pack.Name;
            item["version"] = pack.Version;
            item["embedding_model"] = pack.EmbeddingModel;
            item["embedding_dim"] = pack.EmbeddingDim;
            item["license"] = pack.License;
            item["pages"] = pages;
            item["duplicate"] = !seen.Add(pack.Name);
            var (change, reason, blocked) = Judge(pack, pages, installed.GetValueOrDefault(pack.Name), digest, item);
            if (item["checksum"]!.ToString() == "mismatch") { change = "checksum-mismatch"; reason = "its checksum differs from the one listed: the file is damaged or was changed"; blocked = true; }
            if (item["duplicate"]!.GetValue<bool>()) { reason = "another file of this upload is the same pack"; blocked = true; }
            item["change"] = change;
            item["reason"] = reason;
            item["blocked"] = blocked;
            packs.Add(item);
        }
        foreach (var listed in sums.Keys.Where(k => k.EndsWith(Registry.PackSuffix, StringComparison.Ordinal) && !files.Any(f => Path.GetFileName(f) == k)))
            warnings.Add($"listed in the checksums but not uploaded: {listed}");
        var kind2 = packs.Count > 0 ? (files.Count(f => f.EndsWith(Registry.PackSuffix, StringComparison.Ordinal)) > 1 ? "bundle" : "pack") : kinds.Count > 0 ? "index" : "empty";
        if (packs.Count == 0) warnings.Add("no pack in this upload: send a .kpack or a zip of them");
        return new JsonObject { ["upload"] = id, ["kind"] = kind2, ["files"] = kinds, ["packs"] = packs, ["warnings"] = new JsonArray([.. warnings.Select(w => JsonValue.Create(w))]) };
    }

    /// <summary>What applying a pack would do, why not if it may not, and whether the person may say yes anyway (older, fewer pages).</summary>
    static (string Change, string Reason, bool Blocked) Judge(InstalledPack pack, long pages, InstalledPack? have, string digest, JsonObject item)
    {
        if (!pack.Compatible) return ("incompatible", pack.IncompatibleReason, true);
        // One installed that cannot be read (or whose library file is gone) is replaced as if it were not there.
        if (have is null || have.EmbeddingModel.Length == 0) return ("new", have is null ? "" : "replaces an installed pack that cannot be read", false);
        item["installed_version"] = have.Version;
        item["installed_pages"] = Registry.PageCount(have.Path);
        var order = string.CompareOrdinal(Registry.VersionKey(pack.Version), Registry.VersionKey(have.Version));
        var samePack = File.Exists(have.Path) && Registry.Sha256File(have.Path) == digest;
        if (order == 0 && samePack) return ("same", "already installed, identical", false);
        if (order < 0) return ("older", $"older than the installed {have.Version}: replacing it needs your yes", true);
        var before = item["installed_pages"]!.GetValue<long>();
        if (before > 0 && pages < before * FewerPagesBelow)
            return ("fewer-pages", $"{pages} pages where {before} are installed: replacing it needs your yes", true);
        return (order == 0 ? "same-version" : "newer", order == 0 ? "the version is the same but the content differs" : "", false);
    }

    /// <summary>A SHA256SUMS (lines "hash  file") or an index.json (what Registry.WriteIndex writes): their checksums taken by file name.</summary>
    static string ReadList(string path, Dictionary<string, string> sums, List<string> warnings)
    {
        var name = Path.GetFileName(path);
        string text;
        try { text = File.ReadAllText(path); }
        catch (IOException) { return "unreadable"; }
        if (text.Length > 0 && text[0] == '{')
        {
            try
            {
                var index = JsonNode.Parse(text) as JsonObject;
                foreach (var e in index?["packs"] as JsonArray ?? [])
                {
                    var url = e?["url"]?.ToString() ?? "";
                    var file = Path.GetFileName(url.Split('?')[0]);
                    var sha = (e?["sha256"]?.ToString() ?? "").ToLowerInvariant();
                    if (file.Length > 0 && Hex64().IsMatch(sha)) sums[file] = sha;
                }
                return "index";
            }
            catch (JsonException) { warnings.Add($"{name} is not a readable index"); return "unreadable"; }
        }
        var any = false;
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) continue;
            var hash = parts[0].ToLowerInvariant();
            var file = Path.GetFileName(parts[1].TrimStart('*').Trim());
            if (!Hex64().IsMatch(hash) || file.Length == 0) continue;
            sums[file] = hash;
            any = true;
        }
        if (!any) warnings.Add($"{name} is neither a SHA256SUMS nor an index.json: ignored");
        return any ? "checksums" : "unreadable";
    }

    /// <summary>
    /// Installs the packs of an upload the person chose, by name: each through <see cref="Registry.Install"/> with its checksum
    /// where one was listed. A blocked pack is installed only for what the person said yes to. Returns what each did.
    /// </summary>
    public static JsonArray Apply(string packsDir, string id, IReadOnlyCollection<string> names, bool allowOlder, bool allowFewerPages)
    {
        var analysis = Analyse(packsDir, id);
        var dir = Folder(packsDir, id);
        var done = new JsonArray();
        foreach (var item in analysis["packs"]!.AsArray().OfType<JsonObject>())
        {
            var name = item["name"]?.ToString();
            if (name is null || !names.Contains(name, StringComparer.Ordinal)) continue;
            var change = item["change"]!.ToString();
            var allowed = !item["blocked"]!.GetValue<bool>() || (change == "older" && allowOlder && !item["duplicate"]!.GetValue<bool>()) || (change == "fewer-pages" && allowFewerPages);
            if (!allowed) throw new RegistryError($"{name} is held back: {item["reason"]}");
            var file = item["file"]!.ToString();
            var expect = item["checksum"]!.ToString() == "ok" ? item["sha256"]!.ToString() : null;
            var pack = Registry.Install(Path.Combine(dir, file), packsDir, expect);
            done.Add(new JsonObject { ["name"] = pack.Name, ["version"] = pack.Version, ["change"] = change, ["from"] = item["installed_version"]?.DeepClone() });
        }
        if (done.Count == 0) throw new RegistryError("none of the chosen packs is in this upload");
        return done;
    }

    public static void Discard(string packsDir, string id)
    {
        if (!ValidId(id)) return;
        var dir = Folder(packsDir, id);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }
}
