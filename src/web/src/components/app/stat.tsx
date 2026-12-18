// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import type { ReactNode } from 'react'
import { cn } from '@/lib/utils'

/** A headline number: label, value, and a line of context. */
export function Stat({ label, value, hint, tone, className, text }: { label: string; value: ReactNode; hint?: ReactNode; tone?: 'warning' | 'destructive'; className?: string; text?: boolean }) {
  return (
    <div className={cn('@container min-w-0 rounded-xl border bg-card px-4 py-3.5 shadow-sm', className)}>
      <div className="text-xs font-medium text-muted-foreground">{label}</div>
      <div
        className={cn(
          'mt-1 font-bold tracking-tight tabular-nums',
          // A name rather than a number: smaller, and it wraps instead of losing its end. A number shrinks with its
          // card (a narrow grid, a panel open beside the page) before it is ever cut.
          text ? 'text-lg leading-snug break-words' : 'truncate text-[clamp(1.125rem,15cqi,2rem)]',
          !tone && 'text-primary-ink',
          tone === 'warning' && 'text-warning-ink',
          tone === 'destructive' && 'text-destructive-ink',
        )}
        aria-label={label}
      >
        {value}
      </div>
      {/* Two lines at most: a hint is cut only when it is longer than that. */}
      {hint && <div className="mt-0.5 line-clamp-2 text-xs break-words text-muted-foreground">{hint}</div>}
    </div>
  )
}

export function StatGrid({ children, className }: { children: ReactNode; className?: string }) {
  return <div className={cn('stagger grid grid-cols-[repeat(auto-fit,minmax(12rem,1fr))] gap-3', className)}>{children}</div>
}
