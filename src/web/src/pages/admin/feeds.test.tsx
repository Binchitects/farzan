// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'
import type { FeedRow } from './feed-api'

const feed: FeedRow = {
  id: 'f1', name: 'Firewall', kind: 'push', enabled: true, spec: { format: 'lines' }, targets: ['p1'], hasSecret: false, hasToken: true, cursor: null,
  nextRunAt: null, lastRunAt: null, lastError: 'p1 is off', lastLines: 3, totalLines: 40, createdAt: '2026-12-21T00:00:00Z',
}
const pipelines = [{ pipeline: { id: 'p1', name: 'Sign-ins', enabled: true, queued: 0, problem: null, spec: {} }, events: 0, flagged: 0 }]

describe('feeds', () => {
  it('are listed with the pipelines they feed, and a token is made for a pushed one', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/feeds': () => ({ json: [feed] }),
      'GET /api/admin/pipelines': () => ({ json: pipelines }),
      'POST /api/admin/feeds/f1/token': () => ({ json: { token: 'fdt-abc' } }),
    })
    renderApp('/admin/feeds')
    expect(await screen.findByText('Firewall')).toBeInTheDocument()
    expect(await screen.findByText(/Pipelines: Sign-ins/)).toBeInTheDocument()
    expect(screen.getByText('p1 is off')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /New token/ }))
    expect(await screen.findByText(/fdt-abc/)).toBeInTheDocument()
    expect(calls.some((c) => c.method === 'POST' && c.path === '/api/admin/feeds/f1/token')).toBe(true)
  })

  it('one is made with its pipelines chosen', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/feeds': () => ({ json: [] }),
      'GET /api/admin/pipelines': () => ({ json: pipelines }),
      'POST /api/admin/feeds': () => ({ json: feed }),
    })
    renderApp('/admin/feeds')
    await userEvent.click(await screen.findByRole('button', { name: 'New feed' }))
    const dialog = await screen.findByRole('dialog', { name: 'New feed' })
    await userEvent.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'SIEM')
    await userEvent.clear(within(dialog).getByRole('textbox', { name: 'Address' }))
    await userEvent.type(within(dialog).getByRole('textbox', { name: 'Address' }), 'https://siem.example.com/events')
    await userEvent.click(await within(dialog).findByRole('checkbox', { name: 'Sign-ins' }))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST' && c.path === '/api/admin/feeds')?.body).toMatchObject({
      name: 'SIEM', kind: 'http', targets: ['p1'], spec: { url: 'https://siem.example.com/events', everySeconds: 60 },
    }))
  })

  it('a Prometheus start fills the address and makes every read new', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/feeds': () => ({ json: [] }),
      'GET /api/admin/pipelines': () => ({ json: pipelines }),
      'POST /api/admin/feeds': () => ({ json: feed }),
    })
    renderApp('/admin/feeds')
    await userEvent.click(await screen.findByRole('button', { name: 'New feed' }))
    const dialog = await screen.findByRole('dialog', { name: 'New feed' })
    await userEvent.click(within(dialog).getByRole('button', { name: 'Prometheus' }))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST' && c.path === '/api/admin/feeds')?.body).toMatchObject({
      name: 'Prometheus', kind: 'http', spec: { method: 'GET', fresh: true, path: 'data.result', format: 'json' },
    }))
  })

  it('an Elasticsearch start sends its search as the body of a POST', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/feeds': () => ({ json: [] }),
      'GET /api/admin/pipelines': () => ({ json: pipelines }),
      'POST /api/admin/feeds': () => ({ json: feed }),
    })
    renderApp('/admin/feeds')
    await userEvent.click(await screen.findByRole('button', { name: 'New feed' }))
    const dialog = await screen.findByRole('dialog', { name: 'New feed' })
    await userEvent.click(within(dialog).getByRole('button', { name: 'Elasticsearch' }))
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST' && c.path === '/api/admin/feeds')?.body).toMatchObject({
      spec: { method: 'POST', cursorField: '_source.@timestamp', body: expect.stringContaining('{cursor}') },
    }))
  })
})
