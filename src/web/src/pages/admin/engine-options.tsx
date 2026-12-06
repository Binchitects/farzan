// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { Lock, Plus, Search, X } from 'lucide-react'
import { useMemo, useState } from 'react'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { cn } from '@/lib/utils'
import { flagOf, parseOptions, useEngineFlags, withLine } from './engine-options-text'

const MOST = 40

/** llama.cpp's presets are `key = value` (no dashes), Ollama's are `NAME = value`, the others' `--flag value`. */
const keyed = (kind: string) => kind === 'llamacpp' || kind === 'ollama'

/**
 * Every flag of the model's engine (from the engine's own help, the release it runs), searchable, added to the model as lines:
 * a switch alone, a choice from its list, a number as a number. The ones the app sets from the model's fields are shown locked
 * with what sets them. The lines can be edited as text too; the API refuses a flag the engine does not know.
 */
export function EngineOptions({
  kind,
  label = 'Advanced',
  value,
  onChange,
  error,
}: {
  kind: string
  label?: string
  value: string
  onChange: (text: string) => void
  error?: string
}) {
  const catalog = useEngineFlags(kind)
  const [query, setQuery] = useState('')
  const [asText, setAsText] = useState(false)
  const lines = useMemo(() => parseOptions(value), [value])
  const q = query.trim().toLowerCase()
  const matches = useMemo(() => {
    if (!catalog.data || !q) return []
    const words = q.split(/\s+/)
    return catalog.data.flags.filter((f) => {
      const hay = `${f.name} ${f.aliases.join(' ')} ${f.group} ${f.help}`.toLowerCase()
      return words.every((w) => hay.includes(w))
    })
  }, [catalog.data, q])
  const set = (name: string, v: string | null) => onChange(withLine(kind, catalog.data, value, name, v))
  const have = new Set(lines.map((l) => flagOf(catalog.data, l.name)?.name ?? l.name))

  return (
    <Field
      label={label}
      error={error}
      hint={
        catalog.data
          ? `Every option of ${catalog.data.kind === 'sdcpp' ? 'sd-server' : kind} ${catalog.data.version} (${catalog.data.flags.length}), from its own help. The ones this form sets itself are locked. An option the engine does not know is refused: it would stop the engine.`
          : 'The engine’s own options.'
      }
    >
      <div className="grid gap-3 rounded-md border p-3">
        {lines.length > 0 && !asText && (
          <ul className="grid gap-2" aria-label="Options set">
            {lines.map((l) => {
              const f = flagOf(catalog.data, l.name)
              return (
                <li key={l.name} className="grid items-center gap-2 sm:grid-cols-[minmax(0,16rem)_1fr_auto]">
                  <code className={cn('truncate text-xs', !f && catalog.data && 'text-destructive')} title={f?.help}>
                    {f?.name ?? l.name}
                  </code>
                  {f?.kind === 'switch' && <span className="text-xs text-muted-foreground">on</span>}
                  {f?.kind === 'choice' && (
                    <Select value={l.value || f.choices[0]} onValueChange={(v) => set(l.name, v)}>
                      <SelectTrigger aria-label={`${f.name} value`}>
                        <SelectValue />
                      </SelectTrigger>
                      <SelectContent>
                        {f.choices.map((c) => (
                          <SelectItem key={c} value={c}>
                            {c}
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                  )}
                  {f && f.kind !== 'switch' && f.kind !== 'choice' && (
                    <Input
                      aria-label={`${f.name} value`}
                      className="font-mono text-xs"
                      inputMode={f.kind === 'int' ? 'numeric' : f.kind === 'float' || f.kind === 'number' ? 'decimal' : undefined}
                      placeholder={f.default ?? f.value ?? ''}
                      value={l.value}
                      onChange={(e) => set(l.name, e.target.value)}
                    />
                  )}
                  {!f && <span className="text-xs text-destructive">{catalog.data ? 'Not an option of this engine.' : ''}</span>}
                  <Button type="button" variant="ghost" size="icon" aria-label={`Remove ${f?.name ?? l.name}`} onClick={() => onChange(withLine(kind, catalog.data, value, l.name, null))}>
                    <X />
                  </Button>
                </li>
              )
            })}
          </ul>
        )}
        {asText && (
          <textarea
            aria-label={`${label} as text`}
            rows={Math.max(4, lines.length + 1)}
            className="w-full rounded-md border bg-background p-2 font-mono text-xs"
            value={value}
            placeholder={keyed(kind) ? (kind === 'ollama' ? 'OLLAMA_DEBUG = 1' : 'flash-attn = on') : '--max-num-batched-tokens 8192'}
            onChange={(e) => onChange(e.target.value)}
          />
        )}
        <div className="flex items-center gap-2">
          <div className="relative min-w-0 flex-1">
            <Search className="pointer-events-none absolute left-2.5 top-2.5 size-4 text-muted-foreground" aria-hidden />
            <Input
              aria-label={`Search ${label.toLowerCase()} options`}
              className="pl-8"
              placeholder="Search the engine’s options (name or what it does)"
              value={query}
              onChange={(e) => setQuery(e.target.value)}
            />
          </div>
          <Button type="button" variant="outline" size="sm" onClick={() => setAsText((t) => !t)}>
            {asText ? 'As a list' : 'As text'}
          </Button>
        </div>
        {catalog.isError && <p className="text-xs text-destructive">The engine’s options could not be read.</p>}
        {q && catalog.data && matches.length === 0 && <p className="text-xs text-muted-foreground">No option matches “{query}”.</p>}
        {matches.length > 0 && (
          <ul className="grid max-h-72 gap-1 overflow-y-auto" aria-label="Options found">
            {matches.slice(0, MOST).map((f) => (
              <li key={f.name} className="flex items-start gap-2 rounded-md px-2 py-1.5 hover:bg-muted/50">
                <div className="min-w-0 flex-1">
                  <div className="flex flex-wrap items-center gap-x-2">
                    <code className="text-xs font-medium">{f.name}</code>
                    {f.aliases.length > 0 && <code className="text-xs text-muted-foreground">{f.aliases.join(', ')}</code>}
                    {f.value && <span className="text-xs text-muted-foreground">{f.choices.length > 0 ? f.choices.join(' | ') : f.value}</span>}
                    {f.default && <span className="text-xs text-muted-foreground">default {f.default}</span>}
                  </div>
                  <p className="text-xs text-muted-foreground">{f.help}</p>
                </div>
                {f.lockedBy ? (
                  <span className="flex shrink-0 items-center gap-1 text-xs text-muted-foreground" title={`Set by ${f.lockedBy}`}>
                    <Lock className="size-3" aria-hidden /> {f.lockedBy}
                  </span>
                ) : (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={have.has(f.name)}
                    aria-label={`Add ${f.name}`}
                    onClick={() => {
                      set(f.name, f.kind === 'switch' ? '' : f.kind === 'choice' ? f.choices[0] : (f.default ?? '').replace(/^None$/, ''))
                      setQuery('')
                    }}
                  >
                    <Plus /> Add
                  </Button>
                )}
              </li>
            ))}
            {matches.length > MOST && <li className="px-2 text-xs text-muted-foreground">{matches.length - MOST} more: search for more of the name.</li>}
          </ul>
        )}
      </div>
    </Field>
  )
}
