// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { api } from '@/lib/api'
import type { SecurityFinding } from '@/pages/code/api'
import { hostTitle } from '@/lib/scopes'

export type RepoHost = 'gitlab' | 'github' | 'gitea' | 'url'
export type RefKind = 'branch' | 'tag' | 'commit'

/** A repository of a task, and at which ref; host url: one named by its https address. On a run, the commit it was read at. */
export interface ReviewRepo {
  host: RepoHost
  project: string
  refKind: RefKind | null
  ref: string | null
  commit?: string | null
}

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

/** What a task is saved as: the whole of it each time. */
export interface TaskBody {
  name: string
  preset: Preset
  mode: Mode
  engine: Engine
  limits?: AgentLimits
  prompt?: string
  skillIds?: string[]
  packIds?: string[]
  scopeId: string | null
  model: string | null
  repos: { host: RepoHost; project: string; refKind: RefKind | null; ref: string | null }[]
  defaultRef: string | null
  schedule: string | null
  enabled: boolean
  shared: boolean
}

export interface ReviewTask extends Omit<TaskBody, 'prompt' | 'skillIds' | 'packIds' | 'limits'> {
  id: string
  limits: AgentLimits
  prompt: string
  skillIds: string[]
  packIds: string[]
  nextRunAt: string | null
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

export interface RunDetail {
  run: RunBrief
  summary: string | null
  limits: AgentLimits | null
  checklist: ChecklistStep[] | null
  /** Whether it has one to show. */
  transcript: boolean
  scans: { id: string; project: string; ref: string | null; commit: string | null; status: RunStatus; step: string | null; error: string | null; open: OpenCounts }[]
}

export const presetTitle: Record<Preset, string> = { security: 'Security', custom: 'Custom', 'change-report': 'Change report' }

export const engineTitle: Record<Engine, string> = { quick: 'Quick', agentic: 'Agentic' }

/** Whether it has something to show: done, or ended early. */
export const ended = (status: RunStatus | undefined) => status === 'done' || status === 'stopped'

export const going = (status: RunStatus | undefined) => status === 'queued' || status === 'running'

const base = '/api/code/code-review'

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

export const reviewRunsQuery = (task: string) => ({
  queryKey: [...reviewTasksKey, 'runs', task] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<RunBrief[]>(`${base}/runs?task=${task}`, { signal }),
  refetchInterval: (q: { state: { data?: RunBrief[] } }) => (q.state.data?.some((r) => going(r.status)) ? 3000 : false),
})

export const reviewRunQuery = (id: string) => ({
  queryKey: [...reviewTasksKey, 'run', id] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<RunDetail>(`${base}/runs/${id}`, { signal }),
  refetchInterval: (q: { state: { data?: RunDetail } }) => (going(q.state.data?.run.status) ? 2000 : false),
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

export const saveTask = (id: string | null, body: TaskBody) => api<ReviewTask>(id ? `${base}/tasks/${id}` : `${base}/tasks`, { method: id ? 'PUT' : 'POST', body })
export const runTask = (id: string) => api<{ id: string }>(`${base}/tasks/${id}/run`, { method: 'POST' })
export const deleteTask = (id: string) => api(`${base}/tasks/${id}`, { method: 'DELETE' })
export const deleteRun = (id: string) => api(`${base}/runs/${id}`, { method: 'DELETE' })
export const exportHref = (run: string, format: 'md' | 'csv' | 'json') => `${base}/runs/${run}/export?format=${format}`

export const hostName = (host: RepoHost) => (host === 'url' ? 'By address' : hostTitle[host]!)

/** "branch release/3", "tag v1.2", "commit 1a2b3c4d5e6f", or what it goes by when it names none. */
export const refLabel = (r: Pick<ReviewRepo, 'refKind' | 'ref'>, defaultRef?: string | null) =>
  r.ref ? `${r.refKind ?? 'branch'} ${r.refKind === 'commit' ? r.ref.slice(0, 12) : r.ref}` : defaultRef ? `the task's ref (${defaultRef})` : 'its default branch'

// The server decides both of these again; here they only say it before the form is sent.

/** Why a branch, tag or commit will not do, or null. */
export function refProblem(kind: RefKind | null, name: string): string | null {
  if (kind === 'commit') return /^[0-9a-f]{7,64}$/i.test(name) ? null : 'A commit is 7 to 64 hex digits.'
  return /^\w[\w./+-]{0,249}$/.test(name) && !/\.\.|\/\/|\/$|\.lock$/.test(name) ? null : 'Not a branch or tag name.'
}

/** Why a repository's address will not do, or null: https, and no name or password in it. */
export function addressProblem(address: string): string | null {
  let url: URL
  try {
    url = new URL(address)
  } catch {
    return 'The address starts with https://'
  }
  if (url.protocol !== 'https:') return 'Only https:// addresses are taken.'
  if (address.includes('@')) return 'Leave the name and password out: the address is kept and shown.'
  if (url.search || url.hash || url.pathname.replace(/\//g, '') === '') return 'The repository’s own address: https://host/owner/repository'
  return null
}

/** Why a repository's path on a code host will not do, or null. */
export function pathProblem(host: RepoHost, path: string): string | null {
  const parts = path.split('/')
  const ok = parts.every((p) => /^[\w.][\w.-]*$/.test(p)) && (host === 'gitlab' ? parts.length >= 2 : parts.length === 2)
  return ok ? null : `Its path: ${host === 'gitlab' ? 'group/project' : 'owner/repository'}`
}
