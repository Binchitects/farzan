// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeAll, describe, expect, it } from 'vitest'
import { admin, fakeApi, member, renderApp, warmChat } from '@/test/utils'

const memory = (id: string, text: string) => ({
  id, text, scope: 'person', kind: 'fact', project: null, source: 'typed', sourceId: null, pinned: false, usedAt: null, uses: 0, replacedBy: null, proposed: false, replaces: null,
  createdAt: '2026-10-01T10:00:00Z', updatedAt: '2026-10-01T10:00:00Z', mine: true, canEdit: true,
})
const view = { enabled: true, on: true, auto: false, max: 1000, maxChars: 500, keepsCompany: false, memories: [memory('m1', 'Deploys with Podman.'), memory('m2', 'Uses Podman to deploy.'), memory('m3', 'Likes tea.')] }
const plan = {
  previewId: 'pv1', expiresAt: '2027-01-01T10:30:00Z', more: false, totals: { before: 100, after: 83 },
  changes: [
    { kind: 'merge', ids: ['m1', 'm2'], into: { id: 'm1', text: 'Deploys with Podman, always.' }, reason: '2 say nearly the same', saves: { tokens: 12 } },
    { kind: 'drop', ids: ['m3'], reason: 'never read in six months', saves: { tokens: 5 } },
  ],
}

beforeAll(warmChat, 60_000)

describe('compacting', () => {
  it('previews, makes only the changes left ticked, and undoes them', async () => {
    let done: object[] = []
    const calls = fakeApi(member, {
      'GET /api/account/memories': () => ({ json: view }),
      'GET /api/account/memories/compact': () => ({ json: { compactions: done } }),
      'POST /api/account/memories/compact/preview': () => ({ json: plan }),
      'POST /api/account/memories/compact/apply': () => {
        done = [{ backupId: 'b1', at: '2027-01-01T10:01:00Z', applied: 1, savedTokens: 12, undoneAt: null, undoUntil: '2027-04-01T10:01:00Z', canUndo: true, changes: [{ kind: 'merge', reason: '2 say nearly the same', ids: ['m1', 'm2'], into: 'm1', after: 'Deploys with Podman, always.', before: [{ id: 'm1', name: null, text: 'Deploys with Podman.' }] }] }]
        return { json: { applied: 1, backupId: 'b1', skipped: [], savedTokens: 12 } }
      },
      'POST /api/account/memories/compact/undo': () => {
        done = [{ ...done[0], undoneAt: '2027-01-01T10:02:00Z', canUndo: false }]
        return { json: { restored: 2 } }
      },
    })
    renderApp('/memory')
    const card = (await screen.findByText('Compact')).closest('[aria-label="Compact memories"]') as HTMLElement
    await userEvent.click(within(card).getByRole('radio', { name: 'Merge only' }))
    await userEvent.click(within(card).getByRole('button', { name: 'Preview' }))
    const changes = await within(card).findByRole('list', { name: 'Changes to make' })
    expect(calls.find((c) => c.path.endsWith('/compact/preview'))?.body).toEqual({ scope: 'all', mode: 'merge' })
    expect(within(card).getByText(/Nothing is changed yet\. About 100 tokens now, 83 tokens after/)).toBeInTheDocument()
    // What each is now, and what it becomes.
    expect(changes).toHaveTextContent('Uses Podman to deploy.')
    expect(changes).toHaveTextContent('Deploys with Podman, always.')
    await userEvent.click(within(changes).getByRole('checkbox', { name: /never read in six months/ }))
    await userEvent.click(within(card).getByRole('button', { name: 'Make 1 change' }))
    await waitFor(() => expect(calls.find((c) => c.path.endsWith('/compact/apply'))?.body).toEqual({ previewId: 'pv1', only: [0] }))

    const list = await within(card).findByRole('list', { name: 'Compactions done' })
    expect(list).toHaveTextContent('1 change, 12 tokens saved')
    await userEvent.click(within(list).getByRole('button', { name: /^Undo the compaction/ }))
    await waitFor(() => expect(calls.find((c) => c.path.endsWith('/compact/undo'))?.body).toEqual({ backupId: 'b1' }))
    expect(await within(card).findByText('Undone')).toBeInTheDocument()
  })

  it('says when there is nothing to do, and is off while memory is', async () => {
    fakeApi(member, {
      'GET /api/account/memories': () => ({ json: view }),
      'GET /api/account/memories/compact': () => ({ json: { compactions: [] } }),
      'POST /api/account/memories/compact/preview': () => ({ json: { ...plan, changes: [] } }),
    })
    const { unmount } = renderApp('/memory')
    await userEvent.click(await screen.findByRole('button', { name: 'Preview' }))
    expect(await screen.findByText('Nothing to compact.')).toBeInTheDocument()
    unmount()
    fakeApi(member, { 'GET /api/account/memories': () => ({ json: { ...view, on: false } }), 'GET /api/account/memories/compact': () => ({ json: { compactions: [] } }) })
    renderApp('/memory')
    expect(await screen.findByRole('button', { name: 'Preview' })).toBeDisabled()
  })

  it('an admin compacts what is the company\'s, and sees of people\'s only how many', async () => {
    const totals = { people: 1, applied: 3, undone: 1, changes: 9, savedTokens: 1200 }
    const calls = fakeApi({ ...admin, isAdmin: false, permissions: ['sharing.skills'] }, {
      'GET /api/skills': () => ({ json: { skills: [], groups: [], changes: [] } }),
      'GET /api/admin/skills/compact': () => ({ json: { compactions: [] } }),
      'GET /api/admin/skills/compact/totals': () => ({ json: totals }),
    })
    renderApp('/admin/memory')
    expect(await screen.findByText(/9 changes by 1 person, 1 of 3 undone, 1,200 tokens saved/)).toBeInTheDocument()
    expect(screen.getByRole('region', { name: "The company's skills" })).toBeInTheDocument()
    // Without knowledge.manage, the notes are neither shown nor asked for.
    expect(screen.queryByRole('region', { name: "The company's notes" })).not.toBeInTheDocument()
    expect(calls.some((c) => c.path.startsWith('/api/admin/memories'))).toBe(false)
  })
})
