// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { ThinkingPicker } from './header'
import type { ChatConfig } from './types'

const prices = { input: null, cachedInput: null, output: null }
const base = { context: 32768, maxOutput: 8192, vision: false, tools: true, loaded: true, prices }
const config = {
  model: 'Gpt-Like',
  models: [
    { ...base, name: 'Gpt-Like', thinking: true, thinkingDefault: 'medium', thinkingLevels: [{ level: 'low', label: 'Low' }, { level: 'medium', label: 'Medium' }, { level: 'high', label: 'High' }] },
    { ...base, name: 'Toggle-Like', thinking: true, thinkingDefault: 'on', thinkingLevels: [{ level: 'off', label: 'Off' }, { level: 'on', label: 'On' }] },
    { ...base, name: 'Plain', thinking: true, thinkingDefault: 'xhigh' },
    { ...base, name: 'Mute', thinking: false, thinkingDefault: null, thinkingLevels: [] },
  ],
  presets: [{ level: 'xhigh', label: 'Deep think' }, { level: 'off', label: 'No thinking' }],
} as unknown as ChatConfig

const options = async (model: string, value: string | null = null) => {
  render(<ThinkingPicker config={config} model={model} value={value} onChange={vi.fn()} />)
  await userEvent.click(screen.getByRole('combobox', { name: 'Thinking' }))
  return screen.getAllByRole('option').map((o) => o.textContent)
}

describe('the thinking picker', () => {
  it('offers only the levels of the chosen model, with its default marked', async () => {
    expect(await options('Gpt-Like')).toEqual(['Default (Medium)', 'Low', 'Medium', 'High'])
  })

  it('offers on and off to a model that has just those', async () => {
    expect(await options('Toggle-Like')).toEqual(['Default (On)', 'Off', 'On'])
  })

  it('offers the company’s levels to a model that lists none, and nothing to one that does not think', async () => {
    expect(await options('Plain')).toEqual(['Default (Deep think)', 'Deep think', 'No thinking'])
  })

  it('has no control for a model that does not think', () => {
    render(<ThinkingPicker config={config} model="Mute" value={null} onChange={vi.fn()} />)
    expect(screen.queryByRole('combobox', { name: 'Thinking' })).not.toBeInTheDocument()
  })

  it('shows the default when the chat’s level is one this model does not have', () => {
    render(<ThinkingPicker config={config} model="Gpt-Like" value="xhigh" onChange={vi.fn()} />)
    expect(screen.getByRole('combobox', { name: 'Thinking' })).toHaveTextContent(/Default/)
  })
})
