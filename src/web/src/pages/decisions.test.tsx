// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, member, renderApp } from '@/test/utils'
import type { Decision, DecisionLog } from '@/lib/decisions'

const item = (over: Partial<Decision>): Decision => ({
  id: 'd1', text: '', scope: 'person', proposed: false, source: 'typed', sourceId: null, sourceTitle: null, link: null, at: '2026-12-01T10:00:00Z', mine: true, ...over,
})

describe('the decisions page', () => {
  it('lists the log, confirms a draft from a meeting and logs a new decision', async () => {
    let log: DecisionLog = {
      on: true, keepsCompany: false, maxChars: 500,
      decisions: [
        item({ id: 'd1', text: 'Ship on Tuesdays.', source: 'meeting', sourceId: 'm1', sourceTitle: 'Planning', link: '/meetings/m1', proposed: true }),
        item({ id: 'd2', text: 'We use Postgres for the ledger. Why: it needs transactions.' }),
        item({ id: 'd3', text: 'Support answers within a day.', scope: 'company', mine: false }),
      ],
    }
    const calls = fakeApi(member, {
      'GET /api/decisions': () => ({ json: log }),
      'POST /api/decisions/d1/confirm': () => {
        log = { ...log, decisions: log.decisions.map((d) => (d.id === 'd1' ? { ...d, proposed: false } : d)) }
        return { json: { id: 'd1' } }
      },
      'POST /api/decisions': () => ({ json: { id: 'd4', text: 'Use Podman.' } }),
    })
    renderApp('/decisions')
    const drafts = await screen.findByRole('list', { name: 'Drafted decisions' })
    const draft = within(drafts).getByRole('listitem', { name: 'Ship on Tuesdays.' })
    expect(within(draft).getByRole('link', { name: /from a meeting: Planning/ })).toHaveAttribute('href', '/meetings/m1')
    const kept = screen.getByRole('list', { name: 'Decisions' })
    expect(within(kept).getByRole('listitem', { name: /We use Postgres/ })).toBeInTheDocument()
    expect(within(kept).getByText("The company's")).toBeInTheDocument()
    // Only someone who keeps the company's knowledge may share.
    expect(screen.queryByRole('button', { name: /Share with the company/ })).not.toBeInTheDocument()

    await userEvent.click(within(draft).getByRole('button', { name: 'Confirm' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.path === '/api/decisions/d1/confirm')).toBe(true))
    await waitFor(() => expect(screen.queryByRole('list', { name: 'Drafted decisions' })).not.toBeInTheDocument())

    await userEvent.type(screen.getByRole('textbox', { name: 'Decision' }), 'Use Podman')
    await userEvent.type(screen.getByRole('textbox', { name: 'Why' }), 'rootless')
    await userEvent.click(screen.getByRole('button', { name: /Log decision/ }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST' && c.path === '/api/decisions')?.body).toEqual({ decision: 'Use Podman', why: 'rootless' }))
  })

  it('offers sharing with the company to those who keep it', async () => {
    fakeApi(admin, { 'GET /api/decisions': () => ({ json: { on: true, keepsCompany: true, maxChars: 500, decisions: [item({ id: 'd2', text: 'Use Podman.' })] } satisfies DecisionLog }) })
    renderApp('/decisions')
    expect(await screen.findByRole('button', { name: 'Share with the company: Use Podman.' })).toBeInTheDocument()
  })
})
