// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { QueryClient } from '@tanstack/react-query'
import { render } from '@testing-library/react'
import { createMemoryRouter } from 'react-router'
import { RouterProvider } from 'react-router/dom'
import { vi } from 'vitest'
import { makeQueryClient, Providers } from '@/app/providers'
import { routes } from '@/app/routes'
import type { Me } from '@/lib/api'
import { productName } from '@/lib/brand'

/**
 * Loads the code of every page these paths open (each matched route's lazy part), so a test's first wait is for the
 * page, never for its code: the chat's page takes a second to import alone and several under a full run's load.
 */
export async function preloadRoutes(paths: string[]) {
  const { matchRoutes } = await import('react-router')
  const lazies = new Set<() => unknown>()
  for (const path of paths) {
    for (const m of matchRoutes(routes, path.split(/[?#]/)[0]) ?? []) {
      if (typeof m.route.lazy === 'function') lazies.add(m.route.lazy as () => unknown)
    }
  }
  await Promise.all([...lazies].map((load) => load()))
}

/** The whole app at `path`, with its own query cache so tests never share data. */
export function renderApp(path: string, options: { state?: unknown } = {}) {
  const client: QueryClient = makeQueryClient()
  client.setDefaultOptions({ queries: { ...client.getDefaultOptions().queries, retry: false } })
  const router = createMemoryRouter(routes, { initialEntries: [options.state === undefined ? path : { pathname: path, state: options.state }] })
  const view = render(
    <Providers client={client}>
      <RouterProvider router={router} />
    </Providers>,
  )
  return { ...view, router, client }
}

export const admin: Me = {
  id: 'a1', userName: 'admin', displayName: 'Ada Admin', email: 'admin@example.test',
  isAdmin: true, source: 'local', twoFactorEnabled: false, signedInAt: 1_700_000_000,
}
export const member: Me = { ...admin, id: 'm1', userName: 'mo', displayName: 'Mo Member', email: 'mo@example.test', isAdmin: false }

export type Handler = (body: unknown, init: RequestInit, url: URL) => {
  status?: number
  json?: unknown
  /** Server-sent events, one per chunk; `hang` keeps the stream open until aborted, `until` until it settles (a JSON answer waits for it, as a long poll's does). */
  events?: object[]
  hang?: boolean
  until?: Promise<unknown>
  /** What fetch does when the request never gets an answer. */
  offline?: boolean
}
export interface Call {
  method: string
  path: string
  body: unknown
  headers: Record<string, string>
}

/**
 * A fake API: routes are "METHOD /path" -> handler; unknown routes are 404.
 * Returns every call made, so tests can check what the UI sent.
 */
export function fakeApi(me: Me | null, routes: Record<string, Handler> = {}) {
  const calls: Call[] = []
  let current = me
  const all: Record<string, Handler> = {
    'GET /api/info': () => ({ json: { name: `${productName}`, version: '1.2.3' } }),
    'GET /api/auth/me': () => (current ? { json: current } : { status: 401, json: { status: 'unauthorized' } }),
    'POST /api/auth/logout': () => {
      current = null
      return { status: 204 }
    },
    'GET /api/account/keys': () => ({
      json: {
        apiOff: false, keys: [], spend: 1.5, apiSpend: 0.5, apiCredit: 10,
        standing: [
          { kind: 'chat', spent: 1, credit: 10, group: null, groupLeft: null },
          { kind: 'api', spent: 0.5, credit: 10, group: null, groupLeft: null },
          { kind: 'pictures', spent: 0, credit: null, group: 'Design', groupLeft: 3 },
          { kind: 'video', spent: 0, credit: null, group: null, groupLeft: null },
          { kind: 'speech', spent: 0, credit: null, group: null, groupLeft: null },
        ],
      },
    }),
    'GET /api/admin/overview': () => ({ json: { people: 3, admins: 1, spend: 4.2, overCredit: [], services: [{ name: 'gateway', purpose: '', ok: true, detail: '' }], model: 'Test-Model' } }),
    ...routes,
  }
  vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init = {}) => {
    const url = new URL(String(input), 'https://llm.test')
    const method = (init.method ?? 'GET').toUpperCase()
    const body = typeof init.body === 'string' ? JSON.parse(init.body) : init.body
    calls.push({ method, path: url.pathname + url.search, body, headers: (init.headers ?? {}) as Record<string, string> })
    const handler = all[`${method} ${url.pathname}`]
    if (!handler) return new Response('{"status":"not_found"}', { status: 404 })
    const { status = 200, json, events, hang, until, offline } = handler(body, init, url)
    if (offline) throw new TypeError('Failed to fetch')
    if (events) {
      const stream = new ReadableStream<Uint8Array>({
        start(controller) {
          for (const e of events) controller.enqueue(new TextEncoder().encode(`data: ${JSON.stringify(e)}\n\n`))
          if (until)
            void until.then(() => {
              try {
                controller.close()
              } catch {
                // aborted first
              }
            })
          else if (!hang) controller.close()
          init.signal?.addEventListener('abort', () => controller.error(new DOMException('Aborted', 'AbortError')))
        },
      })
      return new Response(stream, { status: 200, headers: { 'Content-Type': 'text/event-stream' } })
    }
    if (until) {
      // A long poll: answered once it settles, or never when aborted first.
      await new Promise<void>((resolve, reject) => {
        void until.then(() => resolve(), () => resolve())
        init.signal?.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')))
      })
    }
    return new Response(status === 204 ? null : JSON.stringify(json ?? {}), { status })
  })
  return calls
}

/**
 * Compiles the chat page (its markdown, highlighting and maths) before a file's first test: the first test of a file would pay for it
 * inside its own timeout, which a busy machine runs out. Call it in a beforeAll.
 */
export const warmChat = () => import('@/pages/chat/chat-page').then(() => undefined)
