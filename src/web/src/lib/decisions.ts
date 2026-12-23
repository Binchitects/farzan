// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { api } from './api'

/** One decision of the log: the person's own (kept, or drafted and waiting for them) or the company's. */
export interface Decision {
  id: string
  text: string
  scope: 'person' | 'project' | 'company'
  /** Drafted from a meeting or a room: waiting for the person to confirm it. */
  proposed: boolean
  /** typed, chat, meeting, room, reflected. */
  source: string
  sourceId: string | null
  /** What it was drafted from, when the person may still open it. */
  sourceTitle: string | null
  link: string | null
  at: string
  mine: boolean
}

export interface DecisionLog {
  on: boolean
  /** The person keeps the company's knowledge: they may share a decision with everyone. */
  keepsCompany: boolean
  maxChars: number
  decisions: Decision[]
}

export const decisionsQuery = {
  queryKey: ['decisions'],
  queryFn: ({ signal }: { signal: AbortSignal }) => api<DecisionLog>('/api/decisions', { signal }),
}

export const logDecision = (decision: string, why: string) => api<{ id: string; text: string }>('/api/decisions', { body: { decision, why: why || undefined } })
export const confirmDecision = (id: string) => api<{ id: string }>(`/api/decisions/${id}/confirm`, { body: {} })
export const shareDecision = (id: string) => api<{ id: string }>(`/api/decisions/${id}/share`, { body: {} })
export const draftDecisions = (from: { meetingId?: string; roomId?: string }) => api<{ drafted: number }>('/api/decisions/draft', { body: from })
export const forgetDecision = (id: string) => api(`/api/account/memories/${id}`, { method: 'DELETE' })

export const sourceLabel = (d: Decision) =>
  d.source === 'meeting' ? 'from a meeting' : d.source === 'room' ? 'from a room' : d.source === 'chat' ? 'from a chat' : d.mine ? 'typed' : 'kept by an admin'
