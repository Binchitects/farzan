// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using Llm.Api.Models;
using Llm.Core.Access;

namespace Llm.Api.Gateway;

/// <summary>Which credit a request to the gateway counts to, by its model.</summary>
public static class CreditKinds
{
    /// <summary>A picture, video or speech model's kind; any other model's request with an API key is an API request.</summary>
    public static CreditKind OfModel(string? model, MediaControl media) => (model is null ? null : model == Llm.Api.Media.StudioServer.MusicModel ? "music_generation"
        : model == Llm.Api.Media.StudioServer.CutoutModel ? "image_cutout"
        : model is Llm.Api.Media.StudioServer.Fine3dModel or Llm.Api.Media.StudioServer.Quick3dModel ? "3d_generation" : media.Find(model)?.Mode) switch
    {
        "music_generation" => CreditKind.Speech,
        "image_cutout" or "3d_generation" => CreditKind.Pictures,
        "image_generation" => CreditKind.Pictures,
        "video_generation" => CreditKind.Video,
        "audio_transcription" or "audio_speech" => CreditKind.Speech,
        _ => CreditKind.Api,
    };
}
