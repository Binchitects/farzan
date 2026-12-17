// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { request, type FullConfig } from '@playwright/test'
import { mkdirSync, writeFileSync } from 'node:fs'

/** Signs in as the admin once, through the API, and saves the session for every test. */
export default async function globalSetup(config: FullConfig) {
  const baseURL = config.projects[0]!.use.baseURL!
  // E2E_SIGN_IN_URL: sign in at a stack (https) and use the session on baseURL, a dev server on localhost that forwards
  // to it (a Secure cookie is not kept over plain http).
  const signInURL = process.env.E2E_SIGN_IN_URL ?? baseURL
  const password = process.env.E2E_PASSWORD
  if (!password) throw new Error('Set E2E_PASSWORD to the admin password (ADMIN_PASSWORD in deploy/.env).')
  const ctx = await request.newContext({ baseURL: signInURL, ignoreHTTPSErrors: true })
  // Kept signed in: every test starts from the cookie saved here, which a session idle for an hour (the default)
  // would let lapse once the run is past its first hour.
  const res = await ctx.post('/api/auth/login', {
    data: { userName: process.env.E2E_USER ?? 'admin', password, remember: true, redirect: '/' },
    headers: { 'X-Requested-With': 'e2e' },
  })
  if (!res.ok()) throw new Error(`sign-in failed: HTTP ${res.status()} ${await res.text()}`)
  // "What's new" opens once after each release, over the first page: the tests' account has seen every one.
  const seen = await ctx.put('/api/account/whats-new', { data: { release: '9999.0' }, headers: { 'X-Requested-With': 'e2e' } })
  if (!seen.ok()) throw new Error(`marking "What's new" seen failed: HTTP ${seen.status()}`)
  mkdirSync('e2e/.auth', { recursive: true })
  const state = await ctx.storageState()
  if (signInURL !== baseURL) for (const c of state.cookies) Object.assign(c, { domain: new URL(baseURL).hostname, secure: false })
  writeFileSync('e2e/.auth/state.json', JSON.stringify(state))
  await ctx.dispose()
}
