// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Chat;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Code;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

using Branding;
namespace Llm.Api.Code;

/// <summary>A finding's state: open, fixed, accepted (with why and until when) or wrong (with why).</summary>
public sealed record SecurityFindingChange(string State, string? Why = null, DateTimeOffset? Until = null);

/// <summary>
/// The security review of one repository of a run (Code review): seen by its person and by reviews admins; each finding
/// fixed, accepted as a risk (why and until when) or marked wrong.
/// </summary>
public static class SecurityEndpoints
{
    public static void MapSecurityScans(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/code/code-review").RequireFeature("code-studio").PersonOnly();
        g.MapGet("/{id:guid}", GetAsync);
        g.MapGet("/{id:guid}/sbom", SbomAsync);
        g.MapGet("/{id:guid}/sarif", SarifAsync);
        g.MapPut("/{id:guid}/findings/{findingId:guid}", DecideAsync);
    }

    private static async Task<AppUser> Me(ClaimsPrincipal p, UserManager<AppUser> users) => (await users.GetUserAsync(p))!;

    private static object Brief(SecurityScan s) => new
    {
        s.Id, s.Project, s.Ref, s.Commit, s.Status, s.Step, s.Candidates, s.Read, s.Dropped, s.Remembered, s.Dependencies, s.AdvisoriesAsOf, s.RecheckedAt, s.CreatedAt, s.FinishedAt, s.Error,
        sbom = s.Sbom is not null, scanners = s.Scanners is { } json ? JsonNode.Parse(json) : null,
    };

    private static async Task<SecurityScan?> SeenAsync(AppDbContext db, AccessService access, AppUser me, Guid id, CancellationToken ct)
    {
        var s = await db.SecurityScans.Include(x => x.Findings).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (s is null)
        {
            return null;
        }
        return s.UserId == me.Id || await access.MayAsync(me, Core.Access.Permissions.ReviewsAdmin, ct) ? s : null;
    }

    private static async Task<IResult> GetAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await SeenAsync(db, access, me, id, ct) is not { } s)
        {
            return Results.NotFound();
        }
        var by = await db.Users.AsNoTracking().Where(u => u.Id == s.UserId).Select(u => u.DisplayName == "" ? u.UserName : u.DisplayName).SingleOrDefaultAsync(ct);
        // The review of the same repository and ref before this one: what is new since, and what is gone.
        var previous = await db.SecurityScans.AsNoTracking().Include(x => x.Findings)
            .Where(x => x.Project == s.Project && x.Ref == s.Ref && x.Status == SecurityScan.Done && x.CreatedAt < s.CreatedAt && x.Id != s.Id)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        var before = previous?.Findings.Where(f => f.Verified != false).Select(SecurityReview.Sameness).ToHashSet(StringComparer.Ordinal);
        var now = s.Findings.Where(f => f.Verified != false).Select(SecurityReview.Sameness).ToHashSet(StringComparer.Ordinal);
        return Results.Ok(new
        {
            scan = Brief(s), s.Summary, s.Model, s.PromptTokens, s.CompletionTokens, by, mine = s.UserId == me.Id,
            runId = await db.CodeReviewRuns.AsNoTracking().Where(r => r.BatchId != null && r.BatchId == s.BatchId).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct),
            previous = previous is null ? null : new
            {
                previous.Id, previous.CreatedAt, previous.Commit,
                added = s.Findings.Count(f => f.Verified != false && !before!.Contains(SecurityReview.Sameness(f))),
                gone = before!.Count(x => !now.Contains(x)),
            },
            findings = s.Findings.OrderBy(f => f.Verified == false).ThenByDescending(f => f.Exploited).ThenBy(f => f.Severity switch { "critical" => 0, "high" => 1, "medium" => 2, _ => 3 }).ThenBy(f => f.Path).ThenBy(f => f.Line)
                .Select(f => new
                {
                    f.Id, f.Kind, f.FoundBy, f.Rule, f.Commit, f.Exploited, f.Path, f.Line, f.SinkCode, f.Cwe, f.CweTitle, f.Severity, f.Title, f.Source, f.Flow,
                    f.Exploit, f.Fix, pages = JsonNode.Parse(f.Pages), f.Verified, f.VerifyNote, f.State, f.DecidedAt, f.Why, f.Until, f.FoundAt,
                    isNew = before is not null && f.Verified != false && !before.Contains(SecurityReview.Sameness(f)),
                }),
        });
    }

    /// <summary>The repository's packages at the commit reviewed, as a CycloneDX bill of materials.</summary>
    private static async Task<IResult> SbomAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await SeenAsync(db, access, me, id, ct) is not { Sbom: { } sbom } s)
        {
            return Results.NotFound();
        }
        var name = $"{s.Project.Replace('/', '-')}{(s.Ref is null ? "" : "-" + s.Ref.Replace('/', '-'))}.cdx.json";
        return Results.File(System.Text.Encoding.UTF8.GetBytes(sbom), "application/vnd.cyclonedx+json", name);
    }

    /// <summary>The review's findings as SARIF 2.1.0, for a code host's or an IDE's security view.</summary>
    private static async Task<IResult> SarifAsync(Guid id, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, AccessService access, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (await SeenAsync(db, access, me, id, ct) is not { Status: SecurityScan.Done or SecurityScan.Stopped } s)
        {
            return Results.NotFound();
        }
        var name = $"{s.Project.Replace('/', '-')}{(s.Ref is null ? "" : "-" + s.Ref.Replace('/', '-'))}.sarif";
        return Results.File(System.Text.Encoding.UTF8.GetBytes(Sarif(s).ToJsonString()), "application/sarif+json", name);
    }

    /// <summary>
    /// SARIF 2.1.0: one run, a rule for each scanner rule, CWE or advisory, a result for each finding with what found it and
    /// its state; one accepted as a risk or marked wrong is suppressed, with why.
    /// </summary>
    public static JsonObject Sarif(SecurityScan s)
    {
        static string Level(string severity) => severity is "critical" or "high" ? "error" : severity == "medium" ? "warning" : "note";
        static string RuleOf(SecurityFinding f) => f.Kind == SecurityFinding.Dependency
            ? f.Source?.Split(',')[0].Trim() is { Length: > 0 } advisory ? advisory : f.Cwe
            : f.Rule?.Split(',')[0].Trim() is { Length: > 0 } rule ? rule : f.Cwe.Length > 0 ? f.Cwe : f.Kind;
        var findings = s.Findings.OrderBy(f => f.Path, StringComparer.Ordinal).ThenBy(f => f.Line).ToList();
        var rules = findings.GroupBy(RuleOf).Select(g => (JsonNode)new JsonObject
        {
            ["id"] = g.Key,
            ["shortDescription"] = new JsonObject { ["text"] = g.First().Title },
            ["properties"] = new JsonObject
            {
                ["tags"] = new JsonArray([.. new[] { "security", g.First().Kind }.Concat(g.Select(f => f.Cwe).Where(c => c.Length > 0).Distinct()).Select(t => (JsonNode)t)]),
            },
        }).ToList();
        var results = findings.Select(f =>
        {
            var o = new JsonObject
            {
                ["ruleId"] = RuleOf(f),
                ["level"] = Level(f.Severity),
                ["message"] = new JsonObject { ["text"] = string.Join("\n\n", new[] { f.Title, f.Fix }.Where(t => !string.IsNullOrWhiteSpace(t))) },
                ["locations"] = new JsonArray(new JsonObject
                {
                    ["physicalLocation"] = new JsonObject
                    {
                        ["artifactLocation"] = new JsonObject { ["uri"] = f.Path },
                        ["region"] = new JsonObject { ["startLine"] = Math.Max(1, f.Line) },
                    },
                }),
                ["properties"] = new JsonObject
                {
                    ["severity"] = f.Severity, ["kind"] = f.Kind, ["cwe"] = f.Cwe, ["foundBy"] = new JsonArray([.. f.FoundBy.Select(t => (JsonNode)t)]),
                    ["verified"] = f.Verified, ["state"] = f.State, ["exploited"] = f.Exploited, ["commit"] = f.Commit,
                },
            };
            if (f.State is SecurityFinding.Accepted or SecurityFinding.Wrong)
            {
                o["suppressions"] = new JsonArray(new JsonObject
                {
                    ["kind"] = "external", ["status"] = "accepted",
                    ["justification"] = (f.State == SecurityFinding.Accepted ? "Risk accepted" : "Not a weakness") + (f.Why is null ? "" : $": {f.Why}"),
                });
            }
            return (JsonNode)o;
        }).ToList();
        var run = new JsonObject
        {
            ["tool"] = new JsonObject { ["driver"] = new JsonObject { ["name"] = $"{Brand.Product} security review", ["informationUri"] = "https://github.com/Binchitects/farzan", ["rules"] = new JsonArray([.. rules]) } },
            ["results"] = new JsonArray([.. results]),
        };
        if (s.Commit is not null)
        {
            run["versionControlProvenance"] = new JsonArray(new JsonObject { ["repositoryUri"] = s.Project, ["revisionId"] = s.Commit, ["branch"] = s.Ref });
        }
        return new JsonObject { ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json", ["version"] = "2.1.0", ["runs"] = new JsonArray(run) };
    }

    /// <summary>A finding fixed, accepted as a risk (why, and until when it is looked at again), marked wrong (why), or opened again.</summary>
    private static async Task<IResult> DecideAsync(Guid id, Guid findingId, SecurityFindingChange body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db,
        AccessService access, Audit audit, CancellationToken ct)
    {
        var me = await Me(p, users);
        if (body.State is not (SecurityFinding.Open or SecurityFinding.Fixed or SecurityFinding.Accepted or SecurityFinding.Wrong))
        {
            return AuthEndpoints.Problem(400, "state", "A finding is open, fixed, accepted or wrong.");
        }
        var why = string.IsNullOrWhiteSpace(body.Why) ? null : body.Why.Trim();
        if (body.State is SecurityFinding.Accepted or SecurityFinding.Wrong && why is null)
        {
            return AuthEndpoints.Problem(400, "why", body.State == SecurityFinding.Accepted ? "Say why the risk is accepted." : "Say why it is not a weakness.");
        }
        if (why is { Length: > 2000 })
        {
            return AuthEndpoints.Problem(400, "why", "2000 characters at most.");
        }
        if (body.State == SecurityFinding.Accepted && (body.Until is null || body.Until <= DateTimeOffset.UtcNow || body.Until > DateTimeOffset.UtcNow.AddYears(1)))
        {
            return AuthEndpoints.Problem(400, "until", "An accepted risk is looked at again: give a date within the year.");
        }
        if (await SeenAsync(db, access, me, id, ct) is not { } s || s.Findings.FirstOrDefault(f => f.Id == findingId) is not { } finding)
        {
            return Results.NotFound();
        }
        var open = body.State == SecurityFinding.Open;
        (finding.State, finding.Why, finding.Until) = (body.State, open ? null : why, body.State == SecurityFinding.Accepted ? body.Until : null);
        finding.DecidedById = open ? null : me.Id;
        finding.DecidedAt = open ? null : DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync($"security.finding.{body.State}", $"{s.Project}:{finding.Path}:{finding.Line}", detail: $"{finding.Cwe} {why}".Trim());
        return Results.NoContent();
    }
}
