// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, member, renderApp } from '@/test/utils'

const posture = {
  review: [
    { id: 'passwords', title: 'Strong passwords and lockout', state: 'ok', detail: 'Passwords score 3 or more.' },
    { id: 'tool-tls', title: "Every tool server's certificate is checked", state: 'fail', detail: 'tickets is reached without checking the certificate.' },
    { id: 'two-factor', title: 'Admins sign in with two factors', state: 'warn', detail: 'Two admins sign in with a password alone.', fix: { key: 'two-factor', label: 'Require it of admins', does: 'Settings → Sign-in → …' } },
  ],
  prompts: {
    rules: [
      { id: 'r1', name: 'Jailbreaks', detector: 'injection', action: 'log', monitor: false, enabled: true, stages: ['question'] },
      { id: 'r2', name: 'Secrets in what people send', detector: 'secrets', action: 'block', monitor: false, enabled: true, stages: ['question'] },
    ],
    week: [{ detector: 'injection', outcome: 'logged', monitor: false, count: 4 }],
  },
  skills: { scanners: true, refuseUnsafe: true, total: 10, checked: 9, unsafeHeld: 1, unsafeAllowed: 0 },
  tools: { mcpServers: 2, apis: 1, fromPlugins: 0, certificateUnchecked: 1, customTools: 1, flaggedCustom: [{ tool: 'weather', signs: ['ignore'] }] },
  code: { scanners: true, codeStudio: true },
}

describe('Admin → Security', () => {
  it('opens at the overview, with the red and amber checks first', async () => {
    fakeApi(admin, { 'GET /api/admin/security/posture': () => ({ json: posture }) })
    const { router } = renderApp('/admin/security')
    await waitFor(() => expect(router.state.location.pathname).toBe('/admin/security/overview'))
    const first = await screen.findByRole('list', { name: 'What to look at first' })
    expect(within(first).getByText("Every tool server's certificate is checked")).toBeInTheDocument()
    expect(within(first).queryByText('Strong passwords and lockout')).toBeNull()
    expect(screen.getByRole('link', { name: 'Open the request log' })).toHaveAttribute('href', '/admin/requests')
  })

  it('reviews the configuration, red first, with the step to take for one who may', async () => {
    fakeApi(admin, { 'GET /api/admin/security/posture': () => ({ json: posture }) })
    renderApp('/admin/security/review')
    const titles = await screen.findAllByRole('heading', { level: 2 })
    expect(titles.map((h) => h.textContent)).toEqual(["Every tool server's certificate is checked", 'Admins sign in with two factors', 'Strong passwords and lockout'])
    expect(screen.getByRole('button', { name: 'Require it of admins' })).toBeInTheDocument()
  })

  it('hides the step from a reader who may not change the compliance center', async () => {
    fakeApi({ ...member, permissions: ['security.read'] }, { 'GET /api/admin/security/posture': () => ({ json: posture }) })
    renderApp('/admin/security/review')
    await screen.findByText('Admins sign in with two factors')
    expect(screen.queryByRole('button', { name: 'Require it of admins' })).toBeNull()
  })

  it('shows what reads prompts, skills and tools, and scans the servers on demand', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/security/posture': () => ({ json: posture }),
      'POST /api/admin/security/scan-tools': () => ({
        json: { servers: [{ id: 's1', name: 'tickets', kind: 'mcp', tools: 3, flagged: [{ tool: 'close_ticket', signs: ['exfiltration'] }], error: null }, { id: 's2', name: 'gone', kind: 'mcp', tools: 0, flagged: [], error: 'gone did not answer within 20 seconds.' }] },
      }),
    })
    renderApp('/admin/security/scanners')
    expect(await screen.findByText('Only watched')).toBeInTheDocument()
    expect(screen.getByText('weather')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /Scan every server's tools now/ }))
    const list = await screen.findByRole('list', { name: 'Scanned servers' })
    expect(within(list).getByText('1 flagged')).toBeInTheDocument()
    expect(within(list).getByText('close_ticket')).toBeInTheDocument()
    expect(within(list).getByText('gone did not answer within 20 seconds.')).toBeInTheDocument()
    expect(calls.some((c) => c.method === 'POST' && c.path === '/api/admin/security/scan-tools')).toBe(true)
  })
})
