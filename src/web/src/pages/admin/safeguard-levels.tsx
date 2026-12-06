// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Check, Minus, Pencil, Plus, Trash2 } from 'lucide-react'
import { useMemo, useState } from 'react'
import { QueryError } from '@/components/app/query-state'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { useConfirm } from '@/components/ui/confirm'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Skeleton } from '@/components/ui/skeleton'
import { Switch } from '@/components/ui/switch'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { accessQuery } from './access-api'
import { groupsQuery } from './groups-api'
import { peopleQuery } from './people-api'
import { actionText, emptyLevel, levelsQuery, type LevelDraft, type LevelLookup, type SafeguardLevel } from './safeguards-api'

/** A rule form's choice of levels: none ticked is every level but Off. */
export function LevelChoices({ value, onChange }: { value: string[]; onChange: (v: string[]) => void }) {
  const levels = useQuery(levelsQuery)
  if (!levels.data || levels.data.levels.length === 0) return null
  return (
    <fieldset className="grid gap-1.5">
      <legend className="mb-1 text-sm font-medium">At which levels (none ticked: every level except Off)</legend>
      <div className="flex flex-wrap gap-x-4 gap-y-1.5">
        {levels.data.levels.map((l) => (
          <label key={l.id} className="flex items-center gap-1.5 text-sm" title={l.description ?? undefined}>
            <Checkbox checked={value.includes(l.id)} onCheckedChange={(on) => onChange(on ? [...value, l.id] : value.filter((x) => x !== l.id))} />
            {l.name}
          </label>
        ))}
      </div>
    </fieldset>
  )
}

/** Admin → Safeguards → Levels: the levels and who has them, every rule against every level, and what a person gets. */
export function Levels() {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const levels = useQuery(levelsQuery)
  const groups = useQuery(groupsQuery)
  const access = useQuery(accessQuery)
  const [editing, setEditing] = useState<{ id: string | null; draft: LevelDraft } | null>(null)
  const remove = useMutation({
    mutationFn: (id: string) => api(`/api/admin/safeguards/levels/${id}`, { method: 'DELETE' }),
    onSuccess: () => {
      toast.success('Level removed')
      void queryClient.invalidateQueries({ queryKey: ['admin', 'safeguards'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  if (levels.isError) return <QueryError error={levels.error} retry={() => void levels.refetch()} />
  if (!levels.data) return <Skeleton className="h-40 w-full" />
  const { levels: list, table } = levels.data
  const names = (ids: string[], from: { id: string; name: string }[] | undefined) => ids.map((i) => from?.find((x) => x.id === i)?.name).filter(Boolean)
  const byId = new Map(list.map((l) => [l.id, l]))
  return (
    <div className="grid gap-6">
      <Card>
        <CardHeader className="flex-row items-start justify-between gap-4">
          <div>
            <CardTitle>Levels</CardTitle>
            <CardDescription>
              How strictly the rules treat someone. A level goes to groups, roles and people: a person named on a level has it, else the strictest level their groups and roles give, else the default.
              A rule applies at the levels it names, or at every level but Off.
            </CardDescription>
          </div>
          <Button onClick={() => setEditing({ id: null, draft: emptyLevel })}>
            <Plus /> New level
          </Button>
        </CardHeader>
        <CardContent className="grid gap-3">
          {list.map((l) => (
            <div key={l.id} className="flex flex-wrap items-center gap-3 rounded-md border p-3">
              <div className="min-w-0 flex-1">
                <div className="flex flex-wrap items-center gap-2">
                  <span className="font-medium">{l.name}</span>
                  {l.default && <Badge>Default</Badge>}
                  {l.off && <Badge variant="outline">No rules</Badge>}
                  <span className="text-xs text-muted-foreground">Strictness {l.rank}</span>
                </div>
                {l.description && <p className="text-sm text-muted-foreground">{l.description}</p>}
                <p className="text-xs text-muted-foreground">
                  {[
                    names(l.groups, groups.data).join(', ') && `Groups: ${names(l.groups, groups.data).join(', ')}`,
                    names(l.roles, access.data?.roles).join(', ') && `Roles: ${names(l.roles, access.data?.roles).join(', ')}`,
                    l.people.length > 0 && `${l.people.length} ${l.people.length === 1 ? 'person' : 'people'} named`,
                  ].filter(Boolean).join(' · ') || (l.default ? 'Everyone no other level is given to.' : 'No one has it yet.')}
                </p>
              </div>
              <Button variant="outline" size="sm" aria-label={`Change ${l.name}`} onClick={() => setEditing({ id: l.id, draft: { ...l } })}>
                <Pencil /> Change
              </Button>
              <Button
                variant="ghost"
                size="icon"
                aria-label={`Remove ${l.name}`}
                disabled={l.default}
                title={l.default ? 'Make another level the default first' : undefined}
                onClick={async () => {
                  const named = table.filter((r) => r.named.includes(l.id)).length
                  if (await confirm({ title: `Remove ${l.name}?`, description: named > 0 ? `${named} rules name it: they stop applying there, and a rule that named only it is switched off.` : 'People on it move to the default level, or the strictest of their other levels.', confirm: 'Remove', destructive: true })) remove.mutate(l.id)
                }}
              >
                <Trash2 />
              </Button>
            </div>
          ))}
        </CardContent>
      </Card>

      <Card>
        <CardHeader>
          <CardTitle>What each level gets</CardTitle>
          <CardDescription>Every rule against every level: a tick means it applies there.</CardDescription>
        </CardHeader>
        <CardContent className="overflow-x-auto">
          <table className="w-full text-sm">
            <thead>
              <tr className="border-b text-left">
                <th className="py-2 pr-4 font-medium">Rule</th>
                {list.map((l) => (
                  <th key={l.id} className="px-3 py-2 text-center font-medium">
                    {l.name}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {table.map((r) => (
                <tr key={r.rule} className="border-b last:border-0">
                  <td className="py-2 pr-4">
                    {r.name} <span className="text-xs text-muted-foreground">{actionText[r.action].title}{r.enabled ? '' : ' · off'}</span>
                  </td>
                  {list.map((l) => (
                    <td key={l.id} className="px-3 py-2 text-center">
                      {r.at[l.id] ? <Check className="mx-auto size-4" aria-label="Applies" /> : <Minus className="mx-auto size-4 text-muted-foreground" aria-label="Does not apply" />}
                    </td>
                  ))}
                </tr>
              ))}
              {table.length === 0 && (
                <tr>
                  <td className="py-3 text-muted-foreground">No rules yet.</td>
                </tr>
              )}
            </tbody>
          </table>
        </CardContent>
      </Card>

      <Person levels={byId} />
      {editing && <LevelDialog id={editing.id} start={editing.draft} onClose={() => setEditing(null)} />}
    </div>
  )
}

/** What a person gets: their level, why, and the rules that apply to them there. */
function Person({ levels }: { levels: Map<string, SafeguardLevel> }) {
  const people = useQuery(peopleQuery)
  const [find, setFind] = useState('')
  const [picked, setPicked] = useState<string | null>(null)
  const matches = useMemo(
    () => (find.trim().length > 0 ? (people.data?.people ?? []).filter((p) => `${p.displayName ?? ''} ${p.userName}`.toLowerCase().includes(find.toLowerCase())).slice(0, 6) : []),
    [people.data, find],
  )
  const lookup = useQuery({
    queryKey: ['admin', 'safeguards', 'levels', 'person', picked] as const,
    queryFn: ({ signal }) => api<LevelLookup>(`/api/admin/safeguards/levels/person/${picked}`, { signal }),
    enabled: !!picked,
  })
  return (
    <Card>
      <CardHeader>
        <CardTitle>What a person gets</CardTitle>
        <CardDescription>Their level, why, and the rules that apply to them there.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        <Input aria-label="Find a person" value={find} onChange={(e) => setFind(e.target.value)} placeholder="Type a name to find someone" />
        {matches.length > 0 && (
          <div className="flex flex-wrap gap-2">
            {matches.map((p) => (
              <Button key={p.id} variant={picked === p.id ? 'default' : 'outline'} size="sm" onClick={() => setPicked(p.id)}>
                {p.displayName || p.userName}
              </Button>
            ))}
          </div>
        )}
        {lookup.data && (
          <div className="grid gap-2 rounded-md border p-3 text-sm">
            <p>
              <span className="font-medium">{lookup.data.person.displayName || lookup.data.person.userName}</span> is on{' '}
              <span className="font-medium">{lookup.data.level?.name ?? 'no level'}</span>. <span className="text-muted-foreground">{lookup.data.why}</span>
            </p>
            {lookup.data.level && !levels.has(lookup.data.level.id) && <Alert>The level changed: reload.</Alert>}
            {lookup.data.rules.length === 0 ? (
              <p className="text-muted-foreground">No rule applies to them.</p>
            ) : (
              <ul className="grid gap-1">
                {lookup.data.rules.map((r) => (
                  <li key={r.id}>
                    {r.name} <span className="text-xs text-muted-foreground">{actionText[r.action].title}{r.monitor ? ' · monitor' : ''}{r.limited ? ' · only for some groups and people' : ''}</span>
                  </li>
                ))}
              </ul>
            )}
          </div>
        )}
      </CardContent>
    </Card>
  )
}

function Ticks({ label, items, value, onChange }: { label: string; items: { id: string; name: string }[]; value: string[]; onChange: (v: string[]) => void }) {
  if (items.length === 0) return null
  return (
    <fieldset className="grid gap-1.5">
      <legend className="mb-1 text-sm font-medium">{label}</legend>
      <div className="flex flex-wrap gap-x-4 gap-y-1.5">
        {items.map((i) => (
          <label key={i.id} className="flex items-center gap-1.5 text-sm">
            <Checkbox checked={value.includes(i.id)} onCheckedChange={(on) => onChange(on ? [...value, i.id] : value.filter((x) => x !== i.id))} />
            {i.name}
          </label>
        ))}
      </div>
    </fieldset>
  )
}

function LevelDialog({ id, start, onClose }: { id: string | null; start: LevelDraft; onClose: () => void }) {
  const queryClient = useQueryClient()
  const [l, setL] = useState<LevelDraft>(start)
  const [error, setError] = useState<string | null>(null)
  const [find, setFind] = useState('')
  const groups = useQuery(groupsQuery)
  const access = useQuery(accessQuery)
  const people = useQuery(peopleQuery)
  const set = <K extends keyof LevelDraft>(k: K, v: LevelDraft[K]) => setL((x) => ({ ...x, [k]: v }))
  const save = useMutation({
    mutationFn: () => api(id ? `/api/admin/safeguards/levels/${id}` : '/api/admin/safeguards/levels', { method: id ? 'PUT' : 'POST', body: l }),
    onSuccess: () => {
      toast.success(id ? 'Level saved' : 'Level added', { description: 'It holds at once.' })
      void queryClient.invalidateQueries({ queryKey: ['admin', 'safeguards'] })
      onClose()
    },
    onError: (e) => setError(errorMessage(e)),
  })
  const matches = useMemo(
    () => (people.data?.people ?? []).filter((p) => l.people.includes(p.id) || (find.trim().length > 0 && `${p.displayName ?? ''} ${p.userName}`.toLowerCase().includes(find.toLowerCase()))).slice(0, 8),
    [people.data, find, l.people],
  )
  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-xl">
        <DialogHeader>
          <DialogTitle>{id ? `Change ${start.name}` : 'New level'}</DialogTitle>
          <DialogDescription>Who has it, and how strict it is next to the others.</DialogDescription>
        </DialogHeader>
        <form
          className="grid gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            setError(null)
            save.mutate()
          }}
        >
          {error && <Alert variant="destructive">{error}</Alert>}
          <div className="grid gap-4 sm:grid-cols-[1fr_8rem]">
            <Field label="Name">
              <Input value={l.name} onChange={(e) => set('name', e.target.value)} maxLength={100} required />
            </Field>
            <Field label="Strictness" hint="0 to 100.">
              <Input inputMode="numeric" value={l.rank} onChange={(e) => set('rank', Number(e.target.value) || 0)} />
            </Field>
          </div>
          <Field label="What it is for (optional)">
            <Textarea value={l.description ?? ''} onChange={(e) => set('description', e.target.value || null)} rows={2} maxLength={1000} />
          </Field>
          <div className="flex items-center gap-2 text-sm">
            <Switch id="level-default" checked={l.default} disabled={l.off} onCheckedChange={(v) => set('default', v)} />
            <label htmlFor="level-default">The default: everyone no group, role or person puts on another level</label>
          </div>
          <div className="flex items-center gap-2 text-sm">
            <Switch id="level-off" checked={l.off} disabled={l.default} onCheckedChange={(v) => set('off', v)} />
            <label htmlFor="level-off">No rules: only a rule that names this level applies</label>
          </div>
          <Ticks label="Groups" items={groups.data ?? []} value={l.groups} onChange={(v) => set('groups', v)} />
          <Ticks label="Roles" items={access.data?.roles ?? []} value={l.roles} onChange={(v) => set('roles', v)} />
          <Field label="People named on it (their exception: it beats their groups and roles)">
            <Input value={find} onChange={(e) => setFind(e.target.value)} placeholder="Type a name to find someone" />
          </Field>
          <div className="flex flex-wrap gap-x-4 gap-y-1.5">
            {matches.map((p) => (
              <label key={p.id} className="flex items-center gap-1.5 text-sm">
                <Checkbox checked={l.people.includes(p.id)} onCheckedChange={(on) => set('people', on ? [...l.people, p.id] : l.people.filter((x) => x !== p.id))} />
                {p.displayName || p.userName}
              </label>
            ))}
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={save.isPending}>
              {id ? 'Save' : 'Add the level'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
