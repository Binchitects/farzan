// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects

/** What a model was asked for, by the API's word for it (Llm.Core's SourceKinds; a test there keeps this list whole). */
export const sourceKinds: Record<string, string> = {
  chat: 'Chat',
  agent: 'Agent',
  'sub-agent': 'Sub-agent',
  automation: 'Automation',
  workflow: 'Automation, by hand',
  panel: 'Panel',
  review: 'Review',
  'change-report': 'Change report',
  benchmark: 'Benchmark',
  'load-test': 'Load test',
  'data-question': 'Data question',
  app: 'App',
  deck: 'Deck',
  meeting: 'Meeting',
  call: 'Call',
  media: 'Studio',
  'embedding-build': 'Vectors',
  rerank: 'Reranking',
  judge: 'Check',
  memory: 'Memory',
  compaction: 'Compaction',
  'code-arena': 'Code Arena',
  tool: 'Tool',
  'api-key': 'API key',
  other: 'Other',
  unknown: 'Not recorded',
}

export const useStatuses = { done: 'Done', failed: 'Failed', stopped: 'Stopped', refused: 'Refused', cached: 'From the cache' } as const

export type UseStatus = keyof typeof useStatuses

/** One request to a model: its numbers and what it was for; never its words. */
export interface ModelUseRow {
  id: string
  at: string
  /** Whose it is, in a reviewer's view. */
  person: { id: string; userName: string | null; displayName: string | null } | null
  kind: string
  /** The agent's, automation's or feature's name; empty: none. */
  name: string
  /** The run, job or chat; empty: none. */
  ref: string
  /** False for a key's request that said nothing of what it is for. */
  sourceSent: boolean
  /** chat, embedding, rerank, image… */
  call: string
  surface: string
  model: string
  fallbackFrom: string | null
  promptTokens: number
  cachedTokens: number
  completionTokens: number
  /** Its tokens were estimated: the engine gave none. */
  estimated: boolean
  cost: number
  durationMs: number
  firstTokenMs: number | null
  status: UseStatus
  httpStatus: number
  /** Why it was refused, as a word: budget, rpm, safeguards… */
  refusal: string | null
  link: { to: string; label: string } | null
  /** The company memories it was given, by their ids. */
  memories: string[]
}

export interface ModelUseData {
  items: ModelUseRow[]
  next: string | null
  /** What every row of the filters comes to; with the first page only. */
  totals: {
    requests: number
    failed: number
    promptTokens: number
    completionTokens: number
    cost: number
    kinds: { kind: string; requests: number; tokens: number; cost: number }[]
  } | null
  /** Requests of the person's comparisons not voted on yet: left out, so they stay blind. */
  blind: number
  /** A history: everyone's rows (a reviewer), or the person's own. */
  everyone?: boolean
}
