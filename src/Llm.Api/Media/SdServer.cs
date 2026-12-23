// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Llm.Api.Models;

namespace Llm.Api.Media;

/// <summary>
/// The picture and video servers' own API (stable-diffusion.cpp's sdcpp/v1): a job sent, then asked about every few seconds
/// until it is done (the answer stopping cancels it); pictures from words, from a picture (changed by words, or a little
/// different), clips that start from a picture, and pictures enlarged by its upscaler.
/// </summary>
public sealed class SdServer(IHttpClientFactory http, MediaControl media)
{
    public const string Client = "sd";

    /// <summary>A picture model's GPU budget under which a picture it reads in is encoded in tiles.</summary>
    public const decimal SmallBudgetGb = 6;

    public sealed class SdException(string message) : Exception(message);

    private static string UrlOf(MediaControl.Model model) => model.Mode == Llm.Core.Models.MediaModes.Video ? MediaModels.VideoUrl : MediaModels.ImageUrl;

    /// <summary>A picture as the server takes it: a data URL.</summary>
    public static string DataUrl(byte[] image, string type = "image/png") => $"data:{type};base64,{Convert.ToBase64String(image)}";

    /// <summary>A LoRA of the library and how strongly it is applied.</summary>
    public sealed record Lora(string Name, double Weight);

    /// <summary>A second pass: the picture drawn, made this many times as large, and drawn over again (0 to 1: how much of it).</summary>
    public sealed record Refine(double Scale, double Strength, string? Upscaler);

    /// <summary>The samplers and schedulers the server knows (its own lists), for what a person may choose.</summary>
    public static readonly IReadOnlyList<string> Samplers = ["euler", "euler_a", "heun", "dpm2", "dpm++2s_a", "dpm++2m", "dpm++2mv2", "ipndm", "ipndm_v", "lcm", "ddim_trailing", "tcd",
        "res_multistep", "res_2s", "er_sde"];

    public static readonly IReadOnlyList<string> Schedulers = ["discrete", "normal", "karras", "exponential", "ays", "gits", "sgm_uniform", "simple", "smoothstep", "kl_optimal", "lcm",
        "bong_tangent", "beta", "flux", "flux2"];

    /// <summary>
    /// What a person may add to the model's own settings: words to leave out, how much detail ("draft": half the steps; "fine":
    /// half as many again), or its steps, guidance, sampler and scheduler themselves; LoRAs; a second, larger pass.
    /// </summary>
    public sealed record Extra(string? Negative = null, string? Detail = null, int? OwnSteps = null, double? Cfg = null, string? Sampler = null, string? Scheduler = null,
        IReadOnlyList<Lora>? Loras = null, Refine? Refine = null)
    {
        public int? Steps(int? own) => OwnSteps is { } chosen ? chosen : own is not { } n ? null : Detail switch { "draft" => Math.Max(1, n / 2), "fine" => Math.Min(100, n + Math.Max(1, n / 2)), _ => n };

        public string? NegativeWith(string? own) => (own, Negative) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => $"{own}, {Negative}",
            _ => Negative is { Length: > 0 } ? Negative : own,
        };
    }

    /// <summary>
    /// Pictures from the picture model: from words; from <paramref name="start"/> a little different (<paramref name="strength"/>,
    /// 0 to 1: how far from it); or <paramref name="references"/> changed as the words say. With <paramref name="mask"/>, only where it is white is drawn.
    /// </summary>
    public async Task<IReadOnlyList<byte[]>> PicturesAsync(MediaControl.Model model, string prompt, int width, int height, int count, CancellationToken ct,
        string? start = null, double? strength = null, IReadOnlyList<string>? references = null, Func<int, int, Task>? steps = null, long? seed = null, Extra? extra = null, string? mask = null)
    {
        var m = model.Row;
        extra ??= new Extra();
        var body = new JsonObject
        {
            ["prompt"] = prompt, ["width"] = width, ["height"] = height, ["seed"] = seed ?? -1, ["batch_count"] = Math.Clamp(count, 1, 4), ["output_format"] = "png",
            // The model's own settings, else the server's (its arguments say them).
            ["sample_params"] = SampleParams(m, extra.Steps(m.Steps), extra.Cfg ?? m.CfgScale, m.FlowShift, extra.Sampler ?? m.Sampler, extra.Scheduler),
        };
        if (extra.NegativeWith(m.NegativePrompt) is { Length: > 0 } negative)
        {
            body["negative_prompt"] = negative;
        }
        AddLoras(body, extra);
        if (extra.Refine is { } refine)
        {
            body["hires"] = new JsonObject
            {
                ["enabled"] = true, ["scale"] = refine.Scale, ["denoising_strength"] = refine.Strength,
                // The server knows an upscaler of its folder by its name without the ending.
                ["upscaler"] = refine.Upscaler is { } by ? Path.GetFileNameWithoutExtension(by) : "Lanczos",
            };
            // Decoded in tiles: a picture this large does not fit the budget at once.
            body["vae_tiling_params"] = new JsonObject { ["enabled"] = true };
        }
        if (start is not null)
        {
            body["init_image"] = start;
            body["strength"] = Math.Clamp(strength ?? 0.6, 0.05, 1.0);
            if (mask is not null)
            {
                body["mask_image"] = mask;
            }
        }
        if (references is { Count: > 0 })
        {
            body["ref_images"] = new JsonArray([.. references.Select(r => (JsonNode)r)]);
        }
        // A picture read in on a small GPU budget (the model shares the GPU): its encoding in quarters, as one would not fit.
        if ((start is not null || references is { Count: > 0 }) && m.MaxVramGb is < SmallBudgetGb)
        {
            body["vae_tiling_params"] = new JsonObject { ["enabled"] = true, ["rel_size_x"] = 0.25, ["rel_size_y"] = 0.25 };
        }
        var result = await JobAsync(model, "img_gen", body, steps, ct);
        var images = (result["images"] as JsonArray ?? []).Select(i => i?["b64_json"]?.GetValue<string>()).OfType<string>().Select(Convert.FromBase64String).ToList();
        return images.Count == 0 ? throw new SdException("the picture server sent no picture") : images;
    }

    private static void AddLoras(JsonObject body, Extra extra)
    {
        if (extra.Loras is { Count: > 0 } loras)
        {
            body["lora"] = new JsonArray([.. loras.Select(l => (JsonNode)new JsonObject { ["path"] = l.Name, ["multiplier"] = l.Weight })]);
        }
    }

    /// <summary>A clip of <paramref name="seconds"/> from the video model; from <paramref name="start"/> (its first frame) when given.</summary>
    public async Task<(byte[] Video, string Type)> VideoAsync(MediaControl.Model model, string prompt, int seconds, CancellationToken ct, string? start = null,
        (int Width, int Height)? size = null, Func<int, int, Task>? steps = null, long? seed = null, Extra? extra = null)
    {
        var m = model.Row;
        extra ??= new Extra();
        var fps = m.Fps ?? 16;
        // Wan takes 4n + 1 frames.
        var frames = seconds * fps / 4 * 4 + 1;
        var (width, height) = size ?? (m.Width ?? 640, m.Height ?? 352);
        var body = new JsonObject
        {
            ["prompt"] = prompt, ["negative_prompt"] = extra.NegativeWith(m.NegativePrompt ?? "blurry, distorted, low quality, watermark, text"), ["width"] = width,
            ["height"] = height, ["seed"] = seed ?? -1, ["video_frames"] = frames, ["fps"] = fps, ["output_format"] = "webm",
            ["sample_params"] = SampleParams(m, extra.Steps(m.Steps ?? 20), extra.Cfg ?? m.CfgScale ?? 5.0, m.FlowShift ?? 5.0, extra.Sampler ?? m.Sampler ?? "euler", extra.Scheduler),
        };
        AddLoras(body, extra);
        if (start is not null)
        {
            body["init_image"] = start;
        }
        var result = await JobAsync(model, "vid_gen", body, steps, ct);
        return result["b64_json"]?.GetValue<string>() is { } b64
            ? (Convert.FromBase64String(b64), result["mime_type"]?.GetValue<string>() ?? "video/webm")
            : throw new SdException("the video server sent no clip");
    }

    /// <summary>The video model's size for a picture of this shape: its own, turned to stand when the picture is taller than wide.</summary>
    public static (int Width, int Height) VideoSize(MediaControl.Model model, int pictureWidth, int pictureHeight)
    {
        var (w, h) = (model.Row.Width ?? 640, model.Row.Height ?? 352);
        var (wide, tall) = (Math.Max(w, h), Math.Min(w, h));
        return pictureHeight > pictureWidth * 1.1 ? (tall, wide) : pictureWidth > pictureHeight * 1.1 ? (wide, tall) : (tall + (wide - tall) / 3 / 16 * 16, tall + (wide - tall) / 3 / 16 * 16);
    }

    /// <summary>
    /// The server has no address for enlarging: it runs a script (its DGL), and this one loads the upscaler, enlarges the
    /// picture and gives it back as a JPEG (a PNG that large is tens of megabytes), with no script written into the file.
    /// </summary>
    private static string EnlargeScript(string upscaler) => $$"""
        fn main(input_image) {
            model = load_upscaler("{{MediaModels.UpscalerDir}}/{{upscaler}}")
            pixels = image::decode(input_image, channels = 3)
            return {image = image::encode(upscale(model, pixels), format = "jpeg", quality = 92, metadata = "")}
        }
        """;

    /// <summary>A picture four times as large, by the picture server's upscaler (no generation: quick), as a JPEG.</summary>
    public async Task<(byte[] Jpeg, int Width, int Height)> EnlargeAsync(MediaControl.Model model, byte[] image, CancellationToken ct, string? upscaler = null)
    {
        // Its name goes into a script: only one of the folder's own files, whose names hold nothing a script would read.
        var by = upscaler is null ? MediaModels.Upscaler : media.Upscalers.FirstOrDefault(u => u == upscaler) ?? throw new SdException($"there is no upscaler named {upscaler}");
        media.Touch(model.Name);
        var result = await JobAsync(model, "dgl/jobs", new JsonObject
        {
            ["source"] = EnlargeScript(by),
            ["inputs"] = new JsonObject { ["input_image"] = new JsonObject { ["type"] = "bytes", ["value"] = Convert.ToBase64String(image) } },
        }, null, ct);
        if (result["media"]?[0]?["b64_json"]?.GetValue<string>() is not { } b64)
        {
            throw new SdException("the picture server sent no picture");
        }
        var jpeg = Convert.FromBase64String(b64);
        var (w, h) = Png.SizeOf(jpeg) ?? throw new SdException("the picture server sent something that is not a picture");
        return (jpeg, w, h);
    }

    private static JsonObject SampleParams(Llm.Core.Models.MediaModel m, int? steps, double? cfg, double? shift, string? sampler, string? schedule)
    {
        var guidance = new JsonObject();
        var p = new JsonObject { ["guidance"] = guidance };
        if (steps is { } n)
        {
            p["sample_steps"] = n;
        }
        if (cfg is { } c)
        {
            guidance["txt_cfg"] = c;
        }
        if (m.Guidance is { } g)
        {
            guidance["distilled_guidance"] = g;
        }
        if (sampler is { Length: > 0 })
        {
            p["sample_method"] = sampler;
        }
        if ((schedule ?? m.Scheduler) is { Length: > 0 } scheduler)
        {
            p["scheduler"] = scheduler;
        }
        if (shift is { } s)
        {
            p["flow_shift"] = s;
        }
        return p;
    }

    private static string? ErrorOf(JsonNode? body) => body?["error"] switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonObject o => o["message"]?.GetValue<string>(),
        _ => null,
    };

    /// <summary>One job at the server, asked about every few seconds until it is done; its result.</summary>
    private async Task<JsonNode> JobAsync(MediaControl.Model model, string kind, JsonObject body, Func<int, int, Task>? steps, CancellationToken ct)
    {
        var client = http.CreateClient(Client);
        var url = UrlOf(model);
        using var submitted = await client.PostAsJsonAsync($"{url}/sdcpp/v1/{kind}", body, ct);
        var job = await submitted.Content.ReadFromJsonAsync<JsonObject>(ct);
        if (!submitted.IsSuccessStatusCode || job?["poll_url"]?.GetValue<string>() is not { } poll)
        {
            throw new SdException(ErrorOf(job) ?? $"the server answered HTTP {(int)submitted.StatusCode}");
        }
        var told = (0, 0);
        try
        {
            while (true)
            {
                await Task.Delay(kind == "vid_gen" ? TimeSpan.FromSeconds(3) : TimeSpan.FromMilliseconds(700), ct);
                // In use while it works: not unloaded as idle under a long job.
                media.Touch(model.Name);
                var now = await client.GetFromJsonAsync<JsonObject>(url + poll, ct);
                // The server says how far its drawing is (its other stages, loading and decoding, have no count worth showing).
                if (steps is not null && now?["progress"] is JsonObject p && p["stage"]?.GetValue<string>() == "sampling"
                    && p["completed"]?.GetValue<int>() is { } done && p["total"]?.GetValue<int>() is { } total && total > 0 && (done, total) != told)
                {
                    told = (done, total);
                    await steps(done, total);
                }
                switch (now?["status"]?.GetValue<string>())
                {
                    case "completed":
                        return now["result"] ?? throw new SdException("the server sent no result");
                    case "failed" or "cancelled":
                        throw new SdException(ErrorOf(now) ?? "the server gave up");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            using var _ = await client.PostAsync(url + poll + "/cancel", null, CancellationToken.None);
            throw;
        }
    }
}
