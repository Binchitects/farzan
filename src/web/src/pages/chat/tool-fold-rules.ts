// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { toolTitle } from './format'
import type { Message } from './types'

/** Tools whose cards are never folded: the person answers them, or they are what the answer is. */
const NeverFolded = new Set(['ask_user'])

/**
 * Whether an answer's round folds with its neighbours: a round of tool calls only (no words of its own), finished, with
 * no call waiting for the person, no question to them, no memory offered and no error. The answer's words, a question, an
 * approval and a failed round are never hidden.
 */
export function foldable(a: Message, results: Map<string | null | undefined, Message>, opts: { running: boolean; approvals?: string[] }): boolean {
  if (opts.running || a.content?.trim() || a.error || !a.toolCalls?.length) return false
  return a.toolCalls.every(
    (t) => !NeverFolded.has(t.function.name) && !opts.approvals?.includes(t.id) && results.has(t.id) && !(t.function.name === 'remember' && results.get(t.id)?.details?.memory),
  )
}

/** "Search code ×4, Run python ×2, Read file": what a run of rounds called, the most called first. */
export function foldSummary(calls: { name: string }[]): string {
  const counts = new Map<string, number>()
  for (const c of calls) counts.set(c.name, (counts.get(c.name) ?? 0) + 1)
  return [...counts.entries()]
    .sort((a, b) => b[1] - a[1])
    .map(([name, n]) => (n > 1 ? `${toolTitle(name)} ×${n}` : toolTitle(name)))
    .join(', ')
}
