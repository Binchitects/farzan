// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { productName } from '@/lib/brand'
import { admin, fakeApi, member, renderApp } from '@/test/utils'

const everyone = { audience: 'Everyone', groups: [] }
// A year ahead, so that no test run finds it past: shown with its date.
const opens = `${new Date().getFullYear() + 1}-06-07T06:00:00Z`
const schedule = {
  id: 's1', name: 'Office', enabled: true, scope: 'model', models: ['tiny-b'], timeZone: null,
  windows: [{ days: [1, 2, 3, 4, 5], start: '08:00', end: '18:00' }, { days: [5], start: '22:00', end: '06:00' }],
  holidays: ['2027-12-25'], prewarmMinutes: 0, finishMinutes: 0, loadAtOpen: true, state: 'closed', opensAt: opens, closesAt: null,
}
const known = [
  { name: 'tiny-b', source: 'engine', blockedOnly: false, neededFor: null },
  { name: 'far-model', source: 'remote', blockedOnly: true, neededFor: null },
  { name: 'Embed', source: 'app', blockedOnly: false, neededFor: 'search and indexing' },
]
const closed = { state: 'closed', schedule: 'Office', time_zone: 'Europe/Berlin', windows: 'Mon-Fri 08:00-18:00', opens_at: opens, closes_at: null, blocked_only: false }

function app(schedules: object[], hours: object | null = null, me = admin) {
  return fakeApi(me, {
    'GET /api/admin/models': () => ({
      json: {
        engine: { enabled: true, error: null, checkedAt: null, kept: [], pinned: [], max: 2, hours: null, onRequest: true, loaded: [], loading: [], unloading: [], gpus: [], plan: null },
        small: null,
        models: [{ name: 'tiny-b', source: 'local', mode: 'chat', file: 'tiny.gguf', status: 'unloaded', vision: false, access: everyone, kept: true, keptNow: false, hours }],
      },
    }),
    'GET /api/admin/working-hours': () => ({ json: { timeZone: 'Europe/Berlin', problem: null, now: new Date().toISOString(), schedules, models: known } }),
    'POST /api/admin/working-hours': () => ({ status: 201, json: {} }),
    'PATCH /api/admin/working-hours/s1': () => ({ json: {} }),
  })
}

const region = () => screen.findByRole('region', { name: 'Working hours' })

describe('admin models: working hours', () => {
  it('lists each schedule with its hours, its state and when it opens, and a closed model cannot be loaded', async () => {
    app([schedule], closed)
    renderApp('/admin/models')
    const row = await within(await region()).findByRole('listitem')
    expect(row).toHaveTextContent(/Closed until \w{3} \d{4}-06-07 08:00/)
    expect(row).toHaveTextContent('tiny-b · Mon–Fri 08:00–18:00; Fri 22:00–06:00 (next day) · Europe/Berlin · closed on 1 holiday')
    // No exception is on: none is mentioned.
    expect(row).not.toHaveTextContent(/before opening|after closing/)
    const card = screen.getByRole('heading', { name: 'tiny-b' }).closest('section')!
    expect(within(card).getByText('Its requests are refused, and nothing loads it.')).toBeInTheDocument()
    expect(within(card).getByRole('button', { name: 'Load' })).toBeDisabled()
    expect(within(card).getByRole('button', { name: 'Load' })).toHaveAttribute('title', 'Outside its working hours: change them to load it now')
  })

  it('adds hours for a group, strict unless an exception is set, and warns of what waits and what stays loaded', async () => {
    const calls = app([])
    renderApp('/admin/models')
    const card = await region()
    await waitFor(() => expect(within(card).getByRole('button', { name: 'Add working hours' })).toBeEnabled())
    await userEvent.click(within(card).getByRole('button', { name: 'Add working hours' }))
    const dialog = await screen.findByRole('dialog', { name: 'Add working hours' })
    await userEvent.type(within(dialog).getByRole('textbox', { name: 'Name' }), 'Nights')
    await userEvent.click(within(dialog).getByRole('combobox', { name: 'For' }))
    await userEvent.click(await screen.findByRole('option', { name: 'A group of models' }))
    // Nothing chosen: nothing to add.
    expect(within(dialog).getByRole('button', { name: 'Add' })).toBeDisabled()
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'far-model' }))
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Embed' }))
    expect(within(dialog).getByText(`${productName} itself needs some of these models`)).toBeInTheDocument()
    expect(within(dialog).getByText(/this waits: search and indexing/)).toBeInTheDocument()
    expect(within(dialog).getByText(/cannot unload far-model/)).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add a window' }))
    expect(within(dialog).getByRole('group', { name: 'Window 2' })).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Remove window 1' }))
    await userEvent.type(within(dialog).getByRole('textbox', { name: 'Holidays' }), '2027-12-25, 2027-12-26')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(calls.find((c) => c.method === 'POST')?.body ?? null).toEqual({
      name: 'Nights', enabled: true, scope: 'group', models: ['far-model', 'Embed'], timeZone: '',
      windows: [{ days: [1, 2, 3, 4, 5], start: '08:00', end: '18:00' }], holidays: ['2027-12-25', '2027-12-26'],
      prewarmMinutes: 0, finishMinutes: 0, loadAtOpen: true,
    })
  })

  it('turns a schedule off, and says its exceptions', async () => {
    const calls = app([{ ...schedule, prewarmMinutes: 15, finishMinutes: 5 }])
    renderApp('/admin/models')
    const row = await within(await region()).findByRole('listitem')
    expect(row).toHaveTextContent('loads 15 min before opening · up to 5 min after closing to finish answers')
    await userEvent.click(within(row).getByRole('switch', { name: 'Office on' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PATCH')?.body).toEqual({ enabled: false }))
  })

  it('shows the hours to who may not change them, without the controls', async () => {
    app([schedule], null, { ...member, permissions: ['models.read'] } as typeof member)
    renderApp('/admin/models')
    const card = await region()
    await within(card).findByRole('listitem')
    expect(within(card).queryByRole('button')).not.toBeInTheDocument()
    expect(within(card).queryByRole('switch')).not.toBeInTheDocument()
  })
})
