// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects

export interface Question {
  type: 'choice' | 'score' | 'noul'
  instructions: string
  criteria?: string[] | Record<string, string>
}

export interface Rule {
  name: string
  action: 'flag' | 'drop'
  field: 'line' | 'message' | 'host' | 'user'
  contains?: string | null
  pattern?: string | null
}

export interface Spec {
  questions: Record<string, Question>
  rules: Rule[]
  flagWhen: Record<string, string[]>
  routeAt: number
  sample: number
  retainDays: number
  mostQueued: number
  workflowId?: string | null
  mostRunsPerHour: number
  reportEveryHours: number
  reportEmails: string[]
  reportWebhook?: string | null
  skills?: string[]
  model?: string | null
}

export interface Pipeline {
  id: string
  name: string
  enabled: boolean
  problem: string | null
  createdAt: string
  nextReportAt: string | null
  hasToken: boolean
  queued: number
  spec: Spec
}

export interface PipelineRow {
  pipeline: Pipeline
  events: number
  flagged: number
}

export interface PipelineEvent {
  id: number
  status: 'flagged' | 'unsure' | 'sampled'
  at: string
  host: string | null
  user: string | null
  text: string
  decision: { tags: Record<string, string>; sure: Record<string, number>; rules: string[]; source: string | null } | null
}

export interface Row {
  value: string
  n: number
}

export interface Figures {
  events: number
  eventsBefore: number
  flagged: number
  unsure: number
  dropped: number
  rules: Row[]
  tags: Record<string, Row[]>
  hosts: Row[]
  users: Row[]
  shapes: Row[]
  newShapes: Row[]
}

export interface Report {
  id: string
  from: string
  to: string
  createdAt: string
  figures: Figures
  text: string | null
  note: string | null
}

export interface Note {
  id: string
  text: string
  createdAt: string
}

export const pipelinesKey = ['admin', 'pipelines'] as const

/** The questions the decision model can be taught: a score is not learnt. */
export const teachable = (spec: Spec): [string, Question][] => Object.entries(spec.questions ?? {}).filter(([, q]) => q.type !== 'score')
