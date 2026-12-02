// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { ToolFold } from './tool-fold'
import { foldable, foldSummary } from './tool-fold-rules'
import type { Message } from './types'

const call = (id: string, name: string) => ({ id, type: 'function' as const, function: { name, arguments: '{}' } })
const round = (id: string, calls: ReturnType<typeof call>[], o: Partial<Message> = {}) => ({ id, role: 'assistant', content: '', toolCalls: calls, ...o }) as unknown as Message
const result = (id: string, status = 'complete', details?: object) => ({ id: `r-${id}`, role: 'tool', toolCallId: id, content: 'ok', status, details, durationMs: 500 }) as unknown as Message

describe('tool calls folded', () => {
  const results = new Map<string | null | undefined, Message>([['a', result('a')], ['b', result('b', 'failed')], ['q', result('q')], ['m', result('m', 'complete', { memory: {} })]])

  it('folds finished rounds of calls only: never words, a question, a memory, one waiting or the round still running', () => {
    expect(foldable(round('1', [call('a', 'search_code')]), results, { running: false })).toBe(true)
    expect(foldable(round('2', [call('a', 'search_code')], { content: 'Here is what I found.' }), results, { running: false })).toBe(false)
    expect(foldable(round('3', [call('q', 'ask_user')]), results, { running: false })).toBe(false)
    expect(foldable(round('4', [call('m', 'remember')]), results, { running: false })).toBe(false)
    expect(foldable(round('5', [call('a', 'search_code')]), results, { running: false, approvals: ['a'] })).toBe(false)
    expect(foldable(round('6', [call('a', 'search_code')]), results, { running: true })).toBe(false)
    expect(foldable(round('7', [call('z', 'search_code')]), results, { running: false })).toBe(false)
  })

  it('says what was called, the most called first', () => {
    expect(foldSummary([{ name: 'read_file' }, { name: 'search_code' }, { name: 'search_code' }, { name: 'run_python' }, { name: 'search_code' }])).toBe(
      'Search code ×3, Read file, Run python',
    )
  })

  it('is one line that opens to the calls, and open from the start when one failed', async () => {
    const { rerender } = render(
      <ToolFold rounds={[round('1', [call('a', 'search_code'), call('a', 'search_code')])]} results={results}>
        <p>the calls</p>
      </ToolFold>,
    )
    const line = screen.getByRole('button', { name: /2 tool calls: Search code ×2/ })
    expect(line).toHaveAttribute('aria-expanded', 'false')
    expect(screen.queryByText('the calls')).toBeNull()
    await userEvent.click(line)
    expect(screen.getByText('the calls')).toBeInTheDocument()
    rerender(
      <ToolFold key="failed" rounds={[round('2', [call('a', 'search_code'), call('b', 'run_python')])]} results={results}>
        <p>with a failure</p>
      </ToolFold>,
    )
    expect(screen.getByText('1 failed')).toBeInTheDocument()
    expect(screen.getByText('with a failure')).toBeInTheDocument()
  })
})
