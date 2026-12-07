// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Net;
using System.Xml.Linq;
using Llm.Api.Compliance;
using Llm.Api.Scorecard;
using Llm.Core.Data;
using Llm.Core.Scorecard;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

[Collection(nameof(AppCollection))]
public sealed class ScorecardReportTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp() =>
        app.Create(app.ConnectionStringFor("screport_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?> { ["Exports:ShowLabel"] = "true", ["Exports:Classification"] = "Confidential", ["Exports:Owner"] = "Example Ltd" });

    /// <summary>
    /// A kept week with the edges: a KPI with no number, one where less is better, one whose floor is its target, one of the
    /// company's own, a domain with no number at all, a gate, and domain weights that are not today's.
    /// </summary>
    private static async Task<DateOnly> KeepAWeekAsync(WebApplicationFactory<Program> f)
    {
        var week = KpiCatalog.WeekOf(DateTimeOffset.UtcNow).AddDays(-7);
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // The app may have measured last week itself already: this test says what it holds.
        await db.ScorecardWeeks.Where(w => w.Week == week).ExecuteDeleteAsync();
        await db.ScorecardValues.Where(v => v.Week == week).ExecuteDeleteAsync();
        db.ScorecardKpis.Add(new ScorecardKpi { Key = "own_labs", Custom = true, Domain = KpiCatalog.People, Name = "Labs held", Unit = "labs", Floor = 2, Target = 2 });
        db.ScorecardWeeks.Add(new ScorecardWeek
        {
            Week = week, Scope = "", MeasuredAt = DateTimeOffset.UtcNow, OnTrack = 80, AtRisk = 55, DomainWeights = """{"adoption":40,"safety":10}""",
            Gates = """[{"domain":"safety","why":"A critical incident was open."}]""",
        });
        ScorecardValue V(string kpi, string domain, double? value, double floor, double target, double weight) =>
            new() { Week = week, Scope = "", Kpi = kpi, Domain = domain, Value = value, Floor = floor, Target = target, Weight = weight, Source = KpiCatalog.Measured };
        db.ScorecardValues.AddRange(
            V("active_people", KpiCatalog.Adoption, 47, 20, 80, 2),
            V("active_days", KpiCatalog.Adoption, 3, 1, 4, 1),
            V("ways_used", KpiCatalog.Adoption, null, 1, 3, 5),
            V("first_token", KpiCatalog.Platform, 7, 15, 3, 1),
            V("gpu_use", KpiCatalog.Platform, 90, 2, 40, 1),
            V("own_labs", KpiCatalog.People, 2, 2, 2, 1),
            V("tasks_on_time", KpiCatalog.Delivery, null, 50, 90, 1),
            V("answers_liked", KpiCatalog.Safety, 70, 50, 90, 1));
        await db.SaveChangesAsync();
        return week;
    }

    private static Dictionary<string, string> Parts(byte[] file)
    {
        using var zip = new ZipArchive(new MemoryStream(file));
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var r = new StreamReader(e.Open());
            return r.ReadToEnd();
        });
    }

    [Fact]
    public async Task A_measured_week_leaves_as_labelled_marked_slides_and_a_workbook_that_works_its_scores_out()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var week = await KeepAWeekAsync(f);

        // What the workbook's formulas come to (checked in LibreOffice with the cached values taken out).
        var shown = (await admin.JsonAsync(await admin.GetAsync($"/api/admin/scorecard?week={week:yyyy-MM-dd}"))).GetProperty("card").GetProperty("score");
        Assert.Equal(69.5, shown.GetProperty("score").GetDouble());

        var xlsx = await admin.GetAsync($"/api/admin/scorecard/export?format=xlsx&week={week:yyyy-MM-dd}");
        await StatusAssert.Is(HttpStatusCode.OK, xlsx);
        Assert.EndsWith(".xlsx", xlsx.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var book = await xlsx.Content.ReadAsByteArrayAsync();
        Assert.NotNull(ExportMarks.Read(book));
        var sheets = Parts(book);
        Assert.Contains("fullCalcOnLoad=\"1\"", sheets["xl/workbook.xml"]);
        Assert.Contains("name=\"KPIs\"", sheets["xl/workbook.xml"]);
        Assert.Contains("Confidential · Example Ltd", sheets["xl/sharedStrings.xml"]);
        var formulas = sheets.Where(p => p.Key.StartsWith("xl/worksheets/", StringComparison.Ordinal))
            .SelectMany(p => XDocument.Parse(p.Value).Descendants().Where(e => e.Name.LocalName == "f")).ToList();
        // Three a KPI, four a domain, and the overall score and band.
        Assert.Equal(8 * 3 + 5 * 4 + 2, formulas.Count);

        var pptx = await admin.GetAsync($"/api/admin/scorecard/export?format=pptx&week={week:yyyy-MM-dd}");
        await StatusAssert.Is(HttpStatusCode.OK, pptx);
        var deck = await pptx.Content.ReadAsByteArrayAsync();
        Assert.NotNull(ExportMarks.Read(deck));
        var slides = Parts(deck).Where(p => p.Key.StartsWith("ppt/slides/slide", StringComparison.Ordinal))
            .OrderBy(p => int.Parse(p.Key[16..^4], System.Globalization.CultureInfo.InvariantCulture)).Select(p => p.Value).ToList();
        // The label is on every slide.
        Assert.All(slides, s => Assert.Contains("Confidential · Example Ltd", s));
        var words = string.Concat(slides);
        Assert.Contains("A critical incident was open.", words);
        Assert.Contains("Labs held", words);
        Assert.Contains("How it is scored", words);

        await using var scope = f.Services.CreateAsyncScope();
        var marks = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ExportMarks.AsNoTracking().Select(m => m.Format).ToListAsync();
        Assert.Equal(["pptx", "xlsx"], marks.Order());
    }

    [Fact]
    public async Task Only_a_week_with_numbers_leaves_and_only_for_who_may_see_the_scorecard()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        await KeepAWeekAsync(f);
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.GetAsync("/api/admin/scorecard/export?format=xlsx&week=2020-01-06"));
        await StatusAssert.Is(HttpStatusCode.NotFound, await admin.GetAsync($"/api/admin/scorecard/export?format=xlsx&group={Guid.NewGuid()}"));
        await StatusAssert.Is(HttpStatusCode.BadRequest, await admin.GetAsync("/api/admin/scorecard/export?format=pdf"));
        var name = "sr" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name, email = $"{name}@example.test" }));
        var person = await new TestBrowser(f).SignedInAsync(name, made.GetProperty("password").GetString()!);
        await StatusAssert.Is(HttpStatusCode.Forbidden, await person.GetAsync("/api/admin/scorecard/export?format=xlsx"));
    }
}
