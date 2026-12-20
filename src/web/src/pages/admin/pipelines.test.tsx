// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'

const spec = {
  questions: { severity: { type: 'choice', instructions: 'How serious?', criteria: ['routine', 'serious'] } },
  rules: [], flagWhen: { severity: ['serious'] }, routeAt: 0.85, sample: 0.001, retainDays: 30, mostQueued: 200000,
  mostRunsPerHour: 6, reportEveryHours: 24, reportEmails: [], reportWebhook: null,
}
const pipeline = { id: 'p1', name: 'Sign-ins', enabled: true, problem: null, createdAt: '2026-12-20T08:00:00Z', nextReportAt: null, hasToken: false, queued: 0, spec }
const figures = { events: 6, eventsBefore: 0, flagged: 2, unsure: 1, dropped: 0, rules: [], tags: { severity: [{ value: 'serious', n: 2 }] }, hosts: [], users: [], shapes: [], newShapes: [] }
const event = { id: 7, status: 'unsure', at: '2026-12-20T08:00:00Z', host: 'web1', user: 'eve', text: 'odd thing', decision: { tags: { severity: 'routine' }, sure: { severity: 0.6 }, rules: [], source: 'model' } }

describe('pipelines', () => {
  it('one is made with its question and what flags it', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/pipelines': () => ({ json: [] }),
      'GET /api/studio': () => ({ json: [] }),
      'POST /api/admin/pipelines': () => ({ json: pipeline }),
    })
    renderApp('/admin/pipelines')
    await userEvent.click(await screen.findByRole('button', { name: 'New pipeline' }))
    const dialog = await screen.findByRole('dialog', { name: 'New pipeline' })
    await userEvent.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Sign-ins')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Create' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST' && c.path === '/api/admin/pipelines')?.body).toMatchObject({
      name: 'Sign-ins',
      spec: { questions: { severity: { type: 'choice', criteria: ['routine', 'suspicious', 'serious'] } }, flagWhen: { severity: ['serious'] }, reportEveryHours: 24, workflowId: null },
    }))
  })

  it('shows what was counted, and a person answers an unsure event', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/pipelines/p1': () => ({ json: pipeline }),
      'GET /api/admin/pipelines/p1/figures': () => ({ json: figures }),
      'GET /api/admin/pipelines/p1/events': () => ({ json: [event] }),
      'GET /api/admin/pipelines/p1/reports': () => ({ json: [] }),
      'GET /api/admin/pipelines/p1/notes': () => ({ json: [] }),
      'POST /api/admin/pipelines/p1/events/7/review': () => ({ json: { warning: null } }),
    })
    renderApp('/admin/pipelines/p1')
    expect(await screen.findByRole('heading', { name: 'Sign-ins' })).toBeInTheDocument()
    await userEvent.type(await screen.findByRole('textbox', { name: 'Why, for e7' }), 'nightly job')
    await userEvent.click(screen.getByRole('button', { name: 'severity: serious' }))
    await waitFor(() => expect(calls.find((c) => c.path === '/api/admin/pipelines/p1/events/7/review')?.body).toEqual({ flag: true, answers: { severity: 'serious' }, note: 'nightly job' }))
  })

  it('is taught from a file whose lines all have one answer', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/pipelines/p1': () => ({ json: pipeline }),
      'GET /api/admin/pipelines/p1/figures': () => ({ json: figures }),
      'GET /api/admin/pipelines/p1/events': () => ({ json: [] }),
      'GET /api/admin/pipelines/p1/reports': () => ({ json: [] }),
      'GET /api/admin/pipelines/p1/notes': () => ({ json: [] }),
      'POST /api/admin/pipelines/p1/examples': () => ({ json: { taught: 2 } }),
    })
    renderApp('/admin/pipelines/p1')
    await userEvent.click(await screen.findByRole('button', { name: 'Teach' }))
    const dialog = await screen.findByRole('dialog', { name: 'Teach from examples' })
    await userEvent.upload(within(dialog).getByLabelText('Examples'), new File(['bad one\nbad two\n'], 'attacks.log'))
    await userEvent.click(within(dialog).getByRole('combobox'))
    await userEvent.click(await screen.findByRole('option', { name: 'serious' }))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Teach' }))
    await waitFor(() => expect(calls.map((c) => c.path)).toContain(`/api/admin/pipelines/p1/examples?answers=${encodeURIComponent('{"severity":"serious"}')}`))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
  })
})
