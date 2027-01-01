// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'

const domains = [
  { key: 'adoption', name: 'Adoption', description: '' },
  { key: 'safety', name: 'Quality and safety', description: '' },
]
const kpi = (key: string, domain: string, name: string, over: object = {}) => ({
  key, domain, name, unit: '%', description: '', source: 'measured', value: 90, sample: 10, floor: 20, target: 80, weight: 1, score: 100, band: 'on_track', enteredBy: null, advice: null, ...over,
})
const card = {
  week: '2026-11-30', preview: false, measuredAt: '2026-12-07T01:00:00Z', onTrack: 75, atRisk: 50,
  score: {
    score: 68, band: 'off_track', covered: 0.5,
    domains: [
      { domain: 'adoption', score: 36, band: 'off_track', covered: 1, gates: [] },
      { domain: 'safety', score: 100, band: 'off_track', covered: 0.5, gates: ['Critical incident: A leaked key'] },
    ],
  },
  kpis: [
    kpi('active_people', 'adoption', 'People active', { value: 41, score: 36, band: 'off_track', advice: 'Show each team one use.' }),
    kpi('guardrail_pass', 'safety', 'Guardrail tests passed'),
    kpi('answers_liked', 'safety', 'Answers rated good', { value: null, score: null, band: 'no_data', sample: null }),
  ],
}
const view = { weeks: ['2026-11-30', '2026-11-23'], groups: [], domains, card, history: [{ week: '2026-11-23', score: 60, band: 'at_risk', domains: {} }, { week: '2026-11-30', score: 68, band: 'off_track', domains: {} }] }

describe('scorecard', () => {
  it('shows the score, what forces it off track, what to do, and what was not measured', async () => {
    fakeApi(admin, { 'GET /api/admin/scorecard': () => ({ json: view }), 'GET /api/arena/people/metrics': () => ({ status: 403, json: { error: 'Change reports are turned off here.' } }) })
    renderApp('/admin/scorecard')
    expect(await screen.findByLabelText('Score')).toHaveTextContent('68')
    expect(screen.getByRole('alert')).toHaveTextContent('Critical incident: A leaked key')
    const actions = screen.getByRole('list', { name: 'Actions' })
    expect(actions).toHaveTextContent('People active: 41%')
    expect(actions).toHaveTextContent('Show each team one use.')
    expect(screen.getByText('Not measured, so left out: Answers rated good.')).toBeInTheDocument()
    expect(screen.getByRole('img', { name: 'Score over the weeks: 60, 68' })).toBeInTheDocument()

    await userEvent.click(screen.getByRole('radio', { name: 'Adoption' }))
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    expect(within(screen.getByRole('table', { name: 'KPIs' })).queryByText('Guardrail tests passed')).not.toBeInTheDocument()
  })

  it('offers the measured week it shows as slides and a workbook', async () => {
    fakeApi(admin, { 'GET /api/admin/scorecard': () => ({ json: view }) })
    renderApp('/admin/scorecard')
    const week = view.card.week
    expect(await screen.findByRole('link', { name: 'Slides' })).toHaveAttribute('href', `/api/admin/scorecard/export?format=pptx&week=${week}`)
    expect(screen.getByRole('link', { name: 'Workbook' })).toHaveAttribute('href', `/api/admin/scorecard/export?format=xlsx&week=${week}`)
  })

  it('adds a KPI of the company\'s own and types its number', async () => {
    const config = {
      onTrack: 75, atRisk: 50, groups: [], allGroups: [], domains: domains.map((d) => ({ ...d, weight: 20 })),
      kpis: [{ key: 'training_done', domain: 'adoption', name: 'AI training done', unit: '%', description: '', source: 'entered', floor: 20, target: 90, weight: 1, companyOnly: false, custom: false, changed: false, off: false }],
    }
    const calls = fakeApi(admin, {
      'GET /api/admin/scorecard': () => ({ json: view }),
      'GET /api/admin/scorecard/config': () => ({ json: config }),
      'GET /api/admin/scorecard/skills': () => ({ json: { settings: { windowDays: 90, dayCap: 4, fullPoints: 30, best: 5, levels: [{ name: 'Starting', from: 0 }], off: [] }, skills: [] } }),
      'PUT /api/admin/scorecard/kpis/tickets_closed': () => ({ status: 204 }),
      'PUT /api/admin/scorecard/values': () => ({ status: 204 }),
    })
    renderApp('/admin/scorecard')
    await userEvent.click(await screen.findByRole('radio', { name: 'Settings' }))
    await userEvent.click(await screen.findByRole('button', { name: /Add a KPI/ }))
    const dialog = await screen.findByRole('dialog', { name: 'A KPI of your own' })
    await userEvent.type(within(dialog).getByLabelText('Name'), 'Tickets closed')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT' && c.path.endsWith('/kpis/tickets_closed'))?.body).toEqual({
      floor: 0, target: 100, weight: 1, off: false, name: 'Tickets closed', domain: 'adoption', unit: '', description: '',
    }))

    const form = screen.getByRole('form', { name: 'Type a number' })
    await userEvent.type(within(form).getByLabelText('Week (its Monday)'), '2026-11-30')
    await userEvent.type(within(form).getByLabelText('Value'), '45')
    await userEvent.click(within(form).getByRole('button', { name: 'Keep the number' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT' && c.path === '/api/admin/scorecard/values')?.body).toEqual({
      week: '2026-11-30', group: null, kpi: 'training_done', value: 45,
    }))
  })
})
