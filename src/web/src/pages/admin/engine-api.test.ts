// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { describe, expect, it } from 'vitest'
import { engineLabel, serverKinds, serverPerModel } from './engine-api'
import { engineChoices } from './engine-choice'

describe('the Basalt engine (experimental)', () => {
  it('is a server of its own, with its pack as its one file form, one answer count up to 64 and none of vLLM\'s extras', () => {
    expect(serverPerModel('basalt')).toBe(true)
    expect(engineLabel('basalt')).toBe('Basalt (experimental)')
    expect(serverKinds.basalt).toMatchObject({ pack: true, snapshot: false, gguf: false, sleep: false, replicas: false, tiers: false, speculative: false, quantization: false, parsers: false, maxParallel: 64 })
    // No other engine runs a pack.
    for (const [kind, own] of Object.entries(serverKinds)) if (kind !== 'basalt') expect(own.pack).toBe(false)
  })

  it('is listed last, disabled while this stack has none', () => {
    const choices = engineChoices([], { llama: true, current: null, moving: false })
    const basalt = choices.find((c) => c.kind === 'basalt')
    expect(basalt?.why).toBe('not on this stack')
    expect(choices.map((c) => c.kind).at(-1)).toBe('basalt')
  })
})
