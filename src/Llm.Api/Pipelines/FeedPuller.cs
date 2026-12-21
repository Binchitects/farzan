// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Llm.Api.Chat.Tools;
using Llm.Api.Insights;
using Llm.Core.Identity;
using Llm.Core.Pipelines;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Llm.Api.Pipelines;

/// <summary>Where feeds may read from: hosts an admin listed (Feeds:Hosts), so a feed cannot be made to reach into the network.</summary>
public sealed class FeedOptions
{
    /// <summary>Host names, comma separated, as for the Web tool: siem.example.com, *.corp.example.com. Empty: no feed reads an address.</summary>
    public string? Hosts { get; set; }
}

/// <summary>A feed that could not be read, and why in words a person can act on.</summary>
public sealed class FeedException(string message) : Exception(message);

/// <summary>Reads what is new from a feed's source: an address (with its secret in a header) or a query on a data source.</summary>
public sealed partial class FeedPuller(IHttpClientFactory http, IOptionsMonitor<FeedOptions> options, IDataProtectionProvider protection,
    DataQuestions data, UserManager<AppUser> users)
{
    public const string Client = "feed";
    private const int MostBody = 16 * 1024 * 1024;
    private readonly IDataProtector _secrets = protection.CreateProtector("feed-secret");

    public string Protect(string secret) => _secrets.Protect(secret);

    [GeneratedRegex(@"^-?\d{1,30}(\.\d{1,12})?$", RegexOptions.CultureInvariant)]
    private static partial Regex Number();

    public async Task<FeedBatch> PullAsync(Feed feed, CancellationToken ct)
    {
        var spec = FeedSpec.Read(feed.Spec);
        return feed.Kind switch
        {
            Feed.Http => await FromAddressAsync(feed, spec, ct),
            Feed.Database => await FromDatabaseAsync(feed, spec, ct),
            _ => throw new FeedException("This kind of feed is not read; it is sent to."),
        };
    }

    /// <summary>Why this address may not be read, or null: its host is one an admin listed, and it is not this machine's own.</summary>
    public async Task<string?> RefusalAsync(Uri url, CancellationToken ct)
    {
        if (!WebGuard.Allowed(url.Host, options.CurrentValue.Hosts))
        {
            return string.IsNullOrWhiteSpace(options.CurrentValue.Hosts)
                ? "No host is allowed for feeds yet: an admin lists them in Settings (Feeds: hosts)."
                : $"{url.Host} is not a host an admin allowed for feeds (Settings → Feeds: hosts).";
        }
        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(url.Host, ct);
        }
        catch (System.Net.Sockets.SocketException)
        {
            return $"{url.Host} does not exist (no DNS answer).";
        }
        return addresses.Length == 0 || addresses.Any(a => IPAddress.IsLoopback(a) || a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)
            || a.IsIPv6LinkLocal || a.IsIPv6Multicast || (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && (a.GetAddressBytes() is [169, 254, ..] or [>= 224, ..])))
            ? $"{url.Host} is this machine's own address or one no feed may read."
            : null;
    }

    private async Task<FeedBatch> FromAddressAsync(Feed feed, FeedSpec spec, CancellationToken ct)
    {
        var text = (spec.Url ?? "").Replace("{cursor}", Uri.EscapeDataString(feed.Cursor is { } c && !c.StartsWith("h:", StringComparison.Ordinal) ? c : spec.StartAt ?? ""), StringComparison.Ordinal);
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url))
        {
            throw new FeedException($"{text} is not an address.");
        }
        if (await RefusalAsync(url, ct) is { } refused)
        {
            throw new FeedException(refused);
        }
        using var request = new HttpRequestMessage(spec.Method == "POST" ? HttpMethod.Post : HttpMethod.Get, url);
        if (spec.Method == "POST")
        {
            var at = feed.Cursor is { } last && !last.StartsWith("h:", StringComparison.Ordinal) ? last : spec.StartAt ?? "";
            request.Content = new StringContent((spec.Body ?? "{}").Replace("{cursor}", BodyValue(at), StringComparison.Ordinal), Encoding.UTF8, "application/json");
        }
        if (spec.SecretHeader is { Length: > 0 } header && feed.SecretProtected is { } protectedSecret)
        {
            string secret;
            try
            {
                secret = _secrets.Unprotect(protectedSecret);
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                throw new FeedException("Its secret cannot be read (APP_DATA_KEY changed since): set it again.");
            }
            request.Headers.TryAddWithoutValidation(header, (spec.SecretPrefix ?? "") + secret);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            using var res = await http.CreateClient(Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!res.IsSuccessStatusCode)
            {
                throw new FeedException($"{url.Host} answered {(int)res.StatusCode}.");
            }
            await using var stream = await res.Content.ReadAsStreamAsync(timeout.Token);
            using var memory = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (memory.Length + read > MostBody)
                {
                    throw new FeedException("The answer is longer than 16 MiB: ask for less at a time (a cursor in the address).");
                }
                memory.Write(buffer, 0, read);
            }
            return FeedReader.Parse(Encoding.UTF8.GetString(memory.GetBuffer(), 0, (int)memory.Length), spec, feed.Cursor);
        }
        catch (HttpRequestException ex)
        {
            throw new FeedException($"{url.Host} could not be reached: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FeedException($"{url.Host} did not answer within 60 seconds.");
        }
    }

    /// <summary>A cursor value put in a JSON body: only characters that cannot end its string.</summary>
    public static string BodyValue(string value) =>
        value.Length > 64 || value.Any(ch => char.IsControl(ch) || ch is '"' or '\\')
            ? throw new FeedException("The last value read cannot be put in the request's body safely; start again from a later value.")
            : value;

    /// <summary>A cursor value as SQL: a number as it is, anything else a quoted text (no quote, backslash or control character).</summary>
    public static string Literal(string value)
    {
        if (Number().IsMatch(value))
        {
            return value;
        }
        if (value.Length > 64 || value.Any(ch => char.IsControl(ch) || ch is '\'' or '\\' or ';'))
        {
            throw new FeedException("The last value of the column to follow cannot be put in the query safely; start again from a later value.");
        }
        return "'" + value + "'";
    }

    private async Task<FeedBatch> FromDatabaseAsync(Feed feed, FeedSpec spec, CancellationToken ct)
    {
        if (feed.OwnerId is not { } ownerId || await users.FindByIdAsync(ownerId.ToString()) is not { } owner)
        {
            throw new FeedException("The person who made this feed is gone: save it again as someone who may use the data source.");
        }
        if (spec.SourceId is not { } id || await data.SourceForAsync(id, owner, ct) is not { } source)
        {
            throw new FeedException("The data source is gone, or its owner may not use it.");
        }
        var start = feed.Cursor ?? spec.StartAt ?? "0";
        var sql = (spec.Query ?? "").Replace("{cursor}", Literal(start), StringComparison.Ordinal);
        DataResult result;
        try
        {
            result = await data.RunAsync(source, sql, owner, "feed", null, ct);
        }
        catch (DataException ex)
        {
            throw new FeedException(ex.Message);
        }
        var names = result.Columns.Select(c => c.Name).ToList();
        var rows = result.Rows.Select(r =>
        {
            var o = new JsonObject();
            for (var i = 0; i < Math.Min(names.Count, r.Count); i++)
            {
                o[names[i]] = r[i]?.DeepClone();
            }
            return o;
        });
        return FeedReader.Rows(rows, spec, feed.Cursor);
    }
}
