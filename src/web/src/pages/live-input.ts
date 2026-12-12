// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects

/** The most of a file sent at once (the server takes 32 KB of text). */
export const MOST_TEXT = 16_000

/** A file's text past what was read (-1: nothing yet), its last part only when it is long; a file made shorter is read anew. */
export async function tail(file: Blob, read: number): Promise<{ text: string; at: number }> {
  const from = read < 0 || file.size < read ? Math.max(0, file.size - MOST_TEXT) : Math.max(read, file.size - MOST_TEXT)
  return { text: file.size > from ? await file.slice(from).text() : '', at: file.size }
}

/** Microphone samples as 16-bit little-endian PCM. */
export function pcm16(pieces: Float32Array[]): ArrayBuffer {
  const out = new DataView(new ArrayBuffer(pieces.reduce((n, p) => n + p.length, 0) * 2))
  let at = 0
  for (const piece of pieces) {
    for (const sample of piece) {
      const s = Math.max(-1, Math.min(1, sample))
      out.setInt16(at, s < 0 ? s * 0x8000 : s * 0x7fff, true)
      at += 2
    }
  }
  return out.buffer
}

/** Nothing but a quiet room: its loudness (root mean square) stays under a whisper's. */
export function silent(pieces: Float32Array[]): boolean {
  let sum = 0
  let count = 0
  for (const piece of pieces) {
    for (const s of piece) sum += s * s
    count += piece.length
  }
  return count === 0 || Math.sqrt(sum / count) < 0.005
}
