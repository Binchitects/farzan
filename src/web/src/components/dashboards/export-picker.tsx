// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQueries, useQuery } from '@tanstack/react-query'
import { Download, FileSpreadsheet, FileText, Sheet } from 'lucide-react'
import { useMemo, useState } from 'react'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Skeleton } from '@/components/ui/skeleton'
import { api } from '@/lib/api'
import type { PanelDef } from './types'

interface Def {
  uid: string
  title: string
  panels: { key: number; title: string; section: string | null }[]
}

interface Listed {
  uid: string
  title: string
}

/** The panels an export can hold: what the page draws (a row only names the section, a text note has no data). */
function exportable(panels: PanelDef[]): Def['panels'] {
  const out: Def['panels'] = []
  let section: string | null = null
  for (const p of [...panels].sort((a, b) => (a.gridPos?.y ?? 0) - (b.gridPos?.y ?? 0) || (a.gridPos?.x ?? 0) - (b.gridPos?.x ?? 0))) {
    if (p.type === 'row') section = p.title ?? null
    else if (p.type !== 'text' && p.supported) out.push({ key: p.key, title: p.title || 'Panel', section })
  }
  return out
}

const formats = [
  { id: 'pdf', label: 'PDF', icon: FileText },
  { id: 'xlsx', label: 'Excel', icon: FileSpreadsheet },
  { id: 'csv', label: 'CSV', icon: Sheet },
]

/**
 * Which dashboards, and which of their charts, figures and tables, an export holds. With `uid` it is that dashboard's
 * panels (the Dashboards page: `panel=KEY`, once for each); without, every dashboard the person may see, each with its
 * panels (Accounting: `dashboard=UID` for all of one, `dashboard=UID:KEY,KEY` for some). Everything is chosen to start with.
 */
export function ExportPicker({
  open,
  onOpenChange,
  path,
  query,
  uid,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  path: string
  query: () => URLSearchParams
  uid?: string
}) {
  const list = useQuery({ queryKey: ['dashboards'], queryFn: ({ signal }) => api<Listed[]>('/api/dashboards', { signal }), enabled: open && !uid })
  const uids = uid ? [uid] : (list.data ?? []).map((d) => d.uid)
  const loaded = useQueries({
    queries: uids.map((u) => ({
      queryKey: ['dashboard', u],
      queryFn: ({ signal }: { signal: AbortSignal }) => api<{ uid: string; title: string; panels: PanelDef[] }>(`/api/dashboards/${u}`, { signal }),
      enabled: open,
    })),
  })
  const defs: Def[] = useMemo(
    () => loaded.flatMap((q) => (q.data ? [{ uid: q.data.uid, title: q.data.title, panels: exportable(q.data.panels) }] : [])).filter((d) => d.panels.length > 0),
    [loaded],
  )
  const waiting = (!uid && list.isPending) || loaded.some((q) => q.isPending)
  // null: everything, as it starts (the dashboards are not known until they are read).
  const [chosen, setChosen] = useState<Set<string> | null>(null)
  const id = (d: Def, key: number) => `${d.uid}:${key}`
  const all = useMemo(() => new Set(defs.flatMap((d) => d.panels.map((p) => id(d, p.key)))), [defs])
  const on = chosen ?? all
  const change = (ids: string[], value: boolean) => {
    const next = new Set(on)
    for (const i of ids) {
      if (value) next.add(i)
      else next.delete(i)
    }
    setChosen(next)
  }

  const href = (format: string) => {
    const q = query()
    q.set('format', format)
    if (uid) {
      const d = defs[0]
      if (d && on.size < d.panels.length) for (const p of d.panels) if (on.has(id(d, p.key))) q.append('panel', String(p.key))
    } else {
      for (const d of defs) {
        const keys = d.panels.filter((p) => on.has(id(d, p.key))).map((p) => p.key)
        if (keys.length === d.panels.length) q.append('dashboard', d.uid)
        else if (keys.length > 0) q.append('dashboard', `${d.uid}:${keys.join(',')}`)
      }
    }
    return `${path}?${q}`
  }
  // Nothing chosen: for one dashboard there is nothing to export; Accounting's own report still is.
  const nothing = !!uid && on.size === 0

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-xl">
        <DialogHeader>
          <DialogTitle>Choose what to export</DialogTitle>
          <DialogDescription>
            {uid ? 'The charts, figures and tables of this dashboard to put in the file.' : 'The dashboards, and the charts, figures and tables of each, to add to the report. None chosen: the report alone.'}
          </DialogDescription>
        </DialogHeader>
        {waiting ? (
          <Skeleton className="h-40" />
        ) : (
          <div className="grid gap-3">
            <div className="flex items-center gap-2 text-xs text-muted-foreground">
              <span>
                {on.size} of {all.size} chosen
              </span>
              <Button type="button" variant="ghost" size="sm" onClick={() => setChosen(new Set(all))}>
                All
              </Button>
              <Button type="button" variant="ghost" size="sm" onClick={() => setChosen(new Set())}>
                None
              </Button>
            </div>
            <div className="grid max-h-[50vh] gap-3 overflow-y-auto pr-1">
              {defs.map((d) => {
                const ids = d.panels.map((p) => id(d, p.key))
                const count = ids.filter((i) => on.has(i)).length
                return (
                  <fieldset key={d.uid} className="grid gap-1 rounded-md border p-3">
                    {!uid && (
                      <label className="flex items-center gap-2 text-sm font-medium">
                        <Checkbox
                          aria-label={d.title}
                          checked={count === ids.length ? true : count === 0 ? false : 'indeterminate'}
                          onCheckedChange={(v) => change(ids, v === true)}
                        />
                        {d.title}
                        <span className="text-xs font-normal text-muted-foreground">
                          {count} of {ids.length}
                        </span>
                      </label>
                    )}
                    <ul className={uid ? 'grid gap-1' : 'ml-6 grid gap-1'}>
                      {d.panels.map((p, i) => (
                        <li key={p.key}>
                          {p.section && p.section !== d.panels[i - 1]?.section && <p className="mt-1 text-xs font-medium text-muted-foreground">{p.section}</p>}
                          <label className="flex items-center gap-2 text-sm">
                            <Checkbox aria-label={uid ? p.title : `${d.title}: ${p.title}`} checked={on.has(id(d, p.key))} onCheckedChange={(v) => change([id(d, p.key)], v === true)} />
                            {p.title}
                          </label>
                        </li>
                      ))}
                    </ul>
                  </fieldset>
                )
              })}
              {defs.length === 0 && <p className="text-sm text-muted-foreground">No dashboard to choose from.</p>}
            </div>
          </div>
        )}
        <DialogFooter className="gap-2 sm:justify-start">
          {formats.map((f) => (
            <Button key={f.id} variant="outline" size="sm" asChild={!nothing && !waiting} disabled={nothing || waiting}>
              {nothing || waiting ? (
                <span>
                  <Download /> {f.label}
                </span>
              ) : (
                <a href={href(f.id)} download onClick={() => onOpenChange(false)}>
                  <f.icon /> {f.label}
                </a>
              )}
            </Button>
          ))}
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
