// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Llm.Api.Access;
using Llm.Api.Endpoints;
using Llm.Api.Identity;
using Llm.Core.Chat;
using Llm.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Llm.Api.Plugins;

/// <summary>
/// Webhooks into plugins: a route whose manifest says access: webhook (POST only), at /api/p/{plugin}/webhooks/{path}, for an
/// outside system (GitLab, a tracker) with no sign-in. A call is taken only signed with the install's secret
/// (X-Arena-Signature: sha256=HMAC-SHA256 of "{timestamp}.{body}", X-Arena-Timestamp within five minutes, a signature once), within
/// the plugin's budget (60 a minute, a burst of 20), from a plugin that is on and not a dev install. Its handler runs as the
/// plugin, with no person; each call is audited (plugin.webhook).
/// </summary>
public static class PluginWebhooks
{
    public const string SignatureHeader = "X-Arena-Signature", TimestampHeader = "X-Arena-Timestamp";
    public static readonly TimeSpan Skew = TimeSpan.FromMinutes(5);
    public const int Burst = 20, PerMinute = 60;

    // Each replica's own: a signature seen here in the last ten minutes, and each plugin's budget.
    private static readonly ConcurrentDictionary<string, DateTimeOffset> Seen = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<Guid, (double Tokens, DateTimeOffset At)> Budgets = new();

    public static void MapPluginWebhooks(this IEndpointRouteBuilder app) =>
        app.MapPost("/api/p/{plugin}/webhooks/{**rest}", HandleAsync)
            .AllowAnonymous("An outside system's call of a plugin's webhook: its signature with the install's secret is checked on each call.")
            .DisableAntiforgery();

    /// <summary>A new secret (32 random bytes, hex), stored encrypted; the plain one is returned to show its admins.</summary>
    public static async Task<string> NewSecretAsync(AppDbContext db, Guid serverId, string dataKey, CancellationToken ct)
    {
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var state = await db.PluginStates.FirstOrDefaultAsync(s => s.ServerId == serverId, ct);
        if (state is null)
        {
            state = new PluginState { ServerId = serverId };
            db.PluginStates.Add(state);
        }
        state.WebhookSecret = Settings.SettingsCrypto.Encrypt(secret, dataKey);
        await db.SaveChangesAsync(ct);
        return secret;
    }

    /// <summary>sha256=hex of HMAC-SHA256("{timestamp}.{body}") with the secret: what a sender puts in X-Arena-Signature.</summary>
    public static string Sign(string secret, string timestamp, byte[] body)
    {
        var message = Encoding.UTF8.GetBytes(timestamp + ".").Concat(body).ToArray();
        return "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));
    }

    private static bool Spend(Guid serverId, DateTimeOffset now)
    {
        var ok = false;
        Budgets.AddOrUpdate(serverId, _ => { ok = true; return (Burst - 1, now); }, (_, b) =>
        {
            var tokens = Math.Min(Burst, b.Tokens + ((now - b.At).TotalSeconds * PerMinute / 60.0));
            ok = tokens >= 1;
            return (ok ? tokens - 1 : tokens, now);
        });
        return ok;
    }

    private static async Task<IResult> HandleAsync(string plugin, string? rest, HttpContext http, AppDbContext db, PluginCalls calls, Audit audit,
        IOptions<AuthOptions> auth, TimeProvider clock, CancellationToken ct)
    {
        var server = await db.McpServers.AsNoTracking().FirstOrDefaultAsync(s => s.Plugin == plugin && s.Url.StartsWith(PluginManifest.PluginScheme), ct);
        if (server is null)
        {
            return Results.NotFound();
        }
        var state = await db.PluginStates.AsNoTracking().FirstOrDefaultAsync(s => s.ServerId == server.Id, ct);
        var manifest = PluginManifest.Parse(server.Manifest!);
        var path = "/" + (rest ?? "");
        var route = manifest.Routes.FirstOrDefault(r => r.Access == "webhook" && r.Method == "POST" && PluginFrontEndpoints.Match(r.Path, path) is not null);
        // A dev install is its developer's alone, and an install with no secret takes no call: neither is there for the outside.
        if (route is null || path.Split('/').Any(x => x is "." or "..") || state?.DevOwnerId is not null
            || state?.WebhookSecret is not { } stored || Settings.SettingsCrypto.Decrypt(stored, auth.Value.DataKey) is not { Length: > 0 } secret)
        {
            return Results.NotFound();
        }
        if (state.State != PluginStates.On)
        {
            return AuthEndpoints.Problem(503, "off", $"{server.Name} is off.");
        }
        var now = clock.GetUtcNow();
        if (!Spend(server.Id, now))
        {
            return AuthEndpoints.Problem(429, "rate", $"{server.Name}'s webhooks take {PerMinute} calls a minute.");
        }
        if (http.Request.ContentLength > PluginFrontEndpoints.MostRouteBody)
        {
            return AuthEndpoints.Problem(413, "body", "A webhook takes at most 1 MB.");
        }
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await http.Request.Body.ReadAsync(buffer, ct)) > 0)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > PluginFrontEndpoints.MostRouteBody)
            {
                return AuthEndpoints.Problem(413, "body", "A webhook takes at most 1 MB.");
            }
        }
        var body = ms.ToArray();
        var timestamp = http.Request.Headers[TimestampHeader].ToString();
        var signature = http.Request.Headers[SignatureHeader].ToString();
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || (now - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > Skew)
        {
            await audit.WriteAsync("plugin.webhook", plugin, success: false, detail: $"{path}: no timestamp within five minutes");
            return AuthEndpoints.Problem(401, "signature", $"{TimestampHeader} is the call's Unix time, within five minutes of Arena's.");
        }
        var expected = Encoding.ASCII.GetBytes(Sign(secret, timestamp, body));
        if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(signature)))
        {
            await audit.WriteAsync("plugin.webhook", plugin, success: false, detail: $"{path}: a wrong signature");
            return AuthEndpoints.Problem(401, "signature", $"{SignatureHeader} is not the body's signature with this install's secret.");
        }
        foreach (var (k, at) in Seen)
        {
            if (now - at > 2 * Skew)
            {
                Seen.TryRemove(k, out _);
            }
        }
        if (!Seen.TryAdd(signature, now))
        {
            return AuthEndpoints.Problem(409, "replay", "That signature was taken already.");
        }
        var headers = new JsonObject();
        foreach (var (k, v) in http.Request.Headers.Take(50))
        {
            if (k is not ("Cookie" or "Authorization" or SignatureHeader) && !k.Equals("cookie", StringComparison.OrdinalIgnoreCase)
                && !k.Equals("authorization", StringComparison.OrdinalIgnoreCase))
            {
                headers[k.ToLowerInvariant()] = v.ToString();
            }
        }
        var who = new PluginCallScope(server.Id, plugin, null, null, null, DateTimeOffset.MaxValue, false);
        var r = await calls.CallAsync(server, manifest, "route.handle", new JsonObject
        {
            ["method"] = "POST", ["route"] = route.Path, ["path"] = path, ["params"] = PluginFrontEndpoints.Match(route.Path, path), ["query"] = new JsonObject(),
            ["headers"] = headers, ["body"] = Encoding.UTF8.GetString(body),
        }, who, ct);
        var status = r.Ok ? r.Result?["status"]?.GetValue<int>() ?? 200 : r.Kind == "off" ? 503 : 502;
        await audit.WriteAsync("plugin.webhook", plugin, success: r.Ok && status < 400, detail: $"{path}: {status}");
        http.Response.Headers.ContentSecurityPolicy = PluginFrontEndpoints.RouteCsp;
        if (!r.Ok)
        {
            return AuthEndpoints.Problem(status, "plugin", $"{server.Name}: {r.Message}");
        }
        var text = r.Result?["body"]?.GetValue<string>() ?? "";
        var type = r.Result?["headers"]?["content-type"]?.GetValue<string>() ?? "application/json";
        type = type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) ? "application/json" : "text/plain; charset=utf-8";
        return Results.Text(text, type, Encoding.UTF8, status is >= 200 and < 600 ? status : 502);
    }
}
