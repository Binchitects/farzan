// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeAll, describe, expect, it } from 'vitest'
import { fakeApi, member, preloadRoutes, renderApp, type Handler } from '@/test/utils'
import { addressProblem, pathProblem, refLabel, refProblem } from './tasks-api'

const base = '/api/code/code-review'

const limits = { maxTurns: 60, maxSeconds: 1800, maxCost: null, maxTokens: 1_000_000, cpus: 2, memoryMb: 2048, diskMb: 1024, wallSeconds: 2100 }

const task = (over: object = {}) => ({
  id: 't1', name: 'Payments nightly', preset: 'security', prompt: '', skillIds: [], packIds: [], scopeId: null, model: null, mode: 'together', engine: 'quick', limits,
  repos: [{ host: 'gitlab', project: 'pay/api', refKind: 'branch', ref: 'release/3', commit: null }, { host: 'github', project: 'acme/web', refKind: null, ref: null, commit: null }],
  defaultRef: null, schedule: '0 2 * * *', nextRunAt: '2027-01-02T02:00:00Z', enabled: true, shared: false, createdAt: '2027-01-01T10:00:00Z', updatedAt: '2027-01-01T10:00:00Z', mine: true, owner: 'Mo Member',
  lastRun: { id: 'r1', status: 'done', step: null, error: null, trigger: 'schedule', createdAt: '2027-01-01T02:00:00Z', finishedAt: '2027-01-01T02:20:00Z', open: { high: 2 } }, ...over,
})

const run = (over: object = {}) => ({
  id: 'r1', taskId: 't1', task: 'Payments nightly', preset: 'security', mode: 'together', engine: 'quick', exitReason: null, status: 'done', step: null, model: 'Main', batchId: 'b1', promptTokens: 1200, completionTokens: 300, error: null, trigger: 'schedule',
  repos: [{ host: 'gitlab', project: 'pay/api', refKind: 'branch', ref: 'release/3', commit: 'a'.repeat(40) }, { host: 'github', project: 'acme/web', refKind: 'branch', ref: 'main', commit: null }],
  createdAt: '2027-01-01T02:00:00Z', startedAt: '2027-01-01T02:00:01Z', finishedAt: '2027-01-01T02:20:00Z', by: 'Mo Member', mine: true, open: { high: 2 }, ...over,
})

const common: Record<string, Handler> = {
  [`GET ${base}`]: () => ({ json: [] }),
  [`GET ${base}/batches`]: () => ({ json: [] }),
  [`GET ${base}/tasks`]: () => ({ json: [] }),
  [`GET ${base}/agent`]: () => ({ json: { problem: null, limits } }),
  'GET /api/code/projects': () => ({ json: [{ path: 'pay/api', defaultBranch: 'main', indexedAt: null }, { path: 'pay/web', defaultBranch: 'main', indexedAt: null }, { path: 'github:acme/web', defaultBranch: 'trunk', indexedAt: null }] }),
  'GET /api/wiki/code/repos': () => ({ json: [{ repo: 'pay/api', branches: [{ branch: 'release/3' }] }] }),
  'GET /api/account/code-hosts': () => ({ json: [{ kind: 'github', linked: false }, { kind: 'gitea', linked: true }] }),
  'GET /api/chat/config': () => ({ json: { model: 'Main', models: [{ name: 'Main', loaded: true }, { name: 'Small', loaded: true }], presets: [], coreIntel: true, tools: [], gitlabUrl: null, maxUploadBytes: 1, imageTypes: [] } }),
  'GET /api/core-intel/scopes': () => ({ json: { scopes: [{ id: 'sc1', key: 'pay', name: 'Payments', description: '', parent: null, role: 'read' }], manage: false } }),
  'GET /api/core-intel/sources': () => ({ status: 403, json: { error: 'For people who make or change scopes.' } }),
  'GET /api/skills': () => ({ json: { skills: [{ id: 'k1', name: 'retry', title: 'Resilience' }, { id: 'k2', name: 'gone', title: 'Turned off', off: true }] } }),
}

const next = () => userEvent.click(screen.getByRole('button', { name: 'Next' }))

describe('code review tasks', () => {
  beforeAll(() => preloadRoutes(['/code-review', '/code-review/tasks/new', '/code-review/tasks/t1', '/code-review/runs/r1']))

  it('lists the tasks with their schedule and last run, and runs one', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`GET ${base}/tasks`]: () => ({ json: [task(), task({ id: 't2', name: 'Retries', preset: 'custom', shared: true, mine: false, owner: 'Ana', schedule: null, nextRunAt: null, lastRun: null, repos: [task().repos[0]] })] }),
      [`POST ${base}/tasks/t2/run`]: () => ({ status: 202, json: { id: 'r2' } }),
      [`GET ${base}/runs/r2`]: () => ({ json: { run: run({ id: 'r2', status: 'queued' }), summary: null, scans: [] } }),
    })
    const { router } = renderApp('/code-review')
    const row = (await screen.findByRole('link', { name: 'Payments nightly' })).closest('tr')!
    expect(row).toHaveTextContent('2, together')
    expect(row).toHaveTextContent('Every day at 02:00 UTC')
    expect(within(row).getByText('2 high')).toBeInTheDocument()
    expect(screen.getByText('By Ana')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Run Retries' }))
    await waitFor(() => expect(router.state.location.pathname).toBe('/code-review/runs/r2'))
    expect(calls.some((c) => c.method === 'POST' && c.path === `${base}/tasks/t2/run`)).toBe(true)
    expect(await screen.findByText('Your code reviews run one at a time.')).toBeInTheDocument()
  })

  it('makes a task with repositories picked one question at a time, each at its own ref', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`POST ${base}/tasks`]: () => ({ status: 201, json: task({ id: 't1' }) }),
      [`GET ${base}/tasks/t1`]: () => ({ json: task() }),
      [`GET ${base}/runs`]: () => ({ json: [] }),
    })
    const { router } = renderApp('/code-review/tasks/new')
    await userEvent.type(await screen.findByLabelText('Name'), 'Payments nightly')
    const make = screen.getByRole('button', { name: 'Make the task' })
    expect(make).toBeDisabled()

    // GitLab: searched, then a branch of its own.
    await userEvent.click(screen.getByRole('button', { name: 'Add a repository' }))
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled()
    await userEvent.click(screen.getByRole('radio', { name: /GitLab/ }))
    await next()
    await userEvent.type(screen.getByLabelText('Repository'), 'pay')
    expect(within(await screen.findByRole('radiogroup', { name: 'Your repositories' })).getAllByRole('radio')).toHaveLength(2)
    await userEvent.click(screen.getByRole('radio', { name: 'pay/api' }))
    await next()
    await userEvent.click(screen.getByRole('radio', { name: 'A branch' }))
    await userEvent.click(await screen.findByRole('button', { name: 'release/3' }))
    await next()
    expect(screen.getByText('branch release/3')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Add to the task' }))

    // By its address: one with a password in it goes no further.
    await userEvent.click(screen.getByRole('button', { name: 'Add a repository' }))
    await userEvent.click(screen.getByRole('radio', { name: /By address/ }))
    await next()
    await userEvent.type(screen.getByLabelText('Address'), 'https://me:pw@git.example.com/a/b')
    expect(screen.getByText(/Leave the name and password out/)).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled()
    await userEvent.clear(screen.getByLabelText('Address'))
    await userEvent.type(screen.getByLabelText('Address'), 'https://git.example.com/a/b')
    await next()
    await userEvent.click(screen.getByRole('radio', { name: 'A commit' }))
    await userEvent.type(screen.getByLabelText('Commit'), 'main')
    expect(screen.getByText('A commit is 7 to 64 hex digits.')).toBeInTheDocument()
    await userEvent.clear(screen.getByLabelText('Commit'))
    await userEvent.type(screen.getByLabelText('Commit'), '1a2b3c4')
    await next()
    await userEvent.click(screen.getByRole('button', { name: 'Add to the task' }))

    // GitHub, with no account linked, at the task's own ref.
    await userEvent.click(screen.getByRole('button', { name: 'Add a repository' }))
    await userEvent.click(screen.getByRole('radio', { name: /GitHub/ }))
    await next()
    expect(await screen.findByText(/Your GitHub account is not linked/)).toBeInTheDocument()
    await userEvent.type(screen.getByLabelText('Repository'), 'acme/web')
    await next()
    await next()
    await userEvent.click(screen.getByRole('button', { name: 'Add to the task' }))

    await userEvent.type(screen.getByLabelText('Ref for those that name none'), 'develop')
    expect(within(screen.getByRole('list', { name: 'The repositories' })).getByText(/the task's ref \(develop\)/)).toBeInTheDocument()
    await userEvent.click(screen.getByRole('radio', { name: 'Separate' }))
    await userEvent.click(screen.getByRole('combobox', { name: 'Runs' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Every day' }))
    await userEvent.click(make)
    await waitFor(() => expect(router.state.location.pathname).toBe('/code-review/tasks/t1'))
    expect(calls.find((c) => c.method === 'POST' && c.path === `${base}/tasks`)?.body).toEqual({
      name: 'Payments nightly', preset: 'security', mode: 'separate', engine: 'quick', scopeId: null, model: null, defaultRef: 'develop', schedule: '0 9 * * *', enabled: true, shared: false,
      repos: [
        { host: 'gitlab', project: 'pay/api', refKind: 'branch', ref: 'release/3' },
        { host: 'url', project: 'https://git.example.com/a/b', refKind: 'commit', ref: '1a2b3c4' },
        { host: 'github', project: 'acme/web', refKind: null, ref: null },
      ],
    })
  })

  it('takes a prompt, skills, packs, a model and a scope for the custom preset, and says what the server refused', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`GET ${base}/tasks/t1`]: () => ({ json: task() }),
      [`GET ${base}/runs`]: () => ({ json: [run()] }),
      [`PUT ${base}/tasks/t1`]: () => ({ status: 400, json: { error: 'No pack named "nope" is installed.' } }),
    })
    renderApp('/code-review/tasks/t1')
    const form = await screen.findByRole('form', { name: 'Code review task' })
    expect(screen.queryByLabelText('Knowledge packs')).not.toBeInTheDocument()
    await userEvent.click(within(form).getByRole('radio', { name: 'Custom' }))
    expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled()
    await userEvent.type(screen.getByLabelText('What to look for'), 'Find retries without a limit.')
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Resilience' }))
    expect(screen.queryByRole('checkbox', { name: 'Turned off' })).not.toBeInTheDocument()
    await userEvent.type(screen.getByLabelText('Knowledge packs'), 'qa, nope')
    await userEvent.click(screen.getByRole('combobox', { name: 'Model' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Small' }))
    await userEvent.click(screen.getByRole('combobox', { name: 'Scope' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Payments' }))
    await userEvent.click(within(form).getByRole('button', { name: 'Save' }))
    expect(await screen.findByText('No pack named "nope" is installed.')).toBeInTheDocument()
    expect(calls.find((c) => c.method === 'PUT')?.body).toMatchObject({ preset: 'custom', prompt: 'Find retries without a limit.', skillIds: ['k1'], packIds: ['qa', 'nope'], model: 'Small', scopeId: 'sc1', schedule: '0 2 * * *' })
  })

  it('makes a change report of the last days, of dates or since a ref, and not of fixed dates on a schedule', async () => {
    const calls = fakeApi(member, {
      ...common,
      [`GET ${base}/tasks/t1`]: () => ({ json: task({ schedule: null, nextRunAt: null }) }),
      [`GET ${base}/runs`]: () => ({ json: [] }),
      [`PUT ${base}/tasks/t1`]: () => ({ status: 403, json: { error: 'Change reports are for reviews admins here.' } }),
    })
    renderApp('/code-review/tasks/t1')
    const form = await screen.findByRole('form', { name: 'Code review task' })
    await userEvent.click(within(form).getByRole('radio', { name: 'Change report' }))
    const save = within(form).getByRole('button', { name: 'Save' })
    await userEvent.click(save)
    expect(await screen.findByText('Change reports are for reviews admins here.')).toBeInTheDocument()
    const sent = () => calls.filter((c) => c.method === 'PUT').at(-1)?.body as { preset: string; period: object; prompt?: string }
    expect(sent()).toMatchObject({ preset: 'change-report', period: { days: 14 } })
    expect(sent().prompt).toBeUndefined()
    expect(within(form).queryByRole('radio', { name: 'Agentic' })).not.toBeInTheDocument()
    await userEvent.click(within(form).getByRole('radio', { name: 'Since a ref' }))
    expect(save).toBeDisabled()
    await userEvent.type(screen.getByLabelText('Commits this ref has not'), 'v1.2')
    await userEvent.click(save)
    await waitFor(() => expect(sent().period).toEqual({ sinceRef: 'v1.2' }))
    await userEvent.click(within(form).getByRole('radio', { name: 'Dates' }))
    fireEvent.change(screen.getByLabelText('From (UTC)'), { target: { value: '2026-10-01' } })
    fireEvent.change(screen.getByLabelText('To, that day too'), { target: { value: '2026-09-30' } })
    expect(screen.getByText('The last day is before the first.')).toBeInTheDocument()
    fireEvent.change(screen.getByLabelText('To, that day too'), { target: { value: '2026-10-31' } })
    await userEvent.click(save)
    await waitFor(() => expect(sent().period).toEqual({ from: '2026-10-01', to: '2026-10-31' }))
    await userEvent.click(screen.getByRole('combobox', { name: 'Runs' }))
    await userEvent.click(await screen.findByRole('option', { name: 'Weekdays' }))
    expect(screen.getByText(/the same days each time/)).toBeInTheDocument()
    expect(save).toBeDisabled()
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
          repos: [{ name: 'pay/api', commits: 3, notRead: 0, merges: 0, authors: 1, files: 4, added: 90, deleted: 10, generated: 40, languages: [share], codeArena: 0, changes: [{ text: 'A cart with a price.', commits: [sha] }] }],
          people: [person(), person({ id: 'p2', name: 'dependabot[bot]', bot: true, time: null, assessment: null, log: [], logTotal: 0 }), person({ id: 'p3', name: 'Bob', email: 'bob@example.com', assessment: { quality: [], skills: [], problem: 'The model could not be asked.' } })],
          rules: [{ about: 'Time', text: 'An estimate, not a measure.' }], rubric: [{ name: 'tests', label: 'Tests', means: '' }],
        },
      }),
    })
    renderApp('/code-review/runs/r1')
    expect((await screen.findByText('A cart with a price.')).closest('li')).toHaveTextContent('cccccccccccc')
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

  it('shows a task another shared to run and read, not to change', async () => {
    fakeApi(member, { ...common, [`GET ${base}/tasks/t1`]: () => ({ json: task({ mine: false, shared: true, owner: 'Ana' }) }), [`GET ${base}/runs`]: () => ({ json: [] }) })
    renderApp('/code-review/tasks/t1')
    expect(await screen.findByRole('button', { name: 'Run it now' })).toBeEnabled()
    expect(screen.getByText(/Only its owner changes it/)).toBeInTheDocument()
    expect(screen.queryByRole('form', { name: 'Code review task' })).not.toBeInTheDocument()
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
        json: { run: run({ error: 'Not reviewed: github:acme/web (No project by that path is visible to you)' }), summary: '## Fix first\n1. pay/api', scans: [{ id: 's1', project: 'pay/api', ref: 'release/3', commit: 'a'.repeat(40), status: 'done', step: null, error: null, open: { high: 2 } }] },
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
    expect(screen.getByText(/Not reviewed: github:acme\/web/)).toBeInTheDocument()
    expect(screen.getByRole('link', { name: /CSV/ })).toHaveAttribute('href', `${base}/runs/r1/export?format=csv`)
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
    renderApp('/code-review/tasks/t1')
    const form = await screen.findByRole('form', { name: 'Code review task' })
    expect(within(form).queryByLabelText('Turns')).not.toBeInTheDocument()
    await userEvent.click(within(form).getByRole('radio', { name: 'Agentic' }))
    expect(await screen.findByText(/Code Arena's program is not in it/)).toBeInTheDocument()
    const turns = await within(form).findByLabelText('Turns')
    expect(turns).toHaveValue(60)
    await userEvent.clear(turns)
    // An empty limit is none to save; only the cost may be left out.
    expect(within(form).getByRole('button', { name: 'Save' })).toBeDisabled()
    await userEvent.type(turns, '25')
    await userEvent.type(within(form).getByLabelText('Cost'), '1.5')
    await userEvent.clear(within(form).getByLabelText('Memory (MB)'))
    await userEvent.type(within(form).getByLabelText('Memory (MB)'), '4096')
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

  it('says what a ref, an address and a path may not be', () => {
    for (const bad of ['--upload-pack=x', 'a..b', 'a//b', 'a/', 'x.lock', 'a b', 'HEAD@{1}']) expect(refProblem('branch', bad)).not.toBeNull()
    for (const good of ['main', 'release/3.0', 'v1.2.0', 'refs/heads/main']) expect(refProblem('branch', good)).toBeNull()
    expect(refProblem('commit', 'main')).not.toBeNull()
    for (const bad of ['http://x.test/a', 'ssh://x.test/a', 'git@x.test:a/b', 'https://u:p@x.test/a', 'https://x.test', 'https://x.test/a?b=c', 'nope']) expect(addressProblem(bad)).not.toBeNull()
    expect(addressProblem('https://git.example.com/a/b.git')).toBeNull()
    expect([pathProblem('github', 'a/b'), pathProblem('gitlab', 'a/b/c')]).toEqual([null, null])
    expect(pathProblem('github', 'a/b/c')).not.toBeNull()
    expect(refLabel({ refKind: 'commit', ref: 'a'.repeat(40) })).toBe(`commit ${'a'.repeat(12)}`)
  })
})
