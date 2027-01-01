// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeAll, describe, expect, it } from 'vitest'
import { fakeApi, member, preloadRoutes, renderApp, type Handler } from '@/test/utils'
import { readRepository } from '@/lib/repositories'
import { refLabel, refProblem } from './tasks-api'

const base = '/api/code/code-review'

const limits = { maxTurns: 60, maxSeconds: 1800, maxCost: null, maxTokens: 1_000_000, cpus: 2, memoryMb: 2048, diskMb: 1024, wallSeconds: 2100 }

const task = (over: object = {}) => ({
  id: 't1', name: 'Payments nightly', preset: 'security', prompt: '', skillMode: 'auto', skillIds: [], packIds: [], scopeId: null, model: null, mode: 'together', engine: 'quick', limits,
  repos: [{ host: 'gitlab', project: 'pay/api', refKind: 'branch', ref: 'release/3', commit: null }, { host: 'gitlab', project: 'pay/web', refKind: null, ref: null, commit: null }],
  defaultRef: null, shared: false, createdAt: '2027-01-01T10:00:00Z', updatedAt: '2027-01-01T10:00:00Z', mine: true, owner: 'Mo Member',
  lastRun: { id: 'r1', status: 'done', step: null, error: null, trigger: 'manual', createdAt: '2027-01-01T02:00:00Z', finishedAt: '2027-01-01T02:20:00Z', open: { high: 2 } }, ...over,
})

const run = (over: object = {}) => ({
  id: 'r1', taskId: 't1', task: 'Payments nightly', preset: 'security', mode: 'together', engine: 'quick', exitReason: null, status: 'done', step: null, model: 'Main', batchId: 'b1', promptTokens: 1200, completionTokens: 300, error: null, trigger: 'manual',
  repos: [{ host: 'gitlab', project: 'pay/api', refKind: 'branch', ref: 'release/3', commit: 'a'.repeat(40) }, { host: 'gitlab', project: 'pay/web', refKind: 'branch', ref: 'main', commit: null }],
  createdAt: '2027-01-01T02:00:00Z', startedAt: '2027-01-01T02:00:01Z', finishedAt: '2027-01-01T02:20:00Z', by: 'Mo Member', mine: true, open: { high: 2 }, ...over,
})

const common: Record<string, Handler> = {
  [`GET ${base}/runs/loose`]: () => ({ json: { earlier: 0, other: 0 } }),
  [`GET ${base}/skills`]: () => ({
    json: [
      { id: 'k1', name: 'retry', title: 'Resilience', description: 'Judging retries', from: 'yours', auto: true, problem: null },
      { id: 'k2', name: 'sql', title: 'Queries', description: 'Judging SQL', from: 'company', auto: true, problem: null },
      { id: 'k3', name: 'quiet', title: 'Quiet', description: 'Only when named', from: 'yours', auto: false, problem: null },
      { id: 'k4', name: 'file', title: 'One file', description: 'For a file', from: 'yours', auto: false, problem: 'One file needs file.' },
    ],
  }),
  [`GET ${base}/tasks`]: () => ({ json: [] }),
  [`GET ${base}/agent`]: () => ({ json: { problem: null, limits } }),
  'GET /api/code/projects': () => ({ json: [{ path: 'pay/api', defaultBranch: 'main', indexedAt: null }, { path: 'pay/web', defaultBranch: 'main', indexedAt: null }, { path: 'github:acme/web', defaultBranch: 'trunk', indexedAt: null }] }),
  'GET /api/wiki/code/repos': () => ({ json: [{ repo: 'pay/api', branches: [{ branch: 'release/3' }] }] }),
  'GET /api/chat/config': () => ({ json: { model: 'Main', models: [{ name: 'Main', loaded: true }, { name: 'Small', loaded: true }], presets: [], coreIntel: true, tools: [], gitlabUrl: 'https://git.corp.test', maxUploadBytes: 1, imageTypes: [] } }),
  'GET /api/core-intel/scopes': () => ({ json: { scopes: [{ id: 'sc1', key: 'pay', name: 'Payments', description: '', parent: null, role: 'read' }], manage: false } }),
  'GET /api/core-intel/sources': () => ({ status: 403, json: { error: 'For people who make or change scopes.' } }),
}

const next = () => userEvent.click(screen.getByRole('button', { name: 'Next' }))

describe('code review tasks', () => {
  beforeAll(() => preloadRoutes(['/code-review', '/code-review/tasks/new', '/code-review/tasks/t1', '/code-review/tasks/t1/edit', '/code-review/runs/r1', '/code-review/results/earlier']))

  it('shows the tasks and nothing else: a row opens its task, its button runs it, and results of no task are a line apart', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`GET ${base}/tasks`]: () => ({ json: [task(), task({ id: 't2', name: 'Retries', preset: 'custom', model: 'Small', shared: true, mine: false, owner: 'Ana', lastRun: null, repos: [task().repos[0]] })] }),
      [`GET ${base}/runs/loose`]: () => ({ json: { earlier: 3, other: 0 } }),
      [`GET ${base}/tasks/t1`]: () => ({ json: task() }),
      [`GET ${base}/runs`]: () => ({ json: [run()] }),
      [`POST ${base}/tasks/t2/run`]: () => ({ status: 202, json: { id: 'r2' } }),
      [`GET ${base}/runs/r2`]: () => ({ json: { run: run({ id: 'r2', status: 'queued' }), summary: null, scans: [] } }),
    })
    const { router } = renderApp('/code-review')
    const row = (await screen.findByRole('link', { name: 'Payments nightly' })).closest('tr')!
    expect(within(row).getAllByRole('cell').map((c) => c.textContent)).toEqual(['Payments nightly', 'Security', '2', 'Default', expect.stringMatching(/Done2 high$/), 'You', expect.stringMatching(/Run$/)])
    expect((screen.getByRole('link', { name: 'Retries' })).closest('tr')).toHaveTextContent(/Custom1SmallNot run yetAna/)
    expect(screen.getAllByRole('table')).toHaveLength(1)
    expect(await screen.findByRole('link', { name: /Earlier security reports/ })).toHaveTextContent('3 results')
    expect(screen.queryByRole('link', { name: /Other results/ })).not.toBeInTheDocument()

    await userEvent.click(within(row).getByText('Security'))
    await waitFor(() => expect(router.state.location.pathname).toBe('/code-review/tasks/t1'))
    expect(await screen.findByRole('heading', { name: 'Run history' })).toBeInTheDocument()
    await router.navigate('/code-review')
    await userEvent.click(await screen.findByRole('button', { name: 'Run Retries' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/code-review/runs/r2'))
    expect(calls.some((c) => c.method === 'POST' && c.path === `${base}/tasks/t2/run`)).toBe(true)
    expect(await screen.findByText('Your code reviews run one at a time.')).toBeInTheDocument()
  })

  it('makes a task in three pages: its type, prompt and skills; its repositories, each at its own ref; and a look at it, to save and run', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`POST ${base}/tasks`]: () => ({ status: 201, json: task({ id: 't1' }) }),
      [`POST ${base}/tasks/t1/run`]: () => ({ status: 202, json: { id: 'r1' } }),
      [`GET ${base}/runs/r1`]: () => ({ json: { run: run(), summary: null, scans: [] } }),
    })
    const { router } = renderApp('/code-review/tasks/new')
    const pages = within(await screen.findByRole('list', { name: 'Pages' }))
    expect(pages.getAllByRole('button').map((b) => b.textContent)).toEqual(['1. Type, prompt and skills', '2. Repositories', '3. Overview'])
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled()
    expect(pages.getByRole('button', { name: '2. Repositories' })).toBeDisabled()
    await userEvent.type(screen.getByLabelText('Name'), 'Payments')
    await userEvent.type(screen.getByLabelText('What matters to you'), 'Mind the tenants.')
    expect(screen.queryByLabelText('Runs')).not.toBeInTheDocument()

    // Skills: what automatic means; found by words and by kind; ticked all at once, as many as there are.
    expect(await screen.findByText(/reads the names and descriptions of the 2 skills it may choose/)).toBeInTheDocument()
    expect(screen.getByRole('checkbox', { name: 'One file' })).toBeDisabled()
    await userEvent.type(screen.getByLabelText('Search skills'), 'judging')
    expect(screen.queryByRole('checkbox', { name: 'Quiet' })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: /Tick all/ }))
    await userEvent.clear(screen.getByLabelText('Search skills'))
    await userEvent.click(screen.getByRole('combobox', { name: 'Which skills' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Chosen' }))
    expect(within(screen.getByRole('list', { name: 'Skills' })).getAllByRole('checkbox')).toHaveLength(2)
    await userEvent.click(screen.getByRole('checkbox', { name: 'Queries' }))
    await next()

    // Repositories: from the list, a branch's page pasted, and one typed; another host's address goes no further.
    await userEvent.click(await screen.findByRole('button', { name: 'pay/api' }))
    const find = screen.getByLabelText('Find a repository')
    await userEvent.click(find)
    await userEvent.paste('https://git.corp.test/pay/web/-/tree/release/3')
    await userEvent.type(find, 'https://github.com/octo/app{Enter}')
    expect(screen.getByText('github.com is not the connected GitLab (git.corp.test).')).toBeInTheDocument()
    await userEvent.clear(find)
    await userEvent.type(find, 'ops/tools{Enter}')
    expect(screen.queryByRole('button', { name: /GitHub|Gitea/ })).not.toBeInTheDocument()
    const repos = within(screen.getByRole('list', { name: 'The repositories' }))
    expect(repos.getAllByRole('listitem')).toHaveLength(3)
    expect(repos.getByLabelText('Branch of pay/web')).toHaveValue('release/3')
    await userEvent.click(repos.getByRole('combobox', { name: 'Read ops/tools at' }))
    await userEvent.click(await screen.findByRole('option', { name: 'A commit' }))
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled()
    expect(screen.getByText('ops/tools: name its commit.')).toBeInTheDocument()
    await userEvent.type(repos.getByLabelText('Commit of ops/tools'), '1a2b3c4')
    await userEvent.type(screen.getByLabelText('Ref for those that name none'), 'develop')
    await userEvent.click(screen.getByRole('radio', { name: 'Separate' }))
    expect(repos.queryByRole('combobox', { name: /Changes of/ })).not.toBeInTheDocument()
    await next()

    // The look: all of it, each part a press away.
    expect(screen.getByText('Mind the tenants.')).toBeInTheDocument()
    expect(screen.getByText('The model chooses for each repository; always: Resilience')).toBeInTheDocument()
    expect(within(screen.getByRole('list', { name: 'The repositories' })).getAllByRole('listitem').map((l) => l.textContent)).toEqual(["pay/api (the task's ref (develop))", 'pay/web (branch release/3)', 'ops/tools (commit 1a2b3c4)'])
    await userEvent.click(screen.getByRole('button', { name: 'Change type, prompt and skills' }))
    expect(screen.getByLabelText('Name')).toHaveValue('Payments')
    await userEvent.click(pages.getByRole('button', { name: '3. Overview' }))
    await userEvent.click(screen.getByRole('button', { name: 'Save and run' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/code-review/runs/r1'))
    expect(calls.find((c) => c.method === 'POST' && c.path === `${base}/tasks`)?.body).toEqual({
      name: 'Payments', preset: 'security', mode: 'separate', engine: 'quick', prompt: 'Mind the tenants.', skillMode: 'auto', skillIds: ['k1'], scopeId: null, model: null, defaultRef: 'develop', shared: false,
      repos: [
        { host: 'gitlab', project: 'pay/api', refKind: null, ref: null },
        { host: 'gitlab', project: 'pay/web', refKind: 'branch', ref: 'release/3' },
        { host: 'gitlab', project: 'ops/tools', refKind: 'commit', ref: '1a2b3c4' },
      ],
    })
  })

  it('says when a task was saved and its run did not start', async () => {
    fakeApi(member, {
      ...common,
      [`GET ${base}/tasks/t1`]: () => ({ json: task() }),
      [`GET ${base}/runs`]: () => ({ json: [] }),
      [`PUT ${base}/tasks/t1`]: () => ({ json: task() }),
      [`POST ${base}/tasks/t1/run`]: () => ({ status: 429, json: { error: 'Five of your runs wait already.' } }),
    })
    const { router } = renderApp('/code-review/tasks/t1/edit')
    await userEvent.click(await screen.findByRole('button', { name: 'Save and run' }))
    expect(await screen.findByText(/It is saved, and did not start: Five of your runs wait already/)).toBeInTheDocument()
    await waitFor(() => expect(router.state.location.pathname).toBe('/code-review/tasks/t1'))
  })

  it('changes a task from its overview: packs, a model and a scope for a question of one\'s own, and what the server refused', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`GET ${base}/tasks/t1`]: () => ({ json: task({ skillIds: ['k1', 'lost'] }) }),
      [`PUT ${base}/tasks/t1`]: () => ({ status: 400, json: { error: 'No pack named "nope" is installed.' } }),
    })
    renderApp('/code-review/tasks/t1/edit')
    expect(await screen.findByRole('button', { name: 'Save' })).toBeEnabled()
    await userEvent.click(screen.getByRole('button', { name: 'Change type, prompt and skills' }))
    expect(screen.queryByLabelText('Knowledge packs')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('radio', { name: 'Custom' }))
    expect(screen.getByText('Say what to look for.')).toBeInTheDocument()
    await userEvent.type(screen.getByLabelText('What to look for'), 'Find retries without a limit.')
    await userEvent.click(screen.getByRole('radio', { name: 'Only those I tick' }))
    await userEvent.click(await screen.findByRole('button', { name: 'Take it out' }))
    await userEvent.type(screen.getByLabelText('Knowledge packs'), 'qa, nope')
    await userEvent.click(screen.getByRole('combobox', { name: 'Model' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Small' }))
    await userEvent.click(screen.getByRole('combobox', { name: 'Scope' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Payments' }))
    await userEvent.click(screen.getByRole('button', { name: '3. Overview' }))
    await userEvent.click(screen.getByRole('button', { name: 'Save' }))
    expect(await screen.findByText('No pack named "nope" is installed.')).toBeInTheDocument()
    expect(calls.find((c) => c.method === 'PUT')?.body).toMatchObject({ preset: 'custom', prompt: 'Find retries without a limit.', skillMode: 'fixed', skillIds: ['k1'], packIds: ['qa', 'nope'], model: 'Small', scopeId: 'sc1' })
  })

  it('counts a change report over a period, and each repository from a tag or a commit of its own', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`GET ${base}/tasks/t1`]: () => ({ json: task() }),
      [`PUT ${base}/tasks/t1`]: () => ({ status: 403, json: { error: 'Change reports are for reviews admins here.' } }),
    })
    renderApp('/code-review/tasks/t1/edit')
    await userEvent.click(await screen.findByRole('button', { name: 'Change type, prompt and skills' }))
    await userEvent.click(screen.getByRole('radio', { name: 'Change report' }))
    expect(screen.queryByRole('radio', { name: 'Agentic' })).not.toBeInTheDocument()
    await next()
    await userEvent.click(screen.getByRole('radio', { name: 'Since a ref' }))
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled()
    await userEvent.type(screen.getByLabelText('Commits this ref has not'), 'v1.2')
    await userEvent.click(screen.getByRole('combobox', { name: 'Changes of pay/web since' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Since a tag' }))
    expect(screen.getByText('pay/web: name the tag its changes start after.')).toBeInTheDocument()
    await userEvent.type(screen.getByLabelText('Tag the changes of pay/web start after'), 'web-7')
    await next()
    expect(screen.getByText('pay/web')).toHaveTextContent('pay/web (its default branch, since tag web-7)')
    await userEvent.click(screen.getByRole('button', { name: 'Save' }))
    expect(await screen.findByText('Change reports are for reviews admins here.')).toBeInTheDocument()
    const sent = () => calls.filter((c) => c.method === 'PUT').at(-1)?.body as { preset: string; period: object; repos: object[] }
    expect(sent()).toMatchObject({ preset: 'change-report', period: { sinceRef: 'v1.2' } })
    expect(sent().repos).toEqual([{ host: 'gitlab', project: 'pay/api', refKind: 'branch', ref: 'release/3' }, { host: 'gitlab', project: 'pay/web', refKind: null, ref: null, fromKind: 'tag', from: 'web-7' }])

    await userEvent.click(screen.getByRole('button', { name: 'Change repositories' }))
    await userEvent.click(screen.getByRole('radio', { name: 'Dates' }))
    fireEvent.change(screen.getByLabelText('From (UTC)'), { target: { value: '2026-10-01' } })
    fireEvent.change(screen.getByLabelText('To, that day too'), { target: { value: '2026-09-30' } })
    expect(screen.getByText('The last day is before the first.')).toBeInTheDocument()
    fireEvent.change(screen.getByLabelText('To, that day too'), { target: { value: '2026-10-31' } })
    await next()
    await userEvent.click(screen.getByRole('button', { name: 'Save' }))
    await waitFor(() => expect(sent().period).toEqual({ from: '2026-10-01', to: '2026-10-31' }))
  })

  it('lists the results from before the tasks, older ones on asking, each to open and for an admin alone to delete', async () => {
    const many = Array.from({ length: 100 }, (_, i) => run({ id: `e${i}`, taskId: null, task: i ? `Old ${i}` : null, trigger: 'earlier', repos: [run().repos[0]] }))
    fakeApi(member, {
      ...common,
      [`GET ${base}/runs`]: (_body, _init, url) => ({ json: url.searchParams.get('skip') === '100' ? [run({ id: 'last', taskId: null, task: 'The first ever', trigger: 'earlier' })] : many }),
      [`GET ${base}/runs/e0`]: () => ({
        json: {
          run: many[0], summary: 'One weakness.', scans: [], across: {
            weaknesses: [{ cwe: 'CWE-89', title: 'CWE-89: SQL Injection (Base)', worst: 'high', findings: 2, repositories: ['pay/api', 'pay/web'] }],
            packages: [{ package: 'Newtonsoft.Json', advisories: 'GHSA-5crp-9r3c-p9vr', worst: 'high', repositories: ['pay/api', 'pay/web'] }], withSecrets: ['pay/api'],
          },
          findings: [{ id: 'f1', scanId: 's1', project: 'pay/api', ref: null, kind: 'code', path: 'a.cs', line: 3, severity: 'high', title: 'SQL from the request', exploited: false, state: 'open' }],
        },
      }),
    })
    const { router } = renderApp('/code-review/results/earlier')
    // One nobody named goes by its repository.
    expect(await screen.findByRole('link', { name: 'pay/api' })).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Older ones' }))
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Older ones' })).not.toBeInTheDocument())
    expect(screen.queryByRole('button', { name: /New task|Run/ })).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('link', { name: 'pay/api' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/code-review/runs/e0'))
    expect(await screen.findByText('One weakness.')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Earlier security reports' })).toHaveAttribute('href', '/code-review/results/earlier')
    expect(screen.getByRole('link', { name: /SQL from the request/ })).toHaveAttribute('href', '/code-review/scans/s1')
    expect(screen.getByText(/Secrets in the code or history of pay\/api/)).toBeInTheDocument()
    expect(within(screen.getByRole('table', { name: 'Weaknesses in more than one' })).getByText('pay/api, pay/web')).toBeInTheDocument()
    expect(within(screen.getByRole('table', { name: 'Vulnerable packages in more than one' })).getByText('Newtonsoft.Json')).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /Markdown/ })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument()
  })

  it('sends the address of an old review of several repositories to its result', async () => {
    fakeApi(member, { ...common, [`GET ${base}/runs/b7`]: () => ({ json: { run: run({ id: 'b7', taskId: null, task: 'Payments', trigger: 'earlier' }), summary: null, scans: [] } }) })
    const { router } = renderApp('/code-review/batches/b7')
    expect(await screen.findByRole('heading', { name: 'Payments' })).toBeInTheDocument()
    expect(router.state.location.pathname).toBe('/code-review/runs/b7')
  })

  it('shows a change report: every score with its commits and basis, what is not detectable, and the rules', async () => {
    const sha = 'c'.repeat(40)
    const share = { name: 'C#', commits: 3, added: 90, deleted: 10, evidence: [sha] }
    const person = (over: object = {}) => ({
      id: 'p1', userId: null, repo: null, name: 'Ana', email: 'ana@example.com', bot: false, repos: ['pay/api'], commits: 3, merges: 0, days: 2, files: 4, added: 90, deleted: 10, generated: 0, codeCommits: 3, withTests: 1,
      languages: [share], areas: [{ ...share, name: 'api: src/Cart' }], codeArena: { commits: 0, of: 3, evidence: [], sessions: 0, linked: 0 }, codeArenaSaid: 'not detectable: none of the commits carries its trailers.',
      time: { hours: 2.5, sittings: 2, commits: 3, sessionHours: 0, basis: '3 commits in 2 sittings' },
      assessment: { quality: [{ name: 'tests', score: 2, why: 'The rounding has no test.', commits: [sha] }], skills: [], basis: 'The diffs of 3 of 3 commits, read by Main' },
      log: [{ repo: 'pay/api', sha, subject: 'Fix the rounding', at: '2026-10-05T15:00:00Z', files: 1, added: 2, deleted: 2, codeArena: false }], logTotal: 3, ...over,
    })
    fakeApi(member, {
      ...common,
      [`GET ${base}/runs/r1`]: () => ({ json: { run: run({ preset: 'change-report', batchId: null, open: {} }), summary: 'Since v1: 3 commits by 1 person in 1 repository.', scans: [] } }),
      [`GET ${base}/runs/r1/report`]: () => ({
        json: {
          id: 'x1', period: 'Since v1', mode: 'together', notes: ['One author is left out: the processing of their data is restricted.'],
          repos: [{ name: 'pay/api', ref: 'main', range: 'Since v1.1', fromCommit: 'b'.repeat(40), commits: 3, notRead: 0, merges: 0, authors: 1, files: 4, added: 90, deleted: 10, generated: 40, languages: [share], codeArena: 0, changes: [{ text: 'A cart with a price.', commits: [sha] }] }],
          people: [person(), person({ id: 'p2', name: 'dependabot[bot]', bot: true, time: null, assessment: null, log: [], logTotal: 0 }), person({ id: 'p3', name: 'Bob', email: 'bob@example.com', assessment: { quality: [], skills: [], problem: 'The model could not be asked.' } })],
          rules: [{ about: 'Time', text: 'An estimate, not a measure.' }], rubric: [{ name: 'tests', label: 'Tests', means: '' }],
        },
      }),
    })
    renderApp('/code-review/runs/r1')
    expect((await screen.findByText('A cart with a price.')).closest('li')).toHaveTextContent('cccccccccccc')
    expect(screen.getByRole('region', { name: 'pay/api' })).toHaveTextContent('Since v1.1 bbbbbbbbbbbb, up to main.')
    const ana = screen.getByRole('region', { name: 'Ana' })
    expect(ana).toHaveTextContent('About 2.5 hours, an estimate: 3 commits in 2 sittings.')
    expect(ana).toHaveTextContent('not detectable: none of the commits carries its trailers.')
    const judged = within(ana).getByRole('row', { name: /The rounding has no test/ })
    expect(judged).toHaveTextContent('Tests2')
    expect(judged).toHaveTextContent('cccccccccccc')
    expect(ana).toHaveTextContent('Basis: The diffs of 3 of 3 commits, read by Main.')
    expect(screen.getByRole('region', { name: 'Bob' })).toHaveTextContent('not assessed. The model could not be asked.')
    expect(screen.queryByRole('region', { name: 'dependabot[bot]' })).not.toBeInTheDocument()
    expect(screen.getByText('An estimate, not a measure.')).toBeInTheDocument()
    expect(screen.getByText(/One author is left out/)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'CSV' })).toHaveAttribute('href', `${base}/runs/r1/export?format=csv`)
  })

  it('says why a change report may not be read', async () => {
    fakeApi(member, {
      ...common,
      [`GET ${base}/runs/r1`]: () => ({ json: { run: run({ preset: 'change-report', batchId: null, open: {} }), summary: null, scans: [] } }),
      [`GET ${base}/runs/r1/report`]: () => ({ status: 403, json: { error: 'Change reports are for reviews admins here: they say what other people did.' } }),
    })
    renderApp('/code-review/runs/r1')
    expect(await screen.findByText(/they say what other people did/)).toBeInTheDocument()
  })

  it('shows a task with its runs, to run or to change; one another shared to run and read alone', async () => {
    fakeApi(member, { ...common, [`GET ${base}/tasks/t1`]: () => ({ json: task() }), [`GET ${base}/runs`]: () => ({ json: [run()] }) })
    const { unmount, router } = renderApp('/code-review/tasks/t1')
    expect(await screen.findByRole('button', { name: 'Run now' })).toBeEnabled()
    expect(screen.getByRole('link', { name: 'Edit' })).toHaveAttribute('href', '/code-review/tasks/t1/edit')
    expect(screen.getByRole('button', { name: 'Delete' })).toBeInTheDocument()
    await userEvent.click(await screen.findByText('1,500'))
    await waitFor(() => expect(router.state.location.pathname).toBe('/code-review/runs/r1'))
    unmount()

    fakeApi(member, { ...common, [`GET ${base}/tasks/t1`]: () => ({ json: task({ mine: false, shared: true, owner: 'Ana' }) }), [`GET ${base}/runs`]: () => ({ json: [] }) })
    renderApp('/code-review/tasks/t1')
    expect(await screen.findByRole('button', { name: 'Run now' })).toBeEnabled()
    expect(screen.getByText(/only its owner changes it/)).toBeInTheDocument()
    expect(await screen.findByText('Not run yet.')).toBeInTheDocument()
    expect(screen.queryByRole('link', { name: 'Edit' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Delete' })).not.toBeInTheDocument()
  })

  it('starts and changes nothing for who may not run reviews', async () => {
    fakeApi({ ...member, denied: ['review.run'] } as typeof member, { ...common, [`GET ${base}/tasks`]: () => ({ json: [task()] }) })
    renderApp('/code-review')
    await screen.findByRole('link', { name: 'Payments nightly' })
    expect(screen.queryByRole('link', { name: 'New task' })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Run Payments nightly' })).not.toBeInTheDocument()
  })

  it('shows a run: each repository at the commit read, the one left out with why, the report and its files', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`GET ${base}/runs/r1`]: () => ({
        json: { run: run({ error: 'Not reviewed: pay/web (No project by that path is visible to you)' }), summary: '## Fix first\n1. pay/api', prompt: 'Mind the tenants.',
          skills: { offered: 12, used: [{ name: 'house', title: 'House rules', pinned: true }, { name: 'sql', title: 'Queries', repo: 'pay/api', why: 'It builds SQL.' }], notes: ['The combined report: no room for sql.'] }, scans: [{ id: 's1', project: 'pay/api', ref: 'release/3', commit: 'a'.repeat(40), status: 'done', step: null, error: null, open: { high: 2 } }] },
      }),
      [`DELETE ${base}/runs/r1`]: () => ({ status: 204 }),
      [`GET ${base}/tasks/t1`]: () => ({ json: task() }),
      [`GET ${base}/runs`]: () => ({ json: [] }),
    })
    const { router } = renderApp('/code-review/runs/r1')
    expect(await screen.findByRole('heading', { name: 'Fix first' })).toBeInTheDocument()
    const repos = within(screen.getByRole('list', { name: 'The repositories' }))
    expect(repos.getByRole('link')).toHaveAttribute('href', '/code-review/scans/s1')
    expect(repos.getByText('aaaaaaaaaaaa')).toBeInTheDocument()
    expect(repos.getByText('Not read')).toBeInTheDocument()
    expect(screen.getByText(/Not reviewed: pay\/web/)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /CSV/ })).toHaveAttribute('href', `${base}/runs/r1/export?format=csv`)
    // What was asked, and the skills: those the task names, those the model chose and why, and what there was no room for.
    expect(screen.getByText('Mind the tenants.')).toBeInTheDocument()
    expect(screen.getByText(/chose its skills from 12/)).toBeInTheDocument()
    expect(within(screen.getByRole('list', { name: 'Skills used' })).getAllByRole('listitem').map((l) => l.textContent)).toEqual(['House rulesnamed by the task', 'Querieschosen for pay/api: It builds SQL.'])
    expect(screen.getByText('The combined report: no room for sql.')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Delete' }))
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Delete' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/code-review/tasks/t1'))
    expect(calls.some((c) => c.method === 'DELETE' && c.path === `${base}/runs/r1`)).toBe(true)
  })

  it('takes an agentic engine with its budget and its sandbox, and says when there is no sandbox to run it', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`GET ${base}/agent`]: () => ({ json: { problem: "Code Arena's program is not in it.", limits } }),
      [`GET ${base}/tasks/t1`]: () => ({ json: task() }),
      [`GET ${base}/runs`]: () => ({ json: [] }),
      [`PUT ${base}/tasks/t1`]: (body) => ({ json: task(body as object) }),
    })
    renderApp('/code-review/tasks/t1/edit')
    const form = await screen.findByRole('form', { name: 'Code review task' })
    await userEvent.click(within(form).getByRole('button', { name: 'Change type, prompt and skills' }))
    expect(within(form).queryByLabelText('Turns')).not.toBeInTheDocument()
    await userEvent.click(within(form).getByRole('radio', { name: 'Agentic' }))
    expect(await screen.findByText(/Code Arena's program is not in it/)).toBeInTheDocument()
    const turns = await within(form).findByLabelText('Turns')
    expect(turns).toHaveValue(60)
    await userEvent.clear(turns)
    // An empty limit is none to save; only the cost may be left out.
    expect(within(form).getByRole('button', { name: 'Next' })).toBeDisabled()
    await userEvent.type(turns, '25')
    await userEvent.type(within(form).getByLabelText('Cost'), '1.5')
    await userEvent.clear(within(form).getByLabelText('Memory (MB)'))
    await userEvent.type(within(form).getByLabelText('Memory (MB)'), '4096')
    await userEvent.click(within(form).getByRole('button', { name: '3. Overview' }))
    await userEvent.click(within(form).getByRole('button', { name: 'Save' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'PUT')?.body).toMatchObject({ engine: 'agentic', limits: { ...limits, maxTurns: 25, maxCost: 1.5, memoryMb: 4096 } }))
  })

  it('shows an agentic run that stopped early: why, its checklist, what it found, and its transcript when asked', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`GET ${base}/runs/r1`]: () => ({
        json: {
          run: run({ engine: 'agentic', status: 'stopped', exitReason: 'max_turns', error: 'It reached its limit of 60 turns.', repos: [run().repos[0]] }), summary: 'What I looked at.', limits, transcript: true,
          checklist: [{ repo: null, id: '1', text: 'Read the sign-in', status: 'done' }, { repo: null, id: '2', text: 'Follow the uploads', status: 'doing' }],
          scans: [{ id: 's1', project: 'pay/api', ref: 'release/3', commit: 'a'.repeat(40), status: 'stopped', step: null, error: 'It reached its limit of 60 turns.', open: { high: 2 } }],
        },
      }),
      [`GET ${base}/runs/r1/transcript`]: () => ({
        json: { cut: true, sessions: [{ repo: null, messages: [{ role: 'user', content: 'Review the code.' }, { role: 'assistant', tool_calls: [{ id: 'c1', name: 'read_file', arguments: '{"path":"a.cs"}' }] }, { role: 'tool', content: '# Not a heading <img src=x onerror=alert(1)>' }] }] },
      }),
    })
    renderApp('/code-review/runs/r1')
    expect(await screen.findByText('It reached its limit of 60 turns.')).toBeInTheDocument()
    expect(screen.getAllByText('Stopped early')).toHaveLength(2)
    const steps = within(screen.getByRole('list', { name: "The agent's checklist" })).getAllByRole('listitem')
    expect(steps.map((s) => s.textContent)).toEqual(['DoneRead the sign-in', 'BegunFollow the uploads'])
    expect(screen.getByRole('link', { name: /Markdown/ })).toBeInTheDocument()
    const asked = () => calls.filter((c) => c.path === `${base}/runs/r1/transcript`).length
    expect(asked()).toBe(0)
    await userEvent.click(screen.getByRole('button', { name: 'Show it' }))
    const transcript = within(await screen.findByRole('region', { name: 'The transcript' }))
    expect(transcript.getByText('read_file {"path":"a.cs"}')).toBeInTheDocument()
    // What a file says is shown as it is written, never as a page.
    expect(transcript.getByText(/# Not a heading <img/)).toBeInTheDocument()
    expect(transcript.getByText(/Only its newest messages were kept/)).toBeInTheDocument()
    expect(asked()).toBe(1)
  })

  it('reads a repository from a path or an address, and says what a ref may not be', () => {
    for (const bad of ['--upload-pack=x', 'a..b', 'a//b', 'a/', 'x.lock', 'a b', 'HEAD@{1}']) expect(refProblem('branch', bad)).not.toBeNull()
    for (const good of ['main', 'release/3.0', 'v1.2.0', 'refs/heads/main']) expect(refProblem('branch', good)).toBeNull()
    expect(refProblem('commit', 'main')).not.toBeNull()
    const at = (text: string) => {
      const r = readRepository(text)
      return r && [r.host, r.project, r.refKind, r.ref]
    }
    expect(at(' /group/sub/app.git ')).toEqual([null, 'group/sub/app', null, null])
    expect(at('https://git.corp.test/group/app/-/tree/release/3?ref_type=heads')).toEqual(['git.corp.test', 'group/app', 'branch', 'release/3'])
    expect(at('https://git.corp.test/group/app/-/tags/v1.2')).toEqual(['git.corp.test', 'group/app', 'tag', 'v1.2'])
    expect(at('https://git.corp.test/group/app/-/merge_requests/7')).toEqual(['git.corp.test', 'group/app', null, null])
    expect(at('git@git.corp.test:group/app.git')).toEqual(['git.corp.test', 'group/app', null, null])
    for (const bad of ['app', 'a b', 'https://git.corp.test/app', 'https://git.corp.test', '-x/y', 'a/../b c']) expect(at(bad)).toBeNull()
    expect(refLabel({ refKind: 'commit', ref: 'a'.repeat(40) })).toBe(`commit ${'a'.repeat(12)}`)
  })
})
