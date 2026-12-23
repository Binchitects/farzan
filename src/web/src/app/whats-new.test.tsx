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
    const tour = await screen.findByRole('dialog', { name: 'Media Builder Graph' })
    expect(within(tour).getByText("What's new in Farzan Arena")).toBeInTheDocument()
    await userEvent.click(within(tour).getByRole('button', { name: 'Next' }))
    await userEvent.click(within(await screen.findByRole('dialog', { name: 'Media, one module at a time' })).getByRole('button', { name: 'Next' }))
    await userEvent.click(within(await screen.findByRole('dialog', { name: 'Change a part, extend, add a LoRA' })).getByRole('button', { name: 'Next' }))
    await userEvent.click(within(await screen.findByRole('dialog', { name: 'Run it, and keep what did not change' })).getByRole('button', { name: 'Next' }))
    await userEvent.click(within(await screen.findByRole('dialog', { name: 'Choose which model makes it' })).getByRole('button', { name: 'Done' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT' && c.path === '/api/account/whats-new')?.body).toEqual({ release: '8.12' }))
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()

    // Again from the account menu, as often as they like.
    await userEvent.click(screen.getByRole('button', { name: /Account menu/ }))
    await userEvent.click(await screen.findByRole('menuitem', { name: "What's new" }))
    expect(await screen.findByRole('dialog', { name: 'Media Builder Graph' })).toBeInTheDocument()
  })

  it('shows the pages in order', async () => {
    fakeApi(member, { 'GET /api/account/whats-new': () => ({ json: { seen: '8.11' } }), 'PUT /api/account/whats-new': () => ({ json: { seen: '8.12' } }) })
    renderApp('/')
    const first = await screen.findByRole('dialog', { name: 'Media Builder Graph' })
    expect(within(first).getByRole('button', { name: 'Open the graph' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Run it, and keep what did not change (4 of 5)' }))
    expect(await screen.findByRole('dialog', { name: 'Run it, and keep what did not change' })).toBeInTheDocument()
  })

  it('leaves out the pages about a feature that is off here', async () => {
    fakeApi({ ...member, featuresOff: ['media'] }, { 'GET /api/account/whats-new': () => ({ json: { seen: '7.7' } }), 'PUT /api/account/whats-new': () => ({ json: { seen: '8.12' } }) })
    renderApp('/')
    await screen.findByRole('button', { name: /Account menu/ })
    await new Promise((r) => setTimeout(r, 50))
    expect(screen.queryByRole('dialog', { name: 'Media Builder Graph' })).not.toBeInTheDocument()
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
      'PUT /api/account/whats-new': () => ({ json: { seen: '8.12' } }),
    })
    renderApp('/')
    const tour = await screen.findByRole('dialog', { name: 'Media Builder Graph' })
    await userEvent.click(within(tour).getByRole('button', { name: 'Open the graph' }))
    // The tour closes and is kept as seen.
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())
    expect(calls.some((c) => c.method === 'PUT' && c.path === '/api/account/whats-new')).toBe(true)
  })
})
