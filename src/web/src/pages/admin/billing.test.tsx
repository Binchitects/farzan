// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { fakeApi, member, renderApp } from '@/test/utils'
import type { Account, Ledger } from '@/components/app/ledger'

const account: Account = { id: 'a1', kind: 'person', subjectId: 'u1', name: 'Ana Ray', prepaid: true, createdAt: '2026-12-01T00:00:00Z', paid: 20, charged: 6, balance: 14 }
const ledger: Ledger = {
  account,
  from: '2026-12-01T00:00:00Z',
  to: '2026-12-12T00:00:00Z',
  opening: 0,
  closing: 14,
  lines: [
    { at: '2026-12-02T10:00:00Z', kind: 'payment', what: 'bank', amount: 20, balance: 20, entry: 'e1', method: 'bank', reference: 'INV-7', by: 'Admin', reversed: false },
    { at: '2026-12-03T23:59:59Z', kind: 'charges', what: 'qwen', amount: -6, balance: 14, requests: 3, reversed: false },
  ],
  days: [{ day: '2026-12-03', charged: 6, paid: 0, balance: 14 }],
}

describe('billing: accounts, payments and a person’s balance', () => {
  it('a person sees the balance that pays for them on Usage & cost, without any way to change it', async () => {
    fakeApi(member, {
      'GET /api/usage/me': () => ({ json: { intervalMs: 3_600_000, totals: { requests: 0, inputMiss: 0, inputHit: 0, output: 0, cost: 0 }, series: [], models: [] } }),
      'GET /api/usage/prompts': () => ({ json: { rows: [], totals: { prompts: 0, prompt: 0, cached: 0, completion: 0, cost: 0, unpriced: 0, blind: 0 }, capped: false, models: [], problem: null } }),
      'GET /api/billing/me': () => ({ json: { account, ledger } }),
    })
    renderApp('/usage')
    expect(await screen.findByText(/Prepaid balance:/)).toHaveTextContent('$14.00')
    const lines = screen.getByRole('region', { name: 'Ledger lines' })
    expect(within(lines).getByText(/qwen, 3 requests/)).toBeInTheDocument()
    expect(within(lines).getByText(/INV-7/)).toBeInTheDocument()
    expect(within(lines).queryByRole('button', { name: /Reverse/ })).not.toBeInTheDocument()
  })
})
