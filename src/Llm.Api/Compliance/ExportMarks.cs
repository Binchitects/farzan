// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.IO.Compression;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Llm.Api.Access;
using Llm.Api.Identity;
using Llm.Core.Compliance;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Compliance;

/// <summary>Configuration section "Exports" (Settings → Exports): the label on what leaves Arena, and its mark.</summary>
public sealed class ExportOptions
{
    /// <summary>Show the label on each page, sheet or file.</summary>
    public bool ShowLabel { get; set; }

    /// <summary>The classification: Internal, Confidential, Restricted…</summary>
    public string Classification { get; set; } = "Internal";

    /// <summary>Whose it is: the company.</summary>
    public string? Owner { get; set; }

    /// <summary>Write a signed export code into each file and keep its hash, so a leaked copy names who took it.</summary>
    public bool Watermark { get; set; } = true;
}

/// <summary>What a file's mark says when it is looked up: the export, and how it was found.</summary>
public sealed record ExportFound(string Code, string Person, string What, string Format, string? Label, DateTimeOffset At, string How);

/// <summary>
/// Labels and marks on what leaves Arena. Each export gets a code, signed with the app's data key (so a mark cannot be made
/// up), written where the format keeps it out of the way: Word, Excel and PowerPoint in a custom document property, a PDF
/// in a comment after its end, Markdown and HTML in a comment, CSV in a first comment line, a PNG in a text chunk, a JPEG in
/// a comment segment. Every export is recorded with its SHA-256, so an exact copy is found by its bytes alone, and a copy
/// that was changed by its code. A pixel mark that survives a picture being saved again is not made: a picture re-saved
/// keeps neither its metadata nor its hash.
/// </summary>
public sealed partial class ExportMarks(AppDbContext db, IOptionsMonitor<ExportOptions> options, IOptions<AuthOptions> auth, Audit audit, TimeProvider clock)
{
    public const string Property = "ArenaExport";

    /// <summary>The visible label as the settings say it, or null when it is not shown.</summary>
    public string? Label(string person)
    {
        var o = options.CurrentValue;
        if (!o.ShowLabel)
        {
            return null;
        }
        var parts = new[] { o.Classification?.Trim(), o.Owner?.Trim(), $"exported by {person} on {clock.GetUtcNow().UtcDateTime:yyyy-MM-dd} UTC" };
        return string.Join(" · ", parts.Where(x => !string.IsNullOrEmpty(x)));
    }

    /// <summary>The file marked (when watermarks are on) and recorded; its code, or null when nothing was written into it.</summary>
    public async Task<(byte[] Bytes, string? Code)> MarkAsync(byte[] bytes, string format, string name, AppUser? user, string? label, CancellationToken ct)
    {
        var o = options.CurrentValue;
        if (!o.Watermark)
        {
            return (bytes, null);
        }
        var code = NewCode();
        var stamp = $"{code}.{Sign(code)}";
        var marked = format.ToLowerInvariant() switch
        {
            "docx" or "xlsx" or "pptx" => MarkOffice(bytes, stamp),
            "pdf" => [.. bytes, .. Encoding.ASCII.GetBytes($"\n%{Property}:{stamp}\n")],
            "md" => [.. bytes, .. Encoding.UTF8.GetBytes($"\n<!-- {Property}: {stamp} -->\n")],
            "html" => [.. bytes, .. Encoding.UTF8.GetBytes($"\n<!-- {Property}: {stamp} -->\n")],
            // After a byte order mark (Excel's cue for UTF-8), which stays first.
            "csv" => bytes.AsSpan().StartsWith((byte[])[0xEF, 0xBB, 0xBF])
                ? [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes($"# {(label is null ? "" : label + " · ")}{Property}: {stamp}\r\n"), .. bytes.AsSpan(3)]
                : [.. Encoding.UTF8.GetBytes($"# {(label is null ? "" : label + " · ")}{Property}: {stamp}\r\n"), .. bytes],
            "png" => MarkPng(bytes, stamp),
            "jpg" or "jpeg" => MarkJpeg(bytes, stamp),
            _ => bytes,
        };
        db.ExportMarks.Add(new ExportMark
        {
            Code = code, UserId = user?.Id, Person = user?.UserName ?? "(nobody signed in)", What = name.Length > 300 ? name[..300] : name, Format = format, Label = label,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(marked)), Size = marked.LongLength, At = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        return (marked, code);
    }

    /// <summary>Who exported this file: by its bytes' hash (an exact copy), else by the signed code written into it. Audited.</summary>
    public async Task<ExportFound?> LookupAsync(byte[] bytes, string? fileName, CancellationToken ct)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var how = "the file is the one exported, byte for byte";
        var mark = await db.ExportMarks.AsNoTracking().FirstOrDefaultAsync(m => m.Sha256 == hash, ct);
        if (mark is null && Read(bytes) is { } stamp)
        {
            var (code, signature) = (stamp[..stamp.IndexOf('.')], stamp[(stamp.IndexOf('.') + 1)..]);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(code)), Encoding.ASCII.GetBytes(signature)))
            {
                await audit.WriteAsync("export.lookup", fileName, success: false, detail: $"a mark not signed here ({code})");
                return null;
            }
            mark = await db.ExportMarks.AsNoTracking().FirstOrDefaultAsync(m => m.Code == code, ct);
            how = "the file was changed since, and its mark names the export";
        }
        await audit.WriteAsync("export.lookup", fileName, success: mark is not null, detail: mark is null ? "no mark found" : $"{mark.Code}, exported by {mark.Person}");
        return mark is null ? null : new ExportFound(mark.Code, mark.Person, mark.What, mark.Format, mark.Label, mark.At, how);
    }

    /// <summary>A code no one can guess or confuse: 12 letters and digits, no O, I, 0 or 1.</summary>
    private static string NewCode()
    {
        const string Letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        return string.Concat(RandomNumberGenerator.GetBytes(12).Select(b => Letters[b % Letters.Length]));
    }

    /// <summary>The code's signature: HMAC-SHA256 with the app's data key, 16 hex characters.</summary>
    private string Sign(string code)
    {
        var key = Encoding.UTF8.GetBytes(auth.Value.DataKey is { Length: > 0 } k ? k : "no-data-key");
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes("export:" + code)))[..16];
    }

    [GeneratedRegex(@"ArenaExport(?::\s?|\x00)([A-HJ-NP-Z2-9]{12}\.[0-9a-f]{16})")]
    private static partial Regex Stamp();

    /// <summary>The stamp a file carries: in an Office file's custom properties, else anywhere in its bytes.</summary>
    public static string? Read(byte[] bytes)
    {
        if (bytes.Length > 4 && bytes[0] == 'P' && bytes[1] == 'K')
        {
            try
            {
                using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
                if (zip.GetEntry("docProps/custom.xml") is { } custom)
                {
                    using var s = custom.Open();
                    var text = XDocument.Load(s).Descendants().FirstOrDefault(e => (string?)e.Attribute("name") == Property)?.Value;
                    if (text is not null && Stamp().Match($"{Property}:{text}") is { Success: true } m)
                    {
                        return m.Groups[1].Value;
                    }
                }
            }
            catch (InvalidDataException)
            {
                // Not a zip after all: looked for in its bytes below.
            }
        }
        var found = Stamp().Match(Encoding.Latin1.GetString(bytes));
        return found.Success ? found.Groups[1].Value : null;
    }

    private static readonly XNamespace Cp = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
    private static readonly XNamespace Vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";

    /// <summary>An Office file with the stamp as a custom document property (docProps/custom.xml, its relationship and content type added when missing).</summary>
    private static byte[] MarkOffice(byte[] bytes, string stamp)
    {
        var ms = new MemoryStream();
        ms.Write(bytes);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry("docProps/custom.xml")?.Delete();
            var custom = new XDocument(new XElement(Cp + "Properties", new XAttribute(XNamespace.Xmlns + "vt", Vt),
                new XElement(Cp + "property", new XAttribute("fmtid", "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}"), new XAttribute("pid", 2), new XAttribute("name", Property),
                    new XElement(Vt + "lpwstr", stamp))));
            using (var w = zip.CreateEntry("docProps/custom.xml").Open())
            {
                custom.Save(w);
            }
            Update(zip, "[Content_Types].xml", doc =>
            {
                XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
                if (!doc.Root!.Elements(ct + "Override").Any(e => (string?)e.Attribute("PartName") == "/docProps/custom.xml"))
                {
                    doc.Root.Add(new XElement(ct + "Override", new XAttribute("PartName", "/docProps/custom.xml"),
                        new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.custom-properties+xml")));
                }
            });
            Update(zip, "_rels/.rels", doc =>
            {
                XNamespace r = "http://schemas.openxmlformats.org/package/2006/relationships";
                const string Type = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/custom-properties";
                if (!doc.Root!.Elements(r + "Relationship").Any(e => (string?)e.Attribute("Type") == Type))
                {
                    doc.Root.Add(new XElement(r + "Relationship", new XAttribute("Id", "rIdArenaExport"), new XAttribute("Type", Type), new XAttribute("Target", "docProps/custom.xml")));
                }
            });
        }
        return ms.ToArray();
    }

    private static void Update(ZipArchive zip, string name, Action<XDocument> change)
    {
        if (zip.GetEntry(name) is not { } entry)
        {
            return;
        }
        XDocument doc;
        using (var s = entry.Open())
        {
            doc = XDocument.Load(s);
        }
        change(doc);
        entry.Delete();
        using var w = zip.CreateEntry(name).Open();
        doc.Save(w);
    }

    /// <summary>A PNG with a tEXt chunk "ArenaExport" before its IEND.</summary>
    private static byte[] MarkPng(byte[] png, string stamp)
    {
        var end = png.Length - 12;
        if (end < 8 || Encoding.ASCII.GetString(png, end + 4, 4) != "IEND")
        {
            return png;
        }
        var data = Encoding.Latin1.GetBytes($"{Property}\0{stamp}");
        var chunk = new byte[12 + data.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        Encoding.ASCII.GetBytes("tEXt").CopyTo(chunk, 4);
        data.CopyTo(chunk, 8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc32(chunk.AsSpan(4, 4 + data.Length)));
        return [.. png.AsSpan(0, end), .. chunk, .. png.AsSpan(end)];
    }

    /// <summary>PNG's CRC-32 (ISO 3309), of a chunk's type and data.</summary>
    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }
        return ~crc;
    }

    /// <summary>A JPEG with a comment segment (COM) after its start.</summary>
    private static byte[] MarkJpeg(byte[] jpeg, string stamp)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return jpeg;
        }
        var text = Encoding.ASCII.GetBytes($"{Property}:{stamp}");
        var length = text.Length + 2;
        byte[] segment = [0xFF, 0xFE, (byte)(length >> 8), (byte)length, .. text];
        return [.. jpeg.AsSpan(0, 2), .. segment, .. jpeg.AsSpan(2)];
    }
}

/// <summary>
/// A file leaving Arena: rendered with the visible label (when shown), marked and recorded (ExportMarks), then sent. Every
/// export of a report, a written report and a canvas goes out as one.
/// </summary>
public sealed class MarkedFile(Func<string?, Task<byte[]>> render, string contentType, string fileName, string format) : IResult
{
    public MarkedFile(Func<string?, byte[]> render, string contentType, string fileName, string format)
        : this(l => Task.FromResult(render(l)), contentType, fileName, format)
    {
    }

    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var http = httpContext;
        var services = http.RequestServices;
        var user = http.User.Identity?.IsAuthenticated == true ? await services.GetRequiredService<UserManager<AppUser>>().GetUserAsync(http.User) : null;
        var marks = services.GetRequiredService<ExportMarks>();
        var label = marks.Label(user?.UserName ?? "someone");
        byte[] rendered;
        try
        {
            rendered = await render(label);
        }
        catch (Chat.Tools.SandboxException ex)
        {
            await Endpoints.AuthEndpoints.Problem(502, "export", ex.Message).ExecuteAsync(http);
            return;
        }
        var (bytes, _) = await marks.MarkAsync(rendered, format, fileName, user, label, http.RequestAborted);
        await Results.File(bytes, contentType, fileName).ExecuteAsync(http);
    }
}

/// <summary>Admin → Security → Exports: who exported a leaked file (security.read).</summary>
public static class ExportMarkEndpoints
{
    public static void MapExportMarks(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/admin/security/exports/lookup", async (HttpRequest request, ExportMarks marks, CancellationToken ct) =>
        {
            if (!request.HasFormContentType || (await request.ReadFormAsync(ct)).Files is not { Count: > 0 } files || files[0] is not { } file)
            {
                return Endpoints.AuthEndpoints.Problem(400, "file", "Send the file.");
            }
            if (file.Length > 200 * 1024 * 1024)
            {
                return Endpoints.AuthEndpoints.Problem(413, "file", "A file up to 200 MB.");
            }
            using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            return await marks.LookupAsync(ms.ToArray(), file.FileName, ct) is { } found
                ? Results.Ok(new { found = true, found.Code, found.Person, found.What, found.Format, found.Label, found.At, found.How })
                : Results.Ok(new { found = false });
        }).RequirePermission(Core.Access.Permissions.SecurityRead).DisableAntiforgery();
        // A file the web makes itself (a chat saved as Markdown or a web page): marked as the server's are.
        app.MapPost("/api/exports/mark", (MarkRequest body) =>
            body.Content is not { Length: > 0 and <= 20_000_000 } content || body.Format is not ("md" or "html" or "json")
                ? Endpoints.AuthEndpoints.Problem(400, "export", "Send md, html or json content (up to 20 MB).")
                : new MarkedFile(label => Encoding.UTF8.GetBytes(body.Format == "md" && label is not null ? $"*{label}*\n\n{content}" : content),
                    body.Format switch { "md" => "text/markdown; charset=utf-8", "html" => "text/html; charset=utf-8", _ => "application/json" },
                    string.IsNullOrWhiteSpace(body.Name) ? "export." + body.Format : body.Name, body.Format)).PersonOnly();
    }

    public sealed record MarkRequest(string? Name, string? Format, string? Content);
}
