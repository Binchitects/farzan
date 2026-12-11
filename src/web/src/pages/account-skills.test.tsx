// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { fakeApi, member, renderApp } from '@/test/utils'

const skills = {
  scored: true, windowDays: 90, best: 5, dayCap: 4,
  levels: [{ name: 'Starting', from: 0 }, { name: 'Regular', from: 20 }, { name: 'Practised', from: 40 }],
  skills: [{ key: 'research', name: 'Research', description: 'Searching the web.', next: 'Ask a question that needs sources.' }],
  mine: {
    now: { score: 24, level: 'Regular', skills: [{ key: 'research', score: 70, days: 18 }] },
    since: '2026-11-30',
    moved: [{ key: 'research', change: 5, days: 1 }],
    history: [{ week: '2026-11-23', score: 20, level: 'Regular' }, { week: '2026-11-30', score: 23, level: 'Regular' }],
  },
}

describe('your skills and the pulse', () => {
  it('says what is counted, then the score, what moved and what is next', async () => {
    fakeApi(member, { 'GET /api/account/skills': () => ({ json: skills }) })
    renderApp('/account')
    expect(await screen.findByLabelText('Your score')).toHaveTextContent('24')
    expect(screen.getByText(/which kinds of work, on how many days. Not from what you wrote/)).toBeInTheDocument()
    const list = screen.getByRole('list', { name: 'Skills' })
    expect(list).toHaveTextContent('Research')
    expect(list).toHaveTextContent('+5')
    expect(list).toHaveTextContent('Next: Ask a question that needs sources.')
    expect(screen.getByText('Practised from 40')).toBeInTheDocument()
  })

  it('sends both answers of the week', async () => {
    const calls = fakeApi(member, {
      'GET /api/pulse': () => ({ json: { week: '2026-12-07', answer: null } }),
      'PUT /api/pulse': () => ({ status: 204 }),
    })
    renderApp('/account')
    const send = await screen.findByRole('button', { name: 'Send' })
    expect(send).toBeDisabled()
    await userEvent.click(within(screen.getByLabelText('Are you satisfied with Arena?')).getByRole('radio', { name: '4' }))
    await userEvent.click(within(screen.getByLabelText('Did it help you get work done?')).getByRole('radio', { name: '5' }))
    await userEvent.click(send)
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT' && c.path === '/api/pulse')?.body).toEqual({ satisfaction: 4, helped: 5 }))
  })
})

describe('people on the leaderboard', () => {
  it('ranks them under the models and says which one is you', async () => {
    fakeApi(member, {
      'GET /api/arena/leaderboard': () => ({ json: { public: true, board: { votes: 0, people: 0, models: [] } } }),
      'GET /api/arena/people': () => ({
        json: { week: '2026-11-30', me: 'b', people: [{ id: 'a', name: 'Ana', score: 61.4, level: 'Advanced', topSkill: 'Research' }, { id: 'b', name: 'Bo', score: 20, level: 'Regular', topSkill: null }] },
      }),
    })
    renderApp('/leaderboard')
    const table = await screen.findByRole('table', { name: 'People' })
    const rows = within(table).getAllByRole('row')
    expect(rows[1]).toHaveTextContent('Ana')
    expect(rows[1]).toHaveTextContent('61')
    expect(rows[2]).toHaveTextContent('Bo')
    expect(rows[2]).toHaveTextContent('You')
  })
})
