// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'

describe('Admin → Security → Exports', () => {
  it('names who exported a file dropped on it, and says so when none did', async () => {
    let found = true
    const calls = fakeApi(admin, {
      'POST /api/admin/security/exports/lookup': () => ({
        json: found
          ? { found: true, code: 'ABCDEFGHJKLM', person: 'ana', what: 'q3.pdf', format: 'pdf', label: 'Confidential', at: '2026-12-01T10:00:00Z', how: 'the file is the one exported, byte for byte' }
          : { found: false },
      }),
    })
    renderApp('/admin/security/exports')
    await userEvent.upload(await screen.findByLabelText('The file to look up'), new File(['%PDF'], 'leak.pdf', { type: 'application/pdf' }))
    expect(await screen.findByText(/Exported by ana on/)).toBeInTheDocument()
    expect(screen.getByText(/labelled "Confidential"/)).toBeInTheDocument()
    expect(calls.some((c) => c.path === '/api/admin/security/exports/lookup' && c.body instanceof FormData)).toBe(true)
    found = false
    await userEvent.upload(screen.getByLabelText('The file to look up'), new File(['x'], 'other.md'))
    await waitFor(() => expect(screen.getByText(/No export of this Arena/)).toBeInTheDocument())
  })
})
