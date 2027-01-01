// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { entriesOf, inFamilies, itemsOf, type ScopeSummary } from '@/lib/scopes'
import { admin, fakeApi, member, renderApp } from '@/test/utils'

const counts = { repos: 1, branches: 2, documents: 0, data: 0, packs: 0, people: 1 }
const scope = { id: 'sc1', key: 'product-v3.3', name: 'Product 3.3', description: '', parent: null, role: 'manager', createdAt: '2026-12-01T00:00:00Z', updatedAt: '2026-12-02T00:00:00Z', counts }
const sources = [
  { id: 'r1', kind: 'repo', ref: 'gitlab:shop/api', name: 'shop/api', detail: 'main, v3.3, v3.4', present: true, seenAt: '' },
  { id: 'r2', kind: 'repo', ref: 'gitlab:shop/web', name: 'shop/web', detail: 'main', present: true, seenAt: '' },
  { id: 'r3', kind: 'repo', ref: 'github:acme/tool', name: 'acme/tool', detail: 'trunk', present: true, seenAt: '' },
  { id: 'd1', kind: 'documents', ref: 'k1', name: 'Product docs', detail: 'confluence', present: true, seenAt: '' },
]
// One item with two refs: shown as two entries, one branch each.
const detail = {
  scope,
  items: [{ source: 'r1', kind: 'repo', name: 'shop/api', present: true, refs: ['v3.3', 'v3.4'], paths: [], excluded: false }],
  resolved: { repos: [{ key: 'gitlab:shop/api', path: 'shop/api', refs: ['v3.3', 'v3.4'], paths: [] }], documents: [], data: [], packs: [], missing: [] },
  members: [{ kind: 'person', id: 'u1', role: 'admin', name: 'Ana' }],
}
const api = {
  'GET /api/core-intel/scopes': () => ({ json: { scopes: [scope], manage: true } }),
  'GET /api/core-intel/scopes/sc1': () => ({ json: detail }),
  'GET /api/core-intel/sources': () => ({ json: { sources } }),
  'PATCH /api/core-intel/scopes/sc1': () => ({ json: scope }),
  'PUT /api/core-intel/scopes/sc1/members': () => ({ status: 204 }),
  'GET /api/core-intel/principals': () => ({ json: { people: [], groups: [{ id: 'g1', name: 'Shop team', kind: 'directory' }] } }),
}

describe('scopes', () => {
  it('lists scopes in a table with what each holds; a row opens its own page', async () => {
    fakeApi(admin, api)
    renderApp('/admin/scopes')
    const table = await screen.findByRole('table')
    expect(within(table).getByText('Product 3.3')).toBeInTheDocument()
    expect(within(table).getByText('1 · 2 branches')).toBeInTheDocument()
    await userEvent.click(within(table).getByText('Product 3.3'))
    expect(await screen.findByRole('heading', { name: 'Product 3.3' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /All scopes/ })).toBeInTheDocument()
  })

  it('shows one branch to a line, adds sources from one dialog by search or address, each at one branch, and saves them as items', async () => {
    const calls = fakeApi(admin, api)
    renderApp('/admin/scopes/sc1')
    expect(await screen.findByRole('heading', { name: 'Product 3.3' })).toBeInTheDocument()
    // The item's two refs are two lines.
    expect(screen.getByRole('button', { name: 'Remove shop/api at v3.3' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Remove shop/api at v3.4' })).toBeInTheDocument()

    // One dialog: the kinds, the search, and under what is chosen its branch, the first indexed one ready.
    await userEvent.click(screen.getByRole('button', { name: 'Add a source' }))
    expect(await screen.findByRole('radio', { name: 'GitHub (1)' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Next' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Add to scope' })).toBeDisabled()
    await userEvent.click(screen.getByRole('radio', { name: 'GitLab (2)' }))
    expect(within(screen.getByRole('radiogroup', { name: 'Sources' })).queryByText('acme/tool')).not.toBeInTheDocument()
    const search = screen.getByRole('textbox', { name: 'Search sources' })
    await userEvent.type(search, 'web')
    expect(within(screen.getByRole('radiogroup', { name: 'Sources' })).queryByText('shop/api')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('radio', { name: /shop\/web/ }))
    expect(screen.getByRole('radio', { name: 'main' })).toBeChecked()
    expect(screen.getByText('GitLab: shop/web at main')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Add, then another' }))
    expect(screen.getByText(/Added shop\/web at main/)).toBeInTheDocument()

    // The next one in the same dialog, by its address: a tag's page brings the tag, and Enter adds it.
    await userEvent.click(search)
    await userEvent.paste('https://git.corp.test/shop/web/-/tags/v9')
    expect(screen.getByLabelText('Another branch, tag or commit')).toHaveValue('v9')
    await userEvent.type(search, '{Enter}')
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument())

    // A second branch of a repository is added again, beside the first: a branch it already holds is not offered.
    await userEvent.click(screen.getAllByRole('button', { name: /Another branch/ })[0]!)
    expect(await screen.findByRole('radio', { name: /^v3\.3/ })).toBeDisabled()
    expect(screen.getByRole('radio', { name: 'main' })).toBeChecked()
    await userEvent.click(screen.getByRole('button', { name: 'Add to scope' }))

    await userEvent.click(screen.getByRole('button', { name: 'Save sources' }))
    await waitFor(() =>
      expect(calls.find((c) => c.method === 'PATCH')?.body).toEqual({
        items: [
          { sourceId: 'r1', refs: ['v3.3', 'v3.4', 'main'], paths: [], excluded: false },
          { sourceId: 'r2', refs: ['main', 'v9'], paths: [], excluded: false },
        ],
      }),
    )
  })

  it('adds a documents source with paths, and edits the people', async () => {
    const calls = fakeApi(admin, api)
    renderApp('/admin/scopes/sc1')
    await screen.findByRole('heading', { name: 'Product 3.3' })
    await userEvent.click(screen.getByRole('button', { name: 'Add a source' }))
    await userEvent.type(await screen.findByRole('textbox', { name: 'Search sources' }), 'shop/gone')
    expect(screen.getByText('shop/gone is not among them: it has to be indexed first.')).toBeInTheDocument()
    await userEvent.clear(screen.getByRole('textbox', { name: 'Search sources' }))
    await userEvent.click(screen.getByRole('radio', { name: /Product docs/ }))
    await userEvent.type(screen.getByRole('textbox', { name: /Paths of Product docs/ }), 'SHOP')
    await userEvent.click(screen.getByRole('button', { name: 'Add to scope' }))
    await userEvent.click(screen.getByRole('button', { name: 'Save sources' }))
    await waitFor(() =>
      expect(calls.find((c) => c.method === 'PATCH')?.body).toEqual({
        items: [
          { sourceId: 'r1', refs: ['v3.3', 'v3.4'], paths: [], excluded: false },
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
      'GET /api/core-intel/scopes': () => ({ json: { scopes: [{ ...scope, role: 'read', counts: null }], manage: false } }),
      'GET /api/core-intel/scopes/sc1': () => ({ json: { ...detail, scope: { ...scope, role: 'read' }, members: null, hidden: 2 } }),
    })
    renderApp('/scopes')
    // No counts for a reader: what the scope keeps from them is not theirs to learn.
    const table = await screen.findByRole('table')
    expect(within(table).getByText('read')).toBeInTheDocument()
    expect(within(table).queryByText(/branch/)).not.toBeInTheDocument()
    await userEvent.click(within(table).getByText('Product 3.3'))
    expect(await screen.findByText('You may use this scope; its admins change it.')).toBeInTheDocument()
    expect(screen.getByText(/2 more sources are in it that you may not read yourself/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Save sources' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Add a source' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'New scope' })).not.toBeInTheDocument()
  })
})

describe('scope entries', () => {
  it('splits an item with several refs into one entry each and joins them back; "every ref" wins', () => {
    const items = [{ source: 'r1', kind: 'repo' as const, name: 'a', present: true, refs: ['x', 'y'], paths: [], excluded: false }, { source: 'r2', kind: 'repo' as const, name: 'b', present: true, refs: [], paths: [], excluded: false }]
    const entries = entriesOf(items)
    expect(entries.map((e) => [e.source, e.ref])).toEqual([['r1', 'x'], ['r1', 'y'], ['r2', null]])
    expect(itemsOf(entries)).toEqual([
      { sourceId: 'r1', refs: ['x', 'y'], paths: [], excluded: false },
      { sourceId: 'r2', refs: [], paths: [], excluded: false },
    ])
    expect(itemsOf([...entries.slice(0, 2), { ...entries[0]!, key: 'r1|', ref: null }])).toEqual([{ sourceId: 'r1', refs: [], paths: [], excluded: false }])
  })

  it('orders scopes in families: a derived scope right under its parent', () => {
    const s = (key: string, parent: string | null) => ({ id: key, key, name: key, description: '', parent, role: 'read', createdAt: '', updatedAt: '' }) as ScopeSummary
    expect(inFamilies([s('b-1', 'b'), s('a', null), s('b', null), s('b-1-1', 'b-1')]).map((r) => [r.key, r.depth])).toEqual([['a', 0], ['b', 0], ['b-1', 1], ['b-1-1', 2]])
  })
})
