// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'

const step = (users: number, p95: number, over: object = {}) => ({
  users, seconds: 30, requests: 100, ok: 100, errors: 0, errorKinds: {}, firstTokenP50Ms: 100, firstTokenP95Ms: 200, firstTokenP99Ms: 300,
  latencyP50Ms: p95 / 2, latencyP95Ms: p95, latencyP99Ms: p95 * 1.2, outputTokens: 1000, tokensPerSecond: users * 10, tokensPerSecondPerUser: 10, peakInFlight: users,
  gpuBusyPercent: 80, vramMiB: 40960, powerWatts: 600, queueDepth: 2, stoppedEarly: false, ...over,
})
const params = { startUsers: 4, stepUsers: 4, maxUsers: 12, stepSeconds: 30, thinkSeconds: 1, promptSet: 'questions', promptTokens: 64, maxTokens: 128, stream: true, requestTimeoutSeconds: 120, stopErrorPercent: 50, kneeLatencyMs: 5000, kneeErrorPercent: 1, kneePercentile: 95 }
const estimate = { steps: [4, 8, 12], peakUsers: 12, seconds: 90, requests: 500, outputTokens: 64000, filesSoft: 1024, filesOpen: 80, filesNeeded: 220, connections: 12, needsConfirm: false, reasons: [], problems: [] }
const row = (id: string, over: object = {}) => ({
  id, model: 'Big', target: 'gateway', status: 'done', error: null, stepsDone: 3, peakTokensPerSecond: 120, peakUsers: 12, kneeUsers: 8, by: 'admin@example.test',
  startedAt: '2026-12-25T08:00:00Z', finishedAt: '2026-12-25T08:02:00Z', parameters: params, preflight: estimate, ...over,
})
const detail = (id: string, over: object = {}) => ({ ...row(id), steps: [step(4, 800), step(8, 4000), step(12, 9000, { errors: 3, ok: 97, errorKinds: { timeout: 3 } })], ...over })

const models = { 'GET /api/admin/models': () => ({ json: { models: [{ name: 'Big', mode: 'chat' }, { name: 'Painter', mode: 'image_generation' }] } }) }

async function openLoad() {
  renderApp('/admin/benchmarks')
  await userEvent.click(await screen.findByRole('tab', { name: 'Load test' }))
}

describe('load test', () => {
  it('shows what it would take and starts only with the confirm a big test needs', async () => {
    const big = { ...estimate, peakUsers: 1024, needsConfirm: true, reasons: ['1024 users ask at once.'], steps: [64, 128] }
    const calls = fakeApi(admin, {
      'GET /api/admin/benchmarks': () => ({ json: [] }),
      'GET /api/admin/benchmarks/runs': () => ({ json: [] }),
      'GET /api/admin/benchmarks/load/runs': () => ({ json: [] }),
      'POST /api/admin/benchmarks/load/estimate': () => ({ json: big }),
      'POST /api/admin/benchmarks/load/runs': () => ({ status: 202, json: { id: 'n1' } }),
      'GET /api/admin/benchmarks/load/runs/n1': () => ({ json: detail('n1', { status: 'running', stepsDone: 0, steps: [] }) }),
      ...models,
    })
    await openLoad()
    await userEvent.click(await screen.findByRole('combobox', { name: 'Model' }))
    const options = await screen.findAllByRole('option')
    // A picture model is not asked: only chat models.
    expect(options.map((o) => o.textContent)).toEqual(['Big'])
    await userEvent.click(options[0]!)
    await userEvent.clear(screen.getByLabelText('Up to'))
    await userEvent.type(screen.getByLabelText('Up to'), '1024')
    // 1 to 1024 by 4 would be 256 steps: at most 64.
    expect(screen.getByRole('button', { name: /Review and start/ })).toBeDisabled()
    expect(screen.getByText(/At most 64 steps/)).toBeInTheDocument()
    await userEvent.clear(screen.getByLabelText('Add each step'))
    await userEvent.type(screen.getByLabelText('Add each step'), '64')
    await userEvent.click(screen.getByRole('button', { name: /Review and start/ }))

    const dialog = await screen.findByRole('dialog', { name: 'Start this load test on Big?' })
    const list = within(dialog).getByRole('list', { name: 'What it would take' })
    expect(list).toHaveTextContent('Up to 1024 users at once')
    expect(list).toHaveTextContent('open files needed about 220')
    const start = within(dialog).getByRole('button', { name: 'Start' })
    // A big test: it does not start until it is confirmed.
    expect(start).toBeDisabled()
    await userEvent.click(within(dialog).getByRole('checkbox'))
    expect(start).toBeEnabled()
    await userEvent.click(start)
    await waitFor(() => {
      const post = calls.find((c) => c.method === 'POST' && c.path === '/api/admin/benchmarks/load/runs')
      expect(post?.body).toMatchObject({ model: 'Big', target: 'gateway', confirm: true, parameters: { maxUsers: 1024, stream: true, kneeLatencyMs: 10000 } })
    })
    // The run's page opens, with its stop.
    expect(await screen.findByRole('dialog', { name: 'Load test of Big' })).toBeInTheDocument()
    expect(await screen.findByRole('button', { name: 'Stop the test' })).toBeInTheDocument()
  })

  it('does not start when the open files limit cannot hold the users, and says so', async () => {
    fakeApi(admin, {
      'GET /api/admin/benchmarks': () => ({ json: [] }),
      'GET /api/admin/benchmarks/runs': () => ({ json: [] }),
      'GET /api/admin/benchmarks/load/runs': () => ({ json: [] }),
      'POST /api/admin/benchmarks/load/estimate': () => ({ json: { ...estimate, filesNeeded: 1300, problems: ['1024 users need about 1,300 open files, and this service may open 1,024.'] } }),
      ...models,
    })
    await openLoad()
    await userEvent.click(await screen.findByRole('combobox', { name: 'Model' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Big' }))
    await userEvent.click(screen.getByRole('button', { name: /Review and start/ }))
    const dialog = await screen.findByRole('dialog', { name: 'Start this load test on Big?' })
    expect(within(dialog).getByRole('alert')).toHaveTextContent('may open 1,024')
    expect(within(dialog).getByRole('button', { name: 'Start' })).toBeDisabled()
  })

  it('asks the engine straight with no streaming, and the gateway always streams', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/benchmarks': () => ({ json: [] }),
      'GET /api/admin/benchmarks/runs': () => ({ json: [] }),
      'GET /api/admin/benchmarks/load/runs': () => ({ json: [] }),
      'POST /api/admin/benchmarks/load/estimate': () => ({ json: estimate }),
      ...models,
    })
    await openLoad()
    expect(await screen.findByRole('checkbox', { name: /Stream the answers/ })).toBeDisabled()
    await userEvent.click(screen.getByRole('combobox', { name: 'Ask' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Straight to the engine' }))
    const stream = screen.getByRole('checkbox', { name: /Stream the answers/ })
    expect(stream).toBeEnabled()
    await userEvent.click(stream)
    await userEvent.click(screen.getByRole('combobox', { name: 'Model' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Big' }))
    // A model of several copies: one copy is asked.
    await userEvent.type(screen.getByRole('spinbutton', { name: 'Copy' }), '2')
    await userEvent.click(screen.getByRole('button', { name: /Review and start/ }))
    await screen.findByRole('dialog', { name: 'Start this load test on Big@2?' })
    expect(calls.find((c) => c.path === '/api/admin/benchmarks/load/estimate')?.body).toMatchObject({ model: 'Big@2', target: 'engine', parameters: { stream: false } })
  })

  it('lists the tests, stops a running one at once, and opens one with its curves, knee and every step', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/benchmarks': () => ({ json: [] }),
      'GET /api/admin/benchmarks/runs': () => ({ json: [] }),
      'GET /api/admin/benchmarks/load/runs': () => ({ json: [row('r2', { status: 'running', stepsDone: 1, kneeUsers: 4, peakUsers: 4, peakTokensPerSecond: 40 }), row('r1')] }),
      'GET /api/admin/benchmarks/load/runs/r1': () => ({ json: detail('r1') }),
      'POST /api/admin/benchmarks/load/runs/r2/stop': () => ({ status: 204 }),
      ...models,
    })
    await openLoad()
    const table = await screen.findByRole('table', { name: 'Load tests' })
    expect(within(table).getAllByRole('row')[1]).toHaveTextContent('Running 1/3')
    await userEvent.click(within(table).getByRole('button', { name: 'Stop the test of Big' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.path.endsWith('/r2/stop'))).toBe(true))

    await userEvent.click(within(table).getAllByRole('button', { name: 'Details' })[1]!)
    const dialog = await screen.findByRole('dialog', { name: 'Load test of Big' })
    // The knee the test was started with: 5 s at p95 holds 4 users (8 users wait 4 s...) — 8 is within 5 s.
    expect(await within(dialog).findByRole('status')).toHaveTextContent('carries 8 users')
    for (const name of ['Tokens a second, by users', 'Wait for the whole answer, by users', 'Wait for the first word, by users', 'Answers that failed, %, by users'])
      expect(within(dialog).getByRole('img', { name })).toBeInTheDocument()
    const steps = within(dialog).getByRole('table', { name: 'Steps' })
    expect(within(steps).getByRole('rowheader', { name: /^8\s*Knee/ })).toBeInTheDocument()
    expect(steps).toHaveTextContent('3 timeout')
    expect(steps).toHaveTextContent('80%')
    expect(steps).toHaveTextContent('40 GiB')
    expect(steps).toHaveTextContent('600 W')

    // A looser limit moves the knee, here in the page, with no new test.
    const latency = within(dialog).getByRole('spinbutton', { name: 'Knee: latency up to, seconds' })
    await userEvent.clear(latency)
    await userEvent.type(latency, '10')
    expect(within(dialog).getByRole('status')).toHaveTextContent('carries 8 users')
    await userEvent.clear(within(dialog).getByRole('spinbutton', { name: 'errors up to, %' }))
    await userEvent.type(within(dialog).getByRole('spinbutton', { name: 'errors up to, %' }), '5')
    expect(within(dialog).getByRole('status')).toHaveTextContent('carries 12 users')
  })

  it('puts tests side by side', async () => {
    fakeApi(admin, {
      'GET /api/admin/benchmarks': () => ({ json: [] }),
      'GET /api/admin/benchmarks/runs': () => ({ json: [] }),
      'GET /api/admin/benchmarks/load/runs': () => ({ json: [row('r2', { kneeUsers: 12, peakTokensPerSecond: 200 }), row('r1')] }),
      'GET /api/admin/benchmarks/load/runs/r1': () => ({ json: detail('r1') }),
      'GET /api/admin/benchmarks/load/runs/r2': () => ({ json: detail('r2', { kneeUsers: 12, peakTokensPerSecond: 200 }) }),
      ...models,
    })
    await openLoad()
    const boxes = await screen.findAllByRole('checkbox', { name: /^Compare the test of Big/ })
    await userEvent.click(boxes[0]!)
    expect(screen.queryByRole('region', { name: 'Compare load tests' })).not.toBeInTheDocument()
    await userEvent.click(boxes[1]!)
    const compared = await screen.findByRole('region', { name: 'Compare load tests' })
    expect(await within(compared).findByRole('img', { name: 'Compared: tokens a second, by users' })).toBeInTheDocument()
    const table = within(compared).getByRole('table', { name: 'Load tests compared' })
    expect(table).toHaveTextContent('200 at 12')
    expect(table).toHaveTextContent('p95 ≤ 5.00 s')
  })
})

describe('quick test', () => {
  it('is one quick check of a model, a picture model by what it makes', async () => {
    fakeApi(admin, {
      'GET /api/admin/benchmarks': () => ({ json: [] }),
      'GET /api/admin/benchmarks/runs': () => ({ json: [] }),
      'GET /api/admin/benchmarks/quick/models/Painter': () => ({
        json: [
          {
            id: 'q2', model: 'Painter', kind: 'capacity', status: 'done', error: null, startedAt: '2026-11-26T10:00:00Z', finishedAt: '2026-11-26T10:01:00Z',
            results: { unit: 'pictures', levels: [{ atOnce: 1, perMinute: 4.5, secondsEach: 13.3, failed: 0, seconds: 13.3 }], best: { atOnce: 1, perMinute: 4.5 } },
          },
          {
            id: 'q1', model: 'Painter', kind: 'capability', status: 'done', error: null, startedAt: '2026-11-26T09:59:00Z', finishedAt: '2026-11-26T10:00:00Z',
            results: { tests: [{ id: 'picture', title: 'Makes a picture', skill: 'pictures', passed: true, why: null, ms: 12000, tokens: 0, answer: '1024×1024, 900 KB' }], passed: 1, total: 1 },
          },
        ],
      }),
      'GET /api/admin/models': () => ({ json: { models: [{ name: 'Big', mode: 'chat' }, { name: 'Painter', mode: 'image_generation' }, { name: 'Voice', mode: 'embedding' }] } }),
    })
    renderApp('/admin/benchmarks')
    await userEvent.click(await screen.findByRole('tab', { name: 'Quick test' }))
    await userEvent.click(await screen.findByRole('combobox', { name: 'Model' }))
    // Chat and media models; not an embedding model.
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual(['Big', 'Painter'])
    await userEvent.click(screen.getByRole('option', { name: 'Painter' }))
    await userEvent.click(screen.getByRole('button', { name: 'Test' }))
    const dialog = await screen.findByRole('dialog', { name: 'Test Painter' })
    expect(dialog).toHaveTextContent('It makes a picture, as big as asked')
    expect(await within(dialog).findByRole('region', { name: 'Capacity' })).toHaveTextContent('4.5 pictures a minute, 1 at once')
    expect(within(dialog).getByRole('table', { name: 'At once' })).toHaveTextContent('13.3 s')
  })
})
