// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { api } from '@/lib/api'
import { when } from '@/lib/format'
import type { RefKind } from '@/lib/repositories'
import type { SecurityFinding } from '@/pages/code/api'
import type { Suggestions, SuggestQuery } from './suggest-input'

export type { RefKind }

/** A repository of a task, and at which ref. On a run, the commit it was read at. */
export interface ReviewRepo {
  /** A task reads the connected GitLab alone; a result from before the tasks may name another. */
  host: string
  project: string
  refKind?: RefKind | null
  ref?: string | null
  commit?: string | null
  /** A change report's boundary in this repository: what came after this tag or commit is reported. None: the task's period. */
  fromKind?: 'tag' | 'commit' | null
  from?: string | null
  fromCommit?: string | null
}

/** auto: the model chooses skills for each repository, beside those named; fixed: those named alone. */
export type SkillMode = 'auto' | 'fixed'

export type Preset = 'security' | 'custom' | 'change-report'
export type Mode = 'together' | 'separate'
export type OpenCounts = Partial<Record<SecurityFinding['severity'], number>>
/** stopped: it ended before its work did, and keeps what it found. */
export type RunStatus = 'queued' | 'running' | 'done' | 'stopped' | 'failed'
/** quick: fixed steps; agentic: Code Arena, by itself in a sandbox. */
export type Engine = 'quick' | 'agentic'

/** What an agentic run may use: its budget, and its sandbox's machine. */
export interface AgentLimits {
  maxTurns: number
  maxSeconds: number
  maxCost: number | null
  maxTokens: number
  cpus: number
  memoryMb: number
  diskMb: number
  wallSeconds: number
}

export interface ChecklistStep {
  /** Which repository's, where each was worked on by itself. */
  repo: string | null
  id: string
  text: string
  status: string
}

/** A message of the agent's transcript, as Code Arena writes it. */
export interface AgentMessage {
  role: string
  content?: string
  tool_calls?: { id: string; name: string; arguments: string }[]
}

/** What a change report covers, said in one of three ways: the last days, from one date to another, or since a ref. */
export interface ReviewPeriod {
  days?: number | null
  from?: string | null
  to?: string | null
  sinceRef?: string | null
}

/** What a task is saved as: the whole of it each time. */
export interface TaskBody {
  name: string
  preset: Preset
  mode: Mode
  engine: Engine
  limits?: AgentLimits
  prompt: string
  skillMode: SkillMode
  skillIds: string[]
  packIds?: string[]
  scopeId: string | null
  model: string | null
  repos: ReviewRepo[]
  defaultRef: string | null
  shared: boolean
  period?: ReviewPeriod | null
}

export interface ReviewTask extends Omit<TaskBody, 'packIds' | 'limits'> {
  id: string
  limits: AgentLimits
  packIds: string[]
  createdAt: string
  updatedAt: string
  mine: boolean
  owner: string | null
  /** The viewer's own last run of it (a reviews admin: anyone's). */
  lastRun: { id: string; status: RunStatus; step: string | null; error: string | null; trigger: string; createdAt: string; finishedAt: string | null; open: OpenCounts } | null
}

export interface RunBrief {
  id: string
  taskId: string | null
  task: string | null
  preset: Preset
  mode: Mode
  engine: Engine
  status: RunStatus
  /** How the agent said it ended (an agentic run). */
  exitReason: string | null
  step: string | null
  model: string | null
  repos: ReviewRepo[]
  batchId: string | null
  promptTokens: number
  completionTokens: number
  error: string | null
  trigger: string
  createdAt: string
  startedAt: string | null
  finishedAt: string | null
  by: string | null
  mine: boolean
  open: OpenCounts
}

export interface RunSkill {
  name: string
  title: string
  /** Chosen for this repository; none: for all of them. */
  repo?: string | null
  pinned?: boolean
  why?: string | null
}

type Severity = SecurityFinding['severity']

/** What the security reviews of a run's repositories share. */
export interface Across {
  weaknesses: { cwe: string; title: string; worst: Severity; findings: number; repositories: string[] }[]
  packages: { package: string; advisories: string; worst: Severity; repositories: string[] }[]
  withSecrets: string[]
}

export interface RunFinding {
  id: string
  scanId: string
  project: string
  ref: string | null
  kind: SecurityFinding['kind']
  path: string
  line: number
  severity: Severity
  title: string
  exploited: boolean
  state: SecurityFinding['state']
}

export interface RunDetail {
  run: RunBrief
  summary: string | null
  prompt?: string
  /** offered: how many the model chose from; 0: it was not asked. */
  skills?: { offered: number; used?: RunSkill[] | null; notes?: string[] | null }
  across?: Across | null
  findings?: RunFinding[]
  limits: AgentLimits | null
  checklist: ChecklistStep[] | null
  /** Whether it has one to show. */
  transcript: boolean
  scans: { id: string; project: string; ref: string | null; commit: string | null; status: RunStatus; step: string | null; error: string | null; open: OpenCounts }[]
}

/** A judgement of the model's: the server keeps none without the commits it rests on. */
export interface Judgement {
  name: string
  score: number
  why: string
  commits: string[]
}

export interface ChangeShare {
  name: string
  commits: number
  added: number
  deleted: number
  evidence: string[]
}

export interface ReportPerson {
  id: string
  userId?: string | null
  /** The one repository this is about, where each stands alone. */
  repo?: string | null
  name: string
  email: string
  bot: boolean
  repos: string[]
  commits: number
  merges: number
  days: number
  files: number
  added: number
  deleted: number
  generated: number
  codeCommits: number
  withTests: number
  languages: ChangeShare[]
  areas: ChangeShare[]
  codeArena: { commits: number; of: number; evidence: string[]; sessions: number; linked: number }
  codeArenaSaid: string
  time?: { hours: number; sittings: number; commits: number; sessionHours: number; basis: string } | null
  assessment?: { quality: Judgement[]; skills: Judgement[]; basis?: string | null; problem?: string | null } | null
  log: { repo: string; sha: string; subject: string; at: string; files: number; added: number; deleted: number; codeArena: boolean }[]
  logTotal: number
}

export interface ChangeReport {
  id: string
  period: string
  mode: Mode
  repos: {
    name: string
    ref?: string | null
    commit?: string | null
    /** What was read: since its own tag or commit, or the report's period. */
    range?: string | null
    /** The commit its own tag or commit was. */
    fromCommit?: string | null
    commits: number
    notRead: number
    merges: number
    authors: number
    files: number
    added: number
    deleted: number
    generated: number
    languages: ChangeShare[]
    codeArena: number
    changes: { text: string; commits: string[] }[]
    problem?: string | null
  }[]
  notes: string[]
  people: ReportPerson[]
  rules: { about: string; text: string }[]
  rubric: { name: string; label: string; means: string }[]
}

export const presetTitle: Record<Preset, string> = { security: 'Security', custom: 'Custom', 'change-report': 'Change report' }

export const engineTitle: Record<Engine, string> = { quick: 'Quick', agentic: 'Agentic' }

/** Whether it has something to show: done, or ended early. */
export const ended = (status: RunStatus | undefined) => status === 'done' || status === 'stopped'

export const going = (status: RunStatus | undefined) => status === 'queued' || status === 'running'

const base = '/api/code/code-review'

/** A skill a task may name. */
export interface ReviewSkill {
  id: string
  name: string
  title: string
  description: string
  from: 'yours' | 'group' | 'company' | 'arena' | 'plugin'
  /** The model may choose it by itself. */
  auto: boolean
  /** Why it cannot be named here. */
  problem: string | null
}

/** Every task, run and their lists: what a change to one of them makes old. */
export const reviewTasksKey = ['code', 'review-tasks'] as const

export const reviewTasksQuery = {
  queryKey: [...reviewTasksKey, 'list'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<ReviewTask[]>(`${base}/tasks`, { signal }),
  refetchInterval: (q: { state: { data?: ReviewTask[] } }) => (q.state.data?.some((t) => going(t.lastRun?.status)) ? 3000 : false),
}

export const reviewTaskQuery = (id: string) => ({
  queryKey: [...reviewTasksKey, 'task', id] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<ReviewTask>(`${base}/tasks/${id}`, { signal }),
})

export const reviewSkillsQuery = {
  queryKey: [...reviewTasksKey, 'skills'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<ReviewSkill[]>(`${base}/skills`, { signal }),
  staleTime: 60_000,
}

/** Whose runs: a task's, or those of no task: from before there were tasks (earlier), an automation's or a deleted task's (other). */
export type RunsOf = { task: string } | { from: Loose }
export type Loose = 'earlier' | 'other'
const aPage = 100

export const reviewRunsQuery = (of: RunsOf) => ({
  queryKey: [...reviewTasksKey, 'runs', of] as const,
  queryFn: ({ signal, pageParam }: { signal: AbortSignal; pageParam: number }) => api<RunBrief[]>(`${base}/runs?${'task' in of ? `task=${of.task}` : `from=${of.from}`}${pageParam ? `&skip=${pageParam}` : ''}`, { signal }),
  initialPageParam: 0,
  getNextPageParam: (last: RunBrief[], pages: RunBrief[][]) => (last.length < aPage ? undefined : pages.length * aPage),
  refetchInterval: (q: { state: { data?: { pages: RunBrief[][] } } }) => (q.state.data?.pages.some((p) => p.some((r) => going(r.status))) ? 3000 : false),
})

/** How many runs of no task there are to see. */
export const looseRunsQuery = {
  queryKey: [...reviewTasksKey, 'loose'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<Record<Loose, number>>(`${base}/runs/loose`, { signal }),
}

export const reviewRunQuery = (id: string) => ({
  queryKey: [...reviewTasksKey, 'run', id] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<RunDetail>(`${base}/runs/${id}`, { signal }),
  refetchInterval: (q: { state: { data?: RunDetail } }) => (going(q.state.data?.run.status) ? 2000 : false),
})

/** A run's change report. Each reading is in the audit log, so it is read once and not again as the window is turned to. */
export const changeReportQuery = (run: string) => ({
  queryKey: [...reviewTasksKey, 'report', run] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<ChangeReport>(`${base}/runs/${run}/report`, { signal }),
  staleTime: Infinity,
  retry: false,
  refetchOnWindowFocus: false,
})

/** What an agentic run has by default, and why one cannot run now (null: it can). */
export const agentQuery = {
  queryKey: [...reviewTasksKey, 'agent'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ problem: string | null; limits: AgentLimits }>(`${base}/agent`, { signal }),
}

export const reviewTranscriptQuery = (id: string) => ({
  queryKey: [...reviewTasksKey, 'transcript', id] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ cut: boolean; sessions: { repo: string | null; messages: AgentMessage[] }[] }>(`${base}/runs/${id}/transcript`, { signal }),
  staleTime: Infinity,
})

/** What can be searched: words, never an address, which may carry a token. */
const searchable = (q: string) => q.length <= 200 && !q.includes('://')

/** The repositories of the connected GitLab the person may read, indexed or not, by words of their path or description. */
export const repoSearchQuery = (q: string): SuggestQuery | null =>
  searchable(q)
    ? {
        queryKey: [...reviewTasksKey, 'repo-search', q],
        queryFn: async ({ signal }): Promise<Suggestions> => {
          const a = await api<{ repos: { path: string; description: string | null }[]; more: boolean }>(`${base}/repo-search?${new URLSearchParams({ q })}`, { signal })
          return { found: a.repos.map((r) => ({ value: r.path, label: r.path, note: r.description })), more: a.more }
        },
      }
    : null

/** A repository's branches, tags or commits, newest first. `of`: the branch or tag whose commits they are, else the default branch's. */
export const repoRefsQuery = (project: string, kind: RefKind, q: string, of?: string | null): SuggestQuery | null =>
  searchable(q)
    ? {
        queryKey: [...reviewTasksKey, 'repo-refs', project, kind, of ?? null, q],
        queryFn: async ({ signal }): Promise<Suggestions> => {
          const a = await api<{ refs: { name: string; sha: string | null; title: string | null; at: string | null; isDefault: boolean }[]; more: boolean }>(
            `${base}/repo-refs?${new URLSearchParams({ project, kind, q, ...(of && { ref: of }) })}`,
            { signal },
          )
          return {
            more: a.more,
            found: a.refs.map((r) => {
              const commit = kind === 'commit'
              const at = r.at ? when(r.at) : null
              return {
                value: commit ? r.sha! : r.name,
                label: commit ? [r.name, r.title].filter(Boolean).join(' ') : r.name,
                note: commit ? at : [at, r.title].filter(Boolean).join(': '),
                ...(r.isDefault && { badge: 'default' }),
              }
            }),
          }
        },
      }
    : null

export const saveTask = (id: string | null, body: TaskBody) => api<ReviewTask>(id ? `${base}/tasks/${id}` : `${base}/tasks`, { method: id ? 'PUT' : 'POST', body })
export const runTask = (id: string) => api<{ id: string }>(`${base}/tasks/${id}/run`, { method: 'POST' })
export const deleteTask = (id: string) => api(`${base}/tasks/${id}`, { method: 'DELETE' })
export const deleteRun = (id: string) => api(`${base}/runs/${id}`, { method: 'DELETE' })
export const exportHref = (run: string, format: 'md' | 'csv' | 'json') => `${base}/runs/${run}/export?format=${format}`

/** What the results of no task are called, by where they are from. */
export const looseTitle: Record<Loose, string> = { earlier: 'Earlier security reports', other: 'Other results' }

/** A repository by its name, with its host when that is not the connected GitLab. */
export const repoName = (r: Pick<ReviewRepo, 'host' | 'project'>) => (r.host === 'gitlab' ? r.project : `${r.host}:${r.project}`)

/** What a run is called: its task, else its repositories. */
export const runTitle = (r: Pick<RunBrief, 'task' | 'repos'>) => r.task ?? (r.repos.length === 1 ? repoName(r.repos[0]!) : `${r.repos.length} repositories`)

/** "since tag v1.2", or null where the task's period holds. */
export const sinceLabel = (r: Pick<ReviewRepo, 'fromKind' | 'from'>) => (r.from ? `since ${r.fromKind ?? 'tag'} ${r.fromKind === 'commit' ? r.from.slice(0, 12) : r.from}` : null)

/** "branch release/3", "tag v1.2", "commit 1a2b3c4d5e6f", or what it goes by when it names none. */
export const refLabel = (r: Pick<ReviewRepo, 'refKind' | 'ref'>, defaultRef?: string | null) =>
  r.ref ? `${r.refKind ?? 'branch'} ${r.refKind === 'commit' ? r.ref.slice(0, 12) : r.ref}` : defaultRef ? `the task's ref (${defaultRef})` : 'its default branch'

// The server decides both of these again; here they only say it before the form is sent.

/** Why a branch, tag or commit will not do, or null. */
export function refProblem(kind: RefKind | null, name: string): string | null {
  if (kind === 'commit') return /^[0-9a-f]{7,64}$/i.test(name) ? null : 'A commit is 7 to 64 hex digits.'
  return /^\w[\w./+-]{0,249}$/.test(name) && !/\.\.|\/\/|\/$|\.lock$/.test(name) ? null : 'Not a branch or tag name.'
}

/** What a change report covers, in words. */
export const periodLabel = (p: ReviewPeriod | null | undefined) => (p?.sinceRef ? `since ${p.sinceRef}` : p?.from ? `from ${p.from} to ${p.to}` : `the last ${p?.days === 1 ? 'day' : `${p?.days ?? 14} days`}`)
