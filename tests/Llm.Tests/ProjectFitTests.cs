// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Text;
using System.Text.Json;
using Llm.Api.Gateway;
using Llm.Api.Projects;
using Llm.Core.Chat;
using Llm.Core.Data;
using Llm.Core.Gateway;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// The project of an API request (its key's, named by X-Arena-Project or metadata.project, refused when not the person's),
/// and use outside the plan: a request with no project read by a model against the person's projects, an API key's never
/// taken as unrelated for coming through a key, one whose words are not kept not judged.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class ProjectFitTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp() => app.Create(app.ConnectionStringFor("pfit_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
        new Dictionary<string, string?> { ["Projects:JudgeModel"] = "Qwen3.8-Flash-Next" });

    private static async Task<HttpResponseMessage> AskAsync(WebApplicationFactory<Program> f, string key, string text, string? header = null, string? metadataProject = null)
    {
        var client = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://gateway.{AppFixture.Domain}"), HandleCookies = false });
        object body = metadataProject is null
            ? new { model = "Qwen3.8-Flash-Next", messages = new[] { new { role = "user", content = text } } }
            : new { model = "Qwen3.8-Flash-Next", messages = new[] { new { role = "user", content = text } }, metadata = new { project = metadataProject } };
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri("/v1/chat/completions", UriKind.Relative))
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new("Bearer", key);
        if (header is not null)
        {
            req.Headers.Add("X-Arena-Project", header);
        }
        var res = await client.SendAsync(req);
        await res.Content.LoadIntoBufferAsync();
        return res;
    }

    private static async Task<List<GatewayRequest>> BookedAsync(WebApplicationFactory<Program> f, Guid user, int atLeast)
    {
        await f.Services.GetRequiredService<ModelGateway>().FlushAsync(CancellationToken.None);
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        for (var waited = 0; ; waited += 50)
        {
            var rows = await db.GatewayRequests.AsNoTracking().Where(r => r.UserId == user && r.Call == "chat").OrderBy(r => r.StartedAt).ToListAsync();
            if (rows.Count >= atLeast || waited > 10_000)
            {
                return rows;
            }
            await Task.Delay(50);
        }
    }

    private static async Task<(Guid Id, string Name, string Key, TestBrowser Browser)> PersonAsync(WebApplicationFactory<Program> f, TestBrowser admin)
    {
        var name = "pf" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var browser = await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!);
        return (made.GetProperty("id").GetGuid(), name, made.GetProperty("apiKey").GetString()!, browser);
    }

    private static async Task<Guid> ProjectAsync(TestBrowser admin, string name, string description, Guid? member)
    {
        var id = (await admin.JsonAsync(await admin.PostAsync("/api/projects", new { name, description }))).GetProperty("id").GetGuid();
        if (member is { } m)
        {
            await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync($"/api/projects/{id}/members", new { userIds = new[] { m }, role = "contributor" }));
        }
        return id;
    }

    [Fact]
    [Trait("Control", "DAT-09")]
    public async Task A_request_names_its_project_by_header_or_metadata_one_not_theirs_is_refused_and_an_owner_moves_their_key_into_a_project()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (id, _, key, me) = await PersonAsync(f, admin);
        var mine = await ProjectAsync(admin, "Billing " + Guid.NewGuid().ToString("N")[..6], "The invoices service.", id);
        var notMine = await ProjectAsync(admin, "Secret " + Guid.NewGuid().ToString("N")[..6], "Not theirs.", null);

        await StatusAssert.Is(HttpStatusCode.OK, await AskAsync(f, key, "first", header: mine.ToString()));
        var byName = (await admin.JsonAsync(await admin.GetAsync($"/api/projects/{mine}"))).GetProperty("name").GetString()!;
        await StatusAssert.Is(HttpStatusCode.OK, await AskAsync(f, key, "second", metadataProject: byName.ToUpperInvariant()));
        var refused = await AskAsync(f, key, "third", header: notMine.ToString());
        await StatusAssert.Is(HttpStatusCode.Forbidden, refused);
        Assert.Contains("project_not_allowed", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await StatusAssert.Is(HttpStatusCode.OK, await AskAsync(f, key, "fourth"));

        // The refused one has its ledger line too: no project, no cost.
        var booked = await BookedAsync(f, id, 4);
        Assert.Equal([(mine, "header"), (mine, "metadata"), ((Guid?)null, (string?)null), ((Guid?)null, (string?)null)], booked.Select(r => (r.ProjectId, r.ProjectSource)));
        Assert.Equal((GatewayRequest.Refused, "project_not_allowed", 0m), (booked[2].Status, booked[2].Refusal, booked[2].Cost));

        // Their own key, moved into their project: what it asks from now on counts there.
        var own = await me.JsonAsync(await me.PostAsync("/api/account/keys/own", new { name = "CI" }));
        var token = own.GetProperty("key").GetProperty("id").GetString()!;
        await StatusAssert.Is(HttpStatusCode.Forbidden, await me.PutAsync($"/api/account/keys/own/{token}", new { name = "CI", projectId = notMine, setProject = true }));
        await StatusAssert.Is(HttpStatusCode.OK, await me.PutAsync($"/api/account/keys/own/{token}", new { name = "CI", projectId = mine, setProject = true }));
        await StatusAssert.Is(HttpStatusCode.OK, await AskAsync(f, own.GetProperty("apiKey").GetString()!, "fifth"));
        var last = (await BookedAsync(f, id, 5)).Last();
        Assert.Equal((mine, "key"), ((Guid)last.ProjectId!, last.ProjectSource!));
    }

    [Fact]
    [Trait("Control", "DAT-09")]
    public async Task Requests_with_no_project_are_read_against_the_persons_projects_an_api_keys_judged_like_any_and_words_not_kept_are_not_judged()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var (id, name, key, _) = await PersonAsync(f, admin);
        var (loner, _, lonerKey, _) = await PersonAsync(f, admin);
        var billing = await ProjectAsync(admin, "Billing " + Guid.NewGuid().ToString("N")[..6], "The invoices service.", id);
        await ProjectAsync(admin, "Search " + Guid.NewGuid().ToString("N")[..6], "The search page.", id);

        await AskAsync(f, key, "Why does the invoice total round wrong? [project 1]");
        await AskAsync(f, key, "Plan my holiday in Rome");
        await AskAsync(f, lonerKey, "Anything at all");
        await f.Services.GetRequiredService<RequestLogWriter>().FlushAsync();
        var rows = await BookedAsync(f, id, 2);
        await BookedAsync(f, loner, 1);
        // One more of theirs whose words were never kept (as when the request log of API requests is off).
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.GatewayRequests.Add(new GatewayRequest
            {
                StartedAt = DateTimeOffset.UtcNow.AddDays(-1), EndedAt = DateTimeOffset.UtcNow.AddDays(-1), Surface = "api", Call = "chat", CreditKind = "api", UserId = id,
                Model = "Qwen3.8-Flash-Next", Status = "done", KeyHash = rows[0].KeyHash,
            });
            await db.SaveChangesAsync();
        }

        Assert.True(await f.Services.GetRequiredService<ProjectJudge>().JudgeAsync(CancellationToken.None) >= 4);
        await using var check = f.Services.CreateAsyncScope();
        var all = await check.ServiceProvider.GetRequiredService<AppDbContext>().GatewayRequests.AsNoTracking().Where(r => r.Call == "chat" && (r.UserId == id || r.UserId == loner))
            .OrderBy(r => r.StartedAt).ToListAsync();
        var mine = all.Where(r => r.UserId == id).ToList();
        // The oldest: no words kept; then the invoice question, put in Billing; then the holiday, outside every project.
        Assert.Equal((ProjectJudge.Unjudged, (Guid?)null), (mine[0].ProjectFit, mine[0].ProjectId));
        Assert.Equal((ProjectJudge.Related, (Guid?)billing, "inferred"), (mine[1].ProjectFit, mine[1].ProjectId, mine[1].ProjectSource));
        Assert.Equal((ProjectJudge.Unrelated, (Guid?)null), (mine[2].ProjectFit, mine[2].ProjectId));
        Assert.Equal("Nothing to do with work.", mine[2].ProjectFitReason);
        Assert.Equal(ProjectJudge.NoProject, all.Single(r => r.UserId == loner).ProjectFit);

        // The request log's numbers and Accounting say so.
        var n = await admin.JsonAsync(await admin.GetAsync($"/api/admin/requests/numbers?person={name}&fit=unrelated"));
        Assert.Equal(1, n.GetProperty("requests").GetInt32());
    }

    [Theory]
    [InlineData("{\"r\": 1, \"project\": 2, \"why\": \"a\"}\n{\"r\": 2, \"project\": null, \"why\": \"b\"}", 1, 1)]
    [InlineData("noise\n{\"r\": 9, \"project\": 1}\n{\"r\": 1, \"project\": 7}", -1, -1)]
    public void The_judges_lines_are_taken_only_when_they_name_a_request_and_a_project_that_exist(string said, int first, int second)
    {
        var found = ProjectJudge.Parse(said, requests: 2, projects: 2);
        Assert.Equal(first, found.TryGetValue(0, out var a) ? a.Project ?? -2 : -1);
        if (second >= 0)
        {
            Assert.Null(found[1].Project);
        }
        else
        {
            Assert.False(found.ContainsKey(1));
        }
    }
}
