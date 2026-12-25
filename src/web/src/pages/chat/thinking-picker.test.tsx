// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { ThinkingPicker } from './header'
import type { ChatConfig } from './types'

const price = { input: 1, cachedInput: 0.1, output: 2 }
const config = {
  model: 'Quick-Model',
  models: [
    { name: 'Quick-Model', context: 32768, maxOutput: 8192, vision: false, tools: true, thinking: true, thinkingDefault: 'low', loaded: true, prices: price },
    { name: 'Deep-Model', context: 32768, maxOutput: 8192, vision: false, tools: true, thinking: true, thinkingDefault: 'xhigh', loaded: true, prices: price },
    { name: 'Mute-Model', context: 32768, maxOutput: 8192, vision: false, tools: true, thinking: false, thinkingDefault: null, loaded: true, prices: price },
  ],
  presets: [{ level: 'xhigh', label: 'Deep think' }, { level: 'low', label: 'Quick' }, { level: 'off', label: 'No thinking' }],
  coreIntel: false, tools: [], gitlabUrl: null, maxUploadBytes: 1, imageTypes: [],
} as ChatConfig

describe('the thinking picker', () => {
  it('names the level the chat model thinks at when nothing is chosen', async () => {
    const { rerender } = render(<ThinkingPicker config={config} model="Quick-Model" value={null} onChange={() => {}} />)
    await userEvent.click(screen.getByRole('combobox', { name: 'Thinking' }))
    expect(await screen.findByRole('option', { name: 'Default (Quick)' })).toBeInTheDocument()
    await userEvent.keyboard('{Escape}')
    rerender(<ThinkingPicker config={config} model="Deep-Model" value={null} onChange={() => {}} />)
    await userEvent.click(screen.getByRole('combobox', { name: 'Thinking' }))
    expect(await screen.findByRole('option', { name: 'Default (Deep think)' })).toBeInTheDocument()
  })

  it('is not there for a model that does not think', () => {
    render(<ThinkingPicker config={config} model="Mute-Model" value={null} onChange={() => {}} />)
    expect(screen.queryByRole('combobox', { name: 'Thinking' })).not.toBeInTheDocument()
  })
})
