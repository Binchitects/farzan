// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { useState } from 'react'
import { describe, expect, it } from 'vitest'
import { ThinkingLevelsEditor, draftBody, draftOf, levelsText, type LevelsDraft, type ModelThinking } from './thinking-levels'

const own: ModelThinking = {
  supported: true, levels: [{ level: 'low', label: 'Low' }, { level: 'medium', label: 'Medium' }, { level: 'high', label: 'High' }], default: 'medium', source: 'model', own: true, written: false,
  text: 'low:Low,medium:Medium,high:High', level: null, recorded: 'medium',
}
const company: ModelThinking = { ...own, levels: [{ level: 'xhigh', label: 'Deep think' }, { level: 'off', label: 'No thinking' }], default: 'xhigh', source: 'global', own: false, text: null }

function Harness({ saved, out }: { saved: ModelThinking; out: { body?: object } }) {
  const [draft, setDraft] = useState<LevelsDraft>(draftOf(saved))
  out.body = draftBody(draft)
  return <ThinkingLevelsEditor saved={saved} draft={draft} onChange={setDraft} />
}

describe('the thinking levels editor', () => {
  it('sends nothing until the admin changes the list', () => {
    const out: { body?: object } = {}
    render(<Harness saved={own} out={out} />)
    expect(screen.getByRole('textbox', { name: 'Level 1' })).toHaveValue('low')
    expect(screen.getByText('From the model.')).toBeInTheDocument()
    expect(out.body).toEqual({})
  })

  it('adds, labels, reorders and removes levels and chooses the default', async () => {
    const out: { body?: object } = {}
    render(<Harness saved={own} out={out} />)
    await userEvent.click(screen.getByRole('button', { name: 'Remove medium' }))
    await userEvent.click(screen.getByRole('button', { name: 'Add a level' }))
    await userEvent.type(screen.getByRole('textbox', { name: 'Level 3' }), 'xhigh')
    await userEvent.type(screen.getByRole('textbox', { name: 'Label of level 3' }), 'Deep think')
    await userEvent.click(screen.getByRole('button', { name: 'Move xhigh up' }))
    expect(out.body).toEqual({ thinkingLevels: 'low:Low,xhigh:Deep think,high:High', thinkingDefault: 'low' })
    expect(screen.getByText('Set by you.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('combobox'))
    await userEvent.click(await screen.findByRole('option', { name: 'Deep think' }))
    expect(out.body).toEqual({ thinkingLevels: 'low:Low,xhigh:Deep think,high:High', thinkingDefault: 'xhigh' })
  })

  it('goes back to the model’s own, and back again without saving', async () => {
    const out: { body?: object } = {}
    render(<Harness saved={own} out={out} />)
    await userEvent.click(screen.getByRole('button', { name: 'Reset to the model’s own' }))
    expect(out.body).toEqual({ resetThinking: true })
    expect(screen.getByText('Back to the model’s own when you save.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Keep what it has now' }))
    expect(out.body).toEqual({})
  })

  it('shows the company’s levels for a model with none of its own, and starts a list from them', async () => {
    const out: { body?: object } = {}
    render(<Harness saved={company} out={out} />)
    expect(screen.getByText('The model says nothing: the company’s levels.', { selector: 'p' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Write this model’s own levels' }))
    expect(out.body).toEqual({ thinkingLevels: 'xhigh:Deep think,off:No thinking', thinkingDefault: 'xhigh' })
  })

  it('writes level:label pairs', () => {
    expect(levelsText([{ level: 'low', label: '' }, { level: 'on', label: 'On' }, { level: 'high', label: 'high' }])).toBe('low,on:On,high')
  })
})
