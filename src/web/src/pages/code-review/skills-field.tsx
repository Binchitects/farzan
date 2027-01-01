// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { useId, useState } from 'react'
import { QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Skeleton } from '@/components/ui/skeleton'
import { reviewSkillsQuery, type ReviewSkill, type SkillMode } from './tasks-api'

const shows = {
  all: 'Every skill',
  chosen: 'Chosen',
  auto: 'The model may choose',
  yours: 'Yours',
  group: "Your groups'",
  company: "The company's",
  plugin: 'From plugins',
  arena: 'Built in',
} as const
type Shown = keyof typeof shows

/**
 * The skills of a task: chosen by the model for each repository, with those ticked here always used; or those ticked here alone. As many as
 * wanted, found by search and a filter, and ticked all at once.
 */
export function SkillsField({ mode, onMode, chosen, onChosen }: { mode: SkillMode; onMode: (m: SkillMode) => void; chosen: string[]; onChosen: (ids: string[]) => void }) {
  const uid = useId()
  const skills = useQuery(reviewSkillsQuery)
  const [words, setWords] = useState('')
  const [show, setShow] = useState<Shown>('all')
  const all = skills.data ?? []
  const gone = skills.data ? chosen.filter((id) => !all.some((s) => s.id === id)) : []
  const q = words.trim().toLowerCase()
  const inView = (s: ReviewSkill) => (show === 'all' || (show === 'chosen' ? chosen.includes(s.id) : show === 'auto' ? s.auto : s.from === show)) && (!q || `${s.title} ${s.name} ${s.description}`.toLowerCase().includes(q))
  const listed = all.filter(inView)
  const ready = listed.filter((s) => !s.problem && !chosen.includes(s.id))
  const automatic = all.filter((s) => s.auto && !chosen.includes(s.id)).length
  return (
    <fieldset className="grid gap-3">
      <legend className="mb-2 text-sm font-medium">Skills</legend>
      <Segmented
        label="How skills are chosen"
        value={mode}
        onChange={onMode}
        options={[
          { value: 'auto', label: 'The model chooses' },
          { value: 'fixed', label: 'Only those I tick' },
        ]}
      />
      <p className="text-xs text-muted-foreground">
        {mode === 'auto'
          ? `Automatic: before each repository the model reads the names and descriptions of ${automatic === 1 ? 'the 1 skill' : `the ${automatic} skills`} it may choose, and takes those that fit what is asked and that code. Only those are read in full; the run says which, and why. Those you tick are used every time.`
          : 'Only the skills you tick are used, in every repository. With none ticked, none are.'}
      </p>
      {skills.error ? (
        <QueryError error={skills.error} retry={() => skills.refetch()} />
      ) : !skills.data ? (
        <Skeleton className="h-24" />
      ) : all.length === 0 ? (
        <p className="text-xs text-muted-foreground">There are no skills yet (Workspace → Skills).</p>
      ) : (
        <div className="grid gap-2">
          <div className="flex flex-wrap items-center gap-2">
            <Input className="h-9 w-60" aria-label="Search skills" placeholder="Search skills" value={words} onChange={(e) => setWords(e.target.value)} onKeyDown={(e) => e.key === 'Enter' && e.preventDefault()} />
            <Select value={show} onValueChange={(v) => setShow(v as Shown)}>
              <SelectTrigger className="h-9 w-52" aria-label="Which skills">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {(Object.keys(shows) as Shown[]).map((k) => (
                  <SelectItem key={k} value={k}>
                    {shows[k]}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <Button type="button" variant="outline" size="sm" disabled={ready.length === 0} onClick={() => onChosen([...chosen, ...ready.map((s) => s.id)])}>
              Tick all {listed.length < all.length ? 'shown' : ''}
            </Button>
            <Button type="button" variant="ghost" size="sm" disabled={chosen.length === 0} onClick={() => onChosen([])}>
              Tick none
            </Button>
            <span className="text-xs text-muted-foreground" role="status">
              {chosen.length} of {all.length} ticked
            </span>
          </div>
          <ul className="grid max-h-72 gap-1 overflow-y-auto rounded-lg border p-2" aria-label="Skills">
            {listed.map((s) => {
              const on = chosen.includes(s.id)
              return (
                <li key={s.id} className="flex items-start gap-2 rounded-md px-1 py-1 text-sm">
                  <Checkbox id={`${uid}-${s.id}`} className="mt-0.5" checked={on} disabled={!!s.problem && !on} onCheckedChange={(v) => onChosen(v ? [...chosen, s.id] : chosen.filter((x) => x !== s.id))} />
                  <div className="min-w-0 flex-1">
                    <label htmlFor={`${uid}-${s.id}`}>{s.title}</label>
                    {s.auto && mode === 'auto' && !on && (
                      <Badge variant="outline" className="ms-2" title="The model may choose it by itself">
                        automatic
                      </Badge>
                    )}
                    <span className="block text-xs text-muted-foreground">{s.problem ?? s.description}</span>
                  </div>
                </li>
              )
            })}
            {listed.length === 0 && <li className="px-1 text-sm text-muted-foreground">None of that kind.</li>}
          </ul>
          {gone.length > 0 && (
            <p className="text-xs text-destructive-ink">
              {gone.length === 1 ? 'One skill it names is' : `${gone.length} skills it names are`} not there for you any more.{' '}
              <button type="button" className="underline" onClick={() => onChosen(chosen.filter((id) => !gone.includes(id)))}>
                Take {gone.length === 1 ? 'it' : 'them'} out
              </button>
            </p>
          )}
        </div>
      )}
    </fieldset>
  )
}
