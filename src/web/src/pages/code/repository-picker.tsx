// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Checkbox } from '@/components/ui/checkbox'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { repositoriesOf } from './severity'

import { myRepositoriesQuery } from './api'

/**
 * Which repositories to review: all of one's own (the server lists them again when it starts, so this is only a preview),
 * ticked from the list, or typed by path for those the list does not hold (github:owner/repo).
 */
export function RepositoryPicker({ list, setList, all, setAll, most }: { list: string; setList: (v: string) => void; all: boolean; setAll: (v: boolean) => void; most: number }) {
  const mine = useQuery(myRepositoriesQuery)
  const [filter, setFilter] = useState('')
  const chosen = new Set(repositoriesOf(list))
  const repos = mine.data ?? []
  const q = filter.trim().toLowerCase()
  const shown = repos.filter((r) => !q || r.path.toLowerCase().includes(q))
  const toggle = (path: string, on: boolean) => {
    const next = new Set(chosen)
    if (on) next.add(path)
    else next.delete(path)
    setList([...next].join('\n'))
  }
  if (repos.length === 0) {
    return (
      <Field label="Repositories" hint={`One a line, 2 to ${most}. ${chosen.size} named.`}>
        <Textarea rows={4} value={list} onChange={(e) => setList(e.target.value)} placeholder={'payments/api\npayments/web\nshared/auth'} />
      </Field>
    )
  }
  const tooMany = repos.length > most
  return (
    <div className="grid gap-3">
      <div className="flex items-center gap-2 text-sm">
        <Checkbox id="repos-all" checked={all} disabled={repos.length < 2 || tooMany} onCheckedChange={(v) => setAll(v === true)} />
        <label htmlFor="repos-all">
          All my repositories <span className="text-muted-foreground">({repos.length}{tooMany ? `, more than the ${most} one review takes` : ''})</span>
        </label>
      </div>
      {!all && (
        <>
          <Field label="Choose repositories" hint={`${chosen.size} chosen, 2 to ${most}. Only those you may read are listed.`}>
            <Input value={filter} onChange={(e) => setFilter(e.target.value)} placeholder="Filter by name" />
          </Field>
          <ul className="grid max-h-56 gap-1 overflow-auto rounded-lg border bg-card p-2" aria-label="Your repositories">
            {shown.map((r, i) => (
              <li key={r.path} className="flex items-center gap-2 text-sm">
                <Checkbox id={`repo-${i}`} checked={chosen.has(r.path)} onCheckedChange={(v) => toggle(r.path, v === true)} />
                <label htmlFor={`repo-${i}`} className="min-w-0 flex-1 truncate">
                  {r.path}
                </label>
              </li>
            ))}
            {shown.length === 0 && <li className="px-1 text-sm text-muted-foreground">No repository by that name.</li>}
          </ul>
        </>
      )}
    </div>
  )
}

/** The person's own repositories as suggestions for a path field: give the field list="my-repositories". */
export function RepositoryOptions() {
  const mine = useQuery(myRepositoriesQuery)
  return <datalist id="my-repositories">{(mine.data ?? []).map((r) => <option key={r.path} value={r.path} />)}</datalist>
}
