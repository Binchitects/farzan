// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Llm.Api.Models;
using Llm.Core.Gateway;

namespace Llm.Api.Media;

/// <summary>
/// The studio server (the studio module, services/studio): a picture's background taken away (BiRefNet lite), a text
/// spoken in a voice from a short sample (Chatterbox), music from words (ACE-Step). Each on the GPU, one at a time there.
/// On its CPU: where the things named are in a picture (CLIPSeg), for a traced drawing's parts.
/// </summary>
public sealed class StudioServer(IHttpClientFactory http, Gateway.IDirectLedger ledger, TimeProvider clock)
{
    public const string Client = "studio";

    /// <summary>What the gateway's log and the items name the studio's models by.</summary>
    public const string CutoutModel = "BiRefNet-lite";
    public const string VoiceModel = "Chatterbox";
    public const string MusicModel = "ACE-Step-v1-3.5B";
    /// <param name="FreeMb">The GPU's free memory, as the server sees it.</param>
    /// <param name="Loaded">Its models loaded now (cutout, voice, music, and a 3D model's "3d:" and its folder).</param>
    /// <param name="Engines3d">The 3D engines its image has code for.</param>
    public sealed record Health(bool Cutout, bool Voice, bool Music, bool Segment, long? FreeMb, IReadOnlyList<string> Loaded, IReadOnlyList<string>? Engines3d = null);

    /// <summary>The server's name for the model a piece of work needs.</summary>
    public static string KindOf(string action) => action switch { Core.Media.MediaJob.Cutout => "cutout", Core.Media.MediaJob.Speak => "voice", _ => "music" };

    /// <summary>The GPU memory each of its models takes as it works, in MB (as the server reckons).</summary>
    public static int NeedMb(string kind) => kind switch { "cutout" => 1800, "voice" => 4500, _ => 10000 };

    /// <summary>Which of its models the studio server has; null when it does not answer.</summary>
    public async Task<Health?> HealthAsync(CancellationToken ct)
    {
        try
        {
            var h = await http.CreateClient(Client).GetFromJsonAsync<JsonObject>(MediaModels.StudioUrl + "/health", ct);
            bool Has(string kind) => h?["models"]?[kind]?.GetValue<bool>() == true;
            return new Health(Has("cutout"), Has("voice"), Has("music"), Has("segment"), h?["free_mb"] is JsonValue f && f.TryGetValue<long>(out var mb) ? mb : null,
                [.. (h?["loaded"] as JsonArray ?? []).Select(x => x?.GetValue<string>()).OfType<string>()], [.. (h?["engines3d"] as JsonArray ?? []).Select(x => x?.GetValue<string>()).OfType<string>()]);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Its models unloaded now: the GPU memory they took goes back (to the chat models that made room).</summary>
    public async Task UnloadAsync()
    {
        try
        {
            using var res = await http.CreateClient(Client).PostAsync(MediaModels.StudioUrl + "/v1/unload", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Not answering: it unloads them itself when unused.
        }
    }

    /// <summary>A picture worked on without a model (sizes, colour, filters, two into one): a PNG.</summary>
    public async Task<byte[]> PixelsAsync(string op, IReadOnlyList<(byte[] Data, string Type)> pictures, JsonObject settings, CancellationToken ct)
    {
        using var res = await http.CreateClient(Client).PostAsJsonAsync(MediaModels.StudioUrl + "/v1/pixels",
            new JsonObject { ["op"] = op, ["pictures"] = new JsonArray([.. pictures.Select(p => (JsonNode)Convert.ToBase64String(p.Data))]), ["params"] = settings }, ct);
        if (!res.IsSuccessStatusCode)
        {
            var said = await res.Content.ReadAsStringAsync(ct);
            throw new SdServer.SdException(said.StartsWith('{') && JsonNode.Parse(said)?["error"]?.ToString() is { } why ? why
                : res.StatusCode == System.Net.HttpStatusCode.NotFound ? "the studio server is from an older release: update it." : $"The studio server answered {(int)res.StatusCode}.");
        }
        return await res.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>The object in a picture as a 3D model (GLB) by a model of the library, its faces at most this many; and how many it has.</summary>
    public Task<(byte[] Glb, int Faces)> Model3dAsync(byte[] picture, Core.Models.Model3d model, int faces, CancellationToken ct, long? seed = null) =>
        ShapeAsync("/v1/3d", null, picture, model, faces, seed, ct);

    /// <summary>A 3D model (GLB) made finer by a refiner of the library, as a picture of it shows; its faces at most this many, and how many it has.</summary>
    public Task<(byte[] Glb, int Faces)> Refine3dAsync(byte[] glb, byte[] picture, Core.Models.Model3d model, int faces, CancellationToken ct, long? seed = null) =>
        ShapeAsync("/v1/3d/refine", glb, picture, model, faces, seed, ct);

    private async Task<(byte[] Glb, int Faces)> ShapeAsync(string path, byte[]? glb, byte[] picture, Core.Models.Model3d model, int faces, long? seed, CancellationToken ct)
    {
        using var res = await http.CreateClient(Client).PostAsJsonAsync(MediaModels.StudioUrl + path,
            new JsonObject
            {
                ["glb"] = glb is null ? null : Convert.ToBase64String(glb), ["image"] = Convert.ToBase64String(picture), ["engine"] = model.Engine, ["folder"] = model.Folder, ["gpu_mb"] = Models.Models3d.NeedMb(model), ["faces"] = faces, ["seed"] = seed,
            }, ct);
        if (!res.IsSuccessStatusCode)
        {
            var said = await res.Content.ReadAsStringAsync(ct);
            throw new SdServer.SdException(said.StartsWith('{') && JsonNode.Parse(said)?["error"]?.ToString() is { } why ? why
                : res.StatusCode == System.Net.HttpStatusCode.NotFound ? "the studio server is from an older release: update it." : $"The studio server answered {(int)res.StatusCode}.");
        }
        var count = res.Headers.TryGetValues("X-Faces", out var f) && int.TryParse(f.FirstOrDefault(), out var n) ? n : 0;
        return (await res.Content.ReadAsByteArrayAsync(ct), count);
    }

    /// <summary>A 3D model as an STL to print: its longest side this long (mm), standing on the plate.</summary>
    public async Task<byte[]?> PrintAsync(byte[] glb, int millimetres, CancellationToken ct)
    {
        using var res = await http.CreateClient(Client).PostAsJsonAsync(MediaModels.StudioUrl + "/v1/3d/print",
            new JsonObject { ["glb"] = Convert.ToBase64String(glb), ["millimetres"] = millimetres }, ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadAsByteArrayAsync(ct) : null;
    }

    /// <summary>The picture with its background transparent, as a PNG.</summary>
    public async Task<byte[]> CutoutAsync(byte[] picture, string type, CancellationToken ct)
    {
        using var content = new ByteArrayContent(picture) { Headers = { ContentType = new MediaTypeHeaderValue(type) } };
        using var res = await http.CreateClient(Client).PostAsync(MediaModels.StudioUrl + "/v1/cutout", content, ct);
        return await BytesAsync(res, ct);
    }

    /// <summary>The text spoken, as an MP3, in the voice of <paramref name="sample"/> (an MP3 or WAV of the voice), or the model's own; and its length.</summary>
    public async Task<(byte[] Mp3, double Seconds)> SpeakAsync(string text, byte[]? sample, double exaggeration, CancellationToken ct, double? pace = null, double? variation = null)
    {
        var body = new JsonObject { ["text"] = text, ["exaggeration"] = exaggeration, ["cfg_weight"] = pace, ["temperature"] = variation };
        if (sample is not null)
        {
            body["voice"] = Convert.ToBase64String(sample);
        }
        using var res = await http.CreateClient(Client).PostAsJsonAsync(MediaModels.StudioUrl + "/v1/speak", body, ct);
        return (await BytesAsync(res, ct), SecondsOf(res));
    }

    /// <summary>Music from a description and lyrics ("[instrumental]" when none), as an MP3, and its length.</summary>
    public async Task<(byte[] Mp3, double Seconds)> MusicAsync(string prompt, string? lyrics, double seconds, CancellationToken ct, int? steps = null, long? seed = null)
    {
        var body = new JsonObject { ["prompt"] = prompt, ["lyrics"] = lyrics ?? "", ["seconds"] = seconds, ["steps"] = steps, ["seed"] = seed };
        using var res = await http.CreateClient(Client).PostAsJsonAsync(MediaModels.StudioUrl + "/v1/music", body, ct);
        return (await BytesAsync(res, ct), SecondsOf(res));
    }

    /// <summary>
    /// Where each thing named is in the picture: a grey map (PNG) for each label, from its least likely point (black) to its most
    /// likely (white), in the order asked.
    /// </summary>
    public async Task<IReadOnlyList<byte[]>> SegmentAsync(byte[] picture, IReadOnlyList<string> labels, Gateway.GatewayCaller caller, CancellationToken ct)
    {
        var body = new JsonObject { ["picture"] = Convert.ToBase64String(picture), ["labels"] = new JsonArray([.. labels.Select(l => (JsonNode)l)]) };
        using var res = await BookedAsync("segment", "clipseg", "/v1/segment", body, caller, ct);
        var masks = JsonNode.Parse(await BytesAsync(res, ct))?["masks"] as JsonArray ?? [];
        return [.. masks.Select(m => Convert.FromBase64String(m?.GetValue<string>() ?? ""))];
    }

    /// <summary>
    /// Who spoke each part of a sound (an MP3): a number for each part, from 0 in the order they first speak, by how alike
    /// their voices are (Chatterbox's voice encoder, on the CPU); <paramref name="speakers"/>, how many there were, when known.
    /// </summary>
    public async Task<IReadOnlyList<int>> SpeakersAsync(byte[] mp3, IReadOnlyList<(double Start, double End)> parts, int? speakers, Gateway.GatewayCaller caller, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["audio"] = Convert.ToBase64String(mp3),
            ["segments"] = new JsonArray([.. parts.Select(p => (JsonNode)new JsonArray(p.Start, p.End))]),
        };
        if (speakers is > 0)
        {
            body["speakers"] = speakers;
        }
        using var res = await BookedAsync("speakers", "chatterbox-voice-encoder", "/v1/speakers", body, caller, ct);
        var labels = JsonNode.Parse(await BytesAsync(res, ct))?["speakers"] as JsonArray ?? [];
        return [.. labels.Select(l => l?.GetValue<int>() ?? 0)];
    }

    /// <summary>Asks one of the small models on the CPU, and puts the call in the ledger: it has no price and no tokens, only its time.</summary>
    private async Task<HttpResponseMessage> BookedAsync(string call, string model, string path, JsonObject body, Gateway.GatewayCaller caller, CancellationToken ct)
    {
        var started = clock.GetUtcNow();
        HttpResponseMessage? res = null;
        try
        {
            return res = await http.CreateClient(Client).PostAsJsonAsync(MediaModels.StudioUrl + path, body, ct);
        }
        finally
        {
            var done = res is { IsSuccessStatusCode: true };
            ledger.Direct(caller, new Gateway.DirectUse(call, model, MediaModels.StudioUrl, started)
            {
                Status = done ? GatewayRequest.Done : res is null && ct.IsCancellationRequested ? GatewayRequest.Stopped : GatewayRequest.Failed, HttpStatus = (int)(res?.StatusCode ?? 0),
                Failure = done ? null : res is null ? "unreachable" : "http",
            });
        }
    }

    private static double SecondsOf(HttpResponseMessage res) =>
        res.Headers.TryGetValues("X-Seconds", out var v) && double.TryParse(v.FirstOrDefault(), System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : 0;

    private static async Task<byte[]> BytesAsync(HttpResponseMessage res, CancellationToken ct)
    {
        if (res.IsSuccessStatusCode)
        {
            return await res.Content.ReadAsByteArrayAsync(ct);
        }
        string? why = null;
        try
        {
            why = (await res.Content.ReadFromJsonAsync<JsonObject>(ct))?["error"]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or NotSupportedException)
        {
            // not JSON: said by its status below
        }
        throw new SdServer.SdException(why ?? $"the studio server answered HTTP {(int)res.StatusCode}");
    }
}
