// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Llm.Tests;

/// <summary>Arena as Code Arena's update server: packages uploaded, one version published, and what Code Arena asks and takes.</summary>
[Collection(nameof(AppCollection))]
public sealed class CodeArenaReleaseTests(AppFixture app) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("arena-releases-").FullName;

    private readonly string _signatures = Directory.CreateTempSubdirectory("arena-signatures-").FullName;

    public void Dispose()
    {
        Directory.Delete(_folder, recursive: true);
        Directory.Delete(_signatures, recursive: true);
    }

    private WebApplicationFactory<Program> NewApp() => app.Create(app.ConnectionStringFor("releases_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
        new Dictionary<string, string?> { ["CodeArena:Directory"] = _folder, ["CodeArena:SignatureDirectory"] = _signatures });

    private static byte[] TarGz(params (string Name, string Content)[] files)
    {
        var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip))
        {
            foreach (var (name, content) in files)
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)) });
            }
        }
        return bytes.ToArray();
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var to = zip.CreateEntry(name).Open();
                to.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return bytes.ToArray();
    }

    private static string Sha(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    private static Task<HttpResponseMessage> UploadAsync(TestBrowser b, string name, byte[] package)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/admin/code-arena/packages/" + name) { Content = new ByteArrayContent(package) };
        request.Headers.Add("X-Requested-With", "test");
        return b.Http.SendAsync(request);
    }

    [Fact]
    public async Task An_uploaded_and_published_version_is_what_Code_Arena_is_offered_and_takes()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var anyone = new TestBrowser(f);

        // Nothing published: Code Arena is told this Arena serves no builds (404).
        // A page asks without a 404 in its console.
        var none = await anyone.JsonAsync(await anyone.GetAsync("/api/downloads/code-arena/available"));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, none.GetProperty("version").ValueKind);
        Assert.Equal(0, none.GetProperty("builds").GetArrayLength());
        await StatusAssert.Is(HttpStatusCode.NotFound, await anyone.GetAsync("/api/downloads/code-arena"));

        await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, "code-arena-2.0.0-linux-x64.tar.gz",
            TarGz(("code-arena-2.0.0-linux-x64/code-arena", "the program"), ("code-arena-2.0.0-linux-x64/code-arena-ide", "the launcher"), ("code-arena-2.0.0-linux-x64/LICENSE", "MIT"))));
        await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, "code-arena-2.0.0-win-x64.zip", Zip(("code-arena-2.0.0-win-x64/code-arena.exe", "for windows"))));
        await StatusAssert.Is(HttpStatusCode.NotFound, await anyone.GetAsync("/api/downloads/code-arena"));

        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync("/api/admin/code-arena/published", new { version = "2.0.0" }));
        var feed = await anyone.JsonAsync(await anyone.GetAsync("/api/downloads/code-arena"));
        Assert.Equal("2.0.0", feed.GetProperty("version").GetString());
        var linux = feed.GetProperty("builds").EnumerateArray().Single(b => b.GetProperty("rid").GetString() == "linux-x64");
        Assert.Equal(Sha("the program"), linux.GetProperty("sha256").GetString());
        Assert.Equal("the program".Length, linux.GetProperty("size").GetInt64());
        Assert.Equal(Sha("the launcher"), linux.GetProperty("ide").GetProperty("sha256").GetString());
        Assert.Equal("the program", await (await anyone.GetAsync("/api/downloads/code-arena/linux-x64")).Content.ReadAsStringAsync());
        Assert.Equal("the launcher", await (await anyone.GetAsync("/api/downloads/code-arena/linux-x64/ide")).Content.ReadAsStringAsync());
        Assert.Equal("for windows", await (await anyone.GetAsync("/api/downloads/code-arena/win-x64")).Content.ReadAsStringAsync());
        await StatusAssert.Is(HttpStatusCode.OK, await anyone.GetAsync("/api/downloads/code-arena/linux-x64/package"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await anyone.GetAsync("/api/downloads/code-arena/osx-arm64"));

        // What was offered does not change under people, a new system may join it, and the published version stays.
        await StatusAssert.Is(HttpStatusCode.Conflict, await UploadAsync(admin, "code-arena-2.0.0-linux-x64.tar.gz", TarGz(("code-arena", "another"))));
        await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, "code-arena-2.0.0-osx-arm64.tar.gz", TarGz(("code-arena", "for mac"))));
        await StatusAssert.Is(HttpStatusCode.Conflict, await admin.Http.DeleteAsync("/api/admin/code-arena/versions/2.0.0"));

        await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, "code-arena-2.1.0-linux-x64.tar.gz", TarGz(("code-arena", "newer"))));
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync("/api/admin/code-arena/published", new { version = "2.1.0" }));
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync("/api/admin/code-arena/versions/2.0.0"));
        var held = await admin.JsonAsync(await admin.GetAsync("/api/admin/code-arena"));
        Assert.Equal(["2.1.0"], held.GetProperty("releases").EnumerateArray().Select(r => r.GetProperty("version").GetString()));

        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync("/api/admin/code-arena/published", new { version = (string?)null }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await anyone.GetAsync("/api/downloads/code-arena"));
    }

    [Fact]
    public async Task Only_a_release_package_is_taken_and_only_from_those_who_manage_settings()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);

        foreach (var (name, content) in new (string, byte[])[]
        {
            ("code-arena.tar.gz", TarGz(("code-arena", "x"))),
            ("code-arena-2.0.0-solaris-x64.tar.gz", TarGz(("code-arena", "x"))),
            ("code-arena-2.0.0-linux-x64.tar.gz", Encoding.UTF8.GetBytes("not an archive")),
            ("code-arena-2.0.0-linux-x64.tar.gz", TarGz(("LICENSE", "no program"))),
            ("code-arena-2.0.0-linux-x64.tar.gz", TarGz(("deep/inside/code-arena", "too deep"))),
            ("code-arena-8.0.0-linux-x64.tar.gz", TarGz(("code-arena", "the old client's number"))),
        })
        {
            await StatusAssert.Is(HttpStatusCode.BadRequest, await UploadAsync(admin, name, content));
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(_folder));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.PutAsync("/api/admin/code-arena/published", new { version = "2.0.0" }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.Http.DeleteAsync("/api/admin/code-arena/versions/.."));

        var name2 = "r" + Guid.NewGuid().ToString("N")[..10];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name2, email = $"{name2}@example.test" }));
        var person = await new TestBrowser(f).SignedInAsync(name2, made.GetProperty("password").GetString()!);
        await StatusAssert.Is(HttpStatusCode.Forbidden, await UploadAsync(person, "code-arena-2.0.0-linux-x64.tar.gz", TarGz(("code-arena", "x"))));
        await StatusAssert.Is(HttpStatusCode.Forbidden, await person.GetAsync("/api/admin/code-arena"));
    }

    /// <summary>What scripts/sign-code-arena.sh writes: the list, its signature and the certificate, for one version.</summary>
    private void Sign(string version, params string[] lines)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Code Arena (test)", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var list = Encoding.ASCII.GetBytes(string.Concat(lines.Select(l => l + "\n")));
        var folder = Directory.CreateDirectory(Path.Combine(_signatures, version)).FullName;
        File.WriteAllBytes(Path.Combine(folder, "SHA256SUMS"), list);
        File.WriteAllBytes(Path.Combine(folder, "SHA256SUMS.sig"), key.SignData(list, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        File.WriteAllText(Path.Combine(folder, "code-signing.crt"), cert.ExportCertificatePem());
        File.WriteAllText(Path.Combine(_signatures, "code-signing.crt"), cert.ExportCertificatePem());
    }

    [Fact]
    public async Task Where_this_Arena_signs_a_signed_version_is_offered_signed_and_one_never_signed_is_published_unsigned()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var anyone = new TestBrowser(f);
        var package = TarGz(("code-arena", "signed program"));
        var line = $"{Sha("signed program")}  linux-x64/code-arena";
        var packageLine = $"{Convert.ToHexStringLower(SHA256.HashData(package))}  linux-x64/code-arena-3.0.0-linux-x64.tar.gz";
        await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, "code-arena-3.0.0-linux-x64.tar.gz", package));

        // Another version's signature turns signing on: this one was never signed, and is published all the same, offered without a signature.
        Sign("1.0.0", "x  linux-x64/code-arena");
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync("/api/admin/code-arena/published", new { version = "3.0.0" }));
        var unsigned = await anyone.JsonAsync(await anyone.GetAsync("/api/downloads/code-arena"));
        Assert.Equal("3.0.0", unsigned.GetProperty("version").GetString());
        Assert.True(unsigned.GetProperty("signature").ValueKind is JsonValueKind.Null);
        await StatusAssert.Is(HttpStatusCode.OK, await anyone.GetAsync("/api/downloads/code-arena/linux-x64"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await anyone.GetAsync("/api/downloads/code-arena/SHA256SUMS"));

        Sign("3.0.0", line, packageLine);
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PutAsync("/api/admin/code-arena/published", new { version = "3.0.0" }));
        var feed = await anyone.JsonAsync(await anyone.GetAsync("/api/downloads/code-arena"));
        Assert.Equal("Code Arena (test)", feed.GetProperty("signature").GetProperty("signer").GetString());
        Assert.Contains(line, await (await anyone.GetAsync("/api/downloads/code-arena/SHA256SUMS")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.OK, await anyone.GetAsync("/api/downloads/code-arena/SHA256SUMS.sig"));
        await StatusAssert.Is(HttpStatusCode.OK, await anyone.GetAsync("/api/downloads/code-arena/code-signing.crt"));

        // A system added afterwards is not offered until it is signed too.
        await StatusAssert.Is(HttpStatusCode.OK, await UploadAsync(admin, "code-arena-3.0.0-osx-arm64.tar.gz", TarGz(("code-arena", "for mac"))));
        feed = await anyone.JsonAsync(await anyone.GetAsync("/api/downloads/code-arena"));
        Assert.Equal(["linux-x64"], feed.GetProperty("builds").EnumerateArray().Select(b => b.GetProperty("rid").GetString()));
        await StatusAssert.Is(HttpStatusCode.NotFound, await anyone.GetAsync("/api/downloads/code-arena/osx-arm64"));

        // A list changed after it was signed is no signature: nothing is offered.
        File.AppendAllText(Path.Combine(_signatures, "3.0.0", "SHA256SUMS"), "more\n");
        await StatusAssert.Is(HttpStatusCode.NotFound, await anyone.GetAsync("/api/downloads/code-arena"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await anyone.GetAsync("/api/downloads/code-arena/linux-x64"));
    }

    [Fact]
    public void Versions_are_ordered_as_Code_Arena_orders_them()
    {
        var versions = new List<string> { "1.10.0", "1.2.0", "2.0.0", "2.0.0-rc.1" };
        versions.Sort(Llm.Api.Downloads.CodeArenaReleases.Compare);
        Assert.Equal(["1.2.0", "1.10.0", "2.0.0-rc.1", "2.0.0"], versions);
    }
}
