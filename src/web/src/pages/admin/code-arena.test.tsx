// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'

const build = { rid: 'linux-x64', size: 100, sha256: 'a', package: 'code-arena-2.0.0-linux-x64.tar.gz', packageSize: 27_000_000, packageSha256: 'b' }
const held = { releases: [{ version: '2.0.0', published: false, added: '2026-12-16T00:00:00Z', builds: [build], signed: [] }], signing: false, systems: [{ rid: 'linux-x64', system: 'Linux (x64)' }] }

describe('code arena versions', () => {
  it('publishes a version, and sends a package as its bytes', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/code-arena': () => ({ json: held }),
      'PUT /api/admin/code-arena/published': () => ({ status: 204 }),
      'PUT /api/admin/code-arena/packages/code-arena-2.0.0-win-x64.zip': () => ({ json: held.releases[0] }),
    })
    renderApp('/admin/code-arena')
    const version = await screen.findByLabelText('Version 2.0.0')
    expect(within(version).getByText('Linux (x64)')).toBeInTheDocument()
    await userEvent.click(within(version).getByRole('button', { name: /Publish/ }))
    await waitFor(() => expect(calls.find((c) => c.path === '/api/admin/code-arena/published')?.body).toEqual({ version: '2.0.0' }))
    await userEvent.upload(screen.getByLabelText('Code Arena packages'), new File(['zip'], 'code-arena-2.0.0-win-x64.zip'))
    await waitFor(() => expect(calls.some((c) => c.method === 'PUT' && c.path.endsWith('win-x64.zip'))).toBe(true))
  })
})
