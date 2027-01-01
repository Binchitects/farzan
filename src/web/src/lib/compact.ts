// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { api } from './api'

export type CompactMode = 'merge' | 'shrink' | 'both'

/** One change a preview plans: several merged into one, a long one summarised, or one dropped (no `into`). */
export interface CompactChange {
  kind: 'merge' | 'drop' | 'summarise'
  ids: string[]
  into?: { id: string; text?: string; body?: string; description?: string }
  reason: string
  saves: { tokens: number }
}

export interface CompactPreview {
  previewId: string
  expiresAt: string
  /** Not everything was looked at: another preview finds more. */
  more: boolean
  changes: CompactChange[]
  totals: { before: number; after: number }
}

/** A compaction done: what each item was while its backup lasts, and Undo. */
export interface CompactionDone {
  backupId: string
  at: string
  applied: number
  savedTokens: number
  undoneAt: string | null
  undoUntil: string
  canUndo: boolean
  changes: { kind: CompactChange['kind']; reason: string; ids: string[]; into: string | null; after: string | null; before: { id: string; name: string | null; text: string }[] }[]
}

export interface CompactTotals {
  people: number
  applied: number
  undone: number
  changes: number
  savedTokens: number
}

/** `base`: whose and what, as /api/account/memories or /api/admin/skills. */
export const compactionsQuery = (base: string) => ({
  queryKey: ['compactions', base],
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ compactions: CompactionDone[] }>(`${base}/compact`, { signal }),
})
export const previewCompaction = (base: string, mode: CompactMode) => api<CompactPreview>(`${base}/compact/preview`, { body: { scope: 'all', mode } })
export const applyCompaction = (base: string, previewId: string, only: number[]) =>
  api<{ applied: number; backupId: string; skipped: number[]; savedTokens: number }>(`${base}/compact/apply`, { body: { previewId, only } })
export const undoCompaction = (base: string, backupId: string) => api<{ restored: number }>(`${base}/compact/undo`, { body: { backupId } })
