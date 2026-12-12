// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Security.Cryptography;
using Llm.Core.Chat;

namespace Llm.Api.Gateway;

/// <summary>A kind of model keys can use besides chat: where it is asked, what goes in and comes out, and whether its answer streams.</summary>
public sealed record MediaKind(string Mode, string Call, string[] Endpoints, string[] Takes, string Gives, bool Streams);

/// <summary>
/// The one list of the media kinds in the API: what is served to keys, what /v1/models says of each, and how a path is
/// read. A kind is here only once its endpoint answers.
/// </summary>
public static class MediaKinds
{
    public static readonly IReadOnlyList<MediaKind> All =
    [
        new("image_generation", "image", ["/v1/images/generations", "/v1/images/edits", "/v1/images/upscale"], ["text", "image"], "image", true),
        new("audio_speech", "speech", ["/v1/audio/speech"], ["text"], "audio", true),
        new("audio_transcription", "transcription", ["/v1/audio/transcriptions"], ["audio"], "text", true),
        new("video_generation", "video", ["/v1/videos"], ["text", "image"], "video", true),
        new("music_generation", "music", ["/v1/audio/music"], ["text"], "audio", true),
        new("image_cutout", "cutout", ["/v1/images/cutout"], ["image"], "image", false),
        new("3d_generation", "3d", ["/v1/3d/generations"], ["image", "text"], "3d", true),
    ];

    public static MediaKind? Of(string mode) => All.FirstOrDefault(k => k.Mode == mode);

    /// <summary>The mode of the model a media job's action needs.</summary>
    public static string ModeOf(string action) => action switch
    {
        Llm.Core.Media.MediaJob.Move => "video_generation", Llm.Core.Media.MediaJob.Music => "music_generation", Llm.Core.Media.MediaJob.Cutout => "image_cutout", Llm.Core.Media.MediaJob.Model3d => "3d_generation",
        _ => "image_generation",
    };

    /// <summary>The kind asked at this path (with or without /v1), or null.</summary>
    public static MediaKind? At(string path) => All.FirstOrDefault(k => k.Endpoints.Any(e => path.EndsWith(e[3..], StringComparison.Ordinal)));
}

/// <summary>A file a media request sent or got, kept with its line in the request log, up to a size.</summary>
public static class MediaFiles
{
    /// <summary>Files an answer made are named so: the log shows them as its own, apart from what went in.</summary>
    public const string Made = "made-";

    public static string Extension(string type) => type.Split(';')[0].Trim().ToLowerInvariant() switch
    {
        "audio/mpeg" => "mp3", "audio/pcm" => "pcm", "audio/wav" or "audio/x-wav" => "wav", "audio/ogg" => "ogg", "audio/flac" => "flac", "audio/mp4" or "audio/x-m4a" => "m4a",
        "audio/webm" or "video/webm" => "webm", "video/mp4" => "mp4", "image/png" => "png", "image/jpeg" => "jpg", "image/webp" => "webp", "model/gltf-binary" => "glb", _ => "bin",
    };

    /// <summary>The note for one too large to keep: its size and print, so the line still says what went through.</summary>
    public static string NotKept(string what, long size, byte[] sha256) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"({what} of {size / (1024.0 * 1024):0.0} MB, sha256 {Convert.ToHexStringLower(sha256)[..16]}: too large to keep)");

    /// <summary>The bytes as a file of the line, or the note why not.</summary>
    public static (RequestLogFile? File, string? Note) Keep(string name, string type, byte[] data) =>
        data.Length <= RequestLogFile.MaxBytes
            ? (new RequestLogFile { Name = name, ContentType = type.Length <= 100 ? type : "application/octet-stream", Data = data }, null)
            : (null, NotKept(name, data.Length, SHA256.HashData(data)));
}
