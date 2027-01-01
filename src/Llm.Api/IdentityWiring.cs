// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Threading.RateLimiting;
using Llm.Api.Endpoints;
using Llm.Api.Gateway;
using Llm.Api.Identity;
using Llm.Api.Ldap;
using Llm.Api.Oidc;
using Llm.Core.Data;
using Llm.Core.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenIddict.Server;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Llm.Api;

public static class IdentityWiring
{
    public static void AddAppIdentity(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var config = builder.Configuration;
        var auth = config.GetSection("Auth").Get<AuthOptions>() ?? new AuthOptions();
        var oidc = config.GetSection("Oidc").Get<OidcOptions>() ?? new OidcOptions();

        services.Configure<AuthOptions>(config.GetSection("Auth"));
        services.Configure<LdapOptions>(config.GetSection("Ldap"));
        services.Configure<OidcOptions>(config.GetSection("Oidc"));
        services.AddHttpContextAccessor();
        services.TryAddSingleton(TimeProvider.System);
        // First of the background services: a lone replica leads before the others start.
        services.Configure<Operations.ReplicaOptions>(config.GetSection("Replicas"));
        // The company's own CA (GITLAB_CA_FILE at install, or Settings): trusted by every HTTP client that brings no handler of its own.
        services.Configure<Operations.TlsOptions>(config.GetSection("Tls"));
        services.AddSingleton<Operations.CompanyCa>();
        services.AddHostedService<Operations.CompanyCaFile>();
        services.ConfigureHttpClientDefaults(b => b.ConfigurePrimaryHttpMessageHandler(Operations.CompanyCa.Handler));
        services.Configure<Downloads.CertificateOptions>(config.GetSection("Certificates"));
        services.AddSingleton<Downloads.SiteCertificate>();
        services.AddSingleton<Downloads.CodeArenaReleases>();
        services.AddSingleton<Operations.Replicas>();
        services.AddHostedService(sp => sp.GetRequiredService<Operations.Replicas>());

        var dataProtection = services.AddDataProtection().PersistKeysToDbContext<AppDbContext>().SetApplicationName("llm-app");
        if (!string.IsNullOrEmpty(auth.DataKey))
        {
            var ringKey = KeyRingEncryptor.Derive(auth.DataKey);
            dataProtection.AddKeyManagementOptions(o => o.XmlEncryptor = new KeyRingEncryptor(ringKey));
        }

        services.AddIdentityCore<AppUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                // Strength is judged by zxcvbn (StrongPasswordValidator), not by character classes.
                o.Password.RequiredLength = 10;
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequiredUniqueChars = 1;
                o.Lockout.AllowedForNewUsers = true;
                o.Lockout.MaxFailedAccessAttempts = 10;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<AppRole>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager<AppSignInManager>()
            .AddDefaultTokenProviders()
            .AddClaimsPrincipalFactory<AppClaimsFactory>()
            .AddPasswordValidator<StrongPasswordValidator>();

        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        // The person's API key, on the routes Code Arena's IDE relays (KeyAuthentication.Policy: the chat's files, projects,
        // sharing's lookups) and no others.
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, ArenaMcp.KeyAuthentication>(ArenaMcp.KeyAuthentication.Name, null);
        services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = "llm_session";
            // The parent domain: one sign-in covers every subdomain.
            o.Cookie.Domain = auth.Domain;
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.ExpireTimeSpan = auth.SessionIdle;
            o.SlidingExpiration = true;
            o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
            o.Events.OnSigningIn = ctx =>
            {
                if (ctx.Properties.IsPersistent)
                {
                    ctx.Properties.ExpiresUtc = DateTimeOffset.UtcNow + auth.RememberMe;
                }
                return Task.CompletedTask;
            };
            o.Events.OnValidatePrincipal = async ctx =>
            {
                await SecurityStampValidator.ValidatePrincipalAsync(ctx);
                if (ctx.Principal is null)
                {
                    return;
                }
                // The session's own record: ended, past its cap or unknown (a cookie from before records) is over.
                if (UserSessions.IdOf(ctx.Principal) is not { } sid
                    || !Guid.TryParse(ctx.Principal.FindFirstValue(ClaimTypes.NameIdentifier), out var person)
                    || !await ctx.HttpContext.RequestServices.GetRequiredService<UserSessions>().OpenAsync(sid, person))
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                    return;
                }
                // The absolute cap: activity keeps a session alive, but not past this.
                var limit = ctx.Properties.IsPersistent ? auth.RememberMe : auth.SessionMax;
                if (AppClaimsFactory.SignedInAt(ctx.Principal) is not { } at || DateTimeOffset.UtcNow - at > limit)
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                }
            };
        });
        services.ConfigureExternalCookie(o => o.Cookie.SecurePolicy = CookieSecurePolicy.Always);
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, o =>
        {
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.ExpireTimeSpan = TimeSpan.FromMinutes(5);
        });
        services.Configure<SecurityStampValidatorOptions>(o =>
        {
            // A disabled person, or a reset password, ends sessions within a minute.
            o.ValidationInterval = auth.SessionRecheck;
            o.OnRefreshingPrincipal = ctx =>
            {
                foreach (var type in new[] { AppClaimsFactory.AuthTime, "amr", TwoFactorPolicy.EnrolClaim, UserSessions.Claim })
                {
                    var old = ctx.CurrentPrincipal?.FindFirst(type);
                    var id = ctx.NewPrincipal?.Identity as ClaimsIdentity;
                    if (old is not null && id is not null)
                    {
                        foreach (var fresh in id.FindAll(type).ToList())
                        {
                            id.RemoveClaim(fresh);
                        }
                        id.AddClaim(new Claim(type, old.Value));
                    }
                }
                return Task.CompletedTask;
            };
        });
        services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, Access.PermissionHandler>();
        // A route's permission ("permission:people.read") is a policy made on first use.
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider, Access.PermissionPolicies>();
        services.AddAuthorizationBuilder()
            .AddPolicy(AdminEndpoints.Policy, p => p.AddAuthenticationSchemes(IdentityConstants.ApplicationScheme).AddRequirements(new Access.PermissionRequirement(null)))
            .AddPolicy(ArenaMcp.KeyAuthentication.Policy, p => p.AddAuthenticationSchemes(IdentityConstants.ApplicationScheme, ArenaMcp.KeyAuthentication.Name).RequireAuthenticatedUser());

        services.AddOpenIddict()
            .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<AppDbContext>().ReplaceDefaultEntities<Guid>())
            .AddServer(o =>
            {
                o.SetIssuer(new Uri(auth.Origin + "/"));
                o.SetAuthorizationEndpointUris("connect/authorize")
                 .SetTokenEndpointUris("connect/token")
                 .SetUserInfoEndpointUris("connect/userinfo")
                 .SetEndSessionEndpointUris("connect/logout");
                o.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow().AllowClientCredentialsFlow();
                o.RegisterScopes(Scopes.OpenId, Scopes.Email, Scopes.Profile, Scopes.OfflineAccess, OidcScopes.Groups, OidcScopes.Api);
                o.RegisterClaims(Claims.Subject, Claims.Name, Claims.PreferredUsername, Claims.Email, Claims.EmailVerified, OidcScopes.Groups);
                // Plain signed JWTs, so any resource server can check them against the published keys.
                o.DisableAccessTokenEncryption();
                o.SetAccessTokenLifetime(oidc.AccessTokenLifetime);
                o.SetIdentityTokenLifetime(oidc.AccessTokenLifetime);
                o.SetRefreshTokenLifetime(oidc.RefreshTokenLifetime);
                o.UseAspNetCore()
                 .EnableAuthorizationEndpointPassthrough()
                 .EnableTokenEndpointPassthrough()
                 .EnableUserInfoEndpointPassthrough()
                 .EnableEndSessionEndpointPassthrough();
            })
            .AddValidation(o =>
            {
                o.UseLocalServer();
                o.UseAspNetCore();
            });
        services.AddSingleton<IConfigureOptions<OpenIddictServerOptions>, OidcKeys>();

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // A flood guard only: guessing is stopped by LoginThrottle and account lockout.
            // Generous, because a whole office signing in at 9:00 shares one NAT address (Auth:SignInsPerMinute).
            o.AddPolicy("sign-in", ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(10, ctx.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value.SignInsPerMinute), Window = TimeSpan.FromMinutes(1),
                }));
            o.OnRejected = async (ctx, ct) =>
            {
                ctx.HttpContext.Response.Headers.RetryAfter = "60";
                await ctx.HttpContext.Response.WriteAsJsonAsync(
                    new { status = "rate_limited", error = "Too many requests from your address. Wait a minute and try again." }, ct);
            };
            o.AddPolicy("token", ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) }));
        });

        services.AddAnswerCache(config);
        Chat.VoiceEndpoints.AddVoices(services, config);

        services.Configure<ThrottleOptions>(config.GetSection("Throttle"));
        services.Configure<Settings.BrandingOptions>(config.GetSection("Branding"));
        services.AddSingleton<Settings.SettingsAtStart>();
        services.AddSingleton<Settings.IAppRestarter, Settings.AppRestarter>();
        services.AddScoped<Settings.SettingsService>();
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<ILdapDirectory, LdapDirectory>();
        services.AddSingleton<LdapSync>();
        services.AddHostedService(sp => sp.GetRequiredService<LdapSync>());
        services.Configure<Company.CompanySignInOptions>(config.GetSection("CompanySignIn"));
        services.AddSingleton<Company.CompanyIdp>();
        services.AddHttpClient(Company.CompanyIdp.Client, c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<Company.CompanyPeople>();
        services.AddScoped<Company.CompanySignIn>();
        services.AddSingleton<Company.SamlIdp>();
        services.AddScoped<Company.SamlReplay>();
        services.AddScoped<Scim.ScimTokens>();
        services.AddScoped<Audit>();
        services.AddMemoryCache();
        services.AddScoped<UserSessions>();
        services.Configure<AuditOptions>(config.GetSection("Audit"));
        services.AddSingleton<AuditChainState>();
        services.AddScoped<Scorecard.ScorecardMeasure>();
        services.AddScoped<Scorecard.ScorecardService>();
        services.AddScoped<Scorecard.PeopleSkills>();
        services.AddScoped<Scorecard.PersonMetrics>();
        services.AddHostedService<Scorecard.ScorecardJob>();
        services.AddSingleton<AuditWatch>();
        services.AddHostedService(sp => sp.GetRequiredService<AuditWatch>());
        services.Configure<AuditForwardOptions>(config.GetSection("Audit"));
        services.AddSingleton<AuditForwarder>();
        services.AddHostedService(sp => sp.GetRequiredService<AuditForwarder>());
        services.AddScoped<DirectoryFile>();
        services.AddScoped<PeopleService>();
        services.AddSingleton<Llm.Core.Access.AccessSnapshotCache>();
        services.AddScoped<Access.AccessService>();
        services.AddScoped<SignInService>();
        services.AddScoped<TwoFactorPolicy>();
        services.AddScoped<DirectoryMoves>();
        services.AddScoped<PersonClaims>();
        services.AddScoped<IdentityBootstrap>();
        services.AddScoped<OidcClients>();

        services.Configure<Dashboards.DashboardOptions>(config.GetSection("Dashboards"));
        services.AddSingleton<Dashboards.DashboardStore>();
        services.AddSingleton<Dashboards.GatewayDatasource>();
        services.AddScoped<Dashboards.DashboardBook>();
        services.AddScoped<Gateway.Ledger>();
        services.AddScoped<Notifications.Notifier>();
        services.Configure<Notifications.NotificationOptions>(config.GetSection("Notifications"));
        services.AddScoped<Notifications.NewsDelivery>();
        services.AddScoped<Chat.DocumentPages>();
        services.AddSingleton<Notifications.NewsWatch>();
        services.AddHostedService(sp => sp.GetRequiredService<Notifications.NewsWatch>());
        services.AddHttpClient<Dashboards.PromDatasource>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient<Dashboards.LokiDatasource>(c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient<Dashboards.AlertmanagerClient>(c => c.Timeout = TimeSpan.FromSeconds(15));

        services.Configure<Operations.StackOptions>(config.GetSection("Stack"));
        services.Configure<Operations.CoreIntelOptions>(config.GetSection("CoreIntel"));
        // The features that are on (deploy/features), and which of the stack's modules answer.
        services.AddSingleton<Operations.Features>();
        services.AddSingleton<Operations.Modules>();
        services.AddHttpClient("probe", c => c.Timeout = TimeSpan.FromSeconds(3));
        services.AddSingleton<Oidc.AddressFilter>();
        services.AddHttpClient<Operations.CoreIntelAdmin>(c => c.Timeout = TimeSpan.FromSeconds(15));
        // Packs brought from the browser can be gigabytes: this client waits for them (nothing else uses it).
        services.AddHttpClient(Operations.CoreIntelAdmin.UploadClient, c => c.Timeout = TimeSpan.FromHours(2));
        services.AddScoped<Operations.CoreIntelWebhook>();

        services.Configure<Chat.ChatOptions>(config.GetSection("Chat"));
        services.Configure<Quality.QualityOptions>(config.GetSection("Quality"));
        services.Configure<Safeguards.SafeguardOptions>(config.GetSection("Safeguards"));
        services.AddScoped<Safeguards.Safeguards>();
        services.AddGovernance(config);
        services.AddSingleton<Chat.AnswerGate>();
        services.AddSingleton<Chat.SlotTable>();
        services.AddSingleton<Chat.EngineRoute>();
        services.AddSingleton<Chat.GatewayChat>();
        // The app's own gateway: its clients to the engines, one that checks certificates and one that does not
        // (a server whose VerifyTls is off), as the remote servers' clients are.
        services.AddSingleton<Gateway.GatewayMetrics>();
        services.AddSingleton<Gateway.ModelGateway>();
        services.AddSingleton<Gateway.IDirectLedger>(sp => sp.GetRequiredService<Gateway.ModelGateway>());
        services.Configure<Gateway.GatewayTimeoutOptions>(config.GetSection("Gateway"));
        services.AddHttpClient(Gateway.ModelGateway.Upstream, c => c.Timeout = Timeout.InfiniteTimeSpan);
#pragma warning disable CA5359 // A server the admin chose not to check (Admin → Servers: Check the certificate off), as RemoteServerClient.Unchecked.
        services.AddHttpClient(Gateway.ModelGateway.UpstreamUnchecked, c => c.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        });
#pragma warning restore CA5359
        services.AddSingleton<Chat.ChatModels>();
        // A tool call may run for an hour (Chat:ToolCallTimeout): each request sets its own limit.
        services.AddHttpClient<Chat.CoreIntelMcp>(c => c.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(Chat.Mcp.Handler);
        services.AddHttpClient(Chat.Tools.ToolRegistry.McpClient, c => c.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(Chat.Mcp.Handler);
        services.AddScoped<Chat.Tools.CoreIntelTool>();
        services.AddScoped<Chat.Tools.ImageTool>();
        services.AddScoped<Chat.Tools.VideoTool>();
        services.AddScoped<Chat.Tools.Model3dTool>();
        services.AddScoped<Chat.Tools.SpeechTool>();
        services.AddScoped<Chat.Media>();
        services.AddHttpClient(Media.SdServer.Client, c => c.Timeout = TimeSpan.FromMinutes(2));
        services.AddScoped<Media.SdServer>();
        services.AddHttpClient(Media.StudioServer.Client, c => c.Timeout = TimeSpan.FromMinutes(10));
        services.AddScoped<Media.StudioServer>();
        services.AddScoped<Vector.SvgRender>();
        services.AddScoped<Vector.SvgDraw>();
        services.AddScoped<Vector.SvgDiagram>();
        services.AddScoped<Vector.VectorSandbox>();
        services.AddScoped<Vector.VectorStore>();
        services.AddScoped<Chat.Tools.VectorTool>();
        services.AddScoped<Chat.Tools.StudioTool>();
        services.AddScoped<Chat.Tools.BenchmarksTool>();
        services.AddSingleton<Chat.Tools.CalculatorTool>();
        services.AddSingleton<Chat.Tools.TimeTool>();
        services.AddSingleton<Chat.Tools.AskTool>();
        services.AddSingleton<Chat.Tools.AgentsTool>();
        services.AddSingleton<Chat.Tools.ResearchTool>();
        services.AddScoped<Chat.Tools.FilesTool>();
        services.AddScoped<Chat.Canvases>();
        services.AddScoped<Chat.Tools.CanvasTool>();
        services.Configure<Chat.Tools.SandboxOptions>(config.GetSection("Sandbox"));
        services.AddSingleton<Chat.Tools.SandboxClient>();
        services.AddScoped<Chat.Tools.PythonTool>();
        services.AddScoped<Chat.Tools.CodeTool>();
        services.AddScoped<Lab.LabTool>();
        services.AddScoped<Lab.ChemistryTool>();
        services.AddScoped<Lab.BiologyTool>();
        services.AddScoped<Lab.QuantumTool>();
        services.Configure<Lab.LeanOptions>(config.GetSection("Lean"));
        services.AddSingleton<Lab.LeanClient>();
        services.AddScoped<Lab.ProofTool>();
        services.Configure<Chat.Tools.BlenderOptions>(config.GetSection("Blender"));
        services.Configure<Chat.Tools.ToolOptions>(config.GetSection("Tools"));
        services.AddSingleton<Chat.Tools.ToolUsage>();
        services.AddHostedService(sp => sp.GetRequiredService<Chat.Tools.ToolUsage>());
        services.AddHttpClient(Chat.Tools.CustomTools.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<Chat.Tools.BlenderClient>();
        services.AddScoped<Chat.Tools.BlenderTool>();
        // The browser agent: its browser's DevTools, its sessions (one per chat), and the proxy every page goes through.
        services.Configure<Chat.Tools.Browser.BrowserOptions>(config.GetSection("Browser"));
        services.AddHttpClient(Chat.Tools.Browser.BrowserSessions.Client, c => c.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton<Chat.Tools.Browser.BrowserSessions>();
        services.AddSingleton<Chat.Tools.Browser.BrowserProxy>();
        if (Operations.Features.On(config, "browser"))
        {
            services.AddHostedService(sp => sp.GetRequiredService<Chat.Tools.Browser.BrowserSessions>());
            services.AddHostedService(sp => sp.GetRequiredService<Chat.Tools.Browser.BrowserProxy>());
        }
        services.AddScoped<Chat.Tools.Browser.BrowserTool>();
        // Ask your data: one question to the model as a person (apps use it too), the databases admins connect, the boards' refresher.
        services.AddScoped<Chat.OneQuestion>();
        services.AddScoped<Quality.ModelUse>();
        // The admin assistant: Arena's own API as the person (the app's pipeline, kept as it is built), its changes waiting for a yes.
        services.AddSingleton<AdminHelp.AppPipeline>();
        services.AddTransient<IStartupFilter, AdminHelp.AppPipeline.Filter>();
        services.AddSingleton<AdminHelp.AssistantChanges>();
        services.AddScoped<Insights.DataQuestions>();
        services.AddScoped<Decks.DeckMaker>();
        services.AddScoped<Decks.SlideCanvases>();
        // Automations: its runs (a singleton that runs them in the background, and its schedules), and the step runner.
        // SkillSpector's checks of the skills, through the scanners (Skills:ScannerUrl; none, none checked).
        services.Configure<Chat.SkillScanOptions>(config.GetSection("Skills"));
        services.AddHttpClient(Chat.SkillScans.Client, c => c.Timeout = TimeSpan.FromMinutes(3));
        services.AddSingleton<Chat.SkillScans>();
        services.AddHostedService(sp => sp.GetRequiredService<Chat.SkillScans>());
        services.AddSingleton<Studio.StudioRuns>();
        if (Operations.Features.On(config, "agents"))
        {
            services.AddHostedService(sp => sp.GetRequiredService<Studio.StudioRuns>());
        }
        services.AddScoped<Studio.FlowRunner>();
        // Decision pipelines: events queued, read by the triage cascade, reported.
        services.AddScoped<Pipelines.PipelineIntake>();
        services.AddScoped<Pipelines.PipelineReports>();
        services.AddSingleton<Pipelines.PipelineGate>();
        services.AddSingleton<Pipelines.PipelineWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<Pipelines.PipelineWorker>());
        services.Configure<Pipelines.FeedOptions>(config.GetSection("Feeds"));
        services.AddHttpClient(Pipelines.FeedPuller.Client, c => c.Timeout = TimeSpan.FromSeconds(70))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(15) });
        services.Configure<Pipelines.SyslogOptions>(o => o.Port = config.GetValue<int>("Feeds:SyslogPort"));
        services.AddHostedService<Pipelines.SyslogListener>();
        services.AddScoped<Pipelines.FeedPuller>();
        services.AddScoped<Pipelines.FeedFanout>();
        services.AddSingleton<Pipelines.FeedWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<Pipelines.FeedWorker>());
        services.AddSingleton<Pipelines.PipelineChores>();
        services.AddHostedService(sp => sp.GetRequiredService<Pipelines.PipelineChores>());
        // Fix it: GitLab as the person (their own token), the agent on the branch's files, its runs in the background.
        services.AddScoped<Code.Fixes.GitLabAsPerson>();
        services.AddScoped<Code.Fixes.FixAgent>();
        services.AddSingleton<Code.Fixes.FixRuns>();
        services.AddHostedService<Code.Fixes.WaitingFixes>();
        services.AddSingleton<Panels.PanelRuns>();
        services.AddSingleton<Media.MediaJobs>();
        services.AddSingleton<Media.StoryRuns>();
        services.AddSingleton<Media.GraphRuns>();
        services.AddScoped<Chat.Tools.DataTool>();
        services.AddSingleton<Insights.BoardRefresher>();
        if (Operations.Features.On(config, "data"))
        {
            services.AddHostedService(sp => sp.GetRequiredService<Insights.BoardRefresher>());
        }
        services.AddScoped<Plans.PlansTool>();
        services.AddScoped<Code.ReviewTool>();
        services.Configure<Chat.Tools.WebOptions>(config.GetSection("Web"));
        services.PostConfigure<Chat.Tools.WebOptions>(o =>
        {
            // The web-search feature's own SearXNG, unless an admin set another (Settings -> Tools -> Search engine).
            if (string.IsNullOrWhiteSpace(o.SearchUrl) && Operations.Features.On(config, "web-search"))
            {
                o.SearchUrl = Chat.Tools.WebOptions.OwnSearch;
            }
        });
        services.Configure<Plugins.PluginOptions>(config.GetSection("Plugins"));
        services.Configure<Schedules.GitLabOptions>(config.GetSection("GitLab"));
        services.AddSingleton<Schedules.GitLabBot>();
        services.AddHttpClient(Schedules.GitLabBot.Client, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<Plugins.PluginCatalog>();
        // Plugins with code (v3): the runtime's connection, the gate every call into a plugin goes through (its breaker),
        // the host API that answers plugins, their events and their jobs.
        services.Configure<Plugins.PluginRuntimeOptions>(config.GetSection("PluginRuntime"));
        services.AddSingleton<Plugins.PluginRuntime>();
        services.AddSingleton<Plugins.PluginCalls>();
        services.AddScoped<Plugins.PluginHost>();
        services.AddScoped<Plugins.PluginEvents>();
        services.AddScoped<Plugins.PluginHooks>();
        services.AddSingleton<Plugins.PluginWork>();
        services.AddHostedService(p => p.GetRequiredService<Plugins.PluginWork>());
        services.AddScoped<Plugins.PersonCredentials>();
        services.AddHttpClient(Plugins.PluginCatalog.Client, c => c.Timeout = TimeSpan.FromSeconds(60));
        services.AddSingleton<Chat.Tools.WebResolver>();
        services.AddHttpClient(Chat.Tools.WebFetcher.Client).ConfigurePrimaryHttpMessageHandler(sp => Chat.Tools.WebFetcher.Handler(sp.GetRequiredService<Chat.Tools.WebResolver>()));
        services.AddHttpClient(Chat.Tools.WebFetcher.SearchClient, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<Chat.Tools.WebFetcher>();
        services.AddSingleton<Chat.Tools.WebPageCache>();
        services.AddScoped<Chat.Tools.WebTool>();
        Chat.Tools.LayaTool.AddLaya(services, config);
        services.AddScoped<Chat.Tools.ToolRegistry>();
        Knowledge.KnowledgeWiring.AddKnowledge(services, config);
        // Core Intel's sources and the scopes made of them.
        services.AddScoped<CoreIntel.ScopeService>();
        services.AddScoped<CoreIntel.SourceRegistry>();
        services.AddScoped<CoreIntel.SourceReach>();
        services.AddHostedService<CoreIntel.SourceRegistrySync>();
        services.AddSingleton<Chat.Tools.ToolApprovals>();
        services.AddScoped<Chat.ChatService>();
        services.AddScoped<Chat.SmallModel>();
        services.AddScoped<Chat.AutoModel>();
        services.AddSingleton<Chat.ChatTitles>();
        services.AddScoped<Settings.ISettingWarning>(sp => sp.GetRequiredService<Chat.SmallModel>());
        // What a person asked the chat to remember, and the prompt library.
        services.Configure<Chat.MemoryOptions>(config.GetSection("Memory"));
        services.AddScoped<Chat.Memories>();
        services.AddScoped<Chat.Compactor>();
        services.AddScoped<Company.CompanyMemories>();
        services.AddScoped<Company.CompanyMemoryTool>();
        services.AddSingleton<Chat.BuiltInSkills>();
        services.AddHostedService(sp => sp.GetRequiredService<Chat.BuiltInSkills>());
        services.AddSingleton<Chat.MemoryUpkeep>();
        services.AddHostedService(sp => sp.GetRequiredService<Chat.MemoryUpkeep>());
        services.AddSingleton<Chat.MemoryReflection>();
        services.AddHostedService(sp => sp.GetRequiredService<Chat.MemoryReflection>());
        // Past chats found again by what they were about: each one's digest as it goes quiet, and the search (search_history).
        services.AddSingleton<Chat.ChatDigests>();
        services.AddHostedService(sp => sp.GetRequiredService<Chat.ChatDigests>());
        services.AddScoped<Chat.PastChats>();
        // The memory garden: near-duplicates merged, what was replaced or unused let go, long ones tightened; each with Undo.
        services.AddSingleton<Chat.MemoryGarden>();
        services.AddHostedService(sp => sp.GetRequiredService<Chat.MemoryGarden>());
        services.AddScoped<Chat.Tools.MemoryTool>();
        services.AddScoped<Decisions.DecisionLog>();
        services.AddScoped<Compliance.Questionnaires.Questionnaires>();
        services.AddSingleton<Compliance.Questionnaires.QuestionnaireDrafter>();
        services.AddScoped<IncidentMemory.IncidentLog>();
        services.AddScoped<IncidentMemory.TicketReader>();
        services.AddScoped<IncidentMemory.IncidentsTool>();
        services.AddScoped<Decisions.DecisionsTool>();
        services.AddScoped<Experts.ExpertFinder>();
        services.AddScoped<Experts.IExpertCodeEvidence, Experts.CodeExpertEvidence>();
        services.AddScoped<Experts.ExpertsTool>();
        services.AddScoped<Chat.Tools.SkillTool>();
        ArenaMcp.McpEndpoints.AddArenaMcp(services, config);
        // Answers outlive the page that asked: they run here, and a page re-attaches.
        services.AddSingleton<Chat.RoomHub>();
        services.AddSingleton<Chat.ChatWatch>();
        services.AddSingleton<Chat.ChatChangesOnSave>();
        services.AddHostedService<Chat.ChatWatchStart>();
        // Use as it is booked: Accounting, projects' metrics and Usage read their numbers again at once.
        services.AddSingleton<Reports.UsageWatch>();
        services.AddSingleton<Reports.UsageOnSave>();
        services.AddHostedService<Reports.UsageWatchStart>();
        // The quick test (Admin → Benchmarks → Quick test): its runs go on in the background.
        services.AddSingleton<Models.ModelBench>();
        services.AddSingleton<Benchmarks.BenchmarkRunner>();
        services.AddHostedService(sp => sp.GetRequiredService<Benchmarks.BenchmarkRunner>());
        services.AddSingleton<Load.LoadRunner>();
        services.AddHostedService(sp => sp.GetRequiredService<Load.LoadRunner>());
        services.AddSingleton<Models.ModelCapacity>();
        services.Configure<Chat.RoomCallOptions>(config.GetSection("Rooms:Calls"));
        services.AddSingleton<Chat.RoomCaptions>();
        services.AddSingleton<Code.ReviewEngine>();
        services.AddHostedService(sp => sp.GetRequiredService<Code.ReviewEngine>());
        services.AddSingleton<Code.SecurityReview>();
        services.AddHostedService(sp => sp.GetRequiredService<Code.SecurityReview>());
        services.Configure<Code.ChangeReports.ReviewOptions>(config.GetSection("Reviews"));
        services.AddScoped<Code.ChangeReports.ChangeReportAccess>();
        services.AddScoped<Code.ChangeReports.ChangeReporter>();
        services.Configure<Code.AgentReviewOptions>(config.GetSection("CodeReviewAgent"));
        services.AddSingleton<Code.AgentSandbox>();
        services.AddSingleton<Code.AgentRelay>();
        // The app asking itself for a run's sandbox: no proxy, and as long as the model takes.
        services.AddHttpClient(Code.AgentRelay.Client, c => c.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        services.AddSingleton<Code.CodeReviewRuns>();
        services.AddHostedService(sp => sp.GetRequiredService<Code.CodeReviewRuns>());
        services.AddSingleton<Code.SecurityRecheck>();
        services.AddHostedService(sp => sp.GetRequiredService<Code.SecurityRecheck>());
        services.AddSingleton<Code.Business.BusinessMap>();
        services.Configure<Meetings.MeetingOptions>(config.GetSection("Meetings"));
        services.AddSingleton<Meetings.MeetingEngine>();
        services.AddSingleton<Meetings.MeetingReminders>();
        services.AddSingleton<Access.BuiltInGroups>();
        services.AddHostedService(sp => sp.GetRequiredService<Access.BuiltInGroups>());
        services.AddSingleton<Projects.ProjectJudge>();
        services.AddHostedService(sp => sp.GetRequiredService<Projects.ProjectJudge>());
        if (Operations.Features.On(config, "meetings"))
        {
            services.AddHostedService(sp => sp.GetRequiredService<Meetings.MeetingEngine>());
            services.AddHostedService(sp => sp.GetRequiredService<Meetings.MeetingReminders>());
        }
        services.AddHostedService(sp => sp.GetRequiredService<Code.Business.BusinessMap>());
        services.AddSingleton<Code.AutoReviews>();
        services.AddHostedService(sp => sp.GetRequiredService<Code.AutoReviews>());
        services.AddSingleton<Chat.AnswerJobs>();
        services.AddHostedService(sp => sp.GetRequiredService<Chat.AnswerJobs>());
        services.AddSingleton<Chat.QueuedMessages>();

        // The engine's models (llama.cpp's router): Admin -> Models, and who may use which model.
        services.Configure<Models.EngineOptions>(config.GetSection("Engine"));
        services.Configure<Models.ModelHoursOptions>(config.GetSection("ModelHours"));
        services.Configure<Models.HuggingFaceOptions>(config.GetSection("HuggingFace"));
        // Downloads are hours long for a large model: the client has no timeout of its own (ModelDownloads cuts off a read that stalls).
        services.AddHttpClient<Models.HuggingFace>(c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(10) });
        services.AddSingleton<Models.ModelDownloads>();
        services.AddHostedService(sp => sp.GetRequiredService<Models.ModelDownloads>());
        // A new deployment's default models (MODEL in .env, and the picture, video and speech servers'): fetched only when the installer or an admin asks.
        services.AddHttpClient(Models.Provisioning.Client, c => c.Timeout = TimeSpan.FromMinutes(30));
        services.AddSingleton<Models.Provisioning>();
        services.AddHostedService(sp => sp.GetRequiredService<Models.Provisioning>());
        services.AddHttpClient(Models.MediaControl.Client, c => c.Timeout = TimeSpan.FromSeconds(60));
        services.AddHttpClient(Models.ModelDownloads.SpeechClient, c => c.Timeout = TimeSpan.FromMinutes(30));
        services.Configure<Models.MediaOptions>(config.GetSection("Media"));
        services.AddSingleton<Models.MediaControl>();
        services.AddHostedService(sp => sp.GetRequiredService<Models.MediaControl>());
        services.AddSingleton<Models.GpuShare>();
        services.Configure<Schedules.ScheduleOptions>(config.GetSection("Schedules"));
        services.Configure<Operations.CoreIntelIndexOptions>(config.GetSection("CoreIntelIndex"));
        if (Operations.Features.On(config, "core-intel"))
        {
            services.AddHostedService<Operations.CoreIntelIndexSchedule>();
        }
        services.Configure<Schedules.MailOptions>(config.GetSection("Mail"));
        services.AddSingleton<Schedules.Mailer>();
        services.AddSingleton<Schedules.Webhooks>();
        services.AddHttpClient(Schedules.Webhooks.Client, c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<Code.ReviewLauncher>();
        services.AddScoped<Studio.FlowRules>();
        services.AddSingleton<Models.ModelHoursState>();
        services.AddScoped<Models.ModelHours>();
        // Working hours: outside them a model is unloaded, and neither loads nor answers.
        services.AddSingleton<Models.WorkingHoursBook>();
        services.AddSingleton<Models.AppModels>();
        services.AddScoped<Models.WorkingHoursEndpoints.Change>();
        // The engines: llama.cpp's router, the vLLM supervisors, the servers the app does not run, and all of them as one.
        services.AddHttpClient(Models.LlamaCppBackend.Client, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient(Models.VllmBackend.Client, c => c.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton<Models.LlamaCppBackend>();
        services.AddSingleton<Models.VllmBackends>();
        services.AddSingleton<Models.ExternalBackend>();
        services.AddSingleton<Models.EngineClient>();
        services.AddSingleton<Models.EngineState>();
        // A model's own tokens, where its engine counts them: what fills the window (ContextWindow).
        services.AddSingleton<Chat.ModelTokens>();
        services.AddSingleton<Models.ModelLibrary>();
        services.AddSingleton<Models.ModelDisk>();
        services.AddSingleton<Models.HardwareProbe>();
        // Other GPU servers: their certificates are checked against the system's roots; a server
        // an admin marked unchecked uses the other client.
        services.AddHttpClient(Models.RemoteServerClient.Client);
#pragma warning disable CA5359 // Only for a server an admin marked "do not check its certificate" (a self-signed one with no CA to trust); the page says what that gives up.
        services.AddHttpClient(Models.RemoteServerClient.Unchecked).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
        });
#pragma warning restore CA5359
        services.AddSingleton<Models.RemoteServerClient>();
        services.AddSingleton<Models.RemoteHealth>();
        services.AddScoped<Gateway.GatewayRoutes>();
        // An upgrade from 7.x: LiteLLM's keys and request log brought into the app's own ledger once (off: a test calls it itself).
        services.AddSingleton<Gateway.LedgerImport>();
        if (config.GetValue("Gateway:LedgerImport", true))
        {
            services.AddHostedService(sp => sp.GetRequiredService<Gateway.LedgerImport>());
        }
        services.AddScoped<Models.ModelCatalog>();
        services.AddScoped<Models.ModelMoves>();
        services.AddScoped<Models.ModelPolicy>();
        services.AddScoped<Models.ToolModeBook>();
        services.AddScoped<Models.KeyAccess>();
        services.AddSingleton<Models.KeyAccessWatcher>();
        services.AddSingleton<Models.EngineWatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<Models.EngineWatcher>());
        // Admin → Monitoring's Reload, Restart and Reset of the engines and sandboxes, through files they follow.
        services.AddSingleton<Operations.Runtimes>();
        Bots.BotEndpoints.AddBots(services, config);
        Notifications.PushEndpoints.AddPush(services, config);
    }

    /// <summary>
    /// Refuses to start when stored keys cannot be read (APP_DATA_KEY changed or
    /// lost). Data Protection would otherwise drop them and quietly make new ones:
    /// everyone signed out, and the OIDC signing key unreadable.
    /// </summary>
    private static void CheckKeyRing(IServiceProvider services)
    {
        var keys = services.GetRequiredService<Microsoft.AspNetCore.DataProtection.KeyManagement.IKeyManager>();
        foreach (var key in keys.GetAllKeys().Where(k => !k.IsRevoked && k.ExpirationDate > DateTimeOffset.UtcNow))
        {
            try
            {
                _ = key.Descriptor;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Security.Cryptography.CryptographicException)
            {
                throw new InvalidOperationException(
                    "The stored sign-in keys cannot be decrypted. APP_DATA_KEY in .env must be the value used at the first start " +
                    "(it never changes). Restore it; removing it or making a new one signs everyone out and breaks single sign-on.", ex);
            }
        }
        // Loads (or creates) the OIDC keys now rather than on the first request.
        try
        {
            _ = services.GetRequiredService<IOptions<OpenIddictServerOptions>>().Value;
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            throw new InvalidOperationException("The OIDC signing key cannot be decrypted: APP_DATA_KEY differs from the first start.", ex);
        }
    }

    /// <summary>
    /// A session that must set up two-factor sign-in first (TwoFactorPolicy.EnrolClaim) reaches only who is signed in, the setup
    /// itself, the sign-in notice (accepted first when both are due), signing out and the app's info: the rest of the API, and
    /// other apps' sign-in through this one (OIDC, forwardAuth), answer 403 enrol_2fa until it is set up, a browser on its way
    /// to another app's sign-in (/connect/authorize) shown the setup first, then sent on. Keys are not sessions: they pass.
    /// </summary>
    public static IApplicationBuilder UseTwoFactorEnrolment(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path;
            if (ctx.User.HasClaim(c => c.Type == TwoFactorPolicy.EnrolClaim) && (path.StartsWithSegments("/api") || path.StartsWithSegments("/connect"))
                && !path.StartsWithSegments("/api/auth") && !path.StartsWithSegments("/api/account/2fa") && !path.StartsWithSegments("/api/account/notice")
                && !path.StartsWithSegments("/api/info") && !SessionGates.Passes(path))
            {
                if (await SessionGates.SendBrowserOnAsync(ctx))
                {
                    return;
                }
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { status = "enrol_2fa", error = "Set up two-factor sign-in first: the company requires it." });
                return;
            }
            await next(ctx);
        });

    /// <summary>
    /// State-changing API calls must carry X-Requested-With. A browser only sends
    /// a custom header cross-origin after a CORS preflight this app never approves,
    /// so another site (or a sibling subdomain) cannot make them on someone's behalf.
    /// </summary>
    /// <summary>/api/p/{plugin}/webhooks/...: a plugin's webhook.</summary>
    private static bool PluginWebhookPath(PathString path) =>
        path.Value?.Split('/') is ["", "api", "p", { Length: > 0 }, "webhooks", ..];

    public static IApplicationBuilder UseCsrfGuard(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            var m = ctx.Request.Method;
            // A forwarded port's host is its program's, not Arena's API (Arena's session cookie is Lax: no other site posts with it).
            // Events for tasks (/api/hooks) and workflows (/api/studio/hooks), the chat bots' platforms inbound mail and pipelines' and feeds' pushed events (/api/pipelines, /api/feeds) come from other systems, with no
            // session: their secrets are the guard.
            // A SAML identity provider's answer is a form the browser posts from the provider's page: its signature is the guard.
            // A plugin's webhook (/api/p/{plugin}/webhooks/...) comes from an outside system: its signature with the install's secret is the guard.
            if (ctx.Request.Path.StartsWithSegments("/api") && !ctx.Request.Path.StartsWithSegments("/api/authz") && !ctx.Request.Path.StartsWithSegments("/api/hooks") && !ctx.Request.Path.StartsWithSegments("/api/studio/hooks") &&
                !ctx.Request.Path.StartsWithSegments("/api/bots") && !ctx.Request.Path.StartsWithSegments("/api/mail/inbound") && !ctx.Request.Path.StartsWithSegments("/api/pipelines") && !ctx.Request.Path.StartsWithSegments("/api/feeds") &&
                !ctx.Request.Path.StartsWithSegments("/api/auth/company/saml/acs") && !PluginWebhookPath(ctx.Request.Path) &&
                !(HttpMethods.IsGet(m) || HttpMethods.IsHead(m) || HttpMethods.IsOptions(m)) &&
                !ctx.Request.Headers.ContainsKey("X-Requested-With"))
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                await ctx.Response.WriteAsJsonAsync(new { status = "csrf", error = "Missing X-Requested-With header." });
                return;
            }
            await next(ctx);
        });

    public static void MapAppIdentity(this WebApplication app)
    {
        app.MapAuth();
        app.MapAccount();
        app.MapSessions();
        app.MapAdmin();
        Access.GroupEndpoints.MapGroups(app);
        Access.AccessEndpoints.MapAccess(app);
        Access.AccessBulk.MapAccessBulk(app);
        Access.AccessGroups.MapAccessGroups(app);
        Safeguards.SafeguardEndpoints.MapSafeguards(app);
        Chat.RoomEndpoints.MapRooms(app);
        Chat.RoomTranslations.MapRoomTranslations(app);
        Chat.RoomCalls.MapRoomCalls(app);
        Code.CodeEndpoints.MapCode(app);
        Code.CodeReviewBatches.MapCodeReviewBatches(app);
        Code.SecurityEndpoints.MapSecurityScans(app);
        Code.SecurityBatches.MapSecurityBatches(app);
        Code.CodeReviewTasks.MapCodeReviewTasks(app);
        Code.SecurityOverview.MapSecurityOverview(app);
        Compliance.SecurityPosture.MapSecurityPosture(app);
        Code.ReviewRuleEndpoints.MapReviewRules(app);
        Code.CodeHostLinks.MapCodeHostLinks(app);
        Code.Business.BusinessEndpoints.MapBusiness(app);
        Meetings.MeetingEndpoints.MapMeetings(app);
        Decisions.DecisionEndpoints.MapDecisions(app);
        IncidentMemory.IncidentEndpoints.MapIncidents(app);
        Compliance.Questionnaires.QuestionnaireEndpoints.MapQuestionnaires(app);
        Experts.ExpertEndpoints.MapExperts(app);
        Knowledge.AnswerSourcesEndpoints.MapAnswerSources(app);
        Knowledge.KnowledgeGapEndpoints.MapKnowledgeGaps(app);
        Chat.Tools.Browser.BrowserEndpoints.MapBrowser(app);
        Insights.DataSourceEndpoints.MapDataSources(app);
        Insights.DataEndpoints.MapData(app);
        Decks.DeckEndpoints.MapDecks(app);
        Settings.BrandingEndpoints.MapBranding(app);
        Studio.StudioEndpoints.MapStudio(app);
        Code.Fixes.FixEndpoints.MapFixes(app);
        Panels.PanelEndpoints.MapPanels(app);
        Media.MediaEndpoints.MapMedia(app);
        Media.StoryEndpoints.MapStories(app);
        Media.GraphEndpoints.MapGraphs(app);
        Vector.VectorEndpoints.MapVectors(app);
        Apps.AppEndpoints.MapApps(app);
        Plans.PlanEndpoints.MapPlans(app);
        Lab.LabEndpoints.MapLab(app);
        app.MapForwardAuth();
        Oidc.AddressFilter.MapAddressFilter(app);
        Oidc.NetworkAccess.MapNetworkAccess(app);
        app.MapKeyCheck();
        app.MapOidc();
        Company.CompanyEndpoints.MapCompany(app);
        Scim.ScimEndpoints.MapScim(app);
        Dashboards.DashboardEndpoints.MapDashboards(app);
        Chat.LineMetrics.MapLineMetrics(app);
        Dashboards.UsageEndpoints.MapUsage(app);
        Reports.Accounting.MapAccounting(app);
        Reports.BillingEndpoints.MapBilling(app);
        Reports.UsageWatch.MapUsageWatch(app);
        Dashboards.LogEndpoints.MapLogs(app);
        Dashboards.AlertEndpoints.MapAlerts(app);
        Operations.OperationsEndpoints.MapOperations(app);
        Operations.RuntimeEndpoints.MapRuntimes(app);
        Settings.SettingsEndpoints.MapSettings(app);
        Chat.ChatEndpoints.MapChat(app);
        Chat.CodeArenaSync.MapCodeArenaSync(app);
        Plans.CodeArenaPlans.MapCodeArenaPlans(app);
        Chat.CodeArenaGoals.MapCodeArenaGoals(app);
        Chat.CodeArenaMemory.MapCodeArenaMemory(app);
        Chat.AssistantEndpoints.MapAssistants(app);
        Projects.ProjectEndpoints.MapProjects(app);
        Reports.UsageReports.MapUsageReports(app);
        Chat.ShareEndpoints.MapShares(app);
        Access.SharingEndpoints.MapSharing(app);
        Chat.TraceEndpoints.MapTraces(app);
        Chat.MemoryEndpoints.MapMemories(app);
        Chat.CompactEndpoints.MapCompaction(app);
        Company.CompanyMemoryEndpoints.MapCompanyMemory(app);
        Chat.SkillEndpoints.MapSkills(app);
        Quality.QualityEndpoints.MapQuality(app);
        Chat.Tools.TriageEndpoints.MapTriage(app);
        Pipelines.PipelineEndpoints.MapPipelines(app);
        Pipelines.FeedEndpoints.MapFeeds(app);
        Quality.ProductFeedbackEndpoints.MapProductFeedback(app);
        Notifications.BroadcastEndpoints.MapBroadcasts(app);
        Quality.ModelUseEndpoints.MapModelUse(app);
        CoreIntel.EmbeddingLines.MapEmbeddingLines(app);
        Quality.RequestLogEndpoints.MapRequestLog(app);
        AdminHelp.AdminAssistant.MapAdminAssistant(app);
        Tags.TagEndpoints.MapTags(app);
        Quality.RequestLogReport.MapRequestLogReport(app);
        Chat.ChecklistEndpoints.MapChecklists(app);
        Projects.ProjectWorkEndpoints.MapProjectWork(app);
        Code.CodeArenaAutomation.MapCodeArenaAutomation(app);
        Models.ModelBenchEndpoints.MapModelBench(app);
        Benchmarks.BenchmarkEndpoints.MapBenchmarks(app);
        Load.LoadEndpoints.MapLoad(app);
        Scorecard.ScorecardEndpoints.MapScorecard(app);
        Scorecard.PersonMetricsEndpoints.Map(app);
        Chat.CanvasEndpoints.MapCanvases(app);
        Chat.QueuedMessages.MapQueue(app);
        Chat.Tools.ToolEndpoints.MapTools(app);
        Chat.Tools.ToolCustomizationEndpoints.MapToolCustomization(app);
        Plugins.PluginEndpoints.MapPlugins(app);
        Plugins.PluginAdminEndpoints.MapPluginAdmin(app);
        Plugins.PluginFrontEndpoints.MapPluginFront(app);
        Plugins.PluginWebhooks.MapPluginWebhooks(app);
        ArenaMcp.McpEndpoints.MapArenaMcp(app);
        Knowledge.KnowledgeEndpoints.MapKnowledge(app);
        Wiki.WikiEndpoints.MapWiki(app);
        CoreIntel.ScopeEndpoints.MapScopes(app);
        Models.ModelEndpoints.MapModels(app);
        Models.DefaultModelEndpoints.MapDefaultModels(app);
        Models.ModelHoursEndpoints.MapModelHours(app);
        Models.WorkingHoursEndpoints.MapWorkingHours(app);
        Models.HuggingFaceEndpoints.MapHuggingFace(app);
        Notifications.NotificationEndpoints.MapNotifications(app);
        Downloads.CertificateEndpoints.MapCertificate(app);
        Downloads.CodeArenaEndpoints.MapCodeArenaDownloads(app);
        Models.RemoteServerEndpoints.MapRemoteServers(app);
        app.MapGovernance();
        AnswerCacheEndpoints.MapAnswerCache(app);
        Gateway.ApiPassage.MapApiPassage(app);
        Gateway.KeyJobs.MapKeyJobs(app);
        Gateway.LiveStreams.MapLiveStreams(app);
        Chat.VoiceEndpoints.MapVoices(app);
        Bots.BotEndpoints.MapBots(app);
        Notifications.PushEndpoints.MapPush(app);
    }

    public static async Task BootstrapIdentityAsync(this WebApplication app)
    {
        CheckKeyRing(app.Services);
        await using var scope = app.Services.CreateAsyncScope();
        var fresh = await scope.ServiceProvider.GetRequiredService<IdentityBootstrap>().RunAsync();
        await scope.ServiceProvider.GetRequiredService<OidcClients>().RunAsync();
        // A new installation starts from compliance's defaults (Admin → Security → GRC offers the rest, a step each).
        if (fresh && scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Compliance.ComplianceOptions>>().Value.Starter)
        {
            await scope.ServiceProvider.GetRequiredService<Compliance.ComplianceDefaults>().StarterAsync(CancellationToken.None);
        }
    }
}
