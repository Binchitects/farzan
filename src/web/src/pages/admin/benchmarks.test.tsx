// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'

const bench = { id: 'b1', key: 'arena-basics', version: '1.0.0', name: 'Arena basics', description: 'Small checks.', license: 'AGPL', kind: 'quality', source: 'builtin', tasks: 2 }
const run = (id: string, model: string, over: object = {}) => ({
  id, benchmarkKey: 'arena-basics', benchmarkVersion: '1.0.0', model, judgeModel: null, status: 'done', error: null, maxTokens: 1000, by: 'admin@example.test',
  createdAt: '2026-12-07T08:00:00Z', total: 2, scored: 2, passed: 2, score: 100, criticalFailed: 0, promptTokens: 100, completionTokens: 20, cost: 0.01,
  latencyP50Ms: 400, latencyP95Ms: 900, firstTokenP95Ms: 200, tokensPerSecond: 50, ...over,
})
const result = (taskId: string, passed: boolean) => ({ taskId, category: 'maths', critical: false, passed, score: passed ? 1 : 0, answer: '42', why: passed ? null : 'said 41', tookMs: 500, promptTokens: 10, completionTokens: 2, cost: 0 })

describe('benchmarks', () => {
  it('one is run on the models chosen, with a judge when its tasks need one', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/benchmarks': () => ({ json: [bench] }),
      'GET /api/admin/benchmarks/runs': () => ({ json: [] }),
      'GET /api/admin/benchmarks/b1': () => ({ json: { benchmark: bench, content: [{ scorer: 'exact' }, { scorer: 'judge' }] } }),
      'GET /api/admin/models': () => ({ json: { models: [{ name: 'Big', mode: 'chat' }, { name: 'Small', mode: 'chat' }, { name: 'Painter', mode: 'image_generation' }] } }),
      'POST /api/admin/benchmarks/runs': () => ({ status: 202, json: [] }),
    })
    renderApp('/admin/benchmarks')
    const list = await screen.findByRole('list', { name: 'Benchmarks' })
    await userEvent.click(within(list).getByRole('button', { name: /Run/ }))
    const dialog = await screen.findByRole('dialog', { name: 'Run Arena basics' })
    await userEvent.click(await within(dialog).findByRole('checkbox', { name: 'Small' }))
    expect(within(dialog).queryByRole('checkbox', { name: 'Painter' })).not.toBeInTheDocument()
    const start = within(dialog).getByRole('button', { name: 'Start' })
    expect(start).toBeDisabled()
    await userEvent.click(await within(dialog).findByRole('combobox', { name: 'Judge' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Big' }))
    await userEvent.click(start)
    await waitFor(() => expect(calls.find((c) => c.method === 'POST' && c.path === '/api/admin/benchmarks/runs')?.body).toEqual({
      benchmark: 'b1', models: ['Small'], judge: 'Big', maxTokens: 2000000, maxCost: null, concurrency: 1,
    }))
  })

  it('compares each model\'s latest run task by task, and opens a run', async () => {
    fakeApi(admin, {
      'GET /api/admin/benchmarks': () => ({ json: [bench] }),
      'GET /api/admin/benchmarks/runs': () => ({
        json: [run('r3', 'Small', { score: 50, passed: 1 }), run('r2', 'Big'), run('r1', 'Small', { score: 0, passed: 0, createdAt: '2026-12-01T08:00:00Z' })],
      }),
      'GET /api/admin/benchmarks/runs/r2': () => ({ json: { run: run('r2', 'Big'), results: [result('sum', true), result('city', true)] } }),
      'GET /api/admin/benchmarks/runs/r3': () => ({ json: { run: run('r3', 'Small'), results: [result('sum', false), result('city', true)] } }),
    })
    renderApp('/admin/benchmarks')
    const compared = await screen.findByRole('list', { name: 'Models compared' })
    const rows = within(compared).getAllByRole('listitem')
    expect(rows[0]).toHaveTextContent('Big100%')
    expect(rows[1]).toHaveTextContent('Small50%Before: 0% on')
    const table = await screen.findByRole('table', { name: 'Task by task' })
    const sum = (await within(table).findByRole('rowheader', { name: 'sum' })).closest('tr')!
    await waitFor(() => expect(within(sum).getByLabelText('failed')).toBeInTheDocument())
    expect(within(sum).getByLabelText('passed')).toBeInTheDocument()

    const runs = screen.getByRole('table', { name: 'Runs' })
    await userEvent.click(within(runs).getAllByRole('button', { name: 'Details' })[0])
    const dialog = await screen.findByRole('dialog', { name: 'arena-basics 1.0.0 on Small' })
    expect(await within(dialog).findByText('said 41')).toBeInTheDocument()
  })
})
