// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { NodeKind } from './graph-api'
import { ConfirmProvider } from '@/components/ui/confirm'
import { GraphPage, GraphsPage } from './graph'

const kind = (type: string, label: string, inputs: NodeKind['inputs'], outputs: NodeKind['outputs'], settings: string[] = []): NodeKind => ({
  type, label, group: 'Picture', module: null, seconds: 25, gpuMb: 12000, item: null, about: '', inputs, outputs,
  settings: settings.map((key) => ({ key, label: 'Words', field: 'words' as const, choices: null, default: null, min: null, max: null, step: null, hint: null })),
})
const kinds = [kind('text', 'Words', [], [{ name: 'out', type: 'text' }], ['text']), kind('make', 'Make a picture', [{ name: 'prompt', type: 'text', required: false }], [{ name: 'out', type: 'picture' }], ['prompt'])]
const graph = { id: 'g1', name: 'Tea', createdAt: '2026-12-22T00:00:00Z', updatedAt: '2026-12-22T00:00:00Z', doc: { version: 1, nodes: [{ id: 'make1', type: 'make', x: 10, y: 10, params: {} }], links: [] } }

function stub() {
  const sent: { url: string; method: string; body: unknown }[] = []
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET'
    if (method !== 'GET') sent.push({ url, method, body: init?.body ? JSON.parse(String(init.body)) : undefined })
    const json = (v: unknown, status = 200) => new Response(JSON.stringify(v), { status, headers: { 'Content-Type': 'application/json' } })
    if (url === '/api/media/graphs/nodes') return json(kinds)
    if (url === '/api/media/graphs/g1' && method === 'GET') return json({ graph, run: null })
    if (url === '/api/media/graphs/g2') return json({ graph: { ...graph, id: 'g2' }, run: null })
    if (url === '/api/media/graphs/g1' && method === 'PUT') return json(graph)
    if (url === '/api/media/graphs/g1/runs') return json({ id: 'r1', graphId: 'g1', target: null, status: 'working', error: null, nodes: { make1: { state: 'running', job: null, items: null, text: null, error: null, seconds: null, phase: 'Drawing', progress: 40 } }, files: {} }, 202)
    if (url === '/api/media/graphs' && method === 'GET') return json([graph])
    if (url === '/api/media/graphs' && method === 'POST') return json({ ...graph, id: 'g2' }, 201)
    if (url.startsWith('/api/media/graphs/g1/runs/r1')) return json({ id: 'r1', graphId: 'g1', target: null, status: 'working', error: null, nodes: {}, files: {} })
    return json({})
  }))
  return sent
}

const show = (path: string) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ConfirmProvider>
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/media/graphs" element={<GraphsPage />} />
          <Route path="/media/graphs/:id" element={<GraphPage />} />
        </Routes>
      </MemoryRouter>
      </ConfirmProvider>
    </QueryClientProvider>,
  )

describe('the node studio', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('lists graphs and makes a new one by name', async () => {
    const sent = stub()
    show('/media/graphs')
    expect(await screen.findByText('Tea')).toBeTruthy()
    await userEvent.type(screen.getByLabelText('Name of the new graph'), 'Product pictures')
    await userEvent.click(screen.getByRole('button', { name: /New graph/ }))
    await waitFor(() => expect(sent).toContainEqual({ url: '/api/media/graphs', method: 'POST', body: { name: 'Product pictures' } }))
  })

  it('shows the nodes, adds one from the list, saves the graph and runs it', async () => {
    const sent = stub()
    show('/media/graphs/g1')
    expect(await screen.findByLabelText('Link from Make a picture make1')).toBeTruthy()
    await userEvent.click(screen.getByRole('button', { name: /Words/ }))
    await waitFor(() => expect(sent.some((s) => s.method === 'PUT' && (s.body as { doc: { nodes: unknown[] } }).doc.nodes.length === 2)).toBe(true), { timeout: 3000 })
    // Nothing selected, the panel is the graph's: a click on the empty canvas lets go of the new node.
    await userEvent.click(screen.getByRole('application', { name: 'The graph' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Run' }))
    await waitFor(() => expect(sent.some((s) => s.url === '/api/media/graphs/g1/runs')).toBe(true))
    expect(await screen.findByRole('button', { name: /Stop after this node/ })).toBeTruthy()
  })

  it('keeps what was changed: at once on leaving, when opened again, and after undo', async () => {
    let stored = graph.doc as { nodes: unknown[] }
    vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
      const json = (v: unknown) => new Response(JSON.stringify(v), { headers: { 'Content-Type': 'application/json' } })
      if (url === '/api/media/graphs/nodes') return json(kinds)
      if (init?.method === 'PUT') stored = (JSON.parse(String(init.body)) as { doc: { nodes: unknown[] } }).doc
      return json(url === '/api/media/graphs/g1' && !init?.method?.startsWith('P') ? { graph: { ...graph, doc: stored }, run: null } : graph)
    }))
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    const open = () =>
      render(
        <QueryClientProvider client={client}>
          <ConfirmProvider>
            <MemoryRouter initialEntries={['/media/graphs/g1']}>
              <Routes>
                <Route path="/media/graphs/:id" element={<GraphPage />} />
              </Routes>
            </MemoryRouter>
          </ConfirmProvider>
        </QueryClientProvider>,
      )
    const first = open()
    await screen.findByLabelText('Link from Make a picture make1')
    await userEvent.click(screen.getByRole('button', { name: 'Words' }))
    first.unmount()
    await waitFor(() => expect(stored.nodes).toHaveLength(2))
    open()
    expect(await screen.findByLabelText('Link from Words text2')).toBeTruthy()
    await userEvent.click(screen.getByRole('button', { name: 'Words' }))
    await waitFor(() => expect(stored.nodes).toHaveLength(3), { timeout: 3000 })
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }))
    await waitFor(() => expect(stored.nodes).toHaveLength(2), { timeout: 3000 })
  })

  it('runs several times, keeps settings for who wants them folded, and goes back to an earlier run\'s graph', async () => {
    const more = { ...kind('make', 'Make a picture', [{ name: 'prompt', type: 'text', required: false }], [{ name: 'out', type: 'picture' }], ['prompt', 'negative']) }
    more.settings[1] = { ...more.settings[1], label: 'Leave out', more: true }
    const sent: { url: string; method: string; body: unknown }[] = []
    vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
      const json = (v: unknown, status = 200) => new Response(JSON.stringify(v), { status, headers: { 'Content-Type': 'application/json' } })
      if (init?.method && init.method !== 'GET') sent.push({ url, method: init.method, body: init.body ? JSON.parse(String(init.body)) : undefined })
      if (url === '/api/media/graphs/nodes') return json([more])
      if (url === '/api/media/graphs/g1/runs/old/graph') return json({ version: 1, nodes: [{ id: 'was1', type: 'make', x: 0, y: 0, params: { prompt: 'before' } }, { id: 'x', type: 'gone', x: 0, y: 0, params: {} }], links: [] })
      if (url === '/api/media/graphs/g1/runs' && init?.method === 'POST') return json({ id: 'r1', graphId: 'g1', target: null, status: 'done', error: null, nodes: {}, files: {} }, 202)
      if (url === '/api/media/graphs/g1/runs') return json([{ id: 'old', target: null, status: 'done', error: null, createdAt: '2026-12-22T00:00:00Z', finishedAt: null, graph: true, made: [{ id: 'i1', kind: 'picture', attachmentId: 'a1', thumb: true }] }])
      if (url.startsWith('/api/media/graphs/g1/runs/')) return json({ id: 'old', graphId: 'g1', target: null, status: 'done', error: null, nodes: {}, files: {} })
      if (url === '/api/media/graphs/g1' && !init?.method?.startsWith('P')) return json({ graph, run: null })
      return json(graph)
    }))
    show('/media/graphs/g1')
    const times = await screen.findByLabelText(/How many times/)
    await userEvent.tripleClick(times)
    await userEvent.keyboard('4')
    screen.getByRole('application', { name: 'The graph' }).focus()
    await userEvent.keyboard('{Control>}{Enter}{/Control}')
    await waitFor(() => expect(sent).toContainEqual({ url: '/api/media/graphs/g1/runs', method: 'POST', body: { times: 4, fresh: false } }))
    expect(screen.queryByRole('textbox', { name: 'Make a picture make1: Leave out' })).toBeNull()
    await userEvent.click(await screen.findByRole('button', { name: 'Bring its graph back' }))
    expect(await screen.findByLabelText('Link from Make a picture was1')).toBeTruthy()
    expect(screen.queryByLabelText('Link from Make a picture make1')).toBeNull()
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }))
    expect(await screen.findByLabelText('Link from Make a picture make1')).toBeTruthy()
  })
})
