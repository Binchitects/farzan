// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { ChevronRight, Wrench } from 'lucide-react'
import { useState, type ReactNode } from 'react'
import { cn } from '@/lib/utils'
import { foldSummary } from './tool-fold-rules'
import type { Message } from './types'

/**
 * A run of tool rounds as one line: what was called (and how many failed); opened, each round as it was, its thinking and
 * each call with its arguments and result. A run with a failure is open from the start.
 */
export function ToolFold({ rounds, results, children }: { rounds: Message[]; results: Map<string | null | undefined, Message>; children: ReactNode }) {
  const calls = rounds.flatMap((r) => r.toolCalls ?? []).map((t) => ({ name: t.function.name, failed: results.get(t.id)?.status === 'failed' }))
  const failed = calls.filter((c) => c.failed).length
  const [open, setOpen] = useState(failed > 0)
  const took = rounds.reduce((s, r) => s + (r.durationMs ?? 0), 0) + rounds.flatMap((r) => r.toolCalls ?? []).reduce((s, t) => s + (results.get(t.id)?.durationMs ?? 0), 0)
  return (
    <div className="my-2 rounded-lg border bg-muted/20">
      <button
        type="button"
        className="flex w-full items-center gap-2 px-3 py-2 text-left text-sm text-muted-foreground hover:text-foreground"
        aria-expanded={open}
        onClick={() => setOpen((o) => !o)}
      >
        <ChevronRight className={cn('size-4 shrink-0 transition-transform', open && 'rotate-90')} aria-hidden />
        <Wrench className="size-3.5 shrink-0" aria-hidden />
        <span className="min-w-0 flex-1 truncate">
          {calls.length} tool call{calls.length === 1 ? '' : 's'}: {foldSummary(calls)}
        </span>
        {failed > 0 && <span className="shrink-0 text-destructive-ink">{failed} failed</span>}
        {took > 0 && <span className="shrink-0 tabular-nums">{(took / 1000).toFixed(1)} s</span>}
      </button>
      {open && <div className="border-t px-3 pb-2">{children}</div>}
    </div>
  )
}
