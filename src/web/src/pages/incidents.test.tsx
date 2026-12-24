// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, member, renderApp } from '@/test/utils'
import type { Incident, IncidentLog } from '@/lib/incidents'

const item = (over: Partial<Incident>): Incident => ({
  id: 'i1', title: '', severity: 'sev3', status: 'open', services: '', symptoms: '', cause: '', fix: '', timeline: '', source: 'typed', sourceRef: null,
  startedAt: '2026-12-01T10:00:00Z', resolvedAt: null, scope: 'person', postmortemState: 'none', postmortem: '', signedAt: null, mine: true, ...over,
})

const base = (incidents: Incident[], keepsCompany = false): IncidentLog => ({ keepsCompany, severities: ['sev1', 'sev2', 'sev3', 'sev4'], statuses: ['open', 'mitigated', 'resolved'], incidents })

describe('the incidents page', () => {
  it('finds similar incidents from an alert and marks a draft postmortem as not signed', async () => {
    const calls = fakeApi(member, {
      'GET /api/incidents': () => ({ json: base([item({ id: 'i1', title: 'Checkout timeouts', cause: 'Pool exhausted' })]) }),
      'POST /api/incidents/similar': () => ({ json: { similar: [item({ id: 'i9', title: 'Older checkout slowness', cause: 'Pool too small', postmortemState: 'draft', mine: false })] } }),
    })
    renderApp('/incidents')
    await userEvent.type(await screen.findByRole('textbox', { name: 'Alert or ticket' }), 'HighLatency checkout')
    await userEvent.click(screen.getByRole('button', { name: /Find similar incidents/ }))
    const similar = await screen.findByRole('list', { name: 'Similar incidents' })
    const found = within(similar).getByRole('listitem', { name: 'Older checkout slowness' })
    expect(within(found).getByText(/Postmortem: draft, not signed/)).toBeInTheDocument()
    expect(within(found).getByText(/Pool too small/)).toBeInTheDocument()
    expect(calls.find((c) => c.path === '/api/incidents/similar')?.body).toEqual({ text: 'HighLatency checkout' })
  })

  it('finds similar incidents from a ticket link alone', async () => {
    const calls = fakeApi(member, {
      'GET /api/incidents': () => ({ json: base([]) }),
      'POST /api/incidents/similar': () => ({ json: { ticket: '#12 Decoder drops frames', similar: [item({ id: 'i9', title: 'Frames dropped', mine: false })] } }),
    })
    renderApp('/incidents')
    await userEvent.type(await screen.findByRole('textbox', { name: 'Ticket link' }), 'https://gitlab.test/g/a/-/issues/12')
    await userEvent.click(screen.getByRole('button', { name: /Find similar incidents/ }))
    expect(await screen.findByRole('listitem', { name: 'Frames dropped' })).toBeInTheDocument()
    expect(calls.find((c) => c.path === '/api/incidents/similar')?.body).toEqual({ link: 'https://gitlab.test/g/a/-/issues/12' })
  })

  it('drafts a postmortem, and signing waits until the incident is resolved', async () => {
    let log = base([item({ id: 'i1', title: 'Checkout timeouts' })])
    const calls = fakeApi(member, {
      'GET /api/incidents': () => ({ json: log }),
      'POST /api/incidents/i1/postmortem/draft': () => {
        log = base([item({ id: 'i1', title: 'Checkout timeouts', postmortemState: 'draft', postmortem: '## Summary\nCheckout timeouts' })])
        return { json: log.incidents[0] }
      },
      'PUT /api/incidents/i1': () => {
        log = base([item({ id: 'i1', title: 'Checkout timeouts', status: 'resolved', postmortemState: 'draft', postmortem: '## Summary\nCheckout timeouts' })])
        return { json: log.incidents[0] }
      },
      'POST /api/incidents/i1/postmortem/sign': () => ({ json: item({ postmortemState: 'signed' }) }),
    })
    renderApp('/incidents')
    await userEvent.click(await screen.findByRole('button', { name: 'Draft the postmortem: Checkout timeouts' }))
    const text = await screen.findByRole('textbox', { name: 'Postmortem: Checkout timeouts' })
    expect(text).toHaveValue('## Summary\nCheckout timeouts')
    expect(screen.getByRole('button', { name: 'Sign the postmortem: Checkout timeouts' })).toBeDisabled()
    await userEvent.click(screen.getByRole('button', { name: 'Mark resolved: Checkout timeouts' }))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Sign the postmortem: Checkout timeouts' })).toBeEnabled())
    await userEvent.click(screen.getByRole('button', { name: 'Sign the postmortem: Checkout timeouts' }))
    await waitFor(() => expect(calls.some((c) => c.path === '/api/incidents/i1/postmortem/sign')).toBe(true))
    expect(calls.find((c) => c.method === 'PUT')?.body).toEqual({ status: 'resolved' })
  })

  it('offers sharing a signed postmortem only to those who keep the company knowledge', async () => {
    const signed = item({ id: 'i2', title: 'Search stale', status: 'resolved', postmortemState: 'signed', postmortem: 'x' })
    fakeApi(member, { 'GET /api/incidents': () => ({ json: base([signed]) }) })
    const { unmount } = renderApp('/incidents')
    await screen.findByRole('listitem', { name: 'Search stale' })
    expect(screen.queryByRole('button', { name: /Share with the company/ })).not.toBeInTheDocument()
    unmount()
    fakeApi(admin, { 'GET /api/incidents': () => ({ json: base([signed], true) }) })
    renderApp('/incidents')
    expect(await screen.findByRole('button', { name: 'Share with the company: Search stale' })).toBeInTheDocument()
  })

  it('starts the log form from a security incident it was sent from', async () => {
    fakeApi(member, { 'GET /api/incidents': () => ({ json: base([]) }) })
    renderApp('/incidents', { state: { title: 'Phishing wave', symptoms: 'Many reports', severity: 'sev2', sourceRef: 'Security incident 1' } })
    expect(await screen.findByRole('textbox', { name: 'Title' })).toHaveValue('Phishing wave')
    expect(screen.getByRole('combobox', { name: 'Severity' })).toHaveValue('sev2')
    expect(screen.getByRole('textbox', { name: 'Ticket' })).toHaveValue('Security incident 1')
  })
})
