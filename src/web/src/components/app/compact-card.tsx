// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Shrink, Undo2 } from 'lucide-react'
import { useState } from 'react'
import { Segmented } from '@/components/app/segmented'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { applyCompaction, compactionsQuery, previewCompaction, undoCompaction, type CompactChange, type CompactMode, type CompactPreview } from '@/lib/compact'
import { ago } from '@/lib/format'

const kindWord: Record<CompactChange['kind'], string> = { merge: 'Merge', drop: 'Drop', summarise: 'Shorten' }
const many = (n: number, one: string) => `${n.toLocaleString()} ${n === 1 ? one : `${one}s`}`

/**
 * Compacts memories or skills: a preview of what would be merged, shortened or dropped (nothing changes yet), each change
 * ticked or not, then applied; and the compactions done, each with Undo. `textOf` gives an item's words now, by its id.
 */
export function CompactCard({ base, what, disabled, textOf, onChanged }: { base: string; what: 'memory' | 'skill'; disabled?: boolean; textOf: (id: string) => string | undefined; onChanged: () => unknown }) {
  const queryClient = useQueryClient()
  const [mode, setMode] = useState<CompactMode>('both')
  const [plan, setPlan] = useState<CompactPreview | null>(null)
  const [left, setLeft] = useState<Set<number>>(new Set())
  const done = useQuery(compactionsQuery(base))
  const changed = async () => {
    await queryClient.invalidateQueries({ queryKey: compactionsQuery(base).queryKey })
    await onChanged()
  }
  const failed = (e: unknown) => toast.error(errorMessage(e))
  const preview = useMutation({
    mutationFn: () => previewCompaction(base, mode),
    onSuccess: (p) => {
      setPlan(p)
      setLeft(new Set())
    },
    onError: failed,
  })
  const chosen = (plan?.changes ?? []).map((_, i) => i).filter((i) => !left.has(i))
  const apply = useMutation({
    mutationFn: () => applyCompaction(base, plan!.previewId, chosen),
    onSuccess: async (r) => {
      setPlan(null)
      toast.success(`${many(r.applied, 'change')} made, about ${many(r.savedTokens, 'token')} saved.${r.skipped.length ? ` ${many(r.skipped.length, 'change')} skipped: changed since the preview.` : ''}`)
      await changed()
    },
    onError: failed,
  })
  const undo = useMutation({
    mutationFn: (backupId: string) => undoCompaction(base, backupId),
    onSuccess: async (r) => {
      toast.success(`${r.restored} put back.`)
      await changed()
    },
    onError: failed,
  })
  const plural = what === 'memory' ? 'memories' : 'skills'
  const compactions = done.data?.compactions ?? []
  return (
    <Card className="mt-6" aria-label={`Compact ${plural}`}>
      <CardHeader>
        <CardTitle className="flex items-center gap-2 text-base">
          <Shrink className="size-4" aria-hidden="true" /> Compact
        </CardTitle>
        <CardDescription>
          {what === 'memory'
            ? 'Merges memories that say nearly the same, shortens long ones and drops those no answer reads any more. Pinned ones are never touched.'
            : 'Merges skills that do nearly the same and shortens long ones, keeping every parameter. Shared skills, a plugin’s and those a code review uses are never touched.'}{' '}
          You see every change first, choose which to make, and can undo them for 90 days.
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        <div className="flex flex-wrap items-center gap-3">
          <Segmented
            label="What to do"
            value={mode}
            onChange={setMode}
            options={[
              { value: 'both', label: 'Merge and shorten' },
              { value: 'merge', label: 'Merge only' },
              { value: 'shrink', label: 'Shorten only' },
            ]}
          />
          <Button variant="outline" size="sm" disabled={disabled} loading={preview.isPending} onClick={() => preview.mutate()}>
            Preview
          </Button>
        </div>
        {plan && plan.changes.length === 0 && <p className="text-sm text-muted-foreground">{plan.more ? 'Nothing found in the time there was: try again.' : 'Nothing to compact.'}</p>}
        {plan && plan.changes.length > 0 && (
          <section aria-label="Preview" className="grid gap-3">
            <p className="text-sm text-muted-foreground">
              Nothing is changed yet. About {many(plan.totals.before, 'token')} now, {many(plan.totals.after, 'token')} after all of these.{plan.more && ' There is more to find: apply these, then preview again.'}
            </p>
            <ul className="grid gap-2" aria-label="Changes to make">
              {plan.changes.map((c, i) => (
                <li key={c.ids.join()} className="grid min-w-0 gap-1.5 rounded-md border p-3 text-sm [overflow-wrap:anywhere]">
                  <label className="flex flex-wrap items-center gap-2">
                    <Checkbox
                      checked={!left.has(i)}
                      onCheckedChange={(on) =>
                        setLeft((s) => {
                          const next = new Set(s)
                          if (on) next.delete(i)
                          else next.add(i)
                          return next
                        })
                      }
                    />
                    <Badge variant="secondary">{kindWord[c.kind]}</Badge>
                    <span>{c.reason}</span>
                    <span className="ms-auto text-xs text-muted-foreground">saves {many(c.saves.tokens, 'token')}</span>
                  </label>
                  <ul aria-label="Now" className="grid gap-1 text-muted-foreground">
                    {c.ids.map((id) => (
                      <li key={id} dir="auto" className="line-clamp-4 whitespace-pre-line line-through">
                        {textOf(id) ?? '(not shown here)'}
                      </li>
                    ))}
                  </ul>
                  {c.into && (
                    <p dir="auto" className="max-h-60 overflow-auto whitespace-pre-line">
                      {c.into.text ?? c.into.body}
                    </p>
                  )}
                </li>
              ))}
            </ul>
            <div className="flex flex-wrap items-center gap-2">
              <Button size="sm" disabled={chosen.length === 0} loading={apply.isPending} onClick={() => apply.mutate()}>
                Make {many(chosen.length, 'change')}
              </Button>
              <Button size="sm" variant="ghost" onClick={() => setPlan(null)}>
                Not now
              </Button>
            </div>
          </section>
        )}
        {compactions.length > 0 && (
          <ul className="grid gap-2" aria-label="Compactions done">
            {compactions.map((c) => (
              <li key={c.backupId} className="grid gap-1 rounded-md border p-3 text-sm [overflow-wrap:anywhere]">
                <div className="flex flex-wrap items-center gap-2">
                  <span>
                    {many(c.applied, 'change')}, {many(c.savedTokens, 'token')} saved
                  </span>
                  <span className="text-xs text-muted-foreground">{ago(c.at)}</span>
                  {c.undoneAt ? (
                    <span className="ms-auto text-xs text-muted-foreground">Undone</span>
                  ) : (
                    c.canUndo && (
                      <Button size="sm" variant="ghost" className="ms-auto h-7" loading={undo.isPending && undo.variables === c.backupId} onClick={() => undo.mutate(c.backupId)} aria-label={`Undo the compaction of ${ago(c.at)}`}>
                        <Undo2 /> Undo
                      </Button>
                    )
                  )}
                </div>
                <details>
                  <summary className="cursor-pointer text-xs text-muted-foreground">What it changed</summary>
                  <ul className="mt-1 grid gap-2">
                    {c.changes.map((x) => (
                      <li key={x.ids.join()} className="grid gap-0.5">
                        <span className="text-xs text-muted-foreground">
                          {kindWord[x.kind]}: {x.reason}
                        </span>
                        {x.before.map((b) => (
                          <span key={b.id} dir="auto" className="line-clamp-3 whitespace-pre-line text-muted-foreground line-through">
                            {b.name ? `/${b.name}: ` : ''}
                            {b.text}
                          </span>
                        ))}
                        {x.after && (
                          <span dir="auto" className="line-clamp-3 whitespace-pre-line">
                            {x.after}
                          </span>
                        )}
                      </li>
                    ))}
                  </ul>
                </details>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  )
}
