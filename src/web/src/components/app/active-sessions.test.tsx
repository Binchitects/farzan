// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, member, renderApp } from '@/test/utils'

const row = (id: string, browser: string, system: string, current: boolean, ip: string, method = 'local') => ({
  id, current, browser, system, ip, method, createdAt: '2026-12-25T08:00:00Z', lastSeenAt: '2026-12-25T09:00:00Z', expiresAt: '2026-12-25T20:00:00Z',
})

describe('active sessions in your account', () => {
  it('lists the sessions with browser, address and method, signs one out and all the others', async () => {
    let sessions = [row('s1', 'Firefox 133', 'Linux', true, '10.0.0.5'), row('s2', 'Edge 131', 'Windows', false, '10.0.0.9', 'ldap'), row('s3', 'Safari 18', 'iOS', false, '10.0.0.12', 'sso')]
    const calls = fakeApi(member, {
      'GET /api/account/sessions': () => ({ json: { sessions } }),
      'DELETE /api/account/sessions/s2': () => {
        sessions = sessions.filter((s) => s.id !== 's2')
        return { status: 204 }
      },
      'POST /api/account/sessions/end-others': () => {
        sessions = sessions.filter((s) => s.current)
        return { json: { ended: 1 } }
      },
    })
    renderApp('/account')
    const list = await screen.findByRole('list', { name: 'Active sessions' })
    const here = within(list).getByRole('listitem', { name: 'Firefox 133 on Linux' })
    expect(within(here).getByText('This session')).toBeInTheDocument()
    expect(within(here).getByText(/10\.0\.0\.5/)).toBeInTheDocument()
    expect(within(here).getByText('Password')).toBeInTheDocument()
    expect(within(within(list).getByRole('listitem', { name: 'Edge 131 on Windows' })).getByText('Company directory')).toBeInTheDocument()
    expect(within(within(list).getByRole('listitem', { name: 'Safari 18 on iOS' })).getByText('Company sign-in')).toBeInTheDocument()

    await userEvent.click(screen.getByRole('button', { name: 'Sign out Edge 131 on Windows' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'DELETE' && c.path === '/api/account/sessions/s2')).toBe(true))
    await waitFor(() => expect(screen.queryByRole('listitem', { name: 'Edge 131 on Windows' })).not.toBeInTheDocument())

    await userEvent.click(screen.getByRole('button', { name: /Sign out all other sessions/ }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.path === '/api/account/sessions/end-others')).toBe(true))
    await waitFor(() => expect(screen.queryByRole('listitem', { name: 'Safari 18 on iOS' })).not.toBeInTheDocument())
    expect(screen.queryByRole('button', { name: /Sign out all other sessions/ })).not.toBeInTheDocument()
  })
})

describe('logged-on users', () => {
  const people = [
    { userId: 'u1', userName: 'kim', displayName: 'Kim Lee', email: 'kim@example.test', source: 'local', disabled: false, online: true, lastSeenAt: '2026-12-25T09:00:00Z', count: 2,
      sessions: [row('k1', 'Firefox 133', 'Linux', false, '10.0.0.5'), row('k2', 'Edge 131', 'Windows', false, '10.0.0.6')] },
    { userId: 'u2', userName: 'lou', displayName: 'Lou Ng', email: 'lou@example.test', source: 'ldap', disabled: false, online: false, lastSeenAt: '2026-12-25T07:00:00Z', count: 1,
      sessions: [row('l1', 'Chrome 131', 'macOS', false, '10.0.0.7', 'ldap')] },
  ]

  it('shows who is signed in, filters them, and ends one session or all of a person’s', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/sessions': () => ({ json: { onlineWithinMinutes: 5, people } }),
      'DELETE /api/admin/people/u1/sessions/k1': () => ({ status: 204 }),
      'POST /api/admin/people/u2/sign-out': () => ({ status: 204 }),
    })
    renderApp('/admin/logged-on')
    const kim = await screen.findByLabelText('kim')
    expect(within(kim).getByText('Online')).toBeInTheDocument()
    expect(within(kim).getByText(/2 sessions/)).toBeInTheDocument()
    expect(within(screen.getByLabelText('lou')).getByText('Idle')).toBeInTheDocument()

    await userEvent.click(screen.getByRole('radio', { name: /Online now/ }))
    expect(screen.queryByLabelText('lou')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('radio', { name: /Signed in/ }))
    await userEvent.type(screen.getByLabelText('Search logged-on users'), '10.0.0.7')
    expect(screen.queryByLabelText('kim')).not.toBeInTheDocument()
    await userEvent.clear(screen.getByLabelText('Search logged-on users'))

    await userEvent.click(within(screen.getByLabelText('kim')).getByRole('button', { name: 'Sign out Firefox 133 on Linux' }))
    await userEvent.click(await screen.findByRole('button', { name: 'End session' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'DELETE' && c.path === '/api/admin/people/u1/sessions/k1')).toBe(true))

    await userEvent.click(within(screen.getByLabelText('lou')).getByRole('button', { name: /Sign out everywhere/ }))
    await userEvent.click(await screen.findByRole('button', { name: 'Sign out' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.path === '/api/admin/people/u2/sign-out')).toBe(true))
  })
})
