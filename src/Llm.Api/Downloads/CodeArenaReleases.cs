// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace Llm.Api.Downloads;

/// <summary>One system's build of a release: the program Code Arena replaces itself with, and the package people install first.</summary>
public sealed record CodeArenaFile(string Rid, long Size, string Sha256, long? IdeSize, string? IdeSha256, string Package, long PackageSize, string PackageSha256);

/// <summary>Who signed a version's builds, and until when the certificate holds.</summary>
public sealed record CodeArenaSignature(string Signer, string Issuer, DateTimeOffset Expires);

public sealed record CodeArenaRelease(string Version, bool Published, DateTimeOffset Added, IReadOnlyList<CodeArenaFile> Builds);

public sealed class CodeArenaReleaseException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// The Code Arena versions this Arena holds, as folders of one directory (CodeArena:Directory, the code-arena volume):
/// VERSION/RID/{the program, its launcher, the release package, build.json}, and "published" naming the version clients are offered.
/// </summary>
public sealed partial class CodeArenaReleases(IConfiguration config, TimeProvider clock) : IDisposable
{
    /// <summary>A release package is about 30 MB; a build that grew tenfold still fits.</summary>
    public const long MostPackage = 512L * 1024 * 1024;

    /// <summary>The systems Code Arena's releases are built for, as their packages and its updater name them.</summary>
    public static readonly (string Rid, string System)[] Systems =
    [
        ("linux-x64", "Linux (x64)"), ("linux-x64-static", "Linux (x64, static)"), ("linux-arm64", "Linux (ARM64)"), ("linux-arm64-static", "Linux (ARM64, static)"),
        ("osx-arm64", "macOS (Apple silicon)"), ("osx-x64", "macOS (Intel)"), ("win-x64", "Windows (x64)"), ("win-arm64", "Windows (ARM64)"),
    ];

    [GeneratedRegex(@"^code-arena-(\d{1,4}\.\d{1,4}\.\d{1,4}(?:-[0-9A-Za-z.]{1,32})?)-(linux-x64-static|linux-x64|linux-arm64-static|linux-arm64|osx-arm64|osx-x64|win-x64|win-arm64)\.(tar\.gz|zip)$")]
    private static partial Regex PackageName();

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}(?:-[0-9A-Za-z.]{1,32})?$")]
    private static partial Regex VersionName();

    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    public string Root => config["CodeArena:Directory"] is { Length: > 0 } d ? d : "/code-arena";

    private sealed record Build(CodeArenaFile File, DateTimeOffset Added);

    /// <summary>CodeArena:SignatureDirectory: what scripts/sign-code-arena.sh wrote on the host, mounted read only.</summary>
    public string SignatureRoot => config["CodeArena:SignatureDirectory"] is { Length: > 0 } d ? d : "/code-arena-signature";

    /// <summary>Whether this Arena signs its builds: the host put its certificate there, which the app cannot.</summary>
    public bool Signing => File.Exists(Path.Combine(SignatureRoot, "code-signing.crt"));

    /// <summary>A file of a version's signature (SHA256SUMS, SHA256SUMS.sig, code-signing.crt), or null.</summary>
    public string? SignatureFile(string version, string name) =>
        VersionName().IsMatch(version) && Path.Combine(SignatureRoot, version, name) is var f && File.Exists(f) ? f : null;

    /// <summary>
    /// The builds of a version that its signed list holds as they are (the program, and the launcher when there is one), and
    /// who signed; nothing when the list is missing or its signature does not hold for its certificate.
    /// </summary>
    public (IReadOnlyList<CodeArenaFile> Builds, CodeArenaSignature? By) Covered(CodeArenaRelease release)
    {
        if (SignatureFile(release.Version, "SHA256SUMS") is not { } list || SignatureFile(release.Version, "SHA256SUMS.sig") is not { } sig
            || SignatureFile(release.Version, "code-signing.crt") is not { } crt)
        {
            return ([], null);
        }
        try
        {
            var bytes = File.ReadAllBytes(list);
            using var cert = X509Certificate2.CreateFromPem(File.ReadAllText(crt));
            using var key = cert.GetRSAPublicKey();
            if (key is null || cert.NotAfter.ToUniversalTime() < clock.GetUtcNow() || !key.VerifyData(bytes, File.ReadAllBytes(sig), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            {
                return ([], null);
            }
            var lines = System.Text.Encoding.ASCII.GetString(bytes).Split('\n').ToHashSet(StringComparer.Ordinal);
            var covered = release.Builds.Where(b => lines.Contains($"{b.Sha256}  {b.Rid}/{Program(b.Rid)}")
                && (b.IdeSha256 is null || lines.Contains($"{b.IdeSha256}  {b.Rid}/{Launcher(b.Rid)}"))
                && lines.Contains($"{b.PackageSha256}  {b.Rid}/{b.Package}")).ToList();
            return (covered, covered.Count == 0 ? null : new(cert.GetNameInfo(X509NameType.SimpleName, false), cert.GetNameInfo(X509NameType.SimpleName, true), cert.NotAfter.ToUniversalTime()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            return ([], null);
        }
    }

    /// <summary>
    /// What Code Arena is offered: the published version. Where this Arena signs and the version has been signed, only its signed
    /// builds (a signature that does not hold, offers nothing); a version never signed is offered as it is, with no signature,
    /// which Code Arena then checks only against the SHA-256 this server lists.
    /// </summary>
    public (CodeArenaRelease Release, CodeArenaSignature? Signature)? Offered()
    {
        if (PublishedVersion() is not { } v || Get(v) is not { } release)
        {
            return null;
        }
        if (!Signing || SignatureFile(v, "SHA256SUMS") is null)
        {
            return (release, null);
        }
        var (builds, by) = Covered(release);
        return builds.Count == 0 ? null : (release with { Builds = builds }, by);
    }

    public string? PublishedVersion() => File.Exists(Path.Combine(Root, "published")) ? File.ReadAllText(Path.Combine(Root, "published")).Trim() is var v && VersionName().IsMatch(v) ? v : null : null;

    /// <summary>Every version held, the newest first.</summary>
    public List<CodeArenaRelease> All()
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }
        var published = PublishedVersion();
        return [.. Directory.EnumerateDirectories(Root).Select(Path.GetFileName).OfType<string>().Where(v => VersionName().IsMatch(v))
            .Select(v => Read(v, published)).OfType<CodeArenaRelease>().OrderByDescending(r => r.Version, Comparer<string>.Create(Compare))];
    }

    public CodeArenaRelease? Get(string version) => VersionName().IsMatch(version) ? Read(version, PublishedVersion()) : null;

    private CodeArenaRelease? Read(string version, string? published)
    {
        var folder = Path.Combine(Root, version);
        if (!Directory.Exists(folder))
        {
            return null;
        }
        var builds = Systems.Select(s => Path.Combine(folder, s.Rid, "build.json")).Where(File.Exists)
            .Select(f => System.Text.Json.JsonSerializer.Deserialize<Build>(File.ReadAllText(f))!).ToList();
        return builds.Count == 0 ? null : new(version, version == published, builds.Min(b => b.Added), [.. builds.Select(b => b.File)]);
    }

    /// <summary>x.y.z by number, a pre-release before its release: the order Code Arena itself compares versions in.</summary>
    public static int Compare(string? a, string? b)
    {
        static (Version Number, string Pre) Parse(string v) => v.Split('-', 2) is var p ? (Version.Parse(p[0]), p.Length > 1 ? p[1] : "") : default;
        var (x, y) = (Parse(a!), Parse(b!));
        var n = x.Number.CompareTo(y.Number);
        return n != 0 ? n : x.Pre == y.Pre ? 0 : x.Pre.Length == 0 ? 1 : y.Pre.Length == 0 ? -1 : string.CompareOrdinal(x.Pre, y.Pre);
    }

    /// <summary>A build's program, launcher ("ide") or package, or null when there is none.</summary>
    public string? PathOf(string version, string rid, string what)
    {
        var build = Get(version)?.Builds.FirstOrDefault(b => b.Rid == rid);
        if (build is null)
        {
            return null;
        }
        var folder = Path.Combine(Root, version, rid);
        return what switch
        {
            "program" => Path.Combine(folder, Program(rid)),
            "ide" => build.IdeSha256 is null ? null : Path.Combine(folder, Launcher(rid)),
            _ => Path.Combine(folder, build.Package),
        };
    }

    private static string Program(string rid) => rid.StartsWith("win-", StringComparison.Ordinal) ? "code-arena.exe" : "code-arena";

    private static string Launcher(string rid) => rid.StartsWith("win-", StringComparison.Ordinal) ? "code-arena-ide.exe" : "code-arena-ide";

    /// <summary>
    /// A release package (code-arena-VERSION-SYSTEM.tar.gz or .zip, as published) added to its version: its program and
    /// launcher taken out by name, nothing else of it written. A build of the published version is not replaced.
    /// </summary>
    public async Task<CodeArenaRelease> AddAsync(string name, Stream content, CancellationToken ct)
    {
        var m = PackageName().Match(name);
        if (!m.Success)
        {
            throw new CodeArenaReleaseException(400, "Upload a release package as it was published: code-arena-VERSION-SYSTEM.tar.gz (or .zip), SYSTEM one of " + string.Join(", ", Systems.Select(s => s.Rid)) + ".");
        }
        var (version, rid) = (m.Groups[1].Value, m.Groups[2].Value);
        var numbers = Version.Parse(version.Split('-')[0]);
        if ((numbers.Major, numbers.Minor).CompareTo((4, 1)) >= 0 && (numbers.Major, numbers.Minor).CompareTo((8, 2)) < 0)
        {
            throw new CodeArenaReleaseException(400, $"Code Arena does not take versions 4.1 to 8.1 from an Arena (they were the old client's): {version} would never be offered.");
        }
        Directory.CreateDirectory(Root);
        var work = Directory.CreateDirectory(Path.Combine(Root, ".upload-" + Guid.NewGuid().ToString("n"))).FullName;
        try
        {
            var package = Path.Combine(work, name);
            await using (var to = File.Create(package))
            {
                var chunk = new byte[1 << 16];
                long total = 0;
                int read;
                while ((read = await content.ReadAsync(chunk, ct)) > 0)
                {
                    if ((total += read) > MostPackage)
                    {
                        throw new CodeArenaReleaseException(413, $"A package is at most {MostPackage / 1024 / 1024} MB.");
                    }
                    await to.WriteAsync(chunk.AsMemory(0, read), ct);
                }
            }
            try
            {
                await ExtractAsync(package, work, [Program(rid), Launcher(rid)], ct);
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException or FormatException)
            {
                throw new CodeArenaReleaseException(400, $"{name} is not a whole {m.Groups[3].Value} archive.");
            }
            var program = Path.Combine(work, Program(rid));
            if (!File.Exists(program))
            {
                throw new CodeArenaReleaseException(400, $"{name} holds no {Program(rid)}.");
            }
            var ide = Path.Combine(work, Launcher(rid));
            var (size, sum) = await SumAsync(program, ct);
            var (packageSize, packageSum) = await SumAsync(package, ct);
            (long Size, string Sum)? launcher = File.Exists(ide) ? await SumAsync(ide, ct) : null;
            var build = new Build(new CodeArenaFile(rid, size, sum, launcher?.Size, launcher?.Sum, name, packageSize, packageSum), clock.GetUtcNow());
            await File.WriteAllTextAsync(Path.Combine(work, "build.json"), System.Text.Json.JsonSerializer.Serialize(build), ct);

            await _gate.WaitAsync(ct);
            try
            {
                var target = Path.Combine(Root, version, rid);
                if (Directory.Exists(target))
                {
                    if (PublishedVersion() == version)
                    {
                        throw new CodeArenaReleaseException(409, $"{version} is published and already has a {rid} build: what people were offered does not change under them. Publish another version first, or give this one a new number.");
                    }
                    Directory.Delete(target, recursive: true);
                }
                Directory.CreateDirectory(Path.Combine(Root, version));
                Directory.Move(work, target);
            }
            finally
            {
                _gate.Release();
            }
            return Get(version)!;
        }
        finally
        {
            if (Directory.Exists(work))
            {
                Directory.Delete(work, recursive: true);
            }
        }
    }

    /// <summary>The wanted files (at the archive's top, or in its one folder) written into <paramref name="into"/> under their own names.</summary>
    private static async Task ExtractAsync(string package, string into, string[] wanted, CancellationToken ct)
    {
        string? Wanted(string entry) => entry.Split('/') is { Length: <= 2 } parts && wanted.Contains(parts[^1]) ? parts[^1] : null;
        async Task WriteAsync(string name, Stream from)
        {
            await using var to = File.Create(Path.Combine(into, name));
            var chunk = new byte[1 << 16];
            long total = 0;
            int read;
            while ((read = await from.ReadAsync(chunk, ct)) > 0)
            {
                // A small archive can unpack to any size.
                if ((total += read) > MostPackage)
                {
                    throw new CodeArenaReleaseException(413, $"{name} unpacks to more than {MostPackage / 1024 / 1024} MB.");
                }
                await to.WriteAsync(chunk.AsMemory(0, read), ct);
            }
        }

        if (package.EndsWith(".zip", StringComparison.Ordinal))
        {
            using var zip = ZipFile.OpenRead(package);
            foreach (var entry in zip.Entries)
            {
                if (Wanted(entry.FullName) is { } name)
                {
                    await using var from = entry.Open();
                    await WriteAsync(name, from);
                }
            }
            return;
        }
        await using var file = File.OpenRead(package);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        await using var tar = new TarReader(gzip);
        while (await tar.GetNextEntryAsync(cancellationToken: ct) is { } entry)
        {
            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && entry.DataStream is { } data && Wanted(entry.Name) is { } name)
            {
                await WriteAsync(name, data);
            }
        }
    }

    private static async Task<(long Size, string Sum)> SumAsync(string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return (f.Length, Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct)));
    }

    /// <summary>The version clients are offered from now on; null: none (they are told this Arena serves no builds).</summary>
    public async Task PublishAsync(string? version, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var file = Path.Combine(Root, "published");
            if (version is null)
            {
                File.Delete(file);
                return;
            }
            var release = Get(version) ?? throw new CodeArenaReleaseException(404, $"There is no Code Arena {version} here.");
            // Signing is optional: a version that was never signed is published, and offered without a signature.
            await File.WriteAllTextAsync(file + ".new", version, ct);
            File.Move(file + ".new", file, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string version, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var release = Get(version) ?? throw new CodeArenaReleaseException(404, $"There is no Code Arena {version} here.");
            if (release.Published)
            {
                throw new CodeArenaReleaseException(409, $"{version} is the published version: publish another, or unpublish it, first.");
            }
            Directory.Delete(Path.Combine(Root, version), recursive: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
