// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useState } from 'react'
import { cn } from '@/lib/utils'
import type { NodeKind } from './graph-api'
import { search } from './graph-model'
import { groupColour } from './graph-node'

/** The nodes by name, at the pointer: typed, chosen with the arrows and Enter, or clicked. */
export function QuickAdd({ kinds, x, y, onPick, onClose }: { kinds: NodeKind[]; x: number; y: number; onPick: (kind: NodeKind) => void; onClose: () => void }) {
  const [words, setWords] = useState('')
  const [at, setAt] = useState(0)
  const found = search(kinds, words)
  const chosen = Math.min(at, found.length - 1)
  return (
    <div
      role="dialog"
      aria-label="Add a node"
      className="absolute z-30 w-72 rounded-xl border bg-popover p-2 text-popover-foreground shadow-2xl"
      style={{ left: x, top: y }}
      onPointerDown={(e) => e.stopPropagation()}
      onDoubleClick={(e) => e.stopPropagation()}
      onBlur={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget)) onClose()
      }}
    >
      <input
        // oxlint-disable-next-line jsx-a11y/no-autofocus -- opened by the person to type in it
        autoFocus
        aria-label="Find a node"
        placeholder="Find a node…"
        className="mb-1 h-8 w-full rounded-md border border-input bg-background px-2 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring"
        value={words}
        onChange={(e) => {
          setWords(e.target.value)
          setAt(0)
        }}
        onKeyDown={(e) => {
          e.stopPropagation()
          if (e.key === 'Escape') onClose()
          else if (e.key === 'Enter' && found[chosen]) onPick(found[chosen])
          else if (e.key === 'ArrowDown') setAt(Math.min(found.length - 1, chosen + 1))
          else if (e.key === 'ArrowUp') setAt(Math.max(0, chosen - 1))
          else return
          e.preventDefault()
        }}
      />
      <ul className="max-h-72 overflow-y-auto">
        {found.map((k, i) => (
          <li key={k.type}>
            <button
              type="button"
              className={cn('flex w-full items-center gap-2 rounded-md px-2 py-1 text-left text-sm hover:bg-accent', i === chosen && 'bg-accent')}
              onClick={() => onPick(k)}
            >
              <span className="size-2 shrink-0 rounded-full" style={{ background: groupColour[k.group] }} />
              <span className="truncate">{k.label}</span>
              <span className="ml-auto text-[11px] text-muted-foreground">{k.group}</span>
            </button>
          </li>
        ))}
        {found.length === 0 && <li className="px-2 py-1 text-sm text-muted-foreground">No node is called that.</li>}
      </ul>
    </div>
  )
}
