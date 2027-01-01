// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Check } from 'lucide-react'
import { useId, useState, type ComponentProps } from 'react'
import { Badge } from '@/components/ui/badge'
import { Input } from '@/components/ui/input'
import { Popover, PopoverAnchor, PopoverContent } from '@/components/ui/popover'
import { Spinner } from '@/components/ui/spinner'
import { useDebounced } from '@/lib/use-debounced'
import { cn } from '@/lib/utils'

/** One thing a field suggests. */
export interface Suggestion {
  /** What choosing it puts in the field. */
  value: string
  label: string
  /** A line under it: what it is, or when it changed. */
  note?: string | null
  badge?: string
}

export interface Suggestions {
  found: Suggestion[]
  /** Others match too. */
  more: boolean
}

/** What the server suggests for what was typed, as a query of its own. */
export interface SuggestQuery {
  queryKey: readonly unknown[]
  queryFn: (c: { signal: AbortSignal }) => Promise<Suggestions>
}

/** The pause in typing after which the server is asked. */
export const typingPause = 250

interface Props extends Omit<ComponentProps<typeof Input>, 'value' | 'onChange' | 'list'> {
  value: string
  onChange: (value: string) => void
  /** A suggestion chosen; without it, its value goes in the field. */
  onPick?: (s: Suggestion) => void
  /** The query for what was typed ('' when the field is only opened); null: nothing to ask of it. */
  ask: (typed: string) => SuggestQuery | null
  /** Shown instead when the server cannot answer. */
  otherwise?: Suggestion[]
  /** Whether it is there already: it is marked so. */
  has?: (value: string) => boolean
  /** What is said when nothing matches. */
  none: string
  mono?: boolean
}

/**
 * A text field with suggestions from the server as one types: the arrows go through them, Enter takes the one marked, Escape closes
 * them. They only help: what is typed stands, and a server that cannot answer leaves a plain field.
 */
export function SuggestInput({ value, onChange, onPick, ask, otherwise = [], has, none, mono, className, onKeyDown, 'aria-invalid': invalid, ...props }: Props) {
  const listId = useId()
  const [open, setOpen] = useState(false)
  /** What was typed since it was opened: a name already in the field is no search. */
  const [typed, setTyped] = useState('')
  const [marked, setMarked] = useState<string | null>(null)
  const sought = typed.trim()
  const paused = useDebounced(sought, typingPause)
  const query = ask(paused)
  const answer = useQuery({
    queryKey: query?.queryKey ?? ['suggest', 'nothing'],
    queryFn: ({ signal }) => query!.queryFn({ signal }),
    enabled: open && !!query && paused === sought,
    placeholderData: keepPreviousData,
    staleTime: 60_000,
    retry: false,
  })
  const asked = open && !!ask(sought)
  const own = otherwise.filter((s) => s.value.toLowerCase().includes(sought.toLowerCase()))
  const found = answer.isError ? own : (answer.data?.found ?? [])
  const shown = asked && (found.length > 0 || (answer.isSuccess && !answer.isPlaceholderData))
  const at = found.findIndex((s) => s.value === marked)
  const close = () => {
    setOpen(false)
    setMarked(null)
  }
  const show = () => {
    if (open) return
    setTyped('')
    setOpen(true)
  }
  const pick = (s: Suggestion) => {
    close()
    if (onPick) onPick(s)
    else onChange(s.value)
  }
  const mark = (i: number) => {
    setMarked(found[i]?.value ?? null)
    document.getElementById(`${listId}-${i}`)?.scrollIntoView?.({ block: 'nearest' })
  }

  return (
    <Popover open={shown} onOpenChange={(o) => !o && close()} modal={false}>
      <PopoverAnchor asChild>
        <div className={cn('relative', className)}>
          <Input
            {...props}
            className={cn('w-full', mono && 'h-8 font-mono text-xs', asked && answer.isFetching && 'pr-8')}
            role="combobox"
            // Words being searched for are not wrong yet: it is said once the field is left, or its suggestions closed.
            {...(open ? { 'aria-invalid': false } : invalid !== undefined && { 'aria-invalid': invalid })}
            aria-autocomplete="list"
            aria-expanded={shown}
            aria-controls={shown ? listId : undefined}
            aria-activedescendant={shown && at >= 0 ? `${listId}-${at}` : undefined}
            autoComplete="off"
            spellCheck={false}
            value={value}
            onClick={show}
            onBlur={close}
            onChange={(e) => {
              onChange(e.target.value)
              setTyped(e.target.value)
              setMarked(null)
              setOpen(true)
            }}
            onKeyDown={(e) => {
              if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
                e.preventDefault()
                if (!shown) show()
                else if (found.length) mark(e.key === 'ArrowDown' ? (at + 1) % found.length : (at <= 0 ? found.length : at) - 1)
              } else if (e.key === 'Enter' && shown && at >= 0) {
                e.preventDefault()
                pick(found[at]!)
              } else {
                if (e.key === 'Enter') close()
                onKeyDown?.(e)
              }
            }}
          />
          {asked && answer.isFetching && <Spinner className="pointer-events-none absolute top-1/2 right-2 -translate-y-1/2 text-muted-foreground" />}
        </div>
      </PopoverAnchor>
      <PopoverContent
        align="start"
        collisionPadding={8}
        role="presentation"
        className="w-(--radix-popover-trigger-width) max-w-[calc(100vw-1rem)] min-w-[min(24rem,calc(100vw-1rem))] p-1 motion-reduce:animate-none"
        // The field keeps the focus: what is typed goes on in it, and it says when it is left.
        onOpenAutoFocus={(e) => e.preventDefault()}
        onCloseAutoFocus={(e) => e.preventDefault()}
        onInteractOutside={(e) => e.preventDefault()}
        onMouseDown={(e) => e.preventDefault()}
      >
        <div id={listId} role="listbox" aria-label="Suggestions" className="max-h-72 overflow-y-auto">
          {found.map((s, i) => (
            <div
              key={s.value}
              id={`${listId}-${i}`}
              role="option"
              tabIndex={-1}
              aria-selected={i === at}
              className={cn('flex cursor-default items-start gap-2 rounded-sm px-2 py-1.5 text-sm', i === at && 'bg-accent text-accent-foreground')}
              onMouseMove={() => marked !== s.value && setMarked(s.value)}
              onClick={() => pick(s)}
            >
              <span className="grid min-w-0 flex-1">
                <span className={cn('truncate', mono && 'font-mono text-xs')} title={s.label}>
                  {s.label}
                </span>
                {s.note && (
                  <span className="truncate text-xs text-muted-foreground" title={s.note}>
                    {s.note}
                  </span>
                )}
              </span>
              {s.badge && <Badge variant="secondary">{s.badge}</Badge>}
              {has?.(s.value) && <Check className="mt-0.5 size-4 shrink-0 text-muted-foreground" aria-label="There already" />}
            </div>
          ))}
        </div>
        {(found.length === 0 || (!answer.isError && answer.data?.more)) && (
          <p role="status" className="px-2 py-1.5 text-xs text-muted-foreground">
            {found.length === 0 ? none : 'There are more: type more of it.'}
          </p>
        )}
      </PopoverContent>
    </Popover>
  )
}
