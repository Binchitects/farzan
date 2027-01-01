// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { api } from './api'

export type CompanyMode = 'off' | 'limited' | 'approval'
export type CompanyScope = 'person' | 'team' | 'project'
export type CompanyState = 'private' | 'proposed' | 'approved' | 'rejected'

export const modeLabel: Record<CompanyMode, string> = { off: 'Off', limited: 'Limited', approval: 'On' }
export const companyScopeLabel: Record<CompanyScope, string> = { person: 'Everyone', team: 'A group', project: 'A project' }
export const stateLabel: Record<CompanyState, string> = { private: 'Only you', proposed: 'Waits for an admin', approved: 'Approved', rejected: 'Not approved' }

/** One of the person's own, in any state. */
export interface OwnShared {
  id: string
  text: string
  tags: string[]
  scope: CompanyScope
  project: string
  team: string
  state: CompanyState
  reason: string
  sourceId: string
  from: string
  agent: string
  proposedAt: string
  decidedAt: string | null
}

export interface CompanyMemoryView {
  mode: CompanyMode
  maxChars: number
  /** In limited: the only tags taken; empty: any. */
  tags: string[]
  scopes: CompanyScope[]
  mayRead: boolean
  mayShare: boolean
  restricted: boolean
  read: boolean
  share: boolean
  agentShare: boolean
  groups: { id: string; name: string }[]
  projects: { id: string; name: string }[]
  mine: OwnShared[]
}

/** One an admin approved, as its readers see it. */
export interface CompanyItem {
  id: string
  text: string
  tags: string[]
  scope: CompanyScope
  project: string
  author: string
  approvedBy: string
  approvedAt: string
  sources: string[]
}

export interface QueueItem {
  id: string
  text: string
  tags: string[]
  scope: CompanyScope
  state: CompanyState
  /** The one read: an approval names it, so words changed since are not approved unseen. */
  version: number
  author: string
  agent: string
  from: string
  proposedAt: string
  decidedAt: string | null
  decidedBy: string
  reason: string
  /** The group's or project's name. */
  of: string
  /** The limits of today keep it from being read. */
  outside: boolean
}

export interface CompanyQueue {
  counts: { proposed: number; approved: number; rejected: number }
  mode: CompanyMode
  items: QueueItem[]
}

export interface CompanyPolicy {
  mode: CompanyMode
  scopes: CompanyScope[]
  groups: string[]
  projects: string[]
  repositories: string[]
  tags: string[]
  agentsOff: string[]
  maxChars: number
  keepDays: number
  undecidedDays: number
  mostChars: number
  allGroups: { id: string; name: string }[]
  allProjects: { id: string; name: string }[]
}

const mine = '/api/account/company-memory'
const admin = '/api/admin/company-memory'

export const companyMemoryQuery = { queryKey: ['company-memory', 'mine'], queryFn: ({ signal }: { signal: AbortSignal }) => api<CompanyMemoryView>(mine, { signal }) }
export const companyItemsQuery = (q: string) => ({
  queryKey: ['company-memory', 'items', q],
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ items: CompanyItem[] }>(`${mine}/items?q=${encodeURIComponent(q)}`, { signal }),
})
export const companyQueueQuery = (state: string, skip: number) => ({
  queryKey: ['company-memory', 'queue', state, skip],
  queryFn: ({ signal }: { signal: AbortSignal }) => api<CompanyQueue>(`${admin}?state=${state}&skip=${skip}`, { signal }),
})
export const companyPolicyQuery = { queryKey: ['company-memory', 'policy'], queryFn: ({ signal }: { signal: AbortSignal }) => api<CompanyPolicy>(`${admin}/policy`, { signal }) }

export const switchCompanyMemory = (s: { read?: boolean; share?: boolean; agentShare?: boolean }) => api(`${mine}/switches`, { method: 'PUT', body: s })
export const shareWithCompany = (s: { text: string; tags: string[]; scope: CompanyScope; project?: string; team?: string; sourceId?: string }) => api<{ id: string; state: CompanyState }>(mine, { body: s })
export const changeShared = (id: string, text: string) => api<{ id: string; state: CompanyState }>(`${mine}/${id}`, { method: 'PUT', body: { text } })
export const withdrawShared = (id: string) => api(`${mine}/${id}/withdraw`, { body: {} })
export const deleteShared = (id: string) => api(`${mine}/${id}`, { method: 'DELETE' })

export const decideShared = (id: string, version: number, approve: boolean, reason?: string) => api(`${admin}/${id}/${approve ? 'approve' : 'reject'}`, { body: { version, reason } })
export const removeShared = (id: string) => api(`${admin}/${id}`, { method: 'DELETE' })
export const setCompanyPolicy = (p: Partial<CompanyPolicy>) => api<CompanyPolicy>(`${admin}/policy`, { method: 'PUT', body: p })
