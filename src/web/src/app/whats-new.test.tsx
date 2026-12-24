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
    const tour = await screen.findByRole('dialog', { name: 'Search finds names and codes too' })
    expect(within(tour).getByText("What's new in Farzan Arena")).toBeInTheDocument()
    await userEvent.click(within(tour).getByRole('button', { name: 'Next' }))
    await userEvent.click(within(await screen.findByRole('dialog', { name: 'Answers you can trust' })).getByRole('button', { name: 'Next' }))
    await userEvent.click(within(await screen.findByRole('dialog', { name: 'Who knows about it' })).getByRole('button', { name: 'Next' }))
    await userEvent.click(within(await screen.findByRole('dialog', { name: 'Decisions, in one list' })).getByRole('button', { name: 'Next' }))
    await userEvent.click(within(await screen.findByRole('dialog', { name: 'Has this happened before?' })).getByRole('button', { name: 'Done' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT' && c.path === '/api/account/whats-new')?.body).toEqual({ release: '8.13' }))
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()

    // Again from the account menu, as often as they like.
    await userEvent.click(screen.getByRole('button', { name: /Account menu/ }))
    await userEvent.click(await screen.findByRole('menuitem', { name: "What's new" }))
    expect(await screen.findByRole('dialog', { name: 'Search finds names and codes too' })).toBeInTheDocument()
  })

  it('shows the pages in order', async () => {
    fakeApi(member, { 'GET /api/account/whats-new': () => ({ json: { seen: '8.12' } }), 'PUT /api/account/whats-new': () => ({ json: { seen: '8.13' } }) })
    renderApp('/')
    const first = await screen.findByRole('dialog', { name: 'Search finds names and codes too' })
    expect(within(first).getByRole('button', { name: 'Open Wiki' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Decisions, in one list (4 of 5)' }))
    expect(await screen.findByRole('dialog', { name: 'Decisions, in one list' })).toBeInTheDocument()
  })

  it('leaves out the pages about a feature that is off here', async () => {
    fakeApi({ ...member, featuresOff: ['wiki'] }, { 'GET /api/account/whats-new': () => ({ json: { seen: '7.7' } }), 'PUT /api/account/whats-new': () => ({ json: { seen: '8.13' } }) })
    renderApp('/')
    await screen.findByRole('button', { name: /Account menu/ })
    await new Promise((r) => setTimeout(r, 50))
    expect(screen.queryByRole('dialog', { name: 'Search finds names and codes too' })).not.toBeInTheDocument()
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
      'PUT /api/account/whats-new': () => ({ json: { seen: '8.13' } }),
    })
    renderApp('/')
    const tour = await screen.findByRole('dialog', { name: 'Search finds names and codes too' })
    await userEvent.click(within(tour).getByRole('button', { name: 'Open Wiki' }))
    // The tour closes and is kept as seen.
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(calls.some((c) => c.method === 'PUT' && c.path === '/api/account/whats-new')).toBe(true)
  })
})
