// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { existsSync, readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import { tourRelease } from './whats-new'
import { fakeApi, member, renderApp } from '@/test/utils'

describe("what's new", () => {
  // The release process: a release's tour is written with the release (docs/development.md, Releasing). The test runs
  // wherever the repository's VERSION is next to the web app; the image build has no VERSION and skips it.
  it.skipIf(!existsSync('../../VERSION'))('is not older than the release being built', () => {
    const [major, minor] = readFileSync('../../VERSION', 'utf8').trim().split('.').map(Number)
    const [tourMajor, tourMinor] = tourRelease.split('.').map(Number)
    // Not older than VERSION (a tour may be written ahead, before VERSION is raised for the release).
    const older = tourMajor! < major! || (tourMajor === major && tourMinor! < minor!)
    expect(older, `src/web/src/app/whats-new.tsx has the tour of ${tourRelease}; VERSION is ${major}.${minor}: write this release's tour`).toBe(false)
  })


  it('opens once after a release, goes through its pages, and is kept as seen', async () => {
    let seen: string | null = '7.5'
    const calls = fakeApi(member, {
      'GET /api/account/whats-new': () => ({ json: { seen } }),
      'PUT /api/account/whats-new': (body) => {
        seen = (body as { release: string }).release
        return { json: { seen } }
      },
    })
    renderApp('/')
    const tour = await screen.findByRole('dialog', { name: 'A bolder, quieter look' })
    expect(within(tour).getByText("What's new in Farzan Arena")).toBeInTheDocument()
    await userEvent.click(within(tour).getByRole('button', { name: /Next/ }))
    expect(await screen.findByRole('dialog', { name: 'Core Intel, one place for code, documents and data' })).toBeInTheDocument()
    // A page by its dot, then to the last one: a member has no admin pages to see.
    await userEvent.click(screen.getByRole('button', { name: 'Code Arena updates itself (5 of 5)' }))
    const last = await screen.findByRole('dialog', { name: 'Code Arena updates itself' })
    await userEvent.click(within(last).getByRole('button', { name: 'Done' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT' && c.path === '/api/account/whats-new')?.body).toEqual({ release: '8.10' }))
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()

    // Again from the account menu, as often as they like.
    await userEvent.click(screen.getByRole('button', { name: /Account menu/ }))
    await userEvent.click(await screen.findByRole('menuitem', { name: "What's new" }))
    expect(await screen.findByRole('dialog', { name: 'A bolder, quieter look' })).toBeInTheDocument()
  })

  it('shows Accounting to those who may see it', async () => {
    fakeApi({ ...member, permissions: ['billing.read'] }, { 'GET /api/account/whats-new': () => ({ json: { seen: '8.9' } }), 'PUT /api/account/whats-new': () => ({ json: { seen: '8.10' } }) })
    renderApp('/')
    await screen.findByRole('dialog', { name: 'A bolder, quieter look' })
    await userEvent.click(screen.getByRole('button', { name: 'Accounts and payments (6 of 6)' }))
    const page = await screen.findByRole('dialog', { name: 'Accounts and payments' })
    expect(within(page).getByRole('button', { name: 'Open Accounting' })).toBeInTheDocument()
  })

  it('leaves out the pages about a feature that is off here', async () => {
    fakeApi({ ...member, featuresOff: ['core-intel'] }, { 'GET /api/account/whats-new': () => ({ json: { seen: '7.7' } }), 'PUT /api/account/whats-new': () => ({ json: { seen: '8.10' } }) })
    renderApp('/')
    expect(await screen.findByRole('dialog', { name: 'A bolder, quieter look' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Core Intel, one place for code, documents and data/ })).not.toBeInTheDocument()
  })

  it('does not open for someone who has seen it, or a later one', async () => {
    fakeApi(member, { 'GET /api/account/whats-new': () => ({ json: { seen: '9999.0' } }) })
    renderApp('/')
    await screen.findByRole('button', { name: /Account menu/ })
    await new Promise((r) => setTimeout(r, 50))
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
  })

  it('takes them where to try it', async () => {
    const calls = fakeApi(member, {
      'GET /api/account/whats-new': () => ({ json: { seen: null } }),
      'PUT /api/account/whats-new': () => ({ json: { seen: '8.10' } }),
    })
    renderApp('/')
    const tour = await screen.findByRole('dialog', { name: 'A bolder, quieter look' })
    await userEvent.click(within(tour).getByRole('button', { name: 'Code Arena updates itself (5 of 5)' }))
    await userEvent.click(within(await screen.findByRole('dialog', { name: 'Code Arena updates itself' })).getByRole('button', { name: 'Open Connect your tools' }))
    // Connect your tools.
    expect(await screen.findByRole('heading', { level: 1, name: 'Connect your tools' })).toBeInTheDocument()
    expect(calls.some((c) => c.method === 'PUT' && c.path === '/api/account/whats-new')).toBe(true)
  })

})
