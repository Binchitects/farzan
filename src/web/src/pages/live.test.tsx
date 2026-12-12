// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { describe, expect, it } from 'vitest'
import { MOST_TEXT, pcm16, silent, tail } from './live-input'

describe('live input', () => {
  it('reads what a file gained, its end when long, and a shortened one anew', async () => {
    expect(await tail(new Blob(['a\nb\n']), -1)).toEqual({ text: 'a\nb\n', at: 4 })
    expect(await tail(new Blob(['a\nb\nc\n']), 4)).toEqual({ text: 'c\n', at: 6 })
    expect(await tail(new Blob(['a\nb\n']), 4)).toEqual({ text: '', at: 4 })
    expect(await tail(new Blob(['x\n']), 6)).toEqual({ text: 'x\n', at: 2 })
    expect((await tail(new Blob(['y'.repeat(MOST_TEXT * 2)]), -1)).text).toHaveLength(MOST_TEXT)
  })

  it('writes samples as 16-bit PCM and leaves a quiet room out', () => {
    expect([...new Int16Array(pcm16([new Float32Array([0, 1, -1, 2])]))]).toEqual([0, 32767, -32768, 32767])
    expect(silent([new Float32Array([0.001, -0.001])])).toBe(true)
    expect(silent([new Float32Array([0.2, -0.3])])).toBe(false)
  })
})
