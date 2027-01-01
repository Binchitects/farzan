// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { fakeApi, member, renderApp } from '@/test/utils'

const sha = 'd'.repeat(40)
const rules = [
  { metric: 'programming', name: 'Programming', unit: '1 to 5', rule: 'The mean of judgements.' },
  { metric: 'knowledge:', name: 'Knowledge', unit: '1 to 5', rule: 'What changes show.' },
  { metric: 'language:', name: 'Language', unit: 'commits', rule: 'Commits of it.' },
  { metric: 'tests', name: 'With tests', unit: '%', rule: 'Those with tests.' },
  { metric: 'code-arena', name: 'Code Arena', unit: 'days', rule: 'Days of it.' },
]
const metric = (name: string, value: number, text: string, over: object = {}) => ({ metric: name, window: 90, value, at: '2026-11-30T00:00:00Z', basis: { text, evidence: 3, commits: [sha], judgements: [], ...over } })
const ana = {
  id: 'a', name: 'Ana',
  metrics: [
    metric('programming', 3.5, 'correctness 5, tests 2: a model\'s judgement of 3 commits in 1 change report', { judgements: [{ name: 'tests', score: 2, why: 'The rounding has no test.', commits: [sha], run: 'r1' }] }),
    metric('knowledge:security', 4, 'A model\'s judgement of 2 commits in 1 change report'),
    metric('language:C#', 3, '3 of their 3 commits in change reports'),
    metric('tests', 33.3, '1 of 3 commits that change code change tests too'),
  ],
}
const bo = { id: 'b', name: 'Bo', metrics: [metric('language:C#', 1, '1 of their 1 commit in change reports'), metric('code-arena', 1, '1 day with an answer to Code Arena in the ledger')] }
const everyone = { window: 90, windows: [30, 90, 365], rules, people: [ana, bo] }
const board = { 'GET /api/arena/leaderboard': () => ({ json: { public: true, board: { votes: 0, people: 0, models: [] } } }), 'GET /api/arena/people': () => ({ json: { week: null, me: 'x', people: [] } }) }
const reviewsAdmin = { ...member, permissions: ['reviews.admin', 'scorecard.read'] }

describe('people by their code', () => {
  it('shows each number with its basis, a dash where nothing was measured, and lists people by name', async () => {
    const calls = fakeApi(reviewsAdmin, { ...board, 'GET /api/arena/people/metrics': () => ({ json: everyone }) })
    renderApp('/leaderboard')
    const rows = within(await screen.findByRole('table', { name: 'People by their code' })).getAllByRole('row')
    expect(rows[1]).toHaveTextContent('Ana3.5securityC#33%–')
    expect(rows[2]).toHaveTextContent('Bo–C#–1')
    expect(within(rows[1]!).getByText('3.5')).toHaveAttribute('title', expect.stringContaining('3 commits in 1 change report'))
    const list = screen.getByRole('list', { name: "Ana's metrics" })
    expect(list).toHaveTextContent('Knowledge: security4.0 of 5')
    expect(list).toHaveTextContent('tests 2: The rounding has no test. dddddddddddd')
    expect(screen.getByRole('list', { name: "Bo's metrics" })).toHaveTextContent('Language: C#1 commit')
    await userEvent.click(screen.getByRole('radio', { name: '30 days' }))
    await waitFor(() => expect(calls.filter((c) => c.path.startsWith('/api/arena/people/metrics'))).toHaveLength(2))
  })

  it('is neither shown to nor asked for by who is no reviews admin', async () => {
    const calls = fakeApi(member, board)
    renderApp('/leaderboard')
    expect(await screen.findByText('No votes yet')).toBeInTheDocument()
    expect(screen.queryByText('People by their code')).not.toBeInTheDocument()
    expect(calls.some((c) => c.path.startsWith('/api/arena/people/metrics'))).toBe(false)
  })

  it('says on the scorecard what one person alone knows, first', async () => {
    fakeApi(reviewsAdmin, {
      'GET /api/admin/scorecard': () => ({ json: { weeks: [], card: null, groups: [], domains: [], trend: [] } }),
      'GET /api/arena/people/metrics': () => ({ json: { ...everyone, window: 365 } }),
    })
    renderApp('/admin/scorecard')
    const rows = within(await screen.findByRole('table', { name: 'Who knows the code' })).getAllByRole('row')
    expect(rows[1]).toHaveTextContent('securityKnowledge1Anaalone')
    expect(rows[2]).toHaveTextContent('C#Language2AnaBo')
  })
})

describe('your code metrics', () => {
  it('shows one\'s own over a window and turns them off', async () => {
    let on = true
    const calls = fakeApi(member, {
      'GET /api/account/code-metrics': () => ({ json: { available: true, on, restricted: false, windows: [30, 90, 365], rules, metrics: on ? ana.metrics : [] } }),
      'PUT /api/account/code-metrics': () => {
        on = false
        return { status: 204 }
      },
    })
    renderApp('/account')
    expect(await screen.findByRole('list', { name: 'Your code metrics' })).toHaveTextContent('With tests33%')
    await userEvent.click(screen.getByRole('switch', { name: 'Judge and measure my changes' }))
    await waitFor(() => expect(screen.queryByRole('list', { name: 'Your code metrics' })).not.toBeInTheDocument())
    expect(calls.find((c) => c.method === 'PUT' && c.path === '/api/account/code-metrics')?.body).toEqual({ on: false })
    expect(screen.getByRole('switch', { name: 'Judge and measure my changes' })).not.toBeChecked()
  })

  it('is not there where change reports are turned off', async () => {
    const calls = fakeApi(member, {
      'GET /api/account/code-metrics': () => ({ json: { available: false, on: true, restricted: false, windows: [30], rules, metrics: [] } }),
      'GET /api/pulse': () => ({ json: { week: '2026-12-07', answer: null } }),
    })
    renderApp('/account')
    await screen.findByText("This week's pulse")
    await waitFor(() => expect(calls.some((c) => c.path === '/api/account/code-metrics')).toBe(true))
    expect(screen.queryByText('Your code metrics')).not.toBeInTheDocument()
  })
})
