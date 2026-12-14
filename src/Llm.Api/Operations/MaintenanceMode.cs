// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Access;
using Llm.Api.Identity;
using Llm.Core.Access;
using Llm.Core.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Llm.Api.Operations;

/// <summary>Configuration section "Maintenance": the app kept to those who manage it while they change it.</summary>
public sealed class MaintenanceOptions
{
    public const string DefaultMessage = "The service is being looked after and will be back soon.";

    public bool On { get; set; }

    public string? Message { get; set; }

    public string Shown => string.IsNullOrWhiteSpace(Message) ? DefaultMessage : Message.Trim();
}

/// <summary>
/// While maintenance is on, the app's API, the gateway and the MCP server answer 503 to everyone but the Owners and those who
/// may change settings, who work as always. Signing in and out, the app's info (which carries the message) and the other
/// steps of signing in stay. The stack itself runs on: the installer's own maintenance page is for when it does not.
/// </summary>
public static class MaintenanceMode
{
    public static IApplicationBuilder UseMaintenanceMode(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            var o = ctx.RequestServices.GetRequiredService<IOptionsMonitor<MaintenanceOptions>>().CurrentValue;
            var path = ctx.Request.Path;
            if (!o.On || !Kept(path) || await ManagesAsync(ctx))
            {
                await next(ctx);
                return;
            }
            ctx.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            ctx.Response.Headers.RetryAfter = "300";
            // OpenAI's shape for the gateway, so a client shows the words.
            await ctx.Response.WriteAsJsonAsync(path.StartsWithSegments("/v1")
                ? new { error = new { message = o.Shown, type = "service_unavailable", code = "maintenance" } }
                : (object)new { status = "maintenance", error = o.Shown });
        });

    private static bool Kept(PathString path) =>
        (path.StartsWithSegments("/api") || path.StartsWithSegments("/v1") || path.StartsWithSegments("/mcp"))
        && !path.StartsWithSegments("/api/auth") && !path.StartsWithSegments("/api/info") && !path.StartsWithSegments("/api/account/notice")
        && !path.StartsWithSegments("/api/account/2fa") && !SessionGates.Passes(path);

    /// <summary>A signed-in Owner, or someone who may change settings. Keys are refused: a client gets the words and tries later.</summary>
    private static async Task<bool> ManagesAsync(HttpContext ctx)
    {
        if (ctx.User.Identity is not { IsAuthenticated: true, AuthenticationType: var scheme } || scheme != IdentityConstants.ApplicationScheme)
        {
            return false;
        }
        var user = await ctx.RequestServices.GetRequiredService<UserManager<AppUser>>().GetUserAsync(ctx.User);
        if (user is null || user.IsDisabled)
        {
            return false;
        }
        var member = await ctx.RequestServices.GetRequiredService<AccessService>().MembershipAsync(user, ctx.RequestAborted);
        return member.IsOwner || member.Has(Permissions.SettingsManage);
    }
}
