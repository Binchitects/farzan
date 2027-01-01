// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, member, renderApp } from '@/test/utils'

describe('pages of tabs, and the pages that moved', () => {
  it.each([
    ['/admin/compliance', '/admin/security/grc', ''],
    ['/admin/compliance?tab=risks', '/admin/security/grc', '?tab=risks'],
    ['/admin/compliance/incidents/i1', '/admin/security/grc/incidents/i1', ''],
    ['/admin/compliance/reviews/r1#top', '/admin/security/grc/reviews/r1', ''],
    ['/admin/indexing', '/admin/code/indexing', ''],
    ['/admin/explore', '/admin/code/explore', ''],
    ['/security', '/code-review', ''],
    ['/security/scans/s1?by=model', '/code-review/scans/s1', '?by=model'],
    ['/security/batches/b1', '/code-review/runs/b1', ''],
    ['/code-review/batches/b1', '/code-review/runs/b1', ''],
    ['/code/security', '/code-review', ''],
    ['/code-review/runs', '/code-review', ''],
    ['/code/security/s1', '/code-review/scans/s1', ''],
  ])('%s opens at its new address', async (from, to, search) => {
    fakeApi(admin)
    const { router } = renderApp(from)
    await waitFor(() => expect(router.state.location.pathname).toBe(to))
    expect(router.state.location.search).toBe(search)
  })

  it('leaves Admin → Security where it is: only the person\'s own /security moved', async () => {
    fakeApi(admin)
    const { router } = renderApp('/admin/security/code')
    await screen.findByRole('navigation', { name: 'Security' })
    expect(router.state.location.pathname).toBe('/admin/security/code')
  })

  it('opens a page of tabs at the first tab the person may open', async () => {
    fakeApi({ ...member, permissions: ['compliance.read'] })
    const { router } = renderApp('/admin/security')
    await waitFor(() => expect(router.state.location.pathname).toBe('/admin/security/grc'))
  })

  it('says a tab is not for a person without its permission', async () => {
    fakeApi({ ...member, permissions: ['compliance.read'] })
    renderApp('/admin/security/code')
    expect(await screen.findByText('Not for you')).toBeInTheDocument()
  })

  it('shows the tabs the person may open, as links', async () => {
    fakeApi(admin)
    renderApp('/admin/code/explore')
    const tabs = await screen.findByRole('navigation', { name: 'Code' })
    expect(tabs).toHaveTextContent('Indexing')
    expect(tabs).toHaveTextContent('Explore')
  })
})
