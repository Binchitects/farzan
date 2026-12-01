// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Chat.Tools;
using Llm.Api.Identity;
using Llm.Api.Operations;
using Llm.Api.Safeguards;
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Compliance;

/// <summary>A tool whose name or description carries the signs of an instruction to the model (the safeguards' injection detector).</summary>
public sealed record FlaggedTool(string Tool, IReadOnlyList<string> Signs);

/// <summary>One server's tools as scanned: how many, the flagged ones, or why they could not be listed.</summary>
public sealed record ScannedServer(Guid Id, string Name, string Kind, int Tools, IReadOnlyList<FlaggedTool> Flagged, string? Error);

/// <summary>
/// Admin → Security in one place (security.read): the review of how Arena is set up (the configuration's compliance
/// checks), the scanners and policies in force (the safeguards' rules that read prompts, SkillSpector on skills, the code
/// scanners), and the tools' descriptions scanned for instructions to the model. Nothing here changes anything: each
/// part links where it is set.
/// </summary>
public static class SecurityPosture
{
    /// <summary>The safeguards' detectors that scan what people and tools send (the rest: links, files, words, topics).</summary>
    public static readonly string[] PromptDetectors = ["injection", "secrets", "pii", "exfiltration", "commands"];

    public static void MapSecurityPosture(this WebApplication app)
    {
        var g = app.MapGroup("/api/admin/security").RequirePermission(Core.Access.Permissions.SecurityRead);
        g.MapGet("/posture", PostureAsync);
        g.MapPost("/scan-tools", ScanToolsAsync);
    }

    private static async Task<IResult> PostureAsync(ComplianceChecks checks, AppDbContext db, Features features, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var review = await checks.RunAsync(ComplianceChecks.Configuration, ct);
        var since = clock.GetUtcNow().AddDays(-7);
        var rules = await db.SafeguardRules.AsNoTracking().Where(r => PromptDetectors.Contains(r.Detector)).OrderBy(r => r.Order)
            .Select(r => new { r.Id, r.Name, r.Detector, r.Action, r.Monitor, r.Enabled, r.Stages }).ToListAsync(ct);
        var acted = await db.SafeguardEvents.AsNoTracking().Where(e => e.At >= since && PromptDetectors.Contains(e.Detector))
            .GroupBy(e => new { e.Detector, e.Outcome, e.Monitor }).Select(x => new { x.Key.Detector, x.Key.Outcome, x.Key.Monitor, Count = x.Count() }).ToListAsync(ct);
        var skills = await db.Skills.AsNoTracking().Select(s => new { s.ScannedAt, s.ScanRecommendation, s.ScanAllowedById }).ToListAsync(ct);
        var servers = await db.McpServers.AsNoTracking().Select(s => new { s.Spec, s.Plugin, s.Tls }).ToListAsync(ct);
        var custom = await db.CustomTools.AsNoTracking().Select(t => new { t.Name, t.Title, t.Description }).ToListAsync(ct);
        var refuse = bool.TryParse(config["Skills:RefuseUnsafe"] ?? Settings.SettingsCatalog.ByKey["Skills:RefuseUnsafe"].Default, out var r) && r;
        return Results.Ok(new
        {
            review,
            prompts = new
            {
                rules,
                // What the rules did in the last 7 days, by detector and outcome (monitor-only counted apart).
                week = acted,
            },
            skills = new
            {
                scanners = features.IsOn("scanners"),
                refuseUnsafe = refuse,
                total = skills.Count,
                @checked = skills.Count(s => s.ScannedAt != null),
                unsafeHeld = skills.Count(s => s.ScanRecommendation == Skill.UnsafeScan && s.ScanAllowedById == null),
                unsafeAllowed = skills.Count(s => s.ScanRecommendation == Skill.UnsafeScan && s.ScanAllowedById != null),
            },
            tools = new
            {
                mcpServers = servers.Count(s => s.Spec == null),
                apis = servers.Count(s => s.Spec != null),
                fromPlugins = servers.Count(s => s.Plugin != null),
                certificateUnchecked = servers.Count(s => s.Tls == TlsCheck.Off),
                customTools = custom.Count,
                // Company tools' own words are here already: scanned on every look.
                flaggedCustom = custom.Select(t => new FlaggedTool(t.Name, Signs($"{t.Title}\n{t.Description}"))).Where(f => f.Signs.Count > 0).ToList(),
            },
            code = new { scanners = features.IsOn("scanners"), codeStudio = features.IsOn("code-studio") },
        });
    }

    /// <summary>The kinds of injection signs in a tool's words, as what a tool brings is read (external).</summary>
    public static IReadOnlyList<string> Signs(string text) =>
        [.. Injection.Find(text, external: true).Select(f => f.Kind).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>
    /// Lists every MCP server's tools and every API's operations, as Admin → Tools → Test does (20 s each, nothing
    /// called), and reads each name and description for instructions to the model: a server that tells the model what
    /// to do through its tools' descriptions (tool poisoning) shows here. Audited.
    /// </summary>
    private static async Task<IResult> ScanToolsAsync(AppDbContext db, ToolRegistry registry, IHttpClientFactory http, Audit audit, CancellationToken ct)
    {
        var servers = await db.McpServers.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct);
        var results = new List<ScannedServer>();
        foreach (var server in servers)
        {
            results.Add(await ScanAsync(server, registry, http, ct));
        }
        var flagged = results.Sum(s => s.Flagged.Count);
        await audit.WriteAsync("security.tools.scanned", detail: $"{results.Count} servers, {results.Sum(s => s.Tools)} tools, {flagged} flagged, {results.Count(s => s.Error != null)} not reached");
        return Results.Ok(new { servers = results });
    }

    private static async Task<ScannedServer> ScanAsync(McpServer server, ToolRegistry registry, IHttpClientFactory http, CancellationToken ct)
    {
        var kind = server.Spec != null ? "api" : "mcp";
        try
        {
            IEnumerable<(string Name, string Words)> tools;
            if (server.Spec != null)
            {
                var ops = ((OpenApiTool)registry.Server(server)).Operations();
                tools = ops.Select(o => (o.Function, o.Definition["function"]?["description"]?.GetValue<string>() ?? ""));
            }
            else
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var listed = await ((McpServerTool)registry.Server(server)).ListAsync(timeout.Token);
                tools = listed.OfType<JsonObject>().Select(t => (t["name"]?.GetValue<string>() ?? "", Words(t)));
            }
            var all = tools.ToList();
            var flagged = all.Select(t => new FlaggedTool(t.Name, Signs($"{t.Name}\n{t.Words}"))).Where(f => f.Signs.Count > 0).ToList();
            return new ScannedServer(server.Id, server.Name, kind, all.Count, flagged, null);
        }
        catch (Exception ex) when (ex is McpException or OperationCanceledException or HttpRequestException or UriFormatException or InvalidOperationException)
        {
            var why = ex is OperationCanceledException && !ct.IsCancellationRequested ? $"{server.Name} did not answer within 20 seconds." : ex.Message;
            return new ScannedServer(server.Id, server.Name, kind, 0, [], why);
        }
    }

    /// <summary>A tool's description and its parameters' descriptions: where a poisoned tool hides its orders.</summary>
    private static string Words(JsonObject tool)
    {
        var words = new List<string> { tool["description"]?.GetValue<string>() ?? "" };
        if (tool["inputSchema"]?["properties"] is JsonObject props)
        {
            foreach (var (name, p) in props)
            {
                words.Add(name);
                if (p?["description"] is JsonValue d && d.TryGetValue<string>(out var text))
                {
                    words.Add(text);
                }
            }
        }
        return string.Join("\n", words);
    }
}
