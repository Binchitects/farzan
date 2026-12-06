// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { fakeApi, member, renderApp } from '@/test/utils'
import type { Deck, DeckConfig, Starter } from './decks-api'

const config: DeckConfig = { pictures: false, templates: [], sources: [], designs: [{ name: 'arena', theme: { colors: { accent1: '#2A78D6' } } }] }
const starter = (extra: Partial<Starter>): Starter => ({
  id: 'builtin:pitch', name: 'Pitch', category: 'Business', description: 'A short pitch to win a decision.', outline: '# Pitch\n', shared: false, mine: false, builtIn: true, slides: 6,
  titles: ['[Idea]', 'The problem', 'Our answer'], ...extra,
})
const deck: Deck = { id: 'd9', title: 'Pitch', templateId: null, look: { design: 'arena', footer: null, numbers: true, transition: 'none' }, version: 1, createdAt: '', updatedAt: '', slides: [{ layout: 'title', title: 'Pitch' }] }

afterEach(() => vi.restoreAllMocks())

describe('deck starters', () => {
  it('a built-in is used as it is, or written for a topic, and one’s own can be shared and removed', async () => {
    const mine = starter({ id: 's1', name: 'Board quarter', category: 'Mine', mine: true, builtIn: false })
    const calls = fakeApi(member, {
      'GET /api/decks': () => ({ json: [] }),
      'GET /api/decks/config': () => ({ json: config }),
      'GET /api/decks/starters': () => ({ json: { builtIn: [starter({}), starter({ id: 'builtin:kickoff', name: 'Project kickoff' })], mine: [mine], shared: [] } }),
      'POST /api/decks/starters/builtin%3Apitch/use': () => ({ status: 201, json: deck }),
      'PUT /api/decks/starters/s1': () => ({ json: { ...mine, shared: true } }),
      'DELETE /api/decks/starters/s1': () => ({ status: 204 }),
      'GET /api/decks/d9': () => ({ json: deck }),
    })
    const { router } = renderApp('/decks')
    await userEvent.click(await screen.findByRole('button', { name: /Starters/ }))
    const dialog = await screen.findByRole('dialog')
    expect(await within(dialog).findByText('Project kickoff')).toBeInTheDocument()

    // Written for a topic.
    await userEvent.click(within(dialog).getByRole('button', { name: 'Use Pitch' }))
    expect(within(dialog).getByText('1. [Idea]')).toBeInTheDocument()
    expect(within(dialog).getByRole('button', { name: 'Use it as it is' })).toBeInTheDocument()
    await userEvent.type(within(dialog).getByLabelText('About…'), 'Moving to a new office')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Write it' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/decks/d9'))
    expect(calls.find((c) => c.path === '/api/decks/starters/builtin%3Apitch/use')?.body).toEqual({ about: 'Moving to a new office', templateId: '00000000-0000-0000-0000-000000000000', look: { design: 'arena', footer: null, numbers: true, transition: 'none' } })
  })

  it('one’s own starters are shared and removed', async () => {
    const mine = starter({ id: 's1', name: 'Board quarter', category: 'Mine', mine: true, builtIn: false })
    const calls = fakeApi(member, {
      'GET /api/decks': () => ({ json: [] }),
      'GET /api/decks/config': () => ({ json: config }),
      'GET /api/decks/starters': () => ({ json: { builtIn: [starter({})], mine: [mine], shared: [] } }),
      'PUT /api/decks/starters/s1': () => ({ json: { ...mine, shared: true } }),
      'DELETE /api/decks/starters/s1': () => ({ status: 204 }),
    })
    renderApp('/decks')
    await userEvent.click(await screen.findByRole('button', { name: /Starters/ }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.click(await within(dialog).findByRole('tab', { name: /Mine/ }))
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Share Board quarter' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT')?.body).toEqual({ shared: true }))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Remove Board quarter' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Remove' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'DELETE' && c.path === '/api/decks/starters/s1')).toBe(true))
  })
})
