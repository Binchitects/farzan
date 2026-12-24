// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Llm.Api.Compliance.Questionnaires;
using Llm.Api.Insights;
using Llm.Api.Reports;
using Xunit.Abstractions;

namespace Llm.Tests;

/// <summary>
/// The questionnaire workbench: a customer's sheet is read into questions, each answered only from the controls and approved
/// policies (and left for a person when nothing covers it), and only what a person approved leaves in the file made at the end.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class QuestionnaireTests(AppFixture app, ITestOutputHelper output)
{
    private Task<TestBrowser> AdminAsync() => new TestBrowser(app.Factory).SignedInAsync("admin", AppFixture.AdminPassword);

    private static byte[] Workbook(params (string Id, string Question)[] rows)
    {
        var table = new ReportTable("Questions", [new ReportColumn("Question ID"), new ReportColumn("Question"), new ReportColumn("Answer")], [.. rows.Select(r => (object?[])[r.Id, r.Question, null])]);
        var now = DateTimeOffset.UtcNow;
        return ReportXlsx.Render(new ReportDocument("Customer security questionnaire", "", now, now, now, [], [], [table]));
    }

    private static async Task<HttpResponseMessage> UploadAsync(TestBrowser b, string name, byte[] bytes, string? title = null)
    {
        using var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(bytes);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(part, "file", name);
        if (title is not null)
        {
            form.Add(new StringContent(title), "title");
        }
        return await b.Http.PostAsync(new Uri("/api/admin/compliance/questionnaires", UriKind.Relative), form);
    }

    private static async Task EventuallyAsync(Func<Task<bool>> done)
    {
        for (var i = 0; i < 200 && !await done(); i++)
        {
            await Task.Delay(50);
        }
        Assert.True(await done());
    }

    [Fact]
    [Trait("Control", "GOV-13")]
    public async Task A_questionnaire_is_answered_from_the_controls_and_only_what_a_person_approved_leaves_in_the_file()
    {
        var admin = await AdminAsync();
        var upload = await UploadAsync(admin, "CAIQ-acme.xlsx", Workbook(
            ("A-1", "Do you enforce multi-factor authentication for access to the service?"),
            ("A-2", "Is customer data encrypted at rest?"),
            ("A-3", "Describe the catering arrangements for visiting auditors.")));
        var uploaded = await admin.JsonAsync(upload);
        var id = uploaded.GetProperty("id").GetGuid();
        Assert.Equal(("caiq", 3, 3), (uploaded.GetProperty("kind").GetString(), uploaded.GetProperty("questions").GetInt32(), uploaded.GetProperty("pending").GetInt32()));

        // Nobody without compliance rights reads or answers it.
        var name = "qn" + Guid.NewGuid().ToString("N")[..8];
        var madeUser = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test", displayName = "Quinn" }));
        var quinn = await new TestBrowser(app.Factory).SignedInAsync(name, madeUser.GetProperty("password").GetString()!);
        await StatusAssert.Is(HttpStatusCode.Forbidden, await quinn.GetAsync($"/api/admin/compliance/questionnaires/{id}"));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await UploadAsync(admin, "notes.csv", "just words\nand more words\n"u8.ToArray()));

        await StatusAssert.Is(HttpStatusCode.Accepted, await admin.PostAsync($"/api/admin/compliance/questionnaires/{id}/draft", new { redo = false }));
        async Task<JsonElement> DetailAsync() => await admin.JsonAsync(await admin.GetAsync($"/api/admin/compliance/questionnaires/{id}"));
        await EventuallyAsync(async () => (await DetailAsync()).GetProperty("questionnaire").GetProperty("pending").GetInt32() == 0);
        var detail = await DetailAsync();
        var items = detail.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("ref").GetString()!);
        var mfa = items["A-1"];
        Assert.Equal("suggested", mfa.GetProperty("state").GetString());
        Assert.Contains("IAM-03", mfa.GetProperty("evidence")[0].GetProperty("id").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("We meet this through IAM-03", mfa.GetProperty("answer").GetString(), StringComparison.Ordinal);
        Assert.Contains(items["A-2"].GetProperty("evidence").EnumerateArray(), e => e.GetProperty("id").GetString() == "control:DAT-05");
        // What nothing covers is left empty for a person: it is never made up.
        var catering = items["A-3"];
        Assert.Equal(("uncovered", ""), (catering.GetProperty("state").GetString(), catering.GetProperty("answer").GetString()));
        Assert.Empty(catering.GetProperty("evidence").EnumerateArray());

        // Nothing is approved yet: the file holds no answer.
        var before = TabularFiles.Read("q.xlsx", await (await admin.GetAsync($"/api/admin/compliance/questionnaires/{id}/export?format=xlsx")).Content.ReadAsByteArrayAsync());
        var sheetBefore = before.Single(s => s.Name.EndsWith("Questions", StringComparison.Ordinal));
        Assert.All(sheetBefore.Rows, r => Assert.Equal("Needs a person", r[^1]));
        Assert.All(sheetBefore.Rows, r => Assert.True(r[2] is null or ""));

        // A person approves one, writes the uncovered one by hand and approves it; the suggestion left alone stays out.
        var mfaId = mfa.GetProperty("id").GetGuid();
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PostAsync($"/api/admin/compliance/questionnaires/{id}/approve", new { items = new[] { mfaId } }));
        Assert.Equal(0, (await admin.JsonAsync(await admin.PostAsync($"/api/admin/compliance/questionnaires/{id}/approve", new { items = new[] { catering.GetProperty("id").GetGuid() } }))).GetProperty("approved").GetInt32());
        await StatusAssert.Is(HttpStatusCode.OK, await admin.PutAsync($"/api/admin/compliance/questionnaires/{id}/items/{catering.GetProperty("id").GetGuid()}", new { answer = "Visitors are offered water and coffee." }));
        await admin.PostAsync($"/api/admin/compliance/questionnaires/{id}/approve", new { items = new[] { catering.GetProperty("id").GetGuid() } });

        var export = await admin.GetAsync($"/api/admin/compliance/questionnaires/{id}/export?format=xlsx");
        await StatusAssert.Is(HttpStatusCode.OK, export);
        var sheet = TabularFiles.Read("q.xlsx", await export.Content.ReadAsByteArrayAsync()).Single(s => s.Name.EndsWith("Questions", StringComparison.Ordinal));
        var byRef = sheet.Rows.ToDictionary(r => (string)r[0]!);
        Assert.StartsWith("We meet this through IAM-03", (string)byRef["A-1"][2]!, StringComparison.Ordinal);
        Assert.StartsWith("Approved by admin", (string)byRef["A-1"][^1]!, StringComparison.Ordinal);
        Assert.Contains("IAM-03", (string)byRef["A-1"][^2]!, StringComparison.Ordinal);
        Assert.Equal("Visitors are offered water and coffee.", byRef["A-3"][2]);
        // The answer nobody approved is not in the file, only its row.
        Assert.True(byRef["A-2"][2] is null or "");
        Assert.Equal("Needs a person", byRef["A-2"][^1]);
        // The sheet's own answer column was used: no column is added for it.
        Assert.DoesNotContain("Arena answer (approved)", sheet.Header);

        // An approval can be taken back; a changed answer waits for approval again.
        await admin.PostAsync($"/api/admin/compliance/questionnaires/{id}/withdraw", new { items = new[] { mfaId } });
        Assert.Equal("suggested", (await DetailAsync()).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == mfaId).GetProperty("state").GetString());

        await StatusAssert.Is(HttpStatusCode.NoContent, await admin.Http.DeleteAsync(new Uri($"/api/admin/compliance/questionnaires/{id}", UriKind.Relative)));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.GetAsync($"/api/admin/compliance/questionnaires/{id}"));
    }

    /// <summary>The hand-labelled set: each question and the controls that rightly answer it (any one of them is a hit).</summary>
    private static readonly (string Question, string[] Controls)[] Labelled =
    [
        ("Do you enforce multi-factor authentication for access to the service?", ["IAM-03"]),
        ("Are user sessions terminated after a period of inactivity?", ["IAM-02"]),
        ("Do you encrypt customer data at rest?", ["DAT-05"]),
        ("Is data encrypted in transit using TLS?", ["NET-01"]),
        ("Do you keep audit logs of user activity and administrator actions?", ["LOG-01"]),
        ("Are audit logs protected from being altered?", ["LOG-03"]),
        ("Can logs be forwarded to the customer's SIEM?", ["LOG-04"]),
        ("Do you perform regular backups and test that they can be restored?", ["OPS-01"]),
        ("How are security incidents detected, reported and handled within legal deadlines?", ["MON-02"]),
        ("Is code generated by AI executed in an isolated environment?", ["OPS-02"]),
        ("Can individuals request an export of their personal data?", ["DAT-03", "DAT-06"]),
        ("Do you conduct periodic risk assessments and track treatment?", ["GOV-04"]),
        ("Do you keep a register of suppliers and review them?", ["GOV-08"]),
        ("Are known vulnerabilities in the software you ship checked before release?", ["GOV-03", "VUL-01"]),
        ("Is privileged access reviewed periodically?", ["IAM-07"]),
        ("Is access granted on the principle of least privilege through roles?", ["IAM-05"]),
        ("Can data be placed under legal hold?", ["DAT-02"]),
        ("Do you maintain an inventory of AI systems and assess their risk?", ["GOV-09"]),
        ("Can API keys be revoked and are they tied to a person?", ["IAM-06"]),
        ("Are employees required to accept an acceptable use policy?", ["GOV-02", "GOV-06"]),
    ];

    /// <summary>Written after the lookup was tuned on the set above, and not tuned on: the fairer number.</summary>
    private static readonly (string Question, string[] Controls)[] HeldOut =
    [
        ("Do you require users to use strong passwords?", ["IAM-01"]),
        ("Are the accounts of leavers disabled promptly?", ["IAM-04"]),
        ("How long are logs retained?", ["LOG-02"]),
        ("Do you monitor the availability of the service and alert on failures?", ["MON-01"]),
        ("Is personal data kept from being sent to AI models?", ["DAT-04"]),
        ("Is a software bill of materials available for each release?", ["GOV-03"]),
        ("Do plugins or extensions run with restricted permissions?", ["OPS-03"]),
        ("Do you restrict network access to approved IP addresses?", ["NET-02"]),
    ];

    private static readonly string[] Unanswerable =
    [
        "Describe the catering arrangements for visiting auditors.",
        "How many employees do you have in Switzerland?",
        "What colour is your corporate logo?",
        "Which airline do you use for business travel?",
    ];

    [Fact]
    public void The_nearest_controls_answer_the_labelled_questions_and_nothing_answers_the_others()
    {
        var index = new PassageIndex(Questionnaires.ControlPassages());
        int first = 0, three = 0, heldFirst = 0, heldThree = 0;
        foreach (var (question, controls) in HeldOut)
        {
            var found = index.Search(question, 3).Select(f => f.Passage.Id["control:".Length..]).ToList();
            heldFirst += found.Count > 0 && controls.Contains(found[0]) ? 1 : 0;
            heldThree += found.Any(controls.Contains) ? 1 : 0;
            if (found.Count == 0 || !controls.Contains(found[0]))
            {
                output.WriteLine($"HELD-OUT MISS: \"{question}\" wanted {string.Join("/", controls)}, got [{string.Join(", ", found)}]");
            }
        }
        foreach (var (question, controls) in Labelled)
        {
            var found = index.Search(question, 3).Select(f => f.Passage.Id["control:".Length..]).ToList();
            first += found.Count > 0 && controls.Contains(found[0]) ? 1 : 0;
            three += found.Any(controls.Contains) ? 1 : 0;
            if (found.Count == 0 || !controls.Contains(found[0]))
            {
                output.WriteLine($"MISS: \"{question}\" wanted {string.Join("/", controls)}, got [{string.Join(", ", found)}]");
            }
        }
        var wrongly = Unanswerable.Count(q => index.Search(q, 3).Count > 0);
        output.WriteLine($"MEASURED questionnaire lookup (words): first {first}/{Labelled.Length}, in three {three}/{Labelled.Length}; found something for {wrongly}/{Unanswerable.Length} questions nothing covers");
        output.WriteLine($"MEASURED held-out (not tuned on): first {heldFirst}/{HeldOut.Length}, in three {heldThree}/{HeldOut.Length}");
        Assert.True(heldThree >= HeldOut.Length / 2, $"held-out in three was {heldThree}/{HeldOut.Length}");
        Assert.True(first >= Labelled.Length * 0.7, $"first was {first}/{Labelled.Length}");
        Assert.True(three >= Labelled.Length * 0.8, $"in three was {three}/{Labelled.Length}");
        Assert.Equal(0, wrongly);
    }
}
