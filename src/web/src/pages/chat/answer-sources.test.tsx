// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { TooltipProvider } from '@/components/ui/tooltip'
import { admin, fakeApi } from '@/test/utils'
import { AnswerSources, usedKnowledge } from './answer-sources'
import type { Message } from './types'

const answer = { id: 'm9', parentId: 'm8', role: 'assistant', content: 'Premium economy.', toolCalls: null } as unknown as Message

describe('answer sources', () => {
  it('knows an answer that searched company documents', () => {
    const call = { id: 'c', function: { name: 'search_knowledge', arguments: '{}' } }
    expect(usedKnowledge([{ ...answer, toolCalls: [call] }])).toBe(true)
    expect(usedKnowledge([answer])).toBe(false)
  })

  it('lists the sources with versions, checks the claims, and sends a question to the owner', async () => {
    const calls = fakeApi(admin, {
      'GET /api/chat/conversations/c1/messages/m9/sources': () => ({
        json: { sources: [{ number: 1, documentId: 'd1', title: 'Travel', link: null, source: 'Wiki', section: null, version: 'v7', syncedAt: new Date().toISOString(), status: 'stale', owner: 'hr@example.com' }] },
      }),
      'POST /api/chat/conversations/c1/messages/m9/check': () => ({
        json: {
          sources: [{ number: 1, documentId: 'd1', title: 'Travel', link: null, source: 'Wiki', section: null, version: 'v7', syncedAt: null, status: 'stale', owner: 'hr@example.com' }],
          claims: [{ claim: 'Long flights are premium economy', supported: true, source: 1, quote: 'q' }, { claim: 'Hotels are capped', supported: false, source: null, quote: null }],
          unsupported: 1, rate: 0.5,
        },
      }),
      'POST /api/knowledge/ask-owner': () => ({ json: { id: 'a1', owner: 'hr@example.com' } }),
    })
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <TooltipProvider>
          <AnswerSources chatId="c1" message={answer} />
        </TooltipProvider>
      </QueryClientProvider>,
    )
    await userEvent.click(screen.getByRole('button', { name: 'Sources of this answer' }))
    const list = await screen.findByRole('list', { name: 'Sources' })
    expect(within(list).getByText('Travel')).toBeInTheDocument()
    expect(within(list).getByText('stale')).toBeInTheDocument()
    expect(within(list).getByText(/version v7/)).toBeInTheDocument()

    await userEvent.click(screen.getByRole('button', { name: 'Check the claims' }))
    expect(await screen.findByText('1 of 2 claims are in a source.')).toBeInTheDocument()
    expect(within(screen.getByRole('list', { name: 'Claims' })).getAllByRole('listitem')).toHaveLength(2)

    await userEvent.click(within(list).getByRole('button', { name: 'Ask the owner' }))
    await userEvent.click(screen.getByLabelText(/Your question about/))
    await userEvent.paste('Does leave carry over?')
    await userEvent.click(screen.getByRole('button', { name: 'Send' }))
    await waitFor(() => expect(calls.some((c) => c.path === '/api/knowledge/ask-owner')).toBe(true))
    expect(calls.find((c) => c.path === '/api/knowledge/ask-owner')?.body).toMatchObject({ question: 'Does leave carry over?', document: 'd1' })
  })
})
