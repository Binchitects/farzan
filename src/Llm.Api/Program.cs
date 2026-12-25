// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Access;
using Llm.Api;
using Llm.Core.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

if (args is ["healthcheck"])
{
    return await HealthProbe.RunAsync();
}

var builder = WebApplication.CreateBuilder(args);

if (!builder.Environment.IsDevelopment())
{
    // One JSON object per line: Alloy ships it to Loki as-is, with personal data masked first.
    builder.Logging.ClearProviders()
        .AddConsole(o => o.FormatterName = ScrubbedJsonFormatter.FormatterName)
        .AddConsoleFormatter<ScrubbedJsonFormatter, Microsoft.Extensions.Logging.Console.ConsoleFormatterOptions>();
}

var connectionString = DatabaseSettings.ConnectionString(builder.Configuration);
// People's files sealed at rest with a key from APP_KEY (Llm.Core's FileSealing); without APP_KEY they are stored as they are.
var fileKey = builder.Configuration["Auth:DataKey"] is { Length: > 0 } dataKey ? FileSealer.Derive(dataKey) : null;
builder.Services.AddDbContext<AppDbContext>((sp, o) =>
{
    o.UseNpgsql(connectionString);
    // Tests (Database:StrictQueries) fail on a page of rows taken in no order, which comes back in any order.
    if (builder.Configuration.GetValue<bool>("Database:StrictQueries"))
    {
        o.ConfigureWarnings(w => w.Throw(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.RowLimitingOperationWithoutOrderByWarning));
    }
    ((Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsBuilderInfrastructure)o).AddOrUpdateExtension(new FileKeyExtension(fileKey));
    o.UseOpenIddict<Guid>();
    // The bell's news is pushed to people's devices too, whoever saves it.
    o.AddInterceptors(sp.GetRequiredService<Llm.Api.Notifications.PushOnSave>());
    // A chat's changes reach its owner's pages and Code Arenas at once, whoever saves them.
    o.AddInterceptors(sp.GetRequiredService<Llm.Api.Chat.ChatChangesOnSave>());
    // Use booked (the ledger, a message's time): the pages that add it up read it again at once.
    o.AddInterceptors(sp.GetRequiredService<Llm.Api.Reports.UsageOnSave>());
});
builder.Services.AddHealthChecks().AddDbContextCheck<AppDbContext>("database", tags: ["ready"]);
builder.Services.AddProblemDetails();
builder.AddAppIdentity();
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // The app publishes no port; the only way in is Traefik on the internal
    // network, so the forwarded headers it sets are the ones to believe.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

// Settings saved in the app (the Settings page) are configuration too, and win
// over the environment: added after Build so nothing is read before they are.
var savedSettings = new Llm.Api.Settings.DatabaseConfigurationSource(connectionString, builder.Configuration["Auth:DataKey"]);
builder.Services.AddSingleton(savedSettings.Provider);

var app = builder.Build();
((IConfigurationBuilder)app.Configuration).Add(savedSettings);
// arenactl reset-admin-password (root on the host): the password from stdin, then out; the app itself does not start.
if (args is ["reset-admin-password", .. var resetArgs])
{
    return await Llm.Api.Identity.AdminReset.RunAsync(app.Services, resetArgs, Console.In, Console.Out, Console.Error);
}
// The installer, after an upgrade from before 8.0: LiteLLM's database dropped once its keys and log are imported.
if (args is ["drop-litellm-database", .. var dropArgs])
{
    return await Llm.Api.Gateway.ImportDrop.RunAsync(app.Services, dropArgs, Console.Out, Console.Error);
}

// The installer, before it starts the new release: the database migrated with no time limit while it watches.
if (args is ["migrate"])
{
    return await Llm.Api.StartupDatabase.MigrateCommandAsync(app.Services, connectionString, app.Logger, Console.Error);
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSecurityHeaders();
app.UseCsrfGuard();
// Code's terminals, language servers and debugger reach their workspace over WebSockets.
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
app.UseAuthentication();
// Code's forwarded ports (their own hosts under the domain): answered here, before anything of Arena's API.
app.UseTwoFactorEnrolment();
Llm.Api.Compliance.NoticeGate.UseNoticeGate(app);
// Maintenance on (Settings → Maintenance): the API to those who manage the service alone.
Llm.Api.Operations.MaintenanceMode.UseMaintenanceMode(app);
// The admin API only from the admins' (and Owners') addresses, when those lists are set.
app.Use((http, next) => Llm.Api.Oidc.NetworkAccess.GuardAsync(http, () => next(http)));
app.UseAuthorization();
app.UseRateLimiter();
// A feature that is off (deploy/features): its API answers 404.
Llm.Api.FeatureEndpoints.UseFeatures(app);

app.MapHealthChecks("/healthz", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous("Liveness: up or not, nothing private.");
app.MapHealthChecks("/readyz", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous("Readiness: ready or not, nothing private.");

app.MapAppIdentity();

var api = app.MapGroup("/api");
// Public: the sign-in page shows the name, headline and where to get help.
api.MapGet("/info", async (Microsoft.Extensions.Options.IOptionsMonitor<Llm.Api.Settings.BrandingOptions> branding,
    Microsoft.Extensions.Options.IOptionsMonitor<Llm.Api.Compliance.NoticeOptions> notice, Llm.Core.Data.AppDbContext db,
    Microsoft.Extensions.Options.IOptionsMonitor<Llm.Api.Operations.MaintenanceOptions> maintenance,
    Microsoft.Extensions.Options.IOptions<Llm.Api.Operations.CoreIntelOptions> coreIntel, Microsoft.Extensions.Options.IOptions<Llm.Api.Identity.AuthOptions> auth,
    IConfiguration config, CancellationToken ct) =>
{
    var b = branding.CurrentValue;
    var icon = await Llm.Api.Settings.BrandingEndpoints.IconAsync(db, ct);
    return new
    {
        name = string.IsNullOrWhiteSpace(b.ProductName) ? AppInfo.Current.Name : b.ProductName,
        // The icon an admin chose (Settings → Branding); null: the app's own, /favicon.svg.
        icon = icon?.Url,
        // Where people's coding agents reach the code-intelligence service's MCP (CORE_INTEL_HOST): Code Arena asks here
        // rather than guess its name; null where it is off.
        coreIntelUrl = Llm.Api.Operations.Features.On(config, "core-intel") && coreIntel.Value.Enabled ? coreIntel.Value.PublicUrl(auth.Value, "/mcp") : null,
        version = AppInfo.Current.Version,
        signInHeadline = b.SignInHeadline,
        supportContact = string.IsNullOrWhiteSpace(b.SupportContact) ? null : b.SupportContact,
        // Shown wherever a model answers: that it can be wrong.
        aiNotice = string.IsNullOrWhiteSpace(b.AiNotice) ? Llm.Api.Settings.BrandingOptions.DefaultAiNotice : b.AiNotice,
        // The AGPL's offer of the source to everyone who uses it over a network (LICENSING.md).
        license = "AGPL-3.0-only",
        source = b.SourceUrl,
        // What everyone accepts before using the service, shown on the sign-in page too.
        notice = notice.CurrentValue.On ? new { notice.CurrentValue.Title, notice.CurrentValue.Text, notice.CurrentValue.Version } : null,
        // Maintenance on: what everyone but those who manage the service is shown.
        maintenance = maintenance.CurrentValue.On ? maintenance.CurrentValue.Shown : null,
    };
}).AllowAnonymous("The sign-in page's name, headline and help: public.");
api.MapFallback(() => Results.NotFound()).AllowAnonymous("A plain 404.");
// Pages come from the web container (src/web); Traefik sends only /api,
// /connect, /.well-known and /scim here. Anything else that arrives is a plain 404.
app.MapFallback(() => Results.NotFound()).AllowAnonymous("A plain 404.");

if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    // Replicas starting together go through this one at a time.
    await using (await StartupDatabase.OneAtATimeAsync(connectionString, app.Logger, app.Lifetime.ApplicationStopping))
    {
        await StartupDatabase.MigrateAsync(app.Services, app.Logger, app.Lifetime.ApplicationStopping);
        // On a first start the settings table did not exist when the source first read it.
        savedSettings.Provider.Reload();
        await app.BootstrapIdentityAsync();
    }
}
// What the restart-bound settings were at start, to tell whether a restart is due.
app.Services.GetRequiredService<Llm.Api.Settings.SettingsAtStart>();

await app.RunAsync();
return 0;

public partial class Program;
