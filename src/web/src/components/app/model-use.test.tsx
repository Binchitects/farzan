// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import type { ModelUseData, ModelUseRow } from '@/lib/model-use'
import { admin, fakeApi, member, renderApp, type Call } from '@/test/utils'

const row = (over: Partial<ModelUseRow>): ModelUseRow => ({
  id: 'r', at: '2026-12-30T10:00:00Z', person: null, kind: 'chat', name: '', ref: 'c1', sourceSent: true, call: 'chat', surface: 'app', model: 'Qwen3-4B', fallbackFrom: null, promptTokens: 1200, cachedTokens: 0,
  completionTokens: 300, estimated: false, cost: 0.02, durationMs: 1500, firstTokenMs: 200, status: 'done', httpStatus: 200, refusal: null, link: null, memories: [], ...over,
})
const found = (items: ModelUseRow[], over: Partial<ModelUseData> = {}): ModelUseData => ({
  items, next: null, blind: 0, totals: { requests: items.length, failed: 0, promptTokens: 1200, completionTokens: 300, cost: 0.02, kinds: [{ kind: 'chat', requests: items.length, tokens: 1500, cost: 0.02 }] }, ...over,
})
const asked = (calls: Call[], path: string) => calls.filter((c) => c.path.startsWith(path + '?')).map((c) => new URLSearchParams(c.path.split('?')[1]))
const ann = { id: 'p1', userName: 'ann', displayName: 'Ann' }

describe('model use', () => {
  const path = '/api/admin/requests/model-use'

  it('a reviewer sees who and what used the models, and the link to it; the log is not read meanwhile', async () => {
    const calls = fakeApi(admin, {
      [`GET ${path}`]: () => ({
        json: found(
          [
            row({ id: 'r1', person: ann, kind: 'automation', name: 'Nightly triage', link: { to: '/studio/w1?run=r1', label: 'The run' }, memories: ['abcdefghijkm', 'bcdefghijkmn'] }),
            row({ id: 'r2', person: ann, kind: 'api-key', ref: '', sourceSent: false, status: 'refused', refusal: 'too_long', cost: 0 }),
            row({ id: 'r3', person: null, kind: 'embedding-build', name: 'Knowledge', call: 'embedding', estimated: true }),
          ],
          { totals: { requests: 3, failed: 1, promptTokens: 3600, completionTokens: 900, cost: 0.04, kinds: [{ kind: 'automation', requests: 2, tokens: 10, cost: 0.04 }, { kind: 'api-key', requests: 1, tokens: 5, cost: 0 }] } },
        ),
      }),
      [`GET ${path}/names`]: () => ({ json: ['Nightly triage'] }),
    })
    renderApp('/admin/requests?view=model-use')
    const table = await screen.findByRole('table', { name: 'Model use' })
    const run = within(table).getByText('Nightly triage').closest('tr')!
    expect(run).toHaveTextContent(/Ann.*Automation.*Qwen3-4B.*\$0\.02.*1\.50 s.*Done/)
    expect(within(run).getByRole('link', { name: /The run of Nightly triage/ })).toHaveAttribute('href', '/studio/w1?run=r1')
    expect(within(run).getByRole('link', { name: 'Ann' })).toHaveAttribute('href', '/admin/people/p1')
    expect(within(run).getByText('2 company memories')).toHaveAttribute('title', 'abcdefghijkm, bcdefghijkmn')
    const key = within(table).getByText('source not sent').closest('tr')!
    expect(key).toHaveTextContent(/API key.*Refused.*too long/)
    expect(within(key).getAllByRole('link')).toHaveLength(1)
    expect(within(table).getByText('Knowledge').closest('tr')).toHaveTextContent(/no one.*Vectors.*embedding.*~1\.2 K/)
    expect(screen.getByText('1 failed')).toBeInTheDocument()
    expect(calls.some((c) => c.path.startsWith('/api/admin/requests?'))).toBe(false)
  })

  it('filters by kind, name, person, model, status and time, in the address, and goes on to older ones', async () => {
    const calls = fakeApi(admin, {
      [`GET ${path}`]: (_b, _i, url) => ({
        json: url.searchParams.get('before') ? found([row({ id: 'old', name: 'Older one' })], { totals: null }) : found([row({ id: 'new', name: 'Newer one' })], { next: 'mark' }),
      }),
      [`GET ${path}/names`]: () => ({ json: ['Nightly triage'] }),
    })
    const { router } = renderApp('/admin/requests?view=model-use&kind=automation&status=failed')
    await screen.findByText('Newer one')
    await userEvent.type(screen.getByLabelText('Agent or automation'), 'Nightly triage')
    await userEvent.type(screen.getByLabelText('Person'), 'ann')
    await userEvent.type(screen.getByLabelText('Model'), 'Qwen3-4B')
    await userEvent.click(screen.getByRole('button', { name: 'Search' }))
    await waitFor(() => expect(asked(calls, path).at(-1)?.get('name')).toBe('Nightly triage'))
    const q = asked(calls, path).at(-1)!
    expect([q.get('kind'), q.get('status'), q.get('person'), q.get('model')]).toEqual(['automation', 'failed', 'ann', 'Qwen3-4B'])
    // The last seven days, until another time is chosen.
    expect(Math.round((Date.parse(q.get('to')!) - Date.parse(q.get('from')!)) / 86_400_000)).toBe(7)
    expect(router.state.location.search).toContain('name=Nightly+triage')
    await userEvent.click(await screen.findByRole('button', { name: 'Older' }))
    expect(await screen.findByText('Older one')).toBeInTheDocument()
    expect(screen.getByText('Newer one')).toBeInTheDocument()
    expect(asked(calls, path).at(-1)?.get('before')).toBe('mark')
    await userEvent.click(screen.getByRole('button', { name: 'Clear the filters' }))
    await waitFor(() => expect(router.state.location.search).toBe('?view=model-use'))
  })

  it('a person sees their own on Usage, and that comparisons not voted on are left out', async () => {
    const calls = fakeApi(member, {
      'GET /api/usage/me': () => ({ json: { intervalMs: 1, totals: { requests: 0, inputMiss: 0, inputHit: 0, output: 0, cost: 0 }, series: [], models: [] } }),
      'GET /api/usage/prompts': () => ({ json: { rows: [], totals: { prompts: 0, prompt: 0, cached: 0, completion: 0, cost: 0, unpriced: 0, blind: 0 }, capped: false, models: [], problem: null } }),
      'GET /api/usage/model-use': () => ({ json: found([row({ link: { to: '/chat/c1', label: 'The chat' } })], { blind: 2 }) }),
    })
    renderApp('/usage')
    await userEvent.click(await screen.findByRole('tab', { name: 'Model use' }))
    const table = await screen.findByRole('table', { name: 'Model use' })
    expect(within(table).getByRole('link', { name: /The chat/ })).toHaveAttribute('href', '/chat/c1')
    expect(within(table).queryByRole('columnheader', { name: 'Person' })).toBeNull()
    expect(screen.queryByLabelText('Person')).toBeNull()
    expect(screen.getByText(/2 requests of comparisons you have not voted on yet are left out/)).toBeInTheDocument()
    expect(calls.some((c) => c.path.startsWith('/api/admin'))).toBe(false)
  })

  it('an automation and an assistant have their history: the person’s own, or everyone’s for a reviewer', async () => {
    const flow = { trigger: { kind: 'manual' }, steps: [{ id: 'draft', kind: 'ask', name: 'Draft', prompt: 'x' }] }
    fakeApi(member, {
      'GET /api/studio/w1': () => ({ json: { id: 'w1', name: 'Triage', description: '', enabled: false, reach: 'private', groupIds: [], nextRunAt: null, lastRunAt: null, mine: true, hook: 'https://x/h', secretSet: false, flow } }),
      'GET /api/studio/tools': () => ({ json: [] }),
      'GET /api/studio/w1/history': () => ({ json: found([row({ kind: 'workflow', name: 'Triage' })], { everyone: false }) }),
    })
    const { unmount } = renderApp('/studio/w1')
    await userEvent.click(await screen.findByRole('tab', { name: 'History' }))
    expect(await screen.findByRole('table', { name: 'History' })).toHaveTextContent('Automation, by hand')
    expect(screen.getByText(/Your own requests/)).toBeInTheDocument()
    // Its kind and name are given: no filter by them.
    expect(screen.queryByLabelText('Agent or automation')).toBeNull()
    unmount()

    const assistant = {
      id: 'a1', name: 'Release helper', description: null, icon: 'bot', color: 'blue', reach: 'Company', mine: false, owner: { name: 'Ann' }, model: null, thinking: null, tools: null, starters: [], skills: [],
      instructions: 'Write.', files: [], chats: [], usage: { chats: 1, people: 1 }, canEdit: false, canShare: false, updatedAt: '2026-12-01T00:00:00Z',
    }
    fakeApi(admin, {
      'GET /api/assistants/a1': () => ({ json: assistant }),
      'GET /api/assistants': () => ({ json: [] }),
      'GET /api/chat/config': () => ({ json: { models: [], presets: [], tools: [] } }),
      'GET /api/chat/conversations': () => ({ json: [] }),
      'GET /api/assistants/a1/history': () => ({ json: found([row({ kind: 'agent', name: 'Release helper', person: ann })], { everyone: true }) }),
    })
    renderApp('/chat/assistants/a1?tab=history')
    const table = await screen.findByRole('table', { name: 'History' })
    expect(within(table).getByRole('link', { name: 'Ann' })).toBeInTheDocument()
    expect(screen.getByText(/Everyone’s requests/)).toBeInTheDocument()
  })
})
