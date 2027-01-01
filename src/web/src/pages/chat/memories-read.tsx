// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { Brain } from 'lucide-react'
import { useState } from 'react'
import { Link } from 'react-router'

/** A memory an answer read: what it said, its kind and whose. */
export interface MemoryRead {
  id: string
  text: string
  kind: string
  scope: string
}

/** One of the company's memory an answer looked up, and who shared it. */
export interface CompanyMemoryRead {
  id: string
  text: string
  author: string
  scope: string
}

const kinds: Record<string, string> = { preference: 'preference', fact: 'fact', decision: 'decision', howto: 'how to', lesson: 'lesson' }

/** Under an answer: the memories found for its question and given with it, one click to see them. */
export function MemoriesRead({ memories }: { memories: MemoryRead[] }) {
  const [open, setOpen] = useState(false)
  return (
    <div className="mt-2 text-xs text-muted-foreground" role="note" aria-label="Memories it read">
      <button type="button" className="inline-flex items-center gap-1 rounded-sm hover:text-foreground" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        <Brain className="size-3.5 text-primary-ink" aria-hidden="true" />
        Read {memories.length} {memories.length === 1 ? 'memory' : 'memories'}
      </button>
      {open && (
        <ul className="mt-1 grid gap-0.5 ps-5">
          {memories.map((m) => (
            <li key={m.id} className="list-disc">
              <span className="text-foreground">{m.text}</span> <span>({[kinds[m.kind] ?? m.kind, m.scope === 'company' ? "the company's" : null].filter(Boolean).join(', ')})</span>
            </li>
          ))}
          <li className="list-none">
            <Link to="/memory" className="underline-offset-2 hover:underline">
              All memories
            </Link>
          </li>
        </ul>
      )}
    </div>
  )
}

/** Under an answer: what it was given of the company's memory, and whose it is. */
export function CompanyMemoriesRead({ memories }: { memories: CompanyMemoryRead[] }) {
  const [open, setOpen] = useState(false)
  return (
    <div className="mt-2 text-xs text-muted-foreground" role="note" aria-label="The company's memories it read">
      <button type="button" className="inline-flex items-center gap-1 rounded-sm hover:text-foreground" aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        <Brain className="size-3.5 text-primary-ink" aria-hidden="true" />
        Read {memories.length} {memories.length === 1 ? 'memory' : 'memories'} of the company&apos;s
      </button>
      {open && (
        <ul className="mt-1 grid gap-0.5 ps-5">
          {memories.map((m) => (
            <li key={m.id} className="list-disc">
              <span dir="auto" className="text-foreground">
                {m.text}
              </span>{' '}
              <span>(from {m.author || 'a former colleague'})</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
