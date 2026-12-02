// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, member, renderApp } from '@/test/utils'

const view = {
  mine: '10.1.2.3',
  allow: '10.0.0.0/8',
  block: '203.0.113.7\n198.51.100.0/24 # a scanner',
  admins: '',
  owners: '10.1.0.0/16',
  keys: '',
  bans: [{ id: 'b1', address: '192.0.2.9', login: 'ana', reason: 'account-guessing', failures: 5, createdAt: '2026-12-01T10:00:00Z', until: '2026-12-01T22:00:00Z' }],
}

describe('Admin → Security → Network', () => {
  it('lifts a sign-in ban, blocks an address after asking, and unblocks a line of the block list', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/security/network': () => ({ json: view }),
      'POST /api/admin/security/network/bans/b1/lift': () => ({ status: 204 }),
      'POST /api/admin/security/network/block': () => ({ status: 204 }),
      'POST /api/admin/security/network/unblock': () => ({ status: 204 }),
    })
    renderApp('/admin/security/network')
    expect(await screen.findByText(/You are at 10\.1\.2\.3/)).toBeInTheDocument()
    const bans = screen.getByRole('list', { name: 'Kept from signing in' })
    expect(within(bans).getByText('only as ana')).toBeInTheDocument()
    await userEvent.click(within(bans).getByRole('button', { name: /Unblock/ }))
    await waitFor(() => expect(calls.some((c) => c.path === '/api/admin/security/network/bans/b1/lift')).toBe(true))

    const blocked = screen.getByRole('list', { name: 'Blocked addresses' })
    expect(within(blocked).getByText('198.51.100.0/24')).toBeInTheDocument()
    await userEvent.click(within(blocked).getAllByRole('button', { name: /Unblock/ })[0]!)
    await waitFor(() => expect(calls.find((c) => c.path === '/api/admin/security/network/unblock')?.body).toEqual({ address: '203.0.113.7' }))

    await userEvent.type(screen.getByLabelText('Block an address or range'), '198.51.100.9')
    await userEvent.click(screen.getByRole('button', { name: /^Block$/ }))
    await userEvent.click(await within(await screen.findByRole('alertdialog')).findByRole('button', { name: 'Block' }))
    await waitFor(() => expect(calls.find((c) => c.path === '/api/admin/security/network/block')?.body).toEqual({ address: '198.51.100.9' }))
    expect(screen.getByText(/1 line: 10\.1\.0\.0\/16/)).toBeInTheDocument()
  })

  it('shows a reader the lists without the buttons that change them', async () => {
    fakeApi({ ...member, permissions: ['security.read'] }, { 'GET /api/admin/security/network': () => ({ json: view }) })
    renderApp('/admin/security/network')
    await screen.findByRole('list', { name: 'Kept from signing in' })
    expect(screen.queryByRole('button', { name: /Unblock/ })).toBeNull()
    expect(screen.queryByLabelText('Block an address or range')).toBeNull()
  })
})
