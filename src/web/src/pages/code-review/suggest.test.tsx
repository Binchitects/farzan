// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeAll, describe, expect, it } from 'vitest'
import { fakeApi, member, preloadRoutes, renderApp, type Handler } from '@/test/utils'

const base = '/api/code/code-review'
const sha = (c: string) => c.repeat(40)
const limits = { maxTurns: 60, maxSeconds: 1800, maxCost: null, maxTokens: 1_000_000, cpus: 2, memoryMb: 2048, diskMb: 1024, wallSeconds: 2100 }

const task = (repo: object = {}, over: object = {}) => ({
  id: 't1', name: 'Payments', preset: 'security', prompt: '', skillMode: 'auto', skillIds: [], packIds: [], scopeId: null, model: null, mode: 'together', engine: 'quick', limits,
  repos: [{ host: 'gitlab', project: 'pay/api', refKind: null, ref: null, commit: null, ...repo }],
  defaultRef: null, shared: false, createdAt: '2027-01-01T10:00:00Z', updatedAt: '2027-01-01T10:00:00Z', mine: true, owner: 'Mo Member', lastRun: null, ...over,
})

const all = [
  { path: 'pay/api', description: 'Takes the money', defaultBranch: 'main', indexed: true },
  { path: 'pay/ledger', description: 'Keeps the books', defaultBranch: 'main', indexed: false },
  { path: 'pay/legacy', description: null, defaultBranch: 'main', indexed: false },
]
const named = (name: string, over: object = {}) => ({ name, sha: sha('b'), title: `Work on ${name}`, at: '2026-12-20T10:00:00Z', isDefault: false, ...over })

/** The fake server searches as the real one does: a part of the path, name or message, or the beginning of an id. */
const routes = (t = task()): Record<string, Handler> => ({
  [`GET ${base}/tasks`]: () => ({ json: [] }),
  [`GET ${base}/tasks/t1`]: () => ({ json: t }),
  [`GET ${base}/skills`]: () => ({ json: [] }),
  [`GET ${base}/agent`]: () => ({ json: { problem: null, limits } }),
  'GET /api/code/projects': () => ({ json: [{ path: 'pay/api', defaultBranch: 'main', indexedAt: null }] }),
  'GET /api/wiki/code/repos': () => ({ json: [{ repo: 'pay/api', branches: [{ branch: 'release/3' }] }] }),
  'GET /api/chat/config': () => ({ json: { model: 'Main', models: [{ name: 'Main', loaded: true }], presets: [], coreIntel: true, tools: [], gitlabUrl: 'https://git.corp.test', maxUploadBytes: 1, imageTypes: [] } }),
  'GET /api/core-intel/scopes': () => ({ json: { scopes: [], manage: false } }),
  [`GET ${base}/repo-search`]: (_, _init, url) => ({ json: { repos: all.filter((r) => r.path.includes(url.searchParams.get('q')!)), more: url.searchParams.get('q') === 'pay' } }),
  [`GET ${base}/repo-refs`]: (_, _init, url) => {
    const q = url.searchParams.get('q')!
    const kind = url.searchParams.get('kind')
    const refs =
      kind === 'branch' ? [named('release/3'), named('main', { isDefault: true }), named('fix/rounding')]
      : kind === 'tag' ? [named('v1.1'), named('v1.0')]
      : [named('cccccccc', { sha: sha('c'), title: 'Fix the rounding' }), named('dddddddd', { sha: sha('d'), title: 'Add the cart' })]
    return { json: { refs: refs.filter((r) => `${kind === 'commit' ? `${r.sha} ${r.title}` : r.name}`.toLowerCase().includes(q.toLowerCase())), more: false } }
  },
})

const down = { status: 503, json: { status: 'core-intel', error: 'Core Intel is not set up here.' } }
const searches = (calls: ReturnType<typeof fakeApi>, what = 'repo-search') => calls.filter((c) => c.path.startsWith(`${base}/${what}?`)).map((c) => new URLSearchParams(c.path.split('?')[1]))
const options = async () => (await screen.findAllByRole('option')).map((o) => o.textContent)

/** The page of the repositories, of a task being edited. */
async function repositories(t?: object, over: Record<string, Handler> = {}) {
  const calls = fakeApi(member, { ...routes(t as ReturnType<typeof task>), ...over })
  renderApp('/code-review/tasks/t1/edit')
  await userEvent.click(await screen.findByRole('button', { name: '2. Repositories' }))
  return { calls, rows: within(screen.getByRole('list', { name: 'The repositories' })) }
}

describe('suggestions on the repositories page', () => {
  beforeAll(() => preloadRoutes(['/code-review/tasks/t1/edit']))

  it('searches the repositories as one types, once the typing pauses, and adds one with the keyboard', async () => {
    const { calls, rows } = await repositories()
    const find = screen.getByRole('combobox', { name: 'Find a repository' })
    await userEvent.click(find)
    expect(find).toHaveAttribute('aria-expanded', 'false')
    for (const value of ['p', 'pa', 'pay']) fireEvent.change(find, { target: { value } })
    expect(await options()).toEqual(['pay/apiTakes the money', 'pay/ledgerKeeps the books', 'pay/legacy'])
    expect(searches(calls).map((q) => q.get('q'))).toEqual(['pay'])
    expect(find).toHaveAttribute('aria-expanded', 'true')
    expect(screen.getByText('There are more: type more of it.')).toBeInTheDocument()
    expect(within(screen.getByRole('option', { name: /pay\/api/ })).getByLabelText('There already')).toBeInTheDocument()

    // Narrowed by more of the name; none is marked until the arrows mark one, and Enter takes that one.
    fireEvent.change(find, { target: { value: 'pay/le' } })
    await waitFor(() => expect(screen.getAllByRole('option')).toHaveLength(2))
    expect(find).not.toHaveAttribute('aria-activedescendant')
    await userEvent.keyboard('{ArrowDown}{ArrowDown}')
    expect(screen.getByRole('option', { name: /legacy/ })).toHaveAttribute('aria-selected', 'true')
    await userEvent.keyboard('{ArrowUp}')
    expect(find).toHaveAttribute('aria-activedescendant', screen.getByRole('option', { name: /ledger/ }).id)
    await userEvent.keyboard('{Enter}')
    expect(rows.getAllByRole('listitem').map((l) => l.textContent)).toEqual([expect.stringContaining('pay/api'), expect.stringContaining('pay/ledger')])
    expect(find).toHaveValue('')
    expect(find).toHaveFocus()
    expect(screen.queryByRole('option')).not.toBeInTheDocument()
  })

  it('leaves what is typed as it is: Escape closes the suggestions, Enter without one marked adds the path, and an address is never searched', async () => {
    const { calls, rows } = await repositories()
    const find = screen.getByRole('combobox', { name: 'Find a repository' })
    fireEvent.change(find, { target: { value: 'pay/le' } })
    await options()
    await userEvent.click(find)
    await userEvent.keyboard('{Escape}')
    expect(screen.queryByRole('option')).not.toBeInTheDocument()
    expect(find).toHaveValue('pay/le')
    fireEvent.change(find, { target: { value: 'ops/tools' } })
    expect(await screen.findByText(/None you may read by that path/)).toBeInTheDocument()
    await userEvent.keyboard('{Enter}')
    expect(rows.getByText('ops/tools')).toBeInTheDocument()
    fireEvent.change(find, { target: { value: 'https://oauth2:secret@git.corp.test/pay/web' } })
    await new Promise((r) => setTimeout(r, 400))
    expect(searches(calls).map((q) => q.get('q'))).toEqual(['pay/le', 'ops/tools'])
  })

  it("suggests a repository's branches, tags and commits for its ref, and a commit chosen fills its whole id", async () => {
    const { calls, rows } = await repositories(task({ refKind: 'branch', ref: 'release/3' }))
    const branch = rows.getByRole('combobox', { name: 'Branch of pay/api' })
    // Opened with a name in it: all of them, not that one alone.
    await userEvent.click(branch)
    expect(await options()).toEqual([expect.stringContaining('release/3'), expect.stringMatching(/^main.*default$/), expect.stringContaining('fix/rounding')])
    fireEvent.change(branch, { target: { value: 'fix' } })
    await waitFor(() => expect(screen.getAllByRole('option')).toHaveLength(1))
    await userEvent.click(screen.getByRole('option'))
    expect(branch).toHaveValue('fix/rounding')
    expect(screen.queryByRole('option')).not.toBeInTheDocument()

    await userEvent.click(rows.getByRole('combobox', { name: 'Read pay/api at' }))
    await userEvent.click(await screen.findByRole('option', { name: 'A tag' }))
    await userEvent.click(rows.getByRole('combobox', { name: 'Tag of pay/api' }))
    expect(await options()).toEqual([expect.stringContaining('v1.1'), expect.stringContaining('v1.0')])
    await userEvent.click(rows.getByRole('combobox', { name: 'Read pay/api at' }))
    await userEvent.click(await screen.findByRole('option', { name: 'A commit' }))
    const commit = rows.getByRole('combobox', { name: 'Commit of pay/api' })
    fireEvent.change(commit, { target: { value: 'rounding' } })
    const found = await screen.findByRole('option', { name: /Fix the rounding/ })
    expect(commit).not.toBeInvalid()
    expect(found).toHaveTextContent(/^cccccccc Fix the rounding.*2026/)
    await userEvent.click(found)
    expect(commit).toHaveValue(sha('c'))
    expect(screen.getByRole('button', { name: 'Next' })).toBeEnabled()
    // Left unfinished, the words are no commit, and the field says so.
    await userEvent.click(commit)
    fireEvent.change(commit, { target: { value: 'rounding' } })
    expect(commit).not.toBeInvalid()
    await userEvent.tab()
    expect(commit).toBeInvalid()
    expect(searches(calls, 'repo-refs').map((q) => [q.get('project'), q.get('kind'), q.get('q'), q.get('ref')])).toEqual([
      ['pay/api', 'branch', '', null],
      ['pay/api', 'branch', 'fix', null],
      ['pay/api', 'tag', '', null],
      ['pay/api', 'commit', 'rounding', null],
    ])
  })

  it('suggests where the changes of a report start: its tags, and the commits of the ref it is read at', async () => {
    const { calls, rows } = await repositories(task({ refKind: 'branch', ref: 'release/3', fromKind: 'commit', from: sha('e') }, { preset: 'change-report', period: { days: 14 } }))
    const from = rows.getByRole('combobox', { name: 'Commit the changes of pay/api start after' })
    fireEvent.change(from, { target: { value: 'cart' } })
    await userEvent.click(await screen.findByRole('option', { name: /Add the cart/ }))
    expect(from).toHaveValue(sha('d'))
    expect(searches(calls, 'repo-refs').map((q) => q.get('ref'))).toEqual(['release/3'])
    await userEvent.click(rows.getByRole('combobox', { name: 'Changes of pay/api since' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Since a tag' }))
    await userEvent.click(rows.getByRole('combobox', { name: 'Tag the changes of pay/api start after' }))
    await userEvent.click(await screen.findByRole('option', { name: /v1\.0/ }))
    expect(rows.getByRole('combobox', { name: 'Tag the changes of pay/api start after' })).toHaveValue('v1.0')
  })

  it('goes on by hand when Core Intel cannot answer: paths and refs are typed, and the indexed branches still suggested', async () => {
    const { calls, rows } = await repositories(task({ refKind: 'branch', ref: 'main' }), { [`GET ${base}/repo-search`]: () => down, [`GET ${base}/repo-refs`]: () => down })
    const find = screen.getByRole('combobox', { name: 'Find a repository' })
    fireEvent.change(find, { target: { value: 'ops/tools' } })
    await waitFor(() => expect(searches(calls)).toHaveLength(1))
    expect(screen.queryByRole('option')).not.toBeInTheDocument()
    expect(screen.queryByText(/None you may read by that path/)).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Add' }))
    expect(rows.getByText('ops/tools')).toBeInTheDocument()
    await userEvent.click(rows.getByRole('combobox', { name: 'Branch of pay/api' }))
    expect(await options()).toEqual(['release/3', 'main'])
    await userEvent.click(screen.getByRole('option', { name: 'release/3' }))
    expect(rows.getByRole('combobox', { name: 'Branch of pay/api' })).toHaveValue('release/3')
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })
})
