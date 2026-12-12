// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Llm.Api.Gateway;

/// <summary>What the speech server's streams carried, read back for pricing and the request log.</summary>
public static class MediaStreams
{
    /// <summary>The data of each server-sent event, as JSON objects (anything else is passed over).</summary>
    private static IEnumerable<JsonObject> Events(byte[] sse)
    {
        foreach (var line in Encoding.UTF8.GetString(sse).Split('\n'))
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }
            JsonObject? data = null;
            try
            {
                data = JsonNode.Parse(line[5..].Trim()) as JsonObject;
            }
            catch (JsonException)
            {
                // "[DONE]" and the like.
            }
            if (data is not null)
            {
                yield return data;
            }
        }
    }

    /// <summary>A streamed transcription: how long the sound was (from its last event), and its words.</summary>
    public static (double? Seconds, string Text) Transcript(byte[] sse)
    {
        double? seconds = null;
        var parts = new StringBuilder();
        var whole = "";
        foreach (var e in Events(sse))
        {
            switch (e["type"]?.ToString())
            {
                case "transcript.text.delta":
                    parts.Append(e["delta"]?.ToString());
                    break;
                case "transcript.text.done":
                    whole = e["text"]?.ToString() ?? "";
                    seconds = e["duration"] is JsonValue v && v.TryGetValue<double>(out var s) ? s : null;
                    break;
            }
        }
        return (seconds, whole.Length > 0 ? whole : parts.ToString());
    }

    /// <summary>16-bit mono PCM as a WAV file.</summary>
    public static byte[] Wav(byte[] pcm, int rate)
    {
        using var file = new MemoryStream();
        using (var w = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8);
            w.Write(36 + pcm.Length);
            w.Write("WAVEfmt "u8);
            w.Write(16);
            w.Write((short)1);
            w.Write((short)1);
            w.Write(rate);
            w.Write(rate * 2);
            w.Write((short)2);
            w.Write((short)16);
            w.Write("data"u8);
            w.Write(pcm.Length);
            w.Write(pcm);
        }
        return file.ToArray();
    }

    /// <summary>A streamed reading's sound: its events' 16-bit PCM, put together.</summary>
    public static byte[] Speech(byte[] sse)
    {
        using var sound = new MemoryStream();
        foreach (var e in Events(sse))
        {
            if (e["type"]?.ToString() == "speech.audio.delta" && e["audio"]?.ToString() is { Length: > 0 } b64)
            {
                try
                {
                    sound.Write(Convert.FromBase64String(b64));
                }
                catch (FormatException)
                {
                    // Not sound.
                }
            }
        }
        return sound.ToArray();
    }
}
