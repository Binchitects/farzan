// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation } from '@tanstack/react-query'
import { useId } from 'react'
import { Button } from '@/components/ui/button'
import { Label } from '@/components/ui/label'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'

/** How hard a model thinks when nobody asks: set by an admin, else what the model itself says, else the company's default. */
export interface ModelThinking {
  /** False for a model that does not think: nothing is sent to it, and this control is not shown. */
  supported: boolean
  /** Set by an admin; null: not set. */
  level: string | null
  /** What the model itself says (its family, or its chat template); null: it says nothing. */
  recorded: string | null
  effective: string | null
  source: 'set' | 'model' | 'global' | 'none'
  levels: { level: string; label: string }[]
}

const fromLabel: Record<ModelThinking['source'], string> = { set: 'set by you', model: 'from the model', global: 'the company’s default', none: 'none' }

/** "Thinking": the level this model thinks at when a chat, a request or a benchmark names none; reset to what the model says. */
export function ThinkingLevelPicker({ model, thinking, onChanged }: { model: string; thinking: ModelThinking; onChanged: () => void }) {
  const id = useId()
  const save = useMutation({
    mutationFn: (body: { level?: string; resetLevel?: boolean }) =>
      api<{ thinkingLevel: ModelThinking }>(`/api/admin/models/${encodeURIComponent(model)}/thinking`, { method: 'PUT', body }),
    onSuccess: (r) => toast.success(`${model}: thinking ${r.thinkingLevel.effective ?? 'none'} (${fromLabel[r.thinkingLevel.source]})`),
    onSettled: onChanged,
    onError: (e) => toast.error(errorMessage(e)),
  })
  if (!thinking.supported) return null
  const label = (level: string | null) => thinking.levels.find((l) => l.level === level)?.label ?? level ?? 'none'
  return (
    <div className="grid gap-2 sm:grid-cols-[auto_minmax(0,1fr)] sm:items-center sm:gap-3">
      <Label htmlFor={id} className="text-muted-foreground">
        Thinking
      </Label>
      <div className="grid min-w-0 gap-1">
        <div className="flex flex-wrap items-center gap-2">
          <Select value={thinking.level ?? ''} disabled={save.isPending} onValueChange={(level) => save.mutate({ level })}>
            <SelectTrigger id={id} size="sm" className="w-full max-w-56" aria-describedby={`${id}-about`}>
              <SelectValue placeholder={`${label(thinking.effective)}`} />
            </SelectTrigger>
            <SelectContent>
              {thinking.levels.map((l) => (
                <SelectItem key={l.level} value={l.level}>
                  {l.label}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          {thinking.level !== null && (
            <Button type="button" variant="ghost" size="sm" disabled={save.isPending} onClick={() => save.mutate({ resetLevel: true })}>
              Reset to {thinking.recorded ? 'the model’s own' : 'the default'}
            </Button>
          )}
        </div>
        <p id={`${id}-about`} className="text-xs text-muted-foreground">
          {thinking.level !== null
            ? `Set by you; the model says ${thinking.recorded ? label(thinking.recorded) : 'nothing'}.`
            : thinking.source === 'model'
              ? `From the model: ${label(thinking.effective)}.`
              : `The model says nothing: the company’s default, ${label(thinking.effective)}.`}{' '}
          Chats, the API, Code Arena and benchmarks use it when they name no level.
        </p>
      </div>
    </div>
  )
}
