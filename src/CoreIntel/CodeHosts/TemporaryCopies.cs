// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using CoreIntel.Configuration;
using CoreIntel.Indexing;
using CoreIntel.Util;
using Networking;

namespace CoreIntel.CodeHosts;

/// <summary>A copy that could not be made, in words for the person.</summary>
public sealed class CopyRefused(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Copies of repositories core-intel keeps no mirror of, for as long as one code review reads them: GitHub's and Gitea's,
/// with the person's own token, and any public one by its https address. Each is its person's alone, outside the mirrors,
/// shallow at the commit asked where the host allows (or with its history, when a change report reads that), and deleted when the review ends; one left behind goes after
/// <see cref="UnusedFor"/>, and every one when the server starts.
///
/// What a person types is not trusted: https only, no name or password in the address, and only public addresses, looked up
/// here, checked at every redirect, and then the only ones git may connect to. git follows no redirect itself, speaks no other
/// protocol, and reads none of the machine's settings. A token goes only to its own host, through askpass.
/// </summary>
public sealed class TemporaryCopies : IDisposable
{
    /// <summary>The most one copy may take on the disk, and all of them together.</summary>
    public const long MostBytes = 2L * 1024 * 1024 * 1024;
    public const long MostBytesTogether = 20L * 1024 * 1024 * 1024;
    /// <summary>The longest making one may take.</summary>
    public static readonly TimeSpan MostTime = TimeSpan.FromMinutes(10);
    /// <summary>The copies one person may have: as many as a review reads.</summary>
    public const int MostEach = 20;
    public static readonly TimeSpan UnusedFor = TimeSpan.FromHours(6);
    const int MostRedirects = 5;
    const string UploadPack = "/info/refs?service=git-upload-pack";

    /// <summary>A copy: where it is, whose, its default branch, and whether it is shallow (without its history).</summary>
    public sealed class Copy
    {
        internal Copy(string path, string project) => (Path, Project) = (path, project);

        public string Path { get; }
        public string Project { get; }
        public string DefaultBranch { get; internal set; } = "main";
        public bool Shallow { get; internal set; }
        internal DateTimeOffset UsedAt { get; set; }
        internal object Gate { get; } = new();
        internal bool Gone { get; set; }
        /// <summary>A ref of it was copied in full once.</summary>
        internal bool Made { get; set; }
        /// <summary>How long the call filling it has taken: its git commands share the one limit.</summary>
        internal Stopwatch Taking { get; } = new();
    }

    readonly IndexConfig _index;
    readonly TimeProvider _clock;
    readonly ConcurrentDictionary<(long User, string Project), Copy> _copies = new();
    readonly ITimer _sweep;

    public TemporaryCopies(IndexConfig index, TimeProvider? clock = null)
    {
        _index = index;
        _clock = clock ?? TimeProvider.System;
        _sweep = _clock.CreateTimer(_ => Sweep(), null, TimeSpan.FromMinutes(30), TimeSpan.FromMinutes(30));
    }

    string Folder => System.IO.Path.Combine(_index.DataDir, "temporary");

    /// <summary>
    /// For tests alone, which have no network: a repository's address as a folder holding it, read with git's file transport.
    /// Never set by anything but a test: null here, and there is no setting for it.
    /// </summary>
    internal Func<Uri, string?>? LocalForTests { get; set; }
    /// <summary>The names' addresses, and what answers the look for redirects: a test gives its own.</summary>
    internal Func<string, IPAddress[]> Lookup { get; set; } = Dns.GetHostAddresses;
    internal HttpMessageHandler? HandlerForTests { get; set; }
    internal long Most { get; set; } = MostBytes;
    internal TimeSpan Time { get; set; } = MostTime;

    static string Key(string project) => project.ToLowerInvariant();

    /// <summary>The person's copy of a repository while there is one; null: none.</summary>
    public Copy? Find(long user, string project)
    {
        if (!_copies.TryGetValue((user, Key(project)), out var copy)) return null;
        copy.UsedAt = _clock.GetUtcNow();
        return copy;
    }

    // --- what may be copied ------------------------------------------------------------------

    /// <summary>Whether a project is named by its address rather than a path on a code host.</summary>
    public static bool IsAddress(string project) => project.Contains("://", StringComparison.Ordinal);

    /// <summary>The address, when it is one a person may give: https, without a name or a password, naming a repository. Its numbers are checked where it is opened.</summary>
    public static Uri Address(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
            throw new CopyRefused("A repository's address starts with https:// (no other way is taken).");
        if (url.UserInfo.Length > 0 || address.Contains('@', StringComparison.Ordinal))
            throw new CopyRefused("Leave the name and password out of a repository's address.");
        if (url.Query.Length > 0 || url.Fragment.Length > 0 || url.AbsolutePath.Trim('/').Length == 0)
            throw new CopyRefused("A repository's address is https://host/owner/repository, with nothing after it.");
        return url;
    }

    /// <summary>The host's addresses, every one of them public; one that is not refuses them all, so a name cannot hold a private one among others.</summary>
    IPAddress[] Public(Uri url)
    {
        var host = url.IdnHost.Trim('[', ']');
        IPAddress[] found;
        try { found = IPAddress.TryParse(host, out var ip) ? [ip] : Lookup(host); }
        catch (Exception exc) when (exc is SocketException or ArgumentException) { throw new CopyRefused($"{host} could not be found.", exc); }
        if (found.Length == 0) throw new CopyRefused($"{host} could not be found.");
        return found.All(PublicAddress.Is) ? found : throw new CopyRefused($"{host} is an address of this machine or a private network: only public ones are copied from.");
    }

    /// <summary>
    /// Where the repository is in the end, and its addresses there: each redirect is followed here, and checked as the address
    /// itself was. git is then given the last one and follows none, so it goes nowhere that was not checked.
    /// </summary>
    internal (Uri Url, IPAddress[] Addresses) Settle(Uri address)
    {
        var url = address;
        for (var hop = 0; hop <= MostRedirects; hop++)
        {
            var addresses = Public(url);
            using var own = HandlerForTests is null ? Pinned(addresses) : null;
            using var client = new HttpClient(HandlerForTests ?? own!, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
            using var request = new HttpRequestMessage(HttpMethod.Get, url.AbsoluteUri.TrimEnd('/') + UploadPack);
            // As git asks: some hosts answer a browser with a page.
            request.Headers.TryAddWithoutValidation("User-Agent", "git/2");
            HttpResponseMessage answer;
            try { answer = client.Send(request, HttpCompletionOption.ResponseHeadersRead); }
            catch (Exception exc) when (exc is HttpRequestException or TaskCanceledException or IOException)
            {
                throw new CopyRefused($"{url.Host} could not be reached: {exc.Message}", exc);
            }
            using (answer)
            {
                // A sign-in, or none such: git asks again and says it in its own words (with a token, when there is one for the host).
                if ((int)answer.StatusCode is < 300 or >= 400 || answer.Headers.Location is not { } to) return (url, addresses);
                var next = new Uri(request.RequestUri!, to).AbsoluteUri;
                if (!next.EndsWith(UploadPack, StringComparison.Ordinal)) throw new CopyRefused($"{url.Host} sends that address to one that is not a repository's.");
                url = Address(next[..^UploadPack.Length]);
            }
        }
        throw new CopyRefused($"{address.Host} redirects that address more than {MostRedirects} times.");
    }

    /// <summary>A connection to these addresses alone, whatever the name answers by then, and no proxy, which would look it up itself.</summary>
    static SocketsHttpHandler Pinned(IPAddress[] addresses) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        ConnectCallback = async (context, ct) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    // --- making one --------------------------------------------------------------------------

    /// <summary>
    /// The person's copy of a repository with this ref in it, and the commit the ref is: a branch, a tag (or its full name),
    /// a commit id, or the default branch for none. Asked again with another ref, the same copy holds both.
    /// </summary>
    /// <param name="address">Where it is: a configured host's own (trusted: an admin set it), or null to take the project as a person's address.</param>
    /// <param name="token">The person's token at that host; never given for another.</param>
    /// <param name="history">Every commit the ref reaches too, not its one commit alone.</param>
    public (Copy Copy, string Sha, string Label) Make(long user, string project, Uri? address, string? token, string? rev, bool history = false)
    {
        if (rev is not null && !CodeAt.ValidRev(rev)) throw new CopyRefused($"{PyStr.Repr(rev)} is not a branch, tag or commit id.");
        var typed = address is null ? Address(project) : null;
        var local = LocalForTests?.Invoke(address ?? typed!);
        // Looked up and followed before anything is made.
        var (url, pinned) = local is not null ? (new Uri(local), null) : typed is not null ? Settle(typed) : (address!, (IPAddress[]?)null);
        Sweep();
        if (!_copies.ContainsKey((user, Key(project))) && _copies.Keys.Count(k => k.User == user) >= MostEach)
            throw new CopyRefused($"You have {MostEach} repositories copied for reviews already, as many as one person may: wait for a review to end.");
        if (Size(Folder) >= MostBytesTogether)
            throw new CopyRefused("The space for reviews' copies is full: try again once other reviews have ended.");
        var copy = _copies.GetOrAdd((user, Key(project)), _ => new Copy(System.IO.Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".git"), project));
        copy.UsedAt = _clock.GetUtcNow();
        lock (copy.Gate)
        {
            if (copy.Gone) throw new CopyRefused("That copy was just removed: try again.");
            copy.Taking.Restart();
            try
            {
                var (sha, label) = Fill(copy, new Remote(url.AbsoluteUri, local is not null, pinned, url, typed is null ? token : TokenAt(typed, url, token)), rev, history);
                (copy.UsedAt, copy.Made) = (_clock.GetUtcNow(), true);
                return (copy, sha, label);
            }
            catch
            {
                // Never made in full: what was fetched before it failed is not left behind, whatever it holds.
                if (!copy.Made) Remove((user, Key(project)), copy);
                throw;
            }
        }
    }

    /// <summary>The token for where a typed address ended: its own host's, and none for another one it was redirected to.</summary>
    internal static string? TokenAt(Uri typed, Uri settled, string? token) =>
        typed.Scheme == settled.Scheme && typed.IdnHost.Equals(settled.IdnHost, StringComparison.OrdinalIgnoreCase) && typed.Port == settled.Port ? token : null;

    sealed record Remote(string Url, bool Local, IPAddress[]? Pinned, Uri Uri, string? Token);

    (string Sha, string Label) Fill(Copy copy, Remote remote, string? rev, bool history)
    {
        if (!Directory.Exists(copy.Path))
        {
            Directory.CreateDirectory(Folder);
            Mirror.Git(Folder, ["init", "--quiet", "--bare", copy.Path]);
        }
        if (rev is null)
        {
            // "ref: refs/heads/main\tHEAD"
            var head = Git(copy, remote, ["ls-remote", "--symref", remote.Url, "HEAD"]);
            if (head.Code != 0) throw Refused(copy, remote, head);
            rev = head.Stdout.Split('\n').Select(l => l.Split('\t')).FirstOrDefault(l => l.Length == 2 && l[1] == "HEAD" && l[0].StartsWith("ref: refs/heads/", StringComparison.Ordinal))?[0]["ref: refs/heads/".Length..];
            if (rev is null || !CodeAt.ValidRev(rev)) throw new CopyRefused($"{copy.Project} has no default branch to read: name a branch, a tag or a commit.");
            copy.DefaultBranch = rev;
        }
        if (CodeAt.IsSha(rev)) return (Commit(copy, remote, rev, history), rev);
        string[] names = rev.StartsWith("refs/heads/", StringComparison.Ordinal) || rev.StartsWith("refs/tags/", StringComparison.Ordinal) ? [rev]
            : rev.StartsWith("refs/", StringComparison.Ordinal) ? [] : [$"refs/heads/{rev}", $"refs/tags/{rev}"];
        foreach (var name in names)
            if (Fetch(copy, remote, $"+{name}:{name}", history) && CodeAt.Resolve(copy.Path, name) is { } sha)
                return (sha, rev);
        throw new CopyRefused($"{copy.Project} has no branch or tag {rev}.");
    }

    /// <summary>A commit by its id: asked for by itself where the host gives one (a whole id), else found among the branches and tags.</summary>
    string Commit(Copy copy, Remote remote, string id, bool history)
    {
        if (!(history && Cut(copy)) && CodeAt.Resolve(copy.Path, id) is { } here) return here;
        // Kept under a ref of its own, or git would drop it as reachable from nothing.
        if (!history && id.Length is 40 or 64 && Git(copy, remote, ["fetch", .. Quietly, "--depth", "1", remote.Url, $"+{id}:refs/arena/commit/{id}"]).Code == 0)
        {
            copy.Shallow = true;
            if (CodeAt.Resolve(copy.Path, id) is { } alone) return alone;
        }
        // A copy of a repository of one commit is whole however it was asked for, and git refuses to make it so.
        var all = Git(copy, remote, ["fetch", .. Quietly, .. Whole(copy), remote.Url, "+refs/heads/*:refs/heads/*", "+refs/tags/*:refs/tags/*"]);
        if (all.Code != 0) throw Refused(copy, remote, all);
        copy.Shallow = false;
        return CodeAt.Resolve(copy.Path, id) ?? throw new CopyRefused($"{copy.Project} has no commit {id} that its branches and tags reach.");
    }

    /// <summary>Whether the copy's history is cut off somewhere.</summary>
    static bool Cut(Copy copy) => File.Exists(System.IO.Path.Combine(copy.Path, "shallow"));
    static string[] Whole(Copy copy) => Cut(copy) ? ["--unshallow"] : [];

    static readonly string[] Quietly = ["--quiet", "--no-tags", "--no-write-fetch-head", "--no-recurse-submodules"];

    /// <summary>A ref fetched, its one commit where the host gives a shallow copy, else (or when asked) with its history; false when there is no such ref.</summary>
    bool Fetch(Copy copy, Remote remote, string refspec, bool history)
    {
        if (history)
        {
            var all = Git(copy, remote, ["fetch", .. Quietly, .. Whole(copy), remote.Url, refspec]);
            if (all.Code != 0) return NoRef(all) ? false : throw Refused(copy, remote, all);
            copy.Shallow = Cut(copy);
            return true;
        }
        var shallow = Git(copy, remote, ["fetch", .. Quietly, "--depth", "1", remote.Url, refspec]);
        if (shallow.Code == 0)
        {
            copy.Shallow = true;
            return true;
        }
        if (NoRef(shallow)) return false;
        if (!shallow.Stderr.Contains("shallow", StringComparison.OrdinalIgnoreCase)) throw Refused(copy, remote, shallow);
        var whole = Git(copy, remote, ["fetch", .. Quietly, remote.Url, refspec]);
        return whole.Code == 0 || (NoRef(whole) ? false : throw Refused(copy, remote, whole));
    }

    static bool NoRef(Mirror.GitResult r) => r.Stderr.Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase);

    /// <summary>git's refusal for the person: a sign-in by its own words, else the first of what git said, never the token.</summary>
    static CopyRefused Refused(Copy copy, Remote remote, Mirror.GitResult r)
    {
        var said = remote.Token is { Length: > 0 } t ? r.Stderr.Replace(t, "***", StringComparison.Ordinal) : r.Stderr;
        if (said.Contains("could not read Username", StringComparison.Ordinal) || said.Contains("Authentication failed", StringComparison.Ordinal) || said.Contains("returned error: 403", StringComparison.Ordinal))
            return new CopyRefused(remote.Token is null
                ? $"{copy.Project} is not there, or asks for a sign-in: only a public repository is copied by its address."
                : $"{copy.Project} did not take your token: link one that can read it (Account → Code hosts).");
        if (said.Contains("returned error: 404", StringComparison.Ordinal) || said.Contains("not found", StringComparison.OrdinalIgnoreCase)) return new CopyRefused($"{copy.Project} is not a repository that is there.");
        return new CopyRefused($"{copy.Project} could not be copied: {PyStr.Prefix(PyStr.Strip(said).ReplaceLineEndings(" "), 300)}");
    }

    /// <summary>
    /// git talking to the remote: only https (a test's own folder, for a test; the scheme an admin set, for a configured host),
    /// no redirect followed, none of the machine's settings read, connecting to the addresses checked, stopped when it takes too long or too much.
    /// </summary>
    Mirror.GitResult Git(Copy copy, Remote remote, IEnumerable<string> args)
    {
        var scheme = remote.Local ? "file" : remote.Uri.Scheme;
        List<string> config =
        [
            "-c", "protocol.allow=never", "-c", $"protocol.{scheme}.allow=always", "-c", "http.followRedirects=false", "-c", "transfer.bundleURI=false",
            "-c", "credential.helper=", "-c", "core.hooksPath=/dev/null", "-c", "gc.auto=0", "-c", "http.lowSpeedLimit=1000", "-c", "http.lowSpeedTime=60",
            // The image says so in the system settings, which are not read here: a volume may show its files as another's.
            "-c", "safe.directory=*",
        ];
        var env = new Dictionary<string, string?>(Mirror.AuthEnv(_index, remote.Token, null) ?? [])
        {
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
        };
        if (string.IsNullOrEmpty(remote.Token))
        {
            // Nothing answers a sign-in: one is the repository not being public.
            env["GIT_ASKPASS"] = "";
            env["SSH_ASKPASS"] = "";
        }
        if (remote.Pinned is { } addresses)
        {
            var shown = string.Join(",", addresses.Select(a => a.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{a}]" : a.ToString()));
            config.AddRange(["-c", $"http.curloptResolve={remote.Uri.IdnHost.Trim('[', ']')}:{remote.Uri.Port.ToString(CultureInfo.InvariantCulture)}:{shown}"]);
            // A proxy would look the name up itself, past the addresses checked.
            foreach (var name in new[] { "http_proxy", "https_proxy", "all_proxy", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" }) env[name] = null;
            env["NO_PROXY"] = "*";
            env["no_proxy"] = "*";
        }
        return Run(copy, [.. config, .. args], env);
    }

    /// <summary>A git that is stopped, with what it started, once it has taken too long or the copy too much room.</summary>
    Mirror.GitResult Run(Copy copy, IReadOnlyList<string> args, Dictionary<string, string?> env)
    {
        var path = copy.Path;
        var psi = new ProcessStartInfo("git") { WorkingDirectory = path, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env) psi.Environment[k] = v;
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var proc = Process.Start(psi) ?? throw new GitError("git could not be started");
        proc.StandardInput.Close();
        var (output, errors) = (proc.StandardOutput.ReadToEndAsync(), proc.StandardError.ReadToEndAsync());
        string? stopped = null;
        do
        {
            if (copy.Taking.Elapsed > Time) stopped = $"Copying it took longer than {Time.TotalMinutes:0.#} minutes, so it was stopped.";
            else if (Size(path) > Most) stopped = $"It is larger than a review copies ({Most / 1024 / 1024} MB), so it was stopped.";
            if (stopped is null) continue;
            try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            proc.WaitForExit();
            throw new CopyRefused(stopped);
        }
        while (!proc.WaitForExit(200));
        proc.WaitForExit();
        // A fast one may have ended between two looks.
        return Size(path) > Most ? throw new CopyRefused($"It is larger than a review copies ({Most / 1024 / 1024} MB), so it was stopped.")
            : new Mirror.GitResult(proc.ExitCode, output.GetAwaiter().GetResult(), errors.GetAwaiter().GetResult());
    }

    static long Size(string folder)
    {
        if (!Directory.Exists(folder)) return 0;
        long total = 0;
        try
        {
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
                try { total += f.Length; } catch (FileNotFoundException) { }
        }
        catch (DirectoryNotFoundException) { }
        return total;
    }

    // --- removing ----------------------------------------------------------------------------

    /// <summary>The person's copy of a repository, deleted; false when there was none.</summary>
    public bool Drop(long user, string project)
    {
        var key = (user, Key(project));
        if (!_copies.TryGetValue(key, out var copy)) return false;
        lock (copy.Gate) Remove(key, copy);
        return true;
    }

    void Remove((long, string) key, Copy copy)
    {
        copy.Gone = true;
        _copies.TryRemove(KeyValuePair.Create(key, copy));
        Delete(copy.Path);
    }

    /// <summary>Those nobody read for <see cref="UnusedFor"/> (their review's app went away): deleted.</summary>
    public void Sweep()
    {
        var old = _clock.GetUtcNow() - UnusedFor;
        foreach (var (key, copy) in _copies.Where(c => c.Value.UsedAt < old))
            lock (copy.Gate)
                if (copy.UsedAt < old) Remove(key, copy);
    }

    /// <summary>What a server before this one left: nobody can read it any more.</summary>
    public void DeleteLeft() => Delete(Folder);

    static void Delete(string folder)
    {
        if (!Directory.Exists(folder)) return;
        try
        {
            // git writes its objects read-only, which Windows will not delete.
            if (OperatingSystem.IsWindows())
                foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception exc) when (exc is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"could not delete the copy {folder}: {exc.Message}"); }
    }

    public void Dispose() => _sweep.Dispose();
}
