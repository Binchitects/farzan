// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { test } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { withTheme } from './helpers'

// Screenshots of the main pages, for design reviews and before/after pairs. Off unless SHOTS_DIR is set:
//   SHOTS_DIR=/tmp/shots SHOTS_THEMES=light,dark E2E_PASSWORD=... E2E_CHANNEL=chrome npx playwright test shots --project=desktop
// SHOTS_THEMES: "light", "dark" or "<color-theme>:<light|dark>" (sakura:dark), comma separated.
const dir = process.env.SHOTS_DIR
const themes = (process.env.SHOTS_THEMES ?? 'light,dark').split(',')
const pages = (process.env.SHOTS_PAGES ?? '').split(',').filter(Boolean)

const all: [string, string][] = [
  ['home', '/'],
  ['chat', '/chat'],
  ['assistants', '/assistants'],
  ['projects', '/projects'],
  ['wiki', '/wiki'],
  ['code', '/code'],
  ['media', '/media'],
  ['studio', '/studio'],
  ['apps', '/apps'],
  ['usage', '/usage'],
  ['account', '/account'],
  ['admin-overview', '/admin'],
  ['admin-people', '/admin/people'],
  ['admin-access', '/admin/access'],
  ['admin-models', '/admin/models'],
  ['admin-settings', '/admin/settings'],
  ['admin-security', '/admin/security/overview'],
  ['admin-tools', '/admin/tools'],
  ['admin-dashboards', '/admin/monitoring/dashboards'],
  ['admin-audit', '/admin/audit'],
]

test.skip(!dir, 'set SHOTS_DIR')

for (const theme of themes) {
  const [color, mode] = theme.includes(':') ? theme.split(':') : ['default', theme]
  for (const [name, path] of all.filter(([n]) => !pages.length || pages.includes(n))) {
    test(`${name} ${theme}`, async ({ page }, info) => {
      // The signed-in person's saved colour theme would win over the local one: withTheme overrides both.
      await withTheme(page, mode as 'light' | 'dark', color === 'default' ? undefined : color)
      await page.goto(path)
      await page.getByRole('heading', { level: 1 }).first().waitFor({ timeout: 20_000 }).catch(() => {})
      await page.waitForLoadState('networkidle', { timeout: 15_000 }).catch(() => {})
      await page.waitForTimeout(600)
      mkdirSync(`${dir}/${info.project.name}`, { recursive: true })
      await page.screenshot({ path: `${dir}/${info.project.name}/${name}.${theme.replace(':', '-')}.png` })
    })
  }
}
