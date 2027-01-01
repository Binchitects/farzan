// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using CoreIntel.Access;
using CoreIntel.CodeHosts;
using CoreIntel.Configuration;
using CoreIntel.Indexing;
using CoreIntel.Server;
using CoreIntel.Util;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;

namespace CoreIntel.Tests;

/// <summary>
/// The copies a code review reads of repositories core-intel has no mirror of: one by its address (only https and only public
/// addresses, at every redirect) and GitHub's and Gitea's with the person's token, each at the ref asked, its person's alone,
/// within a size and a time, and gone after. No network: repositories are folders here, or served by this test.
/// </summary>
[Collection("process-state")]
public sealed class TemporaryCopyTests : IDisposable
{
    const string Address = "https://git.example.com/acme/shop";
    readonly TestIndex _ix = new();
    readonly TempDir _dir = new();
    readonly EnvScope _env = new(("CORE_INTEL_ACCESS_NOTICES", "0"), (ForeignHosts.GitHubApiEnv, "off"), (ForeignHosts.GiteaUrlEnv, null), ("CORE_INTEL_SCANNERS_URL", null));
    readonly string _work;
    readonly string _bare;
    readonly string _first;
    readonly string _main;

    public TemporaryCopyTests()
    {
        // main has two commits, release/3 one more, and the tag v1 is the first.
        (_work, _bare) = (Path.Combine(_dir.Path, "work"), Path.Combine(_dir.Path, "shop.git"));
        Directory.CreateDirectory(_work);
        Git(_work, "init", "--quiet", "-b", "main");
        _first = Commit("a.cs", "class First { }\n");
        Git(_work, "tag", "-a", "v1", "-m", "one");
        _main = Commit("a.cs", "class Second { }\n");
        Git(_work, "checkout", "--quiet", "-b", "release/3");
        Commit("b.cs", "class OnRelease { }\n");
        Git(_work, "checkout", "--quiet", "main");
        Git(_dir.Path, "clone", "--quiet", "--mirror", _work, _bare);
    }

    public void Dispose()
    {
        _env.Dispose();
        _dir.Dispose();
        _ix.Dispose();
    }

    static string Git(string cwd, params string[] args) =>
        Mirror.Git(cwd, ["-c", "user.name=t", "-c", "user.email=t@t.test", "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false", .. args]).Trim();

    string Commit(string file, string text)
    {
        File.WriteAllText(Path.Combine(_work, file), text);
        Git(_work, "add", ".");
        Git(_work, "commit", "--quiet", "-m", file);
        return Git(_work, "rev-parse", "HEAD");
    }

    static Identity Person(long id, params (string, string)[] tokens) => new(id, "p" + id, []) { HostTokens = tokens.ToDictionary(t => t.Item1, t => t.Item2) };

    /// <summary>The tools, an https address read from the test's folder.</summary>
    Tools Local(CoreIntelConfig? cfg = null)
    {
        var tools = new Tools(cfg ?? _ix.Config());
        tools.Copies.LocalForTests = url => url.Host == "git.example.com" ? _bare : null;
        return tools;
    }

    string[] Left() => Directory.Exists(Path.Combine(_ix.Root, "temporary")) ? Directory.GetDirectories(Path.Combine(_ix.Root, "temporary")) : [];

    static string S(JsonNode? n) => n!.GetValue<string>();

    [Fact]
    public void A_repository_is_copied_at_its_ref_read_at_that_commit_and_removed()
    {
        var tools = Local();
        var me = Person(1);
        var made = tools.MakeCopy(me, Address, null);
        Assert.Equal((_main, "main", true), (S(made["sha"]), S(made["ref"]), made["shallow"]!.GetValue<bool>()));
        // Shallow: its one commit, and no address or setting of it is left in the copy.
        var copy = Assert.Single(Left());
        Assert.Equal("1", Git(copy, "rev-list", "--count", _main));
        Assert.DoesNotContain("example.com", File.ReadAllText(Path.Combine(copy, "config")), StringComparison.Ordinal);

        Assert.Equal(["a.cs"], tools.FilesAt(me, Address, _main, null, null, 10)["files"]!.AsArray().Select(f => S(f!["path"])));
        Assert.Equal("class Second { }\n", S(tools.FileAt(me, Address, "a.cs", _main, null, null, null)["content"]));
        Assert.Single(tools.GrepAt(me, Address, "Second", _main, null, null, false, true, 10)["matches"]!.AsArray());
        Assert.Equal(_main, S(tools.SbomAt(me, Address, _main, null)["metadata"]!["component"]!["version"]));

        // Another ref goes into the same copy; the address in another case is the same repository.
        Assert.Equal(Git(_work, "rev-parse", "release/3"), S(tools.MakeCopy(me, Address, "refs/heads/release/3")["sha"]));
        Assert.Equal(_first, S(tools.MakeCopy(me, Address, "v1")["sha"]));
        Assert.Single(Left());
        Assert.Equal("class First { }\n", S(tools.FileAt(me, Address.Replace("acme", "ACME", StringComparison.Ordinal), "a.cs", _first, null, null, null)["content"]));

        Assert.True(tools.DropCopy(me, Address)["dropped"]!.GetValue<bool>());
        Assert.Empty(Left());
        Assert.False(tools.DropCopy(me, Address)["dropped"]!.GetValue<bool>());
        Assert.Contains("removed after", Assert.Throws<NotFoundError>(() => tools.FilesAt(me, Address, _main, null, null, 10)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_push_while_it_is_read_changes_nothing()
    {
        var tools = Local();
        var sha = S(tools.MakeCopy(Person(1), Address, "main")["sha"]);
        var pushed = Commit("a.cs", "class Pushed { }\n");
        Git(_work, "push", "--quiet", _bare, "main");
        Assert.Equal("class Second { }\n", S(tools.FileAt(Person(1), Address, "a.cs", sha, null, null, null)["content"]));
        // The next review finds the new one.
        Assert.Equal(pushed, S(tools.MakeCopy(Person(1), Address, "main")["sha"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_commit_is_read_by_its_id_whole_or_shortened(bool whole)
    {
        var tools = Local();
        var made = tools.MakeCopy(Person(1), Address, whole ? _first : _first[..10]);
        Assert.Equal(_first, S(made["sha"]));
        Assert.Equal("class First { }\n", S(tools.FileAt(Person(1), Address, "a.cs", _first, null, null, null)["content"]));
        // A shortened one is found among the branches and tags, which brings their history.
        Assert.Equal(whole, made["shallow"]!.GetValue<bool>());
    }

    [Fact]
    public void A_shortened_commit_after_a_shallow_copy_is_found_in_the_history()
    {
        var tools = Local();
        tools.MakeCopy(Person(1), Address, "main");
        Assert.Equal(_first, S(tools.MakeCopy(Person(1), Address, _first[..10])["sha"]));
    }

    [Fact]
    public void A_copy_is_its_persons_alone_and_never_read_in_a_scope()
    {
        var tools = Local();
        tools.MakeCopy(Person(1), Address, null);
        Assert.Throws<NotFoundError>(() => tools.FilesAt(Person(2), Address, null, null, null, 10));
        Assert.False(tools.DropCopy(Person(2), Address)["dropped"]!.GetValue<bool>());
        var scoped = Person(1) with { Scope = "pay", InScope = (_, _) => true };
        Assert.Contains("is in the scope pay", Assert.Throws<NotFoundError>(() => tools.FilesAt(scoped, Address, null, null, null, 10)).Message, StringComparison.Ordinal);
        Assert.Throws<NotFoundError>(() => tools.MakeCopy(scoped, Address, null));
        Assert.Single(Left());
    }

    [Fact]
    public void A_ref_that_is_not_there_leaves_nothing_behind()
    {
        var tools = Local();
        Assert.Contains("no branch or tag nope", Assert.Throws<ToolError>(() => tools.MakeCopy(Person(1), Address, "nope")).Message, StringComparison.Ordinal);
        Assert.Contains("no commit", Assert.Throws<ToolError>(() => tools.MakeCopy(Person(1), Address, new string('a', 40))).Message, StringComparison.Ordinal);
        Assert.Throws<ToolError>(() => tools.MakeCopy(Person(1), Address, "--upload-pack=touch x"));
        Assert.Throws<ToolError>(() => tools.MakeCopy(Person(1), Address, "refs/pull/1/head"));
        Assert.Empty(Left());
        // One that fails after another was read leaves that one.
        tools.MakeCopy(Person(1), Address, "main");
        Assert.Throws<ToolError>(() => tools.MakeCopy(Person(1), Address, "nope"));
        Assert.Single(Left());
    }

    [Theory]
    [InlineData("http://git.example.com/a/b", "https://")]
    [InlineData("ssh://git.example.com/a/b", "https://")]
    [InlineData("file:///etc", "https://")]
    [InlineData("ext::sh -c id", "is not a repository that is copied")]
    [InlineData("git@git.example.com:a/b", "is not a repository that is copied")]
    [InlineData("https://me:secret@git.example.com/a/b", "name and password")]
    [InlineData("https://git.example.com/a/b?x=1", "nothing after it")]
    [InlineData("https://git.example.com", "nothing after it")]
    [InlineData("https://127.0.0.1/a/b", "private network")]
    [InlineData("https://2130706433/a/b", "private network")]
    [InlineData("https://[::1]/a/b", "private network")]
    [InlineData("https://[::ffff:10.0.0.1]/a/b", "private network")]
    [InlineData("https://169.254.169.254/latest", "private network")]
    [InlineData("https://10.0.0.7/a/b", "private network")]
    public void An_address_that_is_not_a_public_https_one_is_not_opened(string address, string why)
    {
        // As production is: no folder stands for an address, and no name is looked up in these.
        using var log = new StderrCapture();
        var tools = new Tools(_ix.Config());
        tools.Copies.Lookup = host => throw new InvalidOperationException("looked up " + host);
        var refused = Assert.ThrowsAny<ToolError>(() => tools.MakeCopy(Person(1), address, null));
        Assert.Contains(why, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", refused.Message + log.Text, StringComparison.Ordinal);
        Assert.Empty(Left());
    }

    /// <summary>What the audit's log lines said meanwhile.</summary>
    sealed class StderrCapture : IDisposable
    {
        readonly TextWriter _was = Console.Error;
        readonly TextWriter _wasOut = Console.Out;
        readonly StringWriter _said = new();
        public StderrCapture()
        {
            var both = TextWriter.Synchronized(_said);
            Console.SetError(both);
            Console.SetOut(both);
        }
        public string Text => _said.ToString();
        public void Dispose()
        {
            Console.SetError(_was);
            Console.SetOut(_wasOut);
        }
    }

    sealed class Answers(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!);
            var said = answer(request.RequestUri!);
            said.RequestMessage = request;
            return said;
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(Send(request, cancellationToken));
    }

    static HttpResponseMessage To(string where) => new(HttpStatusCode.MovedPermanently) { Headers = { Location = new Uri(where, UriKind.RelativeOrAbsolute) } };

    [Fact]
    public void A_name_that_leads_to_a_private_address_is_refused_at_the_first_look_and_after_every_redirect()
    {
        using var copies = new TemporaryCopies(_ix.Config().Index);
        copies.Lookup = host => host switch
        {
            "git.example.com" or "moved.example.com" => [IPAddress.Parse("93.184.216.34")],
            "inside.example.com" => [IPAddress.Parse("10.0.0.5")],
            // One public address among them does not let the private one in.
            "both.example.com" => [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("192.168.1.1")],
            _ => throw new System.Net.Sockets.SocketException(),
        };
        const string asks = "/info/refs?service=git-upload-pack";
        string Why(string address, Func<Uri, HttpResponseMessage> answer)
        {
            copies.HandlerForTests = new Answers(answer);
            return Assert.Throws<CopyRefused>(() => copies.Settle(new Uri(address))).Message;
        }
        HttpResponseMessage Never(Uri url) => throw new InvalidOperationException("opened " + url);
        Assert.Contains("private network", Why("https://inside.example.com/a/b", Never), StringComparison.Ordinal);
        Assert.Contains("private network", Why("https://both.example.com/a/b", Never), StringComparison.Ordinal);
        Assert.Contains("could not be found", Why("https://nowhere.example.com/a/b", Never), StringComparison.Ordinal);

        foreach (var (to, why) in new[]
                 {
                     ("https://inside.example.com/a/b" + asks, "private network"), ("https://169.254.169.254/a" + asks, "private network"), ("http://moved.example.com/a/b" + asks, "https://"),
                     ("https://u:p@moved.example.com/a/b" + asks, "name and password"), ("https://moved.example.com/login", "not a repository's"), ("file:///etc/passwd" + asks, "https://"),
                 })
        {
            Assert.Contains(why, Why(Address, u => u.Host == "git.example.com" ? To(to) : Never(u)), StringComparison.Ordinal);
        }
        Assert.Contains("redirects", Why(Address, u => To(u.AbsoluteUri)), StringComparison.Ordinal);

        // A host that sends /a/b to /a/b.git, then to another name: git is given the last, with the addresses checked.
        var answers = new Answers(u => u.Host == "git.example.com" ? u.AbsolutePath.StartsWith("/acme/shop.git", StringComparison.Ordinal) ? To("https://moved.example.com/acme/shop.git" + asks) : To("/acme/shop.git" + asks)
            : new HttpResponseMessage(HttpStatusCode.Unauthorized));
        copies.HandlerForTests = answers;
        var (url, addresses) = copies.Settle(new Uri(Address));
        Assert.Equal(("https://moved.example.com/acme/shop.git", "93.184.216.34"), (url.AbsoluteUri, Assert.Single(addresses).ToString()));
        Assert.Equal(3, answers.Asked.Count);
    }

    [Fact]
    public void One_too_large_or_too_slow_is_stopped_and_one_person_has_as_many_as_a_review_reads()
    {
        var tools = Local();
        tools.Copies.Most = 100;
        Assert.Contains("larger than a review copies", Assert.Throws<ToolError>(() => tools.MakeCopy(Person(1), Address, null)).Message, StringComparison.Ordinal);
        tools.Copies.Most = TemporaryCopies.MostBytes;
        tools.Copies.Time = TimeSpan.Zero;
        Assert.Contains("took longer", Assert.Throws<ToolError>(() => tools.MakeCopy(Person(1), Address, null)).Message, StringComparison.Ordinal);
        Assert.Empty(Left());
        tools.Copies.Time = TemporaryCopies.MostTime;
        for (var i = 0; i < TemporaryCopies.MostEach; i++) tools.MakeCopy(Person(1), Address + i, null);
        Assert.Contains("wait for a review to end", Assert.Throws<ToolError>(() => tools.MakeCopy(Person(1), Address, null)).Message, StringComparison.Ordinal);
        tools.MakeCopy(Person(1), Address + "1", "v1");
        tools.MakeCopy(Person(2), Address, null);
    }

    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch.AddYears(57);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void One_left_behind_is_removed_once_unused_and_all_of_them_when_the_server_starts()
    {
        var clock = new Clock();
        using var copies = new TemporaryCopies(_ix.Config().Index, clock) { LocalForTests = _ => _bare };
        copies.Make(1, Address, null, null, null);
        copies.Make(1, Address + "2", null, null, null);
        clock.Now += TimeSpan.FromHours(4);
        Assert.NotNull(copies.Find(1, Address));
        clock.Now += TimeSpan.FromHours(4);
        copies.Sweep();
        Assert.Null(copies.Find(1, Address + "2"));
        Assert.NotNull(copies.Find(1, Address));
        Assert.Single(Left());
        using var next = new TemporaryCopies(_ix.Config().Index, clock);
        next.DeleteLeft();
        Assert.Empty(Left());
    }

    [Fact]
    public async Task GitHubs_and_Giteas_are_copied_with_the_persons_own_token_through_the_apps_routes()
    {
        const string chat = "chat-secret", token = "gt-alpha-secret-token";
        // A Gitea that serves the repository's files plainly: git reads it, without shallow copies, which it then says.
        Git(_bare, "update-server-info");
        var requests = new ConcurrentQueue<(string Path, string Auth)>();
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        await using var gitea = b.Build();
        gitea.Run(async ctx =>
        {
            var auth = ctx.Request.Headers.Authorization.ToString();
            var path = ctx.Request.Path.Value!;
            requests.Enqueue((path + ctx.Request.QueryString, auth));
            if (path == "/api/v1/repos/acme/shop" && auth == "token " + token)
            {
                // The address it gives for cloning is not the one used: the token goes to the host the admin set alone.
                await ctx.Response.WriteAsync("""{"id": 9, "full_name": "acme/shop", "default_branch": "main", "clone_url": "https://elsewhere.example.com/acme/shop.git"}""");
                return;
            }
            if (path.StartsWith("/acme/shop.git/", StringComparison.Ordinal))
            {
                var file = Path.Combine(_bare, path["/acme/shop.git/".Length..]);
                if (auth != "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("oauth2:" + token)))
                {
                    ctx.Response.Headers.WWWAuthenticate = "Basic realm=\"gitea\"";
                    ctx.Response.StatusCode = 401;
                }
                else if (File.Exists(file)) await ctx.Response.SendFileAsync(file);
                else ctx.Response.StatusCode = 404;
                return;
            }
            ctx.Response.StatusCode = 404;
        });
        await gitea.StartAsync();

        await using var gitlab = ReviewFixture.Build();
        using var env = new EnvScope(("CORE_INTEL_KEY_CHECK_URL", null), ("CORE_INTEL_CHAT_CLIENT_TOKEN", chat), ("CORE_INTEL_APP", "off"), ("CORE_INTEL_INDEX_INTERVAL", "0"), ("CORE_INTEL_USERS_FILE", null),
            (ForeignHosts.GiteaUrlEnv, gitea.Urls.First()));
        using var log = new StderrCapture();
        var cfg = _ix.Config() with { GitLab = GitLabConfig.Create(gitlab.Url, FakeGitLabMr.ServiceToken) };
        Directory.CreateDirectory(Path.Combine(_ix.Root, "temporary", "left.git"));
        await using var app = CoreIntelServer.Create(cfg, configure: w => w.WebHost.UseTestServer());
        await app.StartAsync();
        Assert.Empty(Left());
        var http = app.GetTestClient();
        http.BaseAddress = new Uri("http://localhost:7700");
        async Task<(HttpStatusCode Status, JsonNode Body)> Ask(HttpMethod method, string path, string? with = token, JsonObject? body = null, string credential = chat)
        {
            using var req = new HttpRequestMessage(method, path) { Content = body is null ? null : new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new("Bearer", credential);
            req.Headers.Add(CoreIntelServer.ChatEmailHeader, "dev_alpha@core-intel.test");
            if (with is not null) req.Headers.Add(ForeignHosts.TokenHeader("gitea"), with);
            using var resp = await http.SendAsync(req);
            return (resp.StatusCode, JsonNode.Parse(await resp.Content.ReadAsStringAsync()) ?? new JsonObject());
        }
        var shop = new JsonObject { ["project"] = "gitea:acme/shop", ["ref"] = "refs/heads/release/3" };

        Assert.Equal(HttpStatusCode.Unauthorized, (await Ask(HttpMethod.Post, "/review/copy", body: shop, credential: "wrong")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Ask(HttpMethod.Post, "/review/copy", with: null, body: shop)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(HttpMethod.Post, "/review/copy", body: new JsonObject { ["project"] = "http://git.example.com/a/b" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(HttpMethod.Post, "/review/copy", body: [])).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(HttpMethod.Get, "/review/files_at?project=gitea:acme/shop")).Status);

        var (status, made) = await Ask(HttpMethod.Post, "/review/copy", body: shop);
        Assert.True(status == HttpStatusCode.OK, made.ToJsonString());
        Assert.Equal((Git(_work, "rev-parse", "release/3"), false), (S(made["sha"]), made["shallow"]!.GetValue<bool>()));
        var files = (await Ask(HttpMethod.Get, $"/review/files_at?project=gitea:acme/shop&ref={S(made["sha"])}")).Body;
        Assert.Equal(["a.cs", "b.cs"], files["files"]!.AsArray().Select(f => S(f!["path"])));

        // The token went to askpass alone: in no address, no file of the copy, and no line of the log.
        Assert.DoesNotContain(requests, r => r.Path.Contains(token, StringComparison.Ordinal));
        Assert.DoesNotContain(token, File.ReadAllText(Path.Combine(Assert.Single(Left()), "config")), StringComparison.Ordinal);
        Assert.Contains("copy_make", log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(token, log.Text, StringComparison.Ordinal);

        Assert.True((await Ask(HttpMethod.Delete, "/review/copy?project=gitea:acme/shop")).Body["dropped"]!.GetValue<bool>());
        Assert.Empty(Left());
        await app.StopAsync();
        await gitea.StopAsync();
    }

    [Fact]
    public void A_token_is_for_its_own_host_alone()
    {
        using var hosts = new EnvScope((ForeignHosts.GitHubApiEnv, null), (ForeignHosts.GiteaUrlEnv, "https://gitea.corp.test/git"));
        Assert.Equal("https://github.com/o/r.git", ForeignHosts.CloneUrl("github", "o/r")!.AbsoluteUri);
        Assert.Equal("https://gitea.corp.test/git/o/r.git", ForeignHosts.CloneUrl("gitea", "o/r")!.AbsoluteUri);
        Assert.Equal(("github", "o/r"), ForeignHosts.OfAddress(new Uri("https://github.com/o/r.git")));
        Assert.Equal(("gitea", "o/r"), ForeignHosts.OfAddress(new Uri("https://gitea.corp.test/git/o/r")));
        foreach (var other in new[] { "https://github.com.evil.test/o/r", "https://github.com:8443/o/r", "https://evil.test/github.com/o/r", "https://gitea.corp.test/o/r", "http://github.com/o/r" })
            Assert.Null(ForeignHosts.OfAddress(new Uri(other)));
        // An address that redirects takes the token along on its own host only.
        var typed = new Uri("https://github.com/o/r");
        Assert.Equal("t0ken", TemporaryCopies.TokenAt(typed, new Uri("https://GitHub.com/o/renamed"), "t0ken"));
        foreach (var other in new[] { "https://evil.test/o/r", "https://github.com:8443/o/r", "https://github.com.evil.test/o/r" })
            Assert.Null(TemporaryCopies.TokenAt(typed, new Uri(other), "t0ken"));
        using var enterprise = new EnvScope((ForeignHosts.GitHubApiEnv, "https://ghe.corp.test/api/v3"));
        Assert.Equal("https://ghe.corp.test/o/r.git", ForeignHosts.CloneUrl("github", "o/r")!.AbsoluteUri);
    }
}
