// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>The knowledge-gap report: what nobody could answer, the sources behind answers rated down, documents never found, and questions sent to an owner.</summary>
[Collection(nameof(AppCollection))]
public sealed class KnowledgeGapTests(AppFixture app)
{
    [Fact]
    [Trait("Control", "GOV-15")]
    public async Task Questions_nobody_could_answer_and_documents_never_found_are_reported_without_naming_who_asked_and_go_after_their_days()
    {
        await using var f = app.Create(app.ConnectionStringFor("gaps_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(), new Dictionary<string, string?>
        {
            ["Auth:DataKey"] = "a-data-key-for-gap-tests", ["Modules:embed"] = "true", ["Knowledge:QuestionDays"] = "30",
        });
        var admin = await KnowledgeTests.AdminAsync(f);
        var (id, _) = await KnowledgeTests.AddAsync(admin, new { name = "Handbook " + Guid.NewGuid().ToString("N")[..4], kind = "upload", audience = "Everyone" });
        using var form = new MultipartFormDataContent();
        foreach (var (name, text) in new[] { ("leave.md", "# Leave\n\nAnnual leave is thirty days a year."), ("parking.md", "# Parking\n\nThe garage opens at seven.") })
        {
            var part = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text));
            part.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
            form.Add(part, "files", name);
        }
        await StatusAssert.Is(HttpStatusCode.OK, await admin.Http.PostAsync(new Uri($"/api/admin/knowledge/{id}/files", UriKind.Relative), form));
        await KnowledgeTests.SyncAgainAsync(admin, id);
        var docs = (await admin.JsonAsync(await admin.GetAsync($"/api/admin/knowledge/{id}/documents"))).EnumerateArray().ToDictionary(d => d.GetProperty("title").GetString()!, d => d.GetProperty("id").GetGuid());

        await KnowledgeTests.SearchAsync(app, admin, "annual leave days");
        await KnowledgeTests.SearchAsync(app, admin, "qqqzzzxxx");
        await KnowledgeTests.SearchAsync(app, admin, "QQQZZZXXX?");
        var gaps = await admin.JsonAsync(await admin.GetAsync("/api/admin/knowledge/gaps"));
        Assert.True(gaps.GetProperty("questions").GetInt32() == 3, gaps.GetRawText());
        Assert.True(gaps.GetProperty("unanswered").GetArrayLength() == 1, gaps.GetRawText());
        var unanswered = gaps.GetProperty("unanswered")[0];
        _ = gaps.GetRawText();
        Assert.Equal(2, unanswered.GetProperty("times").GetInt32());
        // Only the leave page held words of a question: the parking page was never found.
        Assert.Equal("parking.md", Assert.Single(gaps.GetProperty("neverFound").EnumerateArray()).GetProperty("title").GetString());
        Assert.DoesNotContain("userId", gaps.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // An owner is asked: the document's owner when it has one, the admins when not.
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PutAsync($"/api/admin/knowledge/documents/{docs["leave.md"]}/trust", new { owner = "hr@example.com" }));
        var ask = await admin.JsonAsync(await admin.PostAsync("/api/knowledge/ask-owner", new { question = "Does leave carry over?", document = docs["leave.md"] }));
        Assert.Equal("hr@example.com", ask.GetProperty("owner").GetString());
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.PostAsync("/api/knowledge/ask-owner", new { question = " " }));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.PostAsync("/api/knowledge/ask-owner", new { question = "x?", document = Guid.NewGuid() }));
        var asks = (await admin.JsonAsync(await admin.GetAsync("/api/admin/knowledge/gaps"))).GetProperty("asks");
        Assert.Equal("open", asks[0].GetProperty("state").GetString());
        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.PostAsync($"/api/admin/knowledge/gaps/asks/{asks[0].GetProperty("id").GetGuid()}/answered"));

        // Past their days, the questions go, and so do the counts of what was found.
        await using (var scope = f.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.KnowledgeQuestions.ExecuteUpdateAsync(u => u.SetProperty(q => q.At, DateTimeOffset.UtcNow.AddDays(-31)));
            await Llm.Api.Knowledge.KnowledgeGaps.ForgetAsync(db, 30, DateTimeOffset.UtcNow, default);
            Assert.Equal(0, await db.KnowledgeQuestions.CountAsync());
        }
    }
}
