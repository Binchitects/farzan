// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Llm.Api.Compliance;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Llm.Tests;

/// <summary>
/// Labels and marks on what leaves Arena: every report, written report and canvas export carries a signed code (and is
/// recorded with its hash), so a leaked copy names who exported it and when, an exact copy by its bytes and a changed copy
/// by its mark; a forged mark names no one; the label is shown when asked; nothing is marked when marks are off.
/// </summary>
[Collection(nameof(AppCollection))]
public sealed class ExportMarkTests(AppFixture app)
{
    private WebApplicationFactory<Program> NewApp(Dictionary<string, string?>? settings = null) =>
        app.Create(app.ConnectionStringFor("exp_" + Guid.NewGuid().ToString("N")[..8]), new FakeGateway(),
            new Dictionary<string, string?>(settings ?? []) { ["Auth:DataKey"] = "a-data-key-for-export-tests" });

    private static async Task<(bool Found, string? Person, string? How)> LookupAsync(TestBrowser who, byte[] file, string name)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(file), "file", name } };
        var res = await who.Http.PostAsync(new Uri("/api/admin/security/exports/lookup", UriKind.Relative), form);
        await StatusAssert.Is(HttpStatusCode.OK, res);
        var body = await who.JsonAsync(res);
        return body.GetProperty("found").GetBoolean() ? (true, body.GetProperty("person").GetString(), body.GetProperty("how").GetString()) : (false, null, null);
    }

    private static async Task<byte[]> WrittenReportAsync(TestBrowser admin, string format) =>
        await (await admin.PostAsync("/api/admin/requests/report/file", new { title = "Leak", markdown = "# Secret plan\n\nTop secret.", format })).Content.ReadAsByteArrayAsync();

    [Fact]
    [Trait("Control", "DAT-08")]
    public async Task Every_format_carries_a_signed_mark_an_exact_copy_and_a_changed_one_name_who_exported_it_and_a_forged_one_no_one()
    {
        await using var f = NewApp();
        var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
        var md = await WrittenReportAsync(admin, "md");
        var docx = await WrittenReportAsync(admin, "docx");
        var xlsx = await (await admin.GetAsync("/api/admin/requests/numbers/file?format=xlsx")).Content.ReadAsByteArrayAsync();
        var csv = await (await admin.GetAsync("/api/admin/requests/numbers/file?format=csv")).Content.ReadAsByteArrayAsync();
        var pdf = await (await admin.GetAsync("/api/admin/requests/numbers/file?format=pdf")).Content.ReadAsByteArrayAsync();
        foreach (var (bytes, name) in new[] { (md, "a.md"), (docx, "a.docx"), (xlsx, "a.xlsx"), (csv, "a.csv"), (pdf, "a.pdf") })
        {
            Assert.NotNull(ExportMarks.Read(bytes));
            var (found, person, how) = await LookupAsync(admin, bytes, name);
            Assert.True(found, name);
            Assert.Equal("admin", person);
            Assert.Contains("byte for byte", how, StringComparison.Ordinal);
        }
        // A Word file someone opened and changed: its mark still names the export.
        var changed = Change(docx);
        Assert.NotEqual(docx, changed);
        var (again, by, why) = await LookupAsync(admin, changed, "changed.docx");
        Assert.True(again);
        Assert.Equal("admin", by);
        Assert.Contains("changed since", why, StringComparison.Ordinal);
        // A Markdown file edited by hand: the same.
        Assert.True((await LookupAsync(admin, [.. Encoding.UTF8.GetBytes("edited\n"), .. md], "edited.md")).Found);
        // A mark made up (a code that was never signed here) names no one, and the try is audited.
        var forged = Encoding.UTF8.GetBytes("# x\n<!-- ArenaExport: ABCDEFGHJKLM.0123456789abcdef -->\n");
        Assert.False((await LookupAsync(admin, forged, "forged.md")).Found);
        var audit = (await admin.JsonAsync(await admin.GetAsync("/api/admin/audit?action=export.lookup"))).EnumerateArray().ToList();
        Assert.Contains(audit, e => e.GetProperty("detail").GetString()!.Contains("not signed here", StringComparison.Ordinal));

        // A person without security.read may not look.
        var name2 = "ex" + Guid.NewGuid().ToString("N")[..8];
        var made = await admin.JsonAsync(await admin.PostAsync("/api/admin/people", new { userName = name2, email = $"{name2}@example.test" }));
        var member = await new TestBrowser(f).SignedInAsync(name2, made.GetProperty("password").GetString()!);
        using var form = new MultipartFormDataContent { { new ByteArrayContent(md), "file", "a.md" } };
        await StatusAssert.Is(HttpStatusCode.Forbidden, await member.Http.PostAsync(new Uri("/api/admin/security/exports/lookup", UriKind.Relative), form));
    }

    /// <summary>A Word file opened and saved with a word changed: its document part rewritten, its other parts kept.</summary>
    private static byte[] Change(byte[] docx)
    {
        var ms = new MemoryStream();
        ms.Write(docx);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            var entry = zip.GetEntry("word/document.xml")!;
            string xml;
            using (var r = new StreamReader(entry.Open()))
            {
                xml = r.ReadToEnd();
            }
            entry.Delete();
            using var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            w.Write(xml.Replace("Top secret", "Not so secret", StringComparison.Ordinal));
        }
        return ms.ToArray();
    }

    [Fact]
    public async Task The_label_is_shown_when_asked_and_nothing_is_marked_when_marks_are_off()
    {
        await using (var f = NewApp(new() { ["Exports:ShowLabel"] = "true", ["Exports:Classification"] = "Confidential", ["Exports:Owner"] = "Binchitects" }))
        {
            var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
            var md = Encoding.UTF8.GetString(await WrittenReportAsync(admin, "md"));
            Assert.StartsWith("*Confidential · Binchitects · exported by admin on ", md, StringComparison.Ordinal);
            var csv = Encoding.UTF8.GetString(await (await admin.GetAsync("/api/admin/requests/numbers/file?format=csv")).Content.ReadAsByteArrayAsync());
            Assert.StartsWith("\uFEFF# Confidential · Binchitects · exported by admin", csv, StringComparison.Ordinal);
        }
        await using (var f = NewApp(new() { ["Exports:Watermark"] = "false" }))
        {
            var admin = await new TestBrowser(f).SignedInAsync("admin", AppFixture.AdminPassword);
            var md = await WrittenReportAsync(admin, "md");
            Assert.Null(ExportMarks.Read(md));
            Assert.False((await LookupAsync(admin, md, "a.md")).Found);
        }
    }

    [Fact]
    public async Task A_picture_keeps_its_mark_in_its_metadata_and_stays_a_picture()
    {
        await using var f = NewApp();
        await using var scope = f.Services.CreateAsyncScope();
        var marks = scope.ServiceProvider.GetRequiredService<ExportMarks>();
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var (marked, code) = await marks.MarkAsync(png, "png", "dot.png", null, null, CancellationToken.None);
        Assert.NotNull(code);
        Assert.StartsWith(code + ".", ExportMarks.Read(marked));
        // Still a PNG: its signature first, its IEND last, the tEXt chunk between.
        Assert.Equal(png[..8], marked[..8]);
        Assert.Equal(png[^12..], marked[^12..]);
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xD9];
        var (jmarked, jcode) = await marks.MarkAsync(jpeg, "jpg", "x.jpg", null, null, CancellationToken.None);
        Assert.StartsWith(jcode + ".", ExportMarks.Read(jmarked));
        Assert.Equal([0xFF, 0xD8, 0xFF, 0xFE], jmarked[..4]);
    }
}
