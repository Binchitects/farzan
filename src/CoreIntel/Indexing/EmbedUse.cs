// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using CoreIntel.Access;
using CoreIntel.Server;

namespace CoreIntel.Indexing;

/// <summary>
/// The embedding requests this process made, told to Arena for its ledger of model requests (Admin → Request log → Model use):
/// when, how long, how many tokens and how it went; never a text, a repository or a person. Sent behind the work, some at a
/// time: an index or a search never waits for it, and while Arena cannot be asked the lines wait here, the newest of them
/// dropped past <see cref="MostHeld"/>.
/// </summary>
public sealed class EmbedUse : IDisposable
{
    public const int MostAtOnce = 500;
    public const int MostHeld = 20_000;
    static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
    static readonly Lazy<EmbedUse?> Own = new(FromEnvironment);

    /// <summary>This process's; null for a standalone Core Intel, which has no Arena to tell.</summary>
    public static EmbedUse? Current => Own.Value;

    public sealed record Line(DateTimeOffset At, int Ms, int Tokens, bool Estimated, int Http);

    readonly Uri _url;
    readonly string _credential;
    readonly HttpClient _http;
    readonly Queue<Line> _lines = new();
    readonly Lock _gate = new();
    readonly Lock _sending = new();
    readonly Timer? _timer;
    bool _said;

    /// <param name="alone">No timer: only <see cref="Flush"/> sends (tests).</param>
    public EmbedUse(Uri url, string credential, HttpClient? http = null, bool alone = false)
    {
        (_url, _credential) = (url, credential);
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        _timer = alone ? null : new Timer(_ => Flush(), null, Every, Every);
    }

    static EmbedUse? FromEnvironment()
    {
        var keyUrl = (Environment.GetEnvironmentVariable(ArenaKeys.UrlEnv) ?? "").Trim();
        var credential = (Environment.GetEnvironmentVariable(CoreIntelServer.ChatTokenEnv) ?? "").Trim();
        if (credential.Length == 0 || !Uri.TryCreate(keyUrl, UriKind.Absolute, out var key)) return null;
        var use = new EmbedUse(new Uri(key, "/api/authz/embeddings"), credential);
        // An indexing run is a process of its own: its last lines go as it ends.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => use.Flush();
        return use;
    }

    public void Add(Line line)
    {
        lock (_gate)
            if (_lines.Count < MostHeld) _lines.Enqueue(line);
    }

    /// <summary>Sends what waits; what Arena could not be given stays for the next time, what it refuses is dropped.</summary>
    public void Flush()
    {
        // One at a time: a slow answer never has the same lines sent twice.
        if (!_sending.TryEnter()) return;
        try
        {
            while (true)
            {
                List<Line> some;
                lock (_gate) some = [.. _lines.Take(MostAtOnce)];
                if (some.Count == 0 || !Send(some)) return;
                lock (_gate)
                    for (var i = 0; i < some.Count; i++) _lines.Dequeue();
            }
        }
        finally
        {
            _sending.Exit();
        }
    }

    /// <returns>False when they are to be sent again later.</returns>
    bool Send(List<Line> some)
    {
        var body = new JsonObject
        {
            ["model"] = Embed.Model, ["address"] = Embed.BaseUrl,
            ["lines"] = new JsonArray([.. some.Select(l => (JsonNode)new JsonObject { ["at"] = l.At.ToString("O"), ["ms"] = l.Ms, ["tokens"] = l.Tokens, ["estimated"] = l.Estimated, ["http"] = l.Http })]),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _credential);
        try
        {
            using var response = _http.Send(request);
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode) _said = false;
            else Say($"answered {status}");
            return status < 500;
        }
        catch (Exception exc) when (exc is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            Say($"failed: {exc.Message}");
            return false;
        }
    }

    /// <summary>Said once, until it works again.</summary>
    void Say(string what)
    {
        if (_said) return;
        _said = true;
        Console.Error.WriteLine($"telling Arena of the embedding requests, for its ledger, at {_url} {what}");
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _http.Dispose();
    }
}
