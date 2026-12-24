// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Llm.Api.Knowledge;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Trusted answers: a company document has an owner, a day it was last verified and a day to look at it again; an answer says
/// which of those a source is, can be limited to verified ones, and a nightly report names what is stale, unowned or the same text twice.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class KnowledgeTrustTests(AppFixture app)
{
    private static async Task<Dictionary<string, Guid>> UploadAsync(TestBrowser admin, params (string Name, string Text)[] files)
    {
        var (id, _) = await KnowledgeTests.AddAsync(admin, new { name = "Policies " + Guid.NewGuid().ToString("N")[..4], kind = "upload", audience = "Everyone" });
        using var form = new MultipartFormDataContent();
        foreach (var (name, text) in files)
        {
            var part = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text));
            part.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
            form.Add(part, "files", name);
        }
        await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.PostAsync(new Uri($"/api/admin/knowledge/{id}/files", UriKind.Relative), form));
        await KnowledgeTests.SyncAgainAsync(admin, id);
        var docs = await admin.JsonAsync(await admin.GetAsync($"/api/admin/knowledge/{id}/documents"));
        return docs.EnumerateArray().ToDictionary(d => d.GetProperty("title").GetString()!, d => d.GetProperty("id").GetGuid());
    }

    [Fact]
    [Trait("Control", "GOV-14")]
    public async Task An_answer_says_who_owns_a_source_and_how_old_its_check_is_and_can_use_only_verified_ones()
    {
        await using var f = app.Create(app.ConnectionStringFor("trust_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>
        {
            ["Auth:DataKey"] = "a-data-key-for-trust-tests", ["Modules:embed"] = "true",
        });
        var admin = await KnowledgeTests.AdminAsync(f);
        var docs = await UploadAsync(admin,
            ("travel.md", "# Travel policy\n\nFlights over six hours may be booked in premium economy, approved by the budget owner."),
            ("old-travel.md", "# Old travel policy\n\nFlights over six hours may be booked in business class, approved by the budget owner."),
            ("copy.md", "# Travel policy\n\nFlights over six hours may be booked in premium economy, approved by the budget owner."));

        var found = await KnowledgeTests.SearchAsync(app, admin, "premium economy flights");
        Assert.All(found.GetProperty("results").EnumerateArray(), r => Assert.Equal("unverified", r.GetProperty("status").GetString()));

        // Verified with an owner: the answer says so, with its age. The old policy is past its review day.
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PutAsync($"/api/admin/knowledge/documents/{docs["travel.md"]}/trust", new { owner = "hr@example.com", verified = true, reviewBy = "2099-01-01" }));
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PutAsync($"/api/admin/knowledge/documents/{docs["old-travel.md"]}/trust", new { owner = "hr@example.com", verified = true, reviewBy = "2020-01-01" }));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PutAsync($"/api/admin/knowledge/documents/{docs["travel.md"]}/trust", new { reviewBy = "soon" }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.PutAsync($"/api/admin/knowledge/documents/{Guid.NewGuid()}/trust", new { owner = "x" }));
        var again = await KnowledgeTests.SearchAsync(app, admin, "premium economy flights");
        var by = again.GetProperty("results").EnumerateArray().ToDictionary(r => r.GetProperty("title").GetString()!);
        Assert.Equal("verified", by["travel.md"].GetProperty("status").GetString());
        Assert.Equal("hr@example.com", by["travel.md"].GetProperty("owner").GetString());
        Assert.Equal(0, by["travel.md"].GetProperty("age_days").GetInt32());
        Assert.Equal("review overdue", by["old-travel.md"].GetProperty("status").GetString());
        Assert.Equal("unverified", by["copy.md"].GetProperty("status").GetString());

        // The report: what is unverified, past its review day, without an owner, and the same text twice.
        var report = await admin.JsonAsync(await admin.GetAsync("/api/admin/knowledge/report"));
        Assert.Equal(1, report.GetProperty("verified").GetInt32());
        Assert.Equal(1, report.GetProperty("reviewOverdue").GetInt32());
        Assert.Equal(1, report.GetProperty("unverified").GetInt32());
        Assert.Equal(1, report.GetProperty("withoutOwner").GetInt32());
        Assert.Equal(1, report.GetProperty("duplicateGroups").GetInt32());
        Assert.Equal(2, report.GetProperty("duplicates")[0].GetArrayLength());
        // Kept once a night.
        var nightly = f.Services.GetRequiredService<KnowledgeTrustNightly>();
        Assert.True(await nightly.RunAsync(default));
        Assert.False(await nightly.RunAsync(default));
        var kept = await admin.JsonAsync(await admin.GetAsync($"/api/admin/knowledge/report?day={report.GetProperty("day").GetString()}"));
        Assert.Equal(1, kept.GetProperty("duplicateGroups").GetInt32());

        // Only verified ones: the setting, applied at once.
        await using var strict = app.Create(app.ConnectionStringFor("trust2_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>
        {
            ["Auth:DataKey"] = "a-data-key-for-trust-tests", ["Modules:embed"] = "true", ["Knowledge:TrustedOnly"] = "true",
        });
        var admin2 = await KnowledgeTests.AdminAsync(strict);
        var docs2 = await UploadAsync(admin2, ("travel.md", "# Travel policy\n\nFlights over six hours may be booked in premium economy."), ("draft.md", "# Draft\n\nFlights in premium economy need no approval."));
        Assert.Empty((await KnowledgeTests.SearchAsync(app, admin2, "premium economy flights")).GetProperty("results").EnumerateArray());
        await StatusAssert.Is(HttpStatusCode.OK, await admin2.PutAsync($"/api/admin/knowledge/documents/{docs2["travel.md"]}/trust", new { verified = true }));
        var only = (await KnowledgeTests.SearchAsync(app, admin2, "premium economy flights")).GetProperty("results").EnumerateArray().Select(r => r.GetProperty("title").GetString()).ToList();
        Assert.Equal(["travel.md"], only);
    }
}
