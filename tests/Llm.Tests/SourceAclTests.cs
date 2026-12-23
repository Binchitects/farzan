// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Llm.Api.Knowledge;
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using static Llm.Tests.KnowledgeTests;

namespace Llm.Tests;

/// <summary>
/// GitHub (and Gitea), Jira and Notion as company knowledge that follows who may read what at the source, each against a fake
/// of its API: a public repository is everyone's, a private one its collaborators' (by a linked login or an email), a source
/// that does not say falls back to the people the admin chose, a Jira issue under a security level is never opened to its
/// project, Notion only narrows. And the answer to "why can I not see this" agrees with what a search finds, for every person.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class SourceAclTests(AppFixture app)
{
    private sealed class Fake : HttpMessageHandler
    {
        public ConcurrentDictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> Routes { get; } = new();

        public void Json(string method, string url, JsonNode body) => Routes[$"{method} {url}"] = _ => Ok(body);

        public void Status(string method, string url, HttpStatusCode status) => Routes[$"{method} {url}"] = _ => new HttpResponseMessage(status);

        public static HttpResponseMessage Ok(JsonNode body) => new(HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var full = request.RequestUri!.ToString();
            var bare = request.RequestUri!.GetLeftPart(UriPartial.Path);
            return Task.FromResult(Routes.TryGetValue($"{request.Method} {full}", out var f) || Routes.TryGetValue($"{request.Method} {bare}", out f)
                ? f(request) : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private WebApplicationFactory<Program> NewApp(Fake fake) =>
        app.Create(app.ConnectionStringFor("sourceacl_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Auth:DataKey"] = "a-data-key-for-knowledge-tests", ["Modules:embed"] = "true" },
            s => s.AddHttpClient(ServiceConnector.Client).ConfigurePrimaryHttpMessageHandler(() => fake));

    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    /// <summary>A repository with one README, as the host lists it.</summary>
    private static void Repo(Fake fake, string full, bool isPrivate, string readme, string? visibility = null)
    {
        var api = $"https://api.github.com/repos/{full}";
        fake.Json("GET", api, new JsonObject { ["full_name"] = full, ["default_branch"] = "main", ["html_url"] = $"https://github.com/{full}", ["private"] = isPrivate, ["visibility"] = visibility });
        fake.Json("GET", $"{api}/git/trees/main", new JsonObject { ["tree"] = new JsonArray(new JsonObject { ["path"] = "README.md", ["type"] = "blob", ["sha"] = "s1", ["size"] = 40 }) });
        fake.Json("GET", $"{api}/contents/README.md", new JsonObject { ["content"] = B64(readme) });
    }

    private static void Collaborators(Fake fake, string full, params (string Login, string? Email)[] people)
    {
        fake.Json("GET", $"https://api.github.com/repos/{full}/collaborators", new JsonArray([.. people.Select(p => (JsonNode)new JsonObject { ["login"] = p.Login })]));
        foreach (var (login, email) in people)
        {
            fake.Json("GET", $"https://api.github.com/users/{login}", new JsonObject { ["login"] = login, ["email"] = email });
        }
    }

    /// <summary>The person proved a login at the code host (Account → Code hosts): their own token said whose it is.</summary>
    private static async Task LinkAsync(WebApplicationFactory<Program> f, Guid user, string kind, string login)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.PersonCredentials.Add(new PersonCredential { UserId = user, ToolId = "codehost:" + kind, SecretEncrypted = "not-used", Account = login });
        await db.SaveChangesAsync();
    }

    private static async Task<JsonElement> ExplainAsync(AppFixture app, TestBrowser b, string document)
    {
        var chat = (await b.JsonAsync(await b.PostAsync("/api/chat/conversations", new { tools = new[] { "knowledge" } }))).GetProperty("id").GetGuid();
        var res = await b.PostAsync($"/api/chat/conversations/{chat}/messages", new { content = $"Why [call explain_knowledge_access {{\"document\":\"{document}\"}}]" });
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        await res.Content.ReadAsStringAsync();
        var tool = app.Model.Requests.Last().Body["messages"]!.AsArray().Last(m => m!["role"]!.GetValue<string>() == "tool")!["content"]!.GetValue<string>();
        Assert.StartsWith("[Content from the company's documents", tool, StringComparison.Ordinal);
        return JsonDocument.Parse(tool[(tool.IndexOf('\n', StringComparison.Ordinal) + 1)..]).RootElement;
    }

    private async Task<List<string>> FindsAsync(TestBrowser b, string query) => Links(await SearchAsync(app, b, query));

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task GitHub_private_repositories_are_read_by_their_collaborators_and_public_ones_by_everyone_and_what_the_host_does_not_say_by_the_people_chosen()
    {
        var fake = new Fake();
        Repo(fake, "acme/open", false, "The open handbook explains the lunch menu rotation.", "public");
        Repo(fake, "acme/secret", true, "The secret roadmap lists the pelican migration milestones.", "private");
        Repo(fake, "acme/hidden", true, "The hidden notes describe the walrus audit findings.", "private");
        Repo(fake, "acme/internal", false, "The internal wiki covers the otter onboarding checklist.", "internal");
        Collaborators(fake, "acme/secret", ("ann-gh", "ann@example.test"), ("bobby", null), ("noreply-bot", "123+bot@users.noreply.github.com"));
        fake.Status("GET", "https://api.github.com/repos/acme/hidden/collaborators", HttpStatusCode.Forbidden);
        await using var f = NewApp(fake);
        var admin = await AdminAsync(f);
        var (ann, _) = await PersonAsync(f, admin, "ann");
        var (bob, bobId) = await PersonAsync(f, admin, "bob");
        var (carol, _) = await PersonAsync(f, admin, "carol");
        await LinkAsync(f, bobId, "github", "Bobby");

        var (id, source) = await AddAsync(admin, new { name = "Acme", kind = "github", issues = false, location = "acme/open\nacme/secret\nacme/hidden\nacme/internal", secret = "ghp-test-token" });
        Assert.True("synced" == source.GetProperty("state").GetString(), source.GetProperty("error").ToString());
        var mirror = source.GetProperty("mirror").GetString()!;
        Assert.Contains("1 private repository mirrored from GitHub", mirror, StringComparison.Ordinal);
        Assert.Contains("1 public repository: everyone reads it.", mirror, StringComparison.Ordinal);
        Assert.Contains("acme/hidden", mirror, StringComparison.Ordinal);
        Assert.Contains("acme/internal", mirror, StringComparison.Ordinal);
        var viewers = source.GetProperty("viewers").EnumerateArray().Single();
        Assert.Equal(("acme/secret", 4), (viewers.GetProperty("name").GetString(), viewers.GetProperty("people").GetInt32()));

        const string Open = "https://github.com/acme/open/blob/main/README.md", Secret = "https://github.com/acme/secret/blob/main/README.md",
            Hidden = "https://github.com/acme/hidden/blob/main/README.md", Internal = "https://github.com/acme/internal/blob/main/README.md";
        var queries = new Dictionary<string, string>
        {
            [Open] = "lunch menu rotation", [Secret] = "pelican migration milestones", [Hidden] = "walrus audit findings", [Internal] = "otter onboarding checklist",
        };
        // The admin chose nobody beyond admins: they read what the host did not say, and not a private repository's collaborators' alone.
        var expected = new Dictionary<string, (TestBrowser Who, string[] Reads)>
        {
            ["ann"] = (ann, [Open, Secret]),       // by the email GitHub shows
            ["bob"] = (bob, [Open, Secret]),       // by the login they linked, whatever its case
            ["carol"] = (carol, [Open]),
            ["admin"] = (admin, [Open, Hidden, Internal]),
        };
        foreach (var (name, (who, reads)) in expected)
        {
            foreach (var (link, query) in queries)
            {
                var finds = (await FindsAsync(who, query)).Contains(link);
                Assert.True(finds == reads.Contains(link), $"{name} and {link}: found {finds}");
                // Why they can or cannot read it says the same as the search did, in words, with no other person named.
                var why = await ExplainAsync(app, who, link);
                Assert.Equal(finds, why.GetProperty("mayRead").GetBoolean());
                Assert.Equal(finds, why.GetProperty("title").ValueKind == JsonValueKind.String);
                var text = why.GetProperty("reasons").ToString();
                Assert.DoesNotContain("ann-gh", text, StringComparison.Ordinal);
                Assert.DoesNotContain("bobby", text, StringComparison.Ordinal);
                Assert.DoesNotContain("ann@example.test", text, StringComparison.Ordinal);
            }
        }

        // A sync that fails (a repository the host no longer answers for) changes nobody's reading; the next that succeeds drops a collaborator removed at the host.
        Collaborators(fake, "acme/secret", ("ann-gh", "ann@example.test"));
        fake.Status("GET", "https://api.github.com/repos/acme/hidden", HttpStatusCode.NotFound);
        Assert.Equal("failed", (await SyncAgainAsync(admin, id)).GetProperty("state").GetString());
        Assert.Contains(Secret, await FindsAsync(bob, "pelican migration milestones"));
        Repo(fake, "acme/hidden", true, "The hidden notes describe the walrus audit findings.", "private");
        fake.Status("GET", "https://api.github.com/repos/acme/hidden/collaborators", HttpStatusCode.Forbidden);
        await SyncAgainAsync(admin, id);
        Assert.Contains(Secret, await FindsAsync(ann, "pelican migration milestones"));
        Assert.DoesNotContain(Secret, await FindsAsync(bob, "pelican migration milestones"));

        // The why of a link nobody has says so, and of a document the person may not read gives neither its title nor its text.
        var none = await ExplainAsync(app, carol, "https://github.com/acme/nothing/blob/main/README.md");
        Assert.False(none.GetProperty("found").GetBoolean());
        var no = await ExplainAsync(app, carol, Secret);
        Assert.False(no.GetProperty("mayRead").GetBoolean());
        Assert.DoesNotContain("pelican", no.ToString(), StringComparison.Ordinal);
        Assert.Contains("None is you", no.ToString().Replace("none is you", "None is you", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task A_Gitea_organisation_repository_is_also_read_by_the_people_chosen_as_Gitea_does_not_list_its_teams()
    {
        var fake = new Fake();
        var api = "https://git.test/api/v1/repos/acme/ops";
        fake.Json("GET", api, new JsonObject { ["full_name"] = "acme/ops", ["default_branch"] = "main", ["html_url"] = "https://git.test/acme/ops", ["private"] = true });
        fake.Json("GET", $"{api}/git/trees/main", new JsonObject { ["tree"] = new JsonArray(new JsonObject { ["path"] = "README.md", ["type"] = "blob", ["sha"] = "s1", ["size"] = 40 }) });
        fake.Json("GET", $"{api}/contents/README.md", new JsonObject { ["content"] = B64("The ops runbook for the heron cluster.") });
        fake.Json("GET", $"{api}/collaborators", new JsonArray(new JsonObject { ["login"] = "ann-gt", ["email"] = "ann@example.test" }));
        fake.Json("GET", "https://git.test/api/v1/orgs/acme", new JsonObject { ["username"] = "acme" });
        await using var f = NewApp(fake);
        var admin = await AdminAsync(f);
        var (ann, _) = await PersonAsync(f, admin, "ann");
        var (carol, _) = await PersonAsync(f, admin, "carol");
        var (_, source) = await AddAsync(admin, new { name = "Gitea", kind = "github", issues = false, location = "acme/ops", account = "https://git.test/api/v1", secret = "gitea-token" });
        Assert.True(source.GetProperty("state").GetString() == "synced", source.GetProperty("error").ToString());
        Assert.Contains("organisation's teams", source.GetProperty("mirror").GetString(), StringComparison.Ordinal);
        const string Link = "https://git.test/acme/ops/blob/main/README.md";
        Assert.Contains(Link, await FindsAsync(ann, "ops runbook heron cluster"));
        Assert.Contains(Link, await FindsAsync(admin, "ops runbook heron cluster"));
        Assert.DoesNotContain(Link, await FindsAsync(carol, "ops runbook heron cluster"));
    }

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task Jira_issues_are_read_by_whoever_may_browse_their_project_and_an_issue_under_a_security_level_is_not_opened_to_it()
    {
        var fake = new Fake();
        const string Site = "https://jira.test/rest/api/2";
        JsonObject Issue(string key, string summary, string project, bool secured = false)
        {
            var fields = new JsonObject
            {
                ["summary"] = summary, ["description"] = summary + " in detail.", ["updated"] = "2026-10-01", ["status"] = new JsonObject { ["name"] = "Open" },
                ["issuetype"] = new JsonObject { ["name"] = "Task" }, ["project"] = new JsonObject { ["key"] = project },
            };
            if (secured)
            {
                fields["security"] = new JsonObject { ["name"] = "Staff only" };
            }
            return new JsonObject { ["key"] = key, ["fields"] = fields };
        }
        fake.Json("GET", $"{Site}/search", new JsonObject
        {
            ["issues"] = new JsonArray(Issue("OPS-1", "Rotate the heron certificates", "OPS"), Issue("OPS-2", "Raise the salary bands for staff", "OPS", true), Issue("HR-1", "Plan the otter offsite", "HR")),
        });
        fake.Routes[$"GET {Site}/user/permission/search"] = req => Uri.UnescapeDataString(req.RequestUri!.Query).Contains("projectKey=OPS", StringComparison.Ordinal)
            ? Fake.Ok(new JsonArray(new JsonObject { ["name"] = "ann", ["emailAddress"] = "ann@example.test", ["active"] = true }, new JsonObject { ["name"] = "dave", ["active"] = true }))
            : new HttpResponseMessage(HttpStatusCode.Forbidden);
        await using var f = NewApp(fake);
        var admin = await AdminAsync(f);
        var (ann, _) = await PersonAsync(f, admin, "ann");
        var (dave, _) = await PersonAsync(f, admin, "dave");
        var (carol, _) = await PersonAsync(f, admin, "carol");
        var (_, source) = await AddAsync(admin, new { name = "Jira", kind = "jira", location = "https://jira.test", secret = "pat" });
        var mirror = source.GetProperty("mirror").GetString()!;
        Assert.Contains("OPS: mirrored from Jira, whoever may browse the project, by their email or username.", mirror, StringComparison.Ordinal);
        Assert.Contains("HR: Jira does not show the account who may browse the project", mirror, StringComparison.Ordinal);
        Assert.Contains("1 issue is under a security level", mirror, StringComparison.Ordinal);

        Assert.Contains("https://jira.test/browse/OPS-1", await FindsAsync(ann, "rotate heron certificates"));
        Assert.Contains("https://jira.test/browse/OPS-1", await FindsAsync(dave, "rotate heron certificates")); // by their username (Data Center)
        Assert.DoesNotContain("https://jira.test/browse/OPS-1", await FindsAsync(carol, "rotate heron certificates"));
        // The issue under a security level: not the project's browsers, only the people chosen (admins).
        Assert.DoesNotContain("https://jira.test/browse/OPS-2", await FindsAsync(ann, "salary bands for staff"));
        Assert.Contains("https://jira.test/browse/OPS-2", await FindsAsync(admin, "salary bands for staff"));
        // A project the account cannot read the permissions of: the people chosen.
        Assert.DoesNotContain("https://jira.test/browse/HR-1", await FindsAsync(ann, "otter offsite"));
        Assert.Contains("https://jira.test/browse/HR-1", await FindsAsync(admin, "otter offsite"));
        foreach (var (who, key, query) in new[] { (ann, "OPS-1", "rotate heron certificates"), (carol, "OPS-1", "rotate heron certificates"), (ann, "OPS-2", "salary bands for staff"), (admin, "HR-1", "otter offsite") })
        {
            var link = $"https://jira.test/browse/{key}";
            Assert.Equal((await FindsAsync(who, query)).Contains(link), (await ExplainAsync(app, who, link)).GetProperty("mayRead").GetBoolean());
        }
    }

    [Fact]
    [Trait("Control", "IAM-05")]
    public async Task Notion_pages_are_read_by_the_people_chosen_who_are_also_in_the_workspace_and_a_workspace_that_cannot_be_listed_changes_nothing()
    {
        Fake Notion(bool members)
        {
            var fake = new Fake();
            fake.Json("POST", "https://api.notion.com/v1/search", new JsonObject
            {
                ["results"] = new JsonArray(new JsonObject
                {
                    ["id"] = "p1", ["url"] = "https://notion.so/p1", ["last_edited_time"] = "2026-10-01",
                    ["properties"] = new JsonObject { ["Name"] = new JsonObject { ["type"] = "title", ["title"] = new JsonArray(new JsonObject { ["plain_text"] = "Onboarding" }) } },
                }),
                ["has_more"] = false,
            });
            fake.Json("GET", "https://api.notion.com/v1/blocks/p1/children", new JsonObject
            {
                ["results"] = new JsonArray(new JsonObject { ["id"] = "b1", ["type"] = "paragraph", ["paragraph"] = new JsonObject { ["rich_text"] = new JsonArray(new JsonObject { ["plain_text"] = "Day one: meet your buddy the lynx." }) } }),
                ["has_more"] = false,
            });
            if (members)
            {
                fake.Json("GET", "https://api.notion.com/v1/users", new JsonObject
                {
                    ["results"] = new JsonArray(new JsonObject { ["type"] = "person", ["person"] = new JsonObject { ["email"] = "ann@example.test" } }, new JsonObject { ["type"] = "bot" }),
                    ["has_more"] = false,
                });
            }
            else
            {
                fake.Status("GET", "https://api.notion.com/v1/users", HttpStatusCode.Forbidden);
            }
            return fake;
        }

        await using (var f = NewApp(Notion(true)))
        {
            var admin = await AdminAsync(f);
            var (ann, _) = await PersonAsync(f, admin, "ann");
            var (carol, _) = await PersonAsync(f, admin, "carol");
            var (_, source) = await AddAsync(admin, new { name = "Notion", kind = "notion", secret = "secret_x", audience = "Everyone" });
            Assert.Contains("does not say who may open a page", source.GetProperty("mirror").GetString(), StringComparison.Ordinal);
            Assert.Contains("1 members by email", source.GetProperty("mirror").GetString(), StringComparison.Ordinal);
            Assert.Contains("https://notion.so/p1", await FindsAsync(ann, "meet your buddy the lynx"));
            Assert.DoesNotContain("https://notion.so/p1", await FindsAsync(carol, "meet your buddy the lynx"));
            Assert.DoesNotContain("https://notion.so/p1", await FindsAsync(admin, "meet your buddy the lynx"));
            var why = await ExplainAsync(app, carol, "https://notion.so/p1");
            Assert.False(why.GetProperty("mayRead").GetBoolean());
            Assert.Contains("Required, and you are not", why.GetProperty("reasons").ToString(), StringComparison.Ordinal);
        }
        await using (var f = NewApp(Notion(false)))
        {
            var admin = await AdminAsync(f);
            var (carol, _) = await PersonAsync(f, admin, "carol");
            var (_, source) = await AddAsync(admin, new { name = "Notion", kind = "notion", secret = "secret_x", audience = "Everyone" });
            Assert.Contains("did not list the workspace's members", source.GetProperty("mirror").GetString(), StringComparison.Ordinal);
            Assert.Contains("https://notion.so/p1", await FindsAsync(carol, "meet your buddy the lynx"));
        }
    }
}
