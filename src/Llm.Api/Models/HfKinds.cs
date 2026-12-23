// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
namespace Llm.Api.Models;

/// <summary>A type of model to look for on Hugging Face: what it is called, what it is, words to try, and how it is asked for.</summary>
/// <param name="Filter">Hugging Face's own filter for it (a pipeline or a tag); null: no filter is reliable, or none is wanted.</param>
/// <param name="Among">Hugging Face's filters the first ones are taken from, where the filter alone holds much else (language models have LoRAs too).</param>
/// <param name="Names">Words its repositories are named with, where no filter finds them: each is looked for, with the person's words or alone.</param>
public sealed record HfKind(string Id, string Group, string Label, string About, string Examples, string? Filter = null, IReadOnlyList<string>? Names = null,
    IReadOnlyList<string>? Among = null);

/// <summary>Every type of model the search offers. "any" is all of Hugging Face; the others narrow it.</summary>
public static class HfKinds
{
    public static readonly IReadOnlyList<HfKind> All =
    [
        new("any", "Everything", "Any type", "Every model on Hugging Face, whatever it is. Open one to see what can be done with it here.", "a name, or owner/name"),

        new("chat", "Language", "Chat (GGUF)", "GGUF models, for llama.cpp. Open one to see its files and whether they fit this machine.", "qwen3, llama 3.3, gemma", "filter=gguf"),
        new("snapshot", "Language", "Chat (snapshots)", "Repositories with safetensors weights, for vLLM and SGLang. Open one to download its snapshot.", "qwen3, gpt-oss", "filter=safetensors"),
        new("embedding", "Language", "Embeddings", "Models that turn words into vectors: memory, knowledge and search read with one.", "nomic embed, bge, qwen3 embedding", "pipeline_tag=feature-extraction"),
        new("rerank", "Language", "Rerankers", "Models that put passages in order for search.", "bge reranker, qwen3 reranker", "pipeline_tag=text-ranking"),

        new("image", "Pictures", "Make pictures", "Text to image models. Open one to pick its files: its diffusion model, text encoders and decoder.", "flux, sdxl, z-image", "pipeline_tag=text-to-image"),
        new("image_edit", "Pictures", "Edit pictures", "Image to image models: they change a picture as words say.", "qwen image edit, kontext", "pipeline_tag=image-to-image"),
        new("lora", "Pictures", "LoRAs", "Small additions to a picture or video model: a style, a character, fewer steps.", "flux lora, lightning", "filter=lora",
            Among: ["pipeline_tag=text-to-image", "pipeline_tag=image-to-image", "pipeline_tag=text-to-video", "pipeline_tag=image-to-video"]),
        new("controlnet", "Pictures", "ControlNets", "They make a picture follow a pose, edges or depth.", "canny, openpose, depth", "filter=controlnet"),
        new("upscaler", "Pictures", "Upscalers", "Models that enlarge a picture, sharp.", "real-esrgan, x4", Names: ["esrgan", "upscaler", "ultrasharp"]),
        new("encoder", "Pictures", "Text encoders", "The part of a picture or video model that reads the words. Often in a repository of its own.", "umt5, t5xxl, clip", Names: ["text-encoder", "umt5", "t5xxl"]),
        new("vae", "Pictures", "Decoders (VAE)", "The part of a picture or video model that makes the picture out of what it drew.", "sdxl vae, flux vae, taesd", Names: ["vae", "taesd"]),
        new("cutout", "Pictures", "Cut out and segment", "Models that find the object in a picture, or take its background away.", "birefnet, rmbg", "pipeline_tag=image-segmentation"),

        new("video", "Video", "Make video", "Text to video models. Open one to pick its files.", "wan, ltx, hunyuan video", "pipeline_tag=text-to-video"),
        new("image_video", "Video", "Picture to video", "Models that set a picture moving.", "wan i2v, ltx", "pipeline_tag=image-to-video"),

        new("make3d", "3D", "Make 3D", "Models that make a 3D model from a picture. Open one to see whether the studio has an engine for it.", "triposg, triposr, trellis, hunyuan3d", "pipeline_tag=image-to-3d"),
        new("text3d", "3D", "3D from words", "Models that make a 3D model from words.", "trellis text", "pipeline_tag=text-to-3d"),
        new("refine3d", "3D", "Refine and texture 3D", "Models that sharpen a 3D model's shape, tidy its mesh or paint it.", "detailgen3d, meshanything, paint",
            Names: ["detailgen3d", "ultrashape", "meshanything", "hunyuan3d paint", "3d texture", "step1x-3d"]),

        new("tts", "Sound", "Text to speech", "Models that speak. The speech server's own list (Speech server) shows those it can run.", "kokoro, piper", "pipeline_tag=text-to-speech"),
        new("stt", "Sound", "Speech to text", "Models that write down what is said. The speech server's own list (Speech server) shows those it can run.", "whisper", "pipeline_tag=automatic-speech-recognition"),
        new("music", "Sound", "Music and sound", "Models that make music and sounds from words.", "ace-step, musicgen", "pipeline_tag=text-to-audio"),
    ];

    public static HfKind? Find(string id) => All.FirstOrDefault(k => k.Id == id);
}
