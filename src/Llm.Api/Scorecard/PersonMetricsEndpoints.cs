// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Code.ChangeReports;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Data;
using Llm.Core.Identity;
using Llm.Core.Scorecard;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Llm.Api.Scorecard;

/// <param name="On">Whether their changes may be judged and measured.</param>
public sealed record CodeMetricsSwitch(bool On);

/// <summary>People's code metrics: one's own for each, with the switch that turns them off; everyone's for reviews admins, each reading audited.</summary>
public static class PersonMetricsEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/arena/people/metrics", AllAsync).PersonOnly();
        app.MapGet("/api/account/code-metrics", MineAsync).PersonOnly();
        app.MapPut("/api/account/code-metrics", SwitchAsync).PersonOnly();
    }

    private static object Shown(PersonMetric m) => new { m.Metric, m.Window, m.Value, m.At, basis = JsonNode.Parse(m.Basis) };
    private static readonly object Rules = MetricRules.All.Select(r => new { metric = r.Metric, name = r.Name, unit = r.Unit, rule = r.Rule }).ToList();

    private static async Task<IResult> AllAsync(int? window, ClaimsPrincipal p, UserManager<AppUser> users, PersonMetrics metrics, ChangeReportAccess reports, Audit audit, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        var days = window ?? MetricRules.DefaultWindow;
        if (!MetricRules.Windows.Contains(days))
        {
            return AuthEndpoints.Problem(400, "window", $"The window is one of {string.Join(", ", MetricRules.Windows)} days.");
        }
        if (await reports.MetricsRefusalAsync(me, ct) is { } refused)
        {
            if (reports.On)
            {
                await audit.WriteAsync("code-review.metrics.read", "everyone", success: false, detail: refused);
            }
            return AuthEndpoints.Problem(403, "metrics", refused);
        }
        var people = await metrics.AllAsync(days, ct);
        await audit.WriteAsync("code-review.metrics.read", "everyone", detail: $"{people.Count} people over {days} days");
        return Results.Ok(new { window = days, windows = MetricRules.Windows, rules = Rules, people = people.Select(x => new { x.Id, x.Name, metrics = x.Metrics.Select(Shown) }) });
    }

    /// <summary>One's own, whoever may read others': what is worked out about a person is theirs to see.</summary>
    private static async Task<IResult> MineAsync(ClaimsPrincipal p, UserManager<AppUser> users, PersonMetrics metrics, ChangeReportAccess reports, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        return Results.Ok(new
        {
            available = reports.On, on = me.CodeMetricsOffAt is null, restricted = me.ProcessingRestrictedAt is not null, windows = MetricRules.Windows, rules = Rules,
            metrics = reports.On ? (await metrics.OfAsync(me.Id, ct)).Select(Shown) : [],
        });
    }

    /// <summary>Off forgets the metrics at once and hides the judgements in reports made before; on works them out again.</summary>
    private static async Task<IResult> SwitchAsync(CodeMetricsSwitch body, ClaimsPrincipal p, UserManager<AppUser> users, AppDbContext db, PersonMetrics metrics, Audit audit, TimeProvider clock, CancellationToken ct)
    {
        var me = (await users.GetUserAsync(p))!;
        if (body.On != (me.CodeMetricsOffAt is null))
        {
            DateTimeOffset? off = body.On ? null : clock.GetUtcNow();
            await db.Users.Where(u => u.Id == me.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.CodeMetricsOffAt, off), ct);
            await metrics.MeasureAsync([me.Id], ct);
            await audit.WriteAsync(body.On ? "code-review.metrics.opt_in" : "code-review.metrics.opt_out", me.UserName);
        }
        return Results.NoContent();
    }
}
