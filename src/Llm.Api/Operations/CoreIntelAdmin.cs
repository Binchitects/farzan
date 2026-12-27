// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

using Branding;
namespace Llm.Api.Operations;

public sealed class CoreIntelException(string message, int status) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// core-intel's operator surface (/admin/...), called with the admin token, which
/// never leaves the server. The app passes core-intel's JSON through as it is: until
/// phase 4, core-intel decides what an index or a pack looks like.
/// </summary>
public sealed class CoreIntelAdmin(HttpClient http, IOptions<CoreIntelOptions> options)
{
    /// <summary>The name of the HTTP client that waits for a file as big as a pack.</summary>
    public const string UploadClient = "core-intel-upload";

    public bool Enabled => options.Value.Enabled;

    public Task<JsonNode?> GetAsync(string path, CancellationToken ct = default) => SendAsync(HttpMethod.Get, path, null, ct);

    public Task<JsonNode?> PostAsync(string path, JsonNode body, CancellationToken ct = default) => SendAsync(HttpMethod.Post, path, body, ct);

    public Task<JsonNode?> PatchAsync(string path, JsonNode body, CancellationToken ct = default) => SendAsync(HttpMethod.Patch, path, body, ct);

    public Task<JsonNode?> PutAsync(string path, JsonNode body, CancellationToken ct = default) => SendAsync(HttpMethod.Put, path, body, ct);

    /// <summary>A file passed on as it arrives (a pack from the browser): the body is read from <paramref name="body"/> as core-intel takes it, never held.</summary>
    public Task<JsonNode?> UploadAsync(string path, Stream body, CancellationToken ct = default) => SendAsync(HttpMethod.Post, path, null, ct, new StreamContent(body, 1 << 20));

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken ct, HttpContent? raw = null)
    {
        if (!Enabled)
        {
            throw new CoreIntelException($"{Brand.CoreIntel} is not configured (CORE_INTEL_ADMIN_TOKEN is empty, or the core-intel profile is off).", 404);
        }
        using var req = new HttpRequestMessage(method, new Uri(options.Value.Url.TrimEnd('/') + "/admin/" + path));
        req.Headers.Add("X-Core-Intel-Admin-Token", options.Value.AdminToken);
        if (body is not null)
        {
            req.Content = JsonContent.Create(body);
        }
        else if (raw is not null)
        {
            req.Content = raw;
            raw.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        }
        HttpResponseMessage res;
        try
        {
            res = await http.SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new CoreIntelException($"{Brand.CoreIntel} did not answer.", 502);
        }
        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            JsonNode? json = null;
            try
            {
                json = text.Length == 0 ? new JsonObject() : JsonNode.Parse(text);
            }
            catch (System.Text.Json.JsonException)
            {
                // Not JSON: reported below by status.
            }
            if (!res.IsSuccessStatusCode)
            {
                var message = json?["error"]?.GetValue<string>() ?? $"{Brand.CoreIntel} answered HTTP {(int)res.StatusCode}.";
                throw new CoreIntelException(message, (int)res.StatusCode is 400 or 404 or 409 or 413 ? (int)res.StatusCode : 502);
            }
            return json;
        }
    }
}
