// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useState } from 'react'
import { cn } from '@/lib/utils'

/** Two pictures one over the other: the first left of the line, the second right of it; the line is slid with the pointer or the arrow keys. */
export function Compare({ first, second, className }: { first: string; second: string; className?: string }) {
  const [at, setAt] = useState(50)
  return (
    <div className={cn('relative overflow-hidden rounded-lg bg-muted', className)}>
      <img src={second} alt="The second" draggable={false} className="size-full object-contain" />
      <img src={first} alt="The first" draggable={false} className="absolute inset-0 size-full object-contain" style={{ clipPath: `inset(0 ${100 - at}% 0 0)` }} />
      <span aria-hidden className="pointer-events-none absolute inset-y-0 w-0.5 -translate-x-1/2 bg-white shadow-[0_0_0_1px_rgb(0_0_0/0.5)]" style={{ left: `${at}%` }}>
        <span className="absolute top-1/2 left-1/2 size-5 -translate-x-1/2 -translate-y-1/2 rounded-full border-2 border-white bg-black/50" />
      </span>
      <input
        type="range"
        min={0}
        max={100}
        value={at}
        aria-label="How much of the first picture shows"
        className="absolute inset-0 size-full cursor-ew-resize opacity-0 focus-visible:opacity-20"
        onPointerDown={(e) => e.stopPropagation()}
        onChange={(e) => setAt(Number(e.target.value))}
      />
    </div>
  )
}
