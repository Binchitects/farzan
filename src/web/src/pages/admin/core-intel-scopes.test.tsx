// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, member, renderApp } from '@/test/utils'

const scope = { id: 'sc1', key: 'product-v3.3', name: 'Product 3.3', description: '', parent: null, role: 'manager', createdAt: '', updatedAt: '' }
const sources = [
  { id: 'r1', kind: 'repo', ref: 'gitlab:shop/api', name: 'shop/api', detail: 'main, v3.3', present: true, seenAt: '' },
  { id: 'd1', kind: 'documents', ref: 'k1', name: 'Product docs', detail: 'confluence', present: true, seenAt: '' },
]
const detail = {
  scope,
  items: [{ source: 'r1', kind: 'repo', name: 'shop/api', present: true, refs: ['v3.3'], paths: [], excluded: false }],
  resolved: { repos: [{ key: 'gitlab:shop/api', path: 'shop/api', refs: ['v3.3'], paths: [] }], documents: [], data: [], packs: [], missing: [] },
  members: [{ kind: 'person', id: 'u1', role: 'admin', name: 'Ana' }],
}

describe('scopes', () => {
  it('shows a scope with its sources and people, adds a source and saves both', async () => {
    const calls = fakeApi(admin, {
      'GET /api/core-intel/scopes': () => ({ json: { scopes: [scope], manage: true } }),
      'GET /api/core-intel/scopes/sc1': () => ({ json: detail }),
      'GET /api/core-intel/sources': () => ({ json: { sources } }),
      'PATCH /api/core-intel/scopes/sc1': () => ({ json: scope }),
      'PUT /api/core-intel/scopes/sc1/members': () => ({ status: 204 }),
      'GET /api/core-intel/principals': () => ({ json: { people: [], groups: [{ id: 'g1', name: 'Shop team', kind: 'directory' }] } }),
    })
    renderApp('/admin/scopes')
    expect(await screen.findByRole('heading', { name: 'Product 3.3' })).toBeInTheDocument()
    expect(screen.getByLabelText('Refs of shop/api')).toHaveValue('v3.3')
    // A repository is narrowed by its refs only: no paths for it.
    expect(screen.queryByLabelText('Paths of shop/api')).not.toBeInTheDocument()

    await userEvent.click(screen.getByRole('combobox', { name: 'A source to add' }))
    await userEvent.click(await screen.findByRole('option', { name: /Documents: Product docs/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Add' }))
    await userEvent.type(screen.getByLabelText('Paths of Product docs'), 'SHOP')
    await userEvent.click(screen.getByRole('button', { name: 'Save sources' }))
    await waitFor(() =>
      expect(calls.find((c) => c.method === 'PATCH')?.body).toEqual({
        items: [
          { sourceId: 'r1', refs: ['v3.3'], paths: [], excluded: false },
          { sourceId: 'd1', refs: [], paths: ['SHOP'], excluded: false },
        ],
      }),
    )

    await userEvent.type(screen.getByRole('textbox', { name: 'Find a person or group' }), 'shop')
    await userEvent.click(await screen.findByRole('button', { name: /Shop team/ }))
    await userEvent.click(screen.getByRole('button', { name: 'Save people' }))
    await waitFor(() =>
      expect(calls.find((c) => c.path === '/api/core-intel/scopes/sc1/members')?.body).toEqual([
        { kind: 'person', id: 'u1', role: 'admin' },
        { kind: 'group', id: 'g1', role: 'read' },
      ]),
    )
  })

  it('a reader sees what the scope holds but cannot change it', async () => {
    fakeApi(member, {
      'GET /api/core-intel/scopes': () => ({ json: { scopes: [{ ...scope, role: 'read' }], manage: false } }),
      'GET /api/core-intel/scopes/sc1': () => ({ json: { ...detail, scope: { ...scope, role: 'read' }, members: null, hidden: 2 } }),
    })
    renderApp('/scopes')
    expect(await screen.findByText('You may use this scope; its admins change it.')).toBeInTheDocument()
    expect(screen.getByText(/2 more sources are in it that you may not read yourself/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Save sources' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'New scope' })).not.toBeInTheDocument()
    expect(within(screen.getByRole('navigation', { name: 'Scopes' })).getByText('read')).toBeInTheDocument()
  })
})
