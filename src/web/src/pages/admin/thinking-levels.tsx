// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { ArrowDown, ArrowUp, Plus, X } from 'lucide-react'
import { useId } from 'react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'

export interface ThinkingLevel {
  level: string
  label: string
}

/** The thinking levels a model has, as the models list says them. */
export interface ModelThinking {
  /** False for a model that does not think: it has no levels, and nothing is sent to it. */
  supported: boolean
  /** The levels in the order the model offers them: its own list (its family's, or one an admin wrote), else the company's (own is false). */
  levels: ThinkingLevel[]
  /** The level a chat, a request or a benchmark gets when it names none. */
  default: string | null
  source: 'set' | 'model' | 'global' | 'none'
  /** The model has a list of its own (its family's or an admin's); false: it follows the company's levels. */
  own: boolean
  /** An admin wrote the list: the start never fills it again. */
  written: boolean
  /** The list as stored: level:Label pairs. */
  text: string | null
  /** The level an admin chose among the list; null: not chosen. */
  level: string | null
  /** The level the model's record says. */
  recorded: string | null
}

/** Where a model's levels come from, in words. */
export const levelsSource = (t: ModelThinking) => (!t.supported ? 'The model does not think.' : t.written ? 'Set by you.' : t.own ? 'From the model.' : 'The model says nothing: the company’s levels.')

/** The levels as chips, the default marked, and where they come from. */
export function ThinkingChips({ thinking }: { thinking: ModelThinking }) {
  return (
    <div className="grid min-w-0 gap-1" data-testid="thinking-levels">
      <div className="flex flex-wrap items-center gap-1.5">
        {thinking.levels.length === 0 && <span className="text-sm text-muted-foreground">None</span>}
        {thinking.levels.map((l) => (
          <Badge key={l.level} variant={l.level === thinking.default ? 'default' : 'outline'} title={l.level === thinking.default ? 'The default' : undefined}>
            {l.label === l.level ? l.level : `${l.label} (${l.level})`}
            {l.level === thinking.default && ' · default'}
          </Badge>
        ))}
      </div>
      <p className="text-xs text-muted-foreground">{levelsSource(thinking)}</p>
    </div>
  )
}

export const levelsText = (rows: ThinkingLevel[]) => rows.map((r) => (r.label.trim() && r.label.trim() !== r.level.trim() ? `${r.level.trim()}:${r.label.trim()}` : r.level.trim())).join(',')

/** What the form keeps of a model's levels: left alone, written by the admin, or reset to the model's own at the next save. */
export interface LevelsDraft {
  mode: 'keep' | 'written' | 'reset'
  rows: ThinkingLevel[]
  default: string
}

export const draftOf = (t: ModelThinking | null | undefined): LevelsDraft => ({ mode: 'keep', rows: t?.own ? t.levels : [], default: t?.default ?? '' })

/** The fields of a save that carry the levels. */
export const draftBody = (d: LevelsDraft) =>
  d.mode === 'reset' ? { resetThinking: true } : d.mode === 'written' ? { thinkingLevels: levelsText(d.rows), thinkingDefault: d.default } : {}

/**
 * The thinking levels of a model, in its edit form: add, remove and reorder levels, give each a label, choose the default, or
 * go back to the model's own. Without a list of its own, the model follows the company's levels (shown here as a start to write from).
 */
export function ThinkingLevelsEditor({ saved, draft, onChange }: { saved: ModelThinking | null | undefined; draft: LevelsDraft; onChange: (d: LevelsDraft) => void }) {
  const id = useId()
  const change = (rows: ThinkingLevel[], def = draft.default) => onChange({ mode: 'written', rows, default: rows.some((r) => r.level.trim() === def) ? def : (rows[0]?.level.trim() ?? '') })
  const move = (i: number, by: number) => {
    const rows = [...draft.rows]
    const [row] = rows.splice(i, 1)
    rows.splice(i + by, 0, row)
    change(rows)
  }
  const shown = draft.mode === 'keep' && saved ? saved : null
  return (
    <div className="grid gap-2" role="group" aria-labelledby={`${id}-title`}>
      <div className="flex flex-wrap items-center gap-2">
        <Label id={`${id}-title`}>Thinking levels</Label>
        {draft.mode === 'reset' ? (
          <span className="text-xs text-muted-foreground">Back to the model’s own when you save.</span>
        ) : (
          saved && <span className="text-xs text-muted-foreground">{draft.mode === 'written' ? 'Set by you.' : levelsSource(saved)}</span>
        )}
      </div>
      {draft.mode === 'reset' ? null : shown && !shown.own ? (
        <div className="grid gap-2">
          <ThinkingChips thinking={{ ...shown, written: false }} />
          <div>
            <Button type="button" variant="outline" size="sm" onClick={() => change(shown.levels.map((l) => ({ ...l })), shown.default ?? undefined)}>
              Write this model’s own levels
            </Button>
          </div>
        </div>
      ) : (
        <div className="grid gap-2">
          {draft.rows.map((r, i) => (
            <div key={i} className="flex flex-wrap items-center gap-2">
              <Input
                aria-label={`Level ${i + 1}`}
                className="w-28"
                value={r.level}
                placeholder="level"
                onChange={(e) => change(draft.rows.map((x, j) => (j === i ? { ...x, level: e.target.value.toLowerCase() } : x)), draft.default === r.level ? e.target.value.toLowerCase() : draft.default)}
              />
              <Input aria-label={`Label of level ${i + 1}`} className="w-40" value={r.label} placeholder="label (optional)" onChange={(e) => change(draft.rows.map((x, j) => (j === i ? { ...x, label: e.target.value } : x)))} />
              <Button type="button" variant="ghost" size="icon-sm" aria-label={`Move ${r.level || 'level'} up`} disabled={i === 0} onClick={() => move(i, -1)}>
                <ArrowUp />
              </Button>
              <Button type="button" variant="ghost" size="icon-sm" aria-label={`Move ${r.level || 'level'} down`} disabled={i === draft.rows.length - 1} onClick={() => move(i, 1)}>
                <ArrowDown />
              </Button>
              <Button type="button" variant="ghost" size="icon-sm" aria-label={`Remove ${r.level || 'level'}`} onClick={() => change(draft.rows.filter((_, j) => j !== i))}>
                <X />
              </Button>
            </div>
          ))}
          <div className="flex flex-wrap items-center gap-2">
            <Button type="button" variant="outline" size="sm" onClick={() => change([...draft.rows, { level: '', label: '' }])}>
              <Plus /> Add a level
            </Button>
            {draft.rows.some((r) => r.level.trim()) && (
              <>
                <Label htmlFor={`${id}-default`} className="text-muted-foreground">
                  Default
                </Label>
                <Select value={draft.default} onValueChange={(v) => onChange({ ...draft, mode: 'written', default: v })}>
                  <SelectTrigger id={`${id}-default`} size="sm" className="w-36">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {draft.rows
                      .filter((r) => r.level.trim())
                      .map((r) => (
                        <SelectItem key={r.level} value={r.level.trim()}>
                          {r.label.trim() || r.level}
                        </SelectItem>
                      ))}
                  </SelectContent>
                </Select>
              </>
            )}
          </div>
        </div>
      )}
      <div>
        {(draft.mode === 'written' || saved?.written || saved?.own) && draft.mode !== 'reset' && (
          <Button type="button" variant="ghost" size="sm" onClick={() => onChange({ mode: 'reset', rows: [], default: '' })}>
            Reset to the model’s own
          </Button>
        )}
        {draft.mode === 'reset' && (
          <Button type="button" variant="ghost" size="sm" onClick={() => onChange(draftOf(saved))}>
            Keep what it has now
          </Button>
        )}
      </div>
      <p className="text-xs text-muted-foreground">
        The chat, Code Arena and the API offer only these levels for this model, and one it does not list is taken as the nearest it does. The default is what a request that names none gets.
      </p>
    </div>
  )
}
