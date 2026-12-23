// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { ChevronDown, Dices } from 'lucide-react'
import { ToggleGroup } from 'radix-ui'
import { useId, useState, type ReactNode } from 'react'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { mediaJobsQuery, startJob, type MediaJobRequest } from './media-api'

/** Starts a job, and says why when it cannot; the page follows it in its results. */
export function useStart(onStarted?: () => void) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: (body: MediaJobRequest) => startJob(body),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: mediaJobsQuery.queryKey })
      onStarted?.()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
}

/** One choice from many, wrapping onto the lines it needs. */
export function Chips({ label, value, onChange, options }: { label: string; value: string; onChange: (v: string) => void; options: { value: string; label: string }[] }) {
  const id = useId()
  return (
    <div className="grid gap-1.5">
      <span id={id} className="text-sm font-medium">
        {label}
      </span>
      <ToggleGroup.Root type="single" value={value} onValueChange={(v) => v && onChange(v)} aria-labelledby={id} className="flex flex-wrap gap-1.5">
        {options.map((o) => (
          <ToggleGroup.Item
            key={o.value}
            value={o.value}
            className="min-h-8 rounded-full border px-3 text-xs font-medium text-muted-foreground transition outline-none hover:border-primary/50 hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring data-[state=on]:border-primary data-[state=on]:bg-primary data-[state=on]:text-primary-foreground"
          >
            {o.label}
          </ToggleGroup.Item>
        ))}
      </ToggleGroup.Root>
    </div>
  )
}

/** The settings used now and then, folded away until asked for. */
export function FineTune({ children }: { children: ReactNode }) {
  const [open, setOpen] = useState(false)
  return (
    <div className="rounded-lg border">
      <button type="button" aria-expanded={open} onClick={() => setOpen(!open)} className="flex w-full items-center justify-between rounded-lg px-3 py-2 text-sm font-medium outline-none hover:bg-muted/60 focus-visible:ring-[3px] focus-visible:ring-ring">
        Fine-tune
        <ChevronDown className={`size-4 transition-transform ${open ? 'rotate-180' : ''}`} aria-hidden="true" />
      </button>
      {open && <div className="grid gap-3 border-t p-3">{children}</div>}
    </div>
  )
}

/** A number to make the same again with; empty: a new one each time. */
export function SeedField({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const id = useId()
  return (
    <div className="grid gap-1.5">
      <label htmlFor={id} className="text-sm font-medium">
        Seed
      </label>
      <div className="flex gap-2">
        <Input id={id} inputMode="numeric" value={value} onChange={(e) => onChange(e.target.value.replace(/\D/g, '').slice(0, 9))} placeholder="Random" />
        <Button type="button" variant="outline" size="icon" aria-label="Pick a seed" onClick={() => onChange(String(Math.floor(Math.random() * 1_000_000_000)))}>
          <Dices />
        </Button>
      </div>
      <p className="text-xs text-muted-foreground">The same seed and words make the same again.</p>
    </div>
  )
}

/** Words a model reads: what was written, and what each choice adds to it ("any" adds nothing). */
export const withWords = (written: string, ...added: string[]) => [written.trim(), ...added.filter((a) => a && a !== 'any')].join(', ')
