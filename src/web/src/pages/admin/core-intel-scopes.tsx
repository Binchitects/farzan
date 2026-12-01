// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Boxes, Plus, RefreshCw, Trash2, UserPlus } from 'lucide-react'
import { useId, useState } from 'react'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { useConfirm } from '@/components/ui/confirm'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { EmptyState } from '@/components/ui/empty-state'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { coreIntelName } from '@/lib/brand'
import { kindTitle, lines, scopeQuery, scopesQuery, sourcesQuery, type ScopeDetail, type ScopeMemberRow, type ScopeSummary, type SourceKind } from '@/lib/scopes'
import { cn } from '@/lib/utils'

interface EditItem {
  source: string
  refs: string
  paths: string
  excluded: boolean
}

const textArea = 'min-h-16 w-full rounded-md border bg-background px-2 py-1 font-mono text-xs'

/**
 * Admin → Core Intel → Scopes: named sets of repositories at their branches or tags, document sources, data connections and
 * packs, each with who may use it (read) and change it (admin). A scope may derive from another. Someone who manages every
 * scope (core-intel.scopes) makes and deletes them; a scope's admins change it and choose its people.
 */
export function ScopesPage() {
  const queryClient = useQueryClient()
  const list = useQuery(scopesQuery)
  const [chosen, setChosen] = useState<string | null>(null)
  const [making, setMaking] = useState(false)
  const sync = useMutation({
    mutationFn: () => api<{ present: number }>('/api/core-intel/sources/sync', { method: 'POST' }),
    onSuccess: (r) => {
      toast.success(`${r.present} sources`)
      void queryClient.invalidateQueries({ queryKey: ['core-intel', 'sources'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  if (list.isPending) return <PageSkeleton />
  if (list.isError) return <QueryError error={list.error} retry={() => void list.refetch()} />
  const scopes = list.data.scopes
  const current = chosen ?? scopes[0]?.id ?? null
  return (
    <div>
      <PageHeader
        title="Scopes"
        description={`Named sets of ${coreIntelName}'s sources (repositories at their branches or tags, documents, data and packs), each with its own people. A chat, a project or a coding session locked to one answers only from it, and only from what each person may read there.`}
        actions={
          list.data.manage && (
            <div className="flex gap-2">
              <Button variant="outline" onClick={() => sync.mutate()} disabled={sync.isPending}>
                <RefreshCw /> Refresh sources
              </Button>
              <Button onClick={() => setMaking(true)}>
                <Plus /> New scope
              </Button>
            </div>
          )
        }
      />
      {scopes.length === 0 ? (
        <EmptyState icon={Boxes} title="No scopes yet">
          {list.data.manage ? 'Make one: a product version, its repositories at its branches, its documents and its data.' : 'None you may use.'}
        </EmptyState>
      ) : (
        <div className="grid gap-4 lg:grid-cols-[18rem_minmax(0,1fr)]">
          <nav aria-label="Scopes" className="flex flex-col gap-1">
            {scopes.map((s) => (
              <button
                key={s.id}
                type="button"
                onClick={() => setChosen(s.id)}
                aria-current={s.id === current ? 'true' : undefined}
                className={cn('rounded-md border px-3 py-2 text-left text-sm hover:bg-accent', s.id === current && 'border-primary bg-accent')}
              >
                <div className="font-medium">{s.name}</div>
                <div className="flex items-center gap-2 text-xs text-muted-foreground">
                  <code>{s.key}</code>
                  {s.parent && <span>from {s.parent}</span>}
                  <Badge variant="outline">{s.role}</Badge>
                </div>
              </button>
            ))}
          </nav>
          {current && <ScopeEditor key={current} id={current} manage={list.data.manage} onDeleted={() => setChosen(null)} />}
        </div>
      )}
      <NewScope open={making} scopes={scopes} onClose={() => setMaking(false)} onMade={(id) => setChosen(id)} />
    </div>
  )
}

function NewScope({ open, scopes, onClose, onMade }: { open: boolean; scopes: ScopeSummary[]; onClose: () => void; onMade: (id: string) => void }) {
  const queryClient = useQueryClient()
  const [key, setKey] = useState('')
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [parent, setParent] = useState('none')
  const make = useMutation({
    mutationFn: () => api<ScopeSummary>('/api/core-intel/scopes', { body: { key, name, description, parent: parent === 'none' ? null : parent } }),
    onSuccess: (s) => {
      void queryClient.invalidateQueries({ queryKey: ['core-intel', 'scopes'] })
      onMade(s.id)
      onClose()
      setKey('')
      setName('')
      setDescription('')
      setParent('none')
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <Dialog open={open} onOpenChange={(o) => !o && onClose()}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>New scope</DialogTitle>
          <DialogDescription>Its sources and people are chosen next. A derived scope takes its parent's sources, and its own replace them.</DialogDescription>
        </DialogHeader>
        <div className="grid gap-3">
          <Field label="Key" hint="As people type it: product-v3.5">
            <Input value={key} onChange={(e) => setKey(e.target.value)} placeholder="product-v3.5" />
          </Field>
          <Field label="Name">
            <Input value={name} onChange={(e) => setName(e.target.value)} placeholder="Product 3.5" />
          </Field>
          <Field label="Description">
            <Input value={description} onChange={(e) => setDescription(e.target.value)} />
          </Field>
          <Field label="Derives from">
            <Select value={parent} onValueChange={setParent}>
              <SelectTrigger>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="none">None</SelectItem>
                {scopes.map((s) => (
                  <SelectItem key={s.id} value={s.id}>
                    {s.name} ({s.key})
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={onClose}>
            Cancel
          </Button>
          <Button onClick={() => make.mutate()} disabled={make.isPending || !key.trim() || !name.trim()}>
            Make it
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

function ScopeEditor({ id, manage, onDeleted }: { id: string; manage: boolean; onDeleted: () => void }) {
  const detail = useQuery(scopeQuery(id))
  if (detail.isPending) return <PageSkeleton />
  if (detail.isError) return <QueryError error={detail.error} retry={() => void detail.refetch()} />
  return <ScopeForm id={id} d={detail.data} manage={manage} onDeleted={onDeleted} />
}

function ScopeForm({ id, d, manage, onDeleted }: { id: string; d: ScopeDetail; manage: boolean; onDeleted: () => void }) {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const checkId = useId()
  const admin = d.scope.role === 'admin' || d.scope.role === 'manager'
  const sources = useQuery({ ...sourcesQuery, enabled: admin })
  const [items, setItems] = useState<EditItem[]>(() => d.items.map((i) => ({ source: i.source, refs: i.refs.join('\n'), paths: i.paths.join('\n'), excluded: i.excluded })))
  const [adding, setAdding] = useState('')
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ['core-intel', 'scopes'] })
  const save = useMutation({
    mutationFn: () =>
      api(`/api/core-intel/scopes/${id}`, {
        method: 'PATCH',
        body: { items: items.map((i) => ({ sourceId: i.source, refs: lines(i.refs), paths: lines(i.paths), excluded: i.excluded })) },
      }),
    onSuccess: () => {
      toast.success('Saved')
      refresh()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const remove = useMutation({
    mutationFn: () => api(`/api/core-intel/scopes/${id}`, { method: 'DELETE' }),
    onSuccess: () => {
      refresh()
      onDeleted()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const all = sources.data?.sources ?? []
  const byId = new Map(all.map((s) => [s.id, s]))
  const named = new Map(d.items.map((i) => [i.source, i]))
  const sourceOf = (sid: string) => byId.get(sid) ?? (named.get(sid) && { id: sid, kind: named.get(sid)!.kind, name: named.get(sid)!.name, present: named.get(sid)!.present, ref: '', detail: null, seenAt: '' })
  const unused = all.filter((s) => !items.some((i) => i.source === s.id))
  return (
    <div className="grid gap-4">
      <Card>
        <CardHeader>
          <CardTitle>{d.scope.name}</CardTitle>
          <CardDescription>
            <code>{d.scope.key}</code>
            {d.scope.parent && <> · derives from {d.scope.parent}</>}
            {d.scope.description && <> · {d.scope.description}</>}
          </CardDescription>
        </CardHeader>
        <CardContent className="grid gap-2 text-sm">
          <div>
            In it, with its parents': {d.resolved.repos.length} repositories, {d.resolved.documents.length} document sources, {d.resolved.data.length} data connections,{' '}
            {d.resolved.packs.length} packs.
          </div>
          {d.resolved.missing.length > 0 && <Alert variant="warning">Not there any more: {d.resolved.missing.join(', ')}.</Alert>}
          {manage && (
            <div>
              <Button
                variant="outline"
                size="sm"
                onClick={async () => {
                  if (await confirm({ title: `Delete ${d.scope.name}?`, description: 'Chats and projects locked to it are locked to none.', confirm: 'Delete', destructive: true }))
                    remove.mutate()
                }}
              >
                <Trash2 /> Delete
              </Button>
            </div>
          )}
        </CardContent>
      </Card>

      <Card>
        <CardHeader>
          <CardTitle>Sources</CardTitle>
          <CardDescription>A repository's refs are branches or tags, one a line (v3.3, release/3.*); none: every ref it is indexed at. Paths narrow documents and data: the start of a document's key (a space, a folder), a connection's tables.</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-3">
          {items.length === 0 && <p className="text-sm text-muted-foreground">No sources of its own{d.scope.parent ? ': its parent\'s apply' : ''}.</p>}
          {items.map((item, n) => {
            const s = sourceOf(item.source)
            return (
              <div key={item.source} className="grid gap-2 rounded-md border p-3 md:grid-cols-[minmax(0,14rem)_minmax(0,1fr)_minmax(0,1fr)_auto] md:items-start">
                <div className="min-w-0">
                  <Badge variant="secondary">{s ? kindTitle[s.kind as SourceKind] : 'Source'}</Badge>
                  <div className="truncate font-medium" title={s?.name}>
                    {s?.name ?? item.source}
                  </div>
                  {s && !s.present && <Badge variant="warning">gone</Badge>}
                </div>
                {s?.kind === 'repo' ? (
                  <textarea aria-label={`Refs of ${s.name}`} className={textArea} disabled={!admin} value={item.refs} onChange={(e) => setItems((list) => list.map((x, i) => (i === n ? { ...x, refs: e.target.value } : x)))} placeholder="every indexed ref" />
                ) : (
                  <div />
                )}
                {s?.kind === 'documents' || s?.kind === 'data' ? (
                  <textarea aria-label={`Paths of ${s?.name ?? item.source}`} className={textArea} disabled={!admin} value={item.paths} onChange={(e) => setItems((list) => list.map((x, i) => (i === n ? { ...x, paths: e.target.value } : x)))} placeholder="all of it" />
                ) : (
                  <div />
                )}
                <div className="flex items-center gap-2">
                  {d.scope.parent && (
                    <span className="flex items-center gap-1 text-xs">
                      <Checkbox id={`${checkId}-${n}`} checked={item.excluded} disabled={!admin} onCheckedChange={(v) => setItems((list) => list.map((x, i) => (i === n ? { ...x, excluded: v === true } : x)))} />
                      <label htmlFor={`${checkId}-${n}`}>taken out</label>
                    </span>
                  )}
                  {admin && (
                    <Button variant="ghost" size="icon" aria-label={`Remove ${s?.name ?? 'source'}`} onClick={() => setItems((list) => list.filter((_, i) => i !== n))}>
                      <Trash2 />
                    </Button>
                  )}
                </div>
              </div>
            )
          })}
          {admin && (
            <div className="flex flex-wrap items-center gap-2">
              <Select value={adding} onValueChange={setAdding}>
                <SelectTrigger className="w-80" aria-label="A source to add">
                  <SelectValue placeholder="Add a source" />
                </SelectTrigger>
                <SelectContent>
                  {unused.map((s) => (
                    <SelectItem key={s.id} value={s.id}>
                      {kindTitle[s.kind]}: {s.name}
                      {s.detail ? ` (${s.detail})` : ''}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
              <Button
                variant="outline"
                disabled={!adding}
                onClick={() => {
                  setItems((list) => [...list, { source: adding, refs: '', paths: '', excluded: false }])
                  setAdding('')
                }}
              >
                <Plus /> Add
              </Button>
              <Button onClick={() => save.mutate()} disabled={save.isPending}>
                Save sources
              </Button>
            </div>
          )}
        </CardContent>
      </Card>

      {d.members && <Members id={id} members={d.members} onSaved={refresh} />}
      {!admin && <p className="text-sm text-muted-foreground">You may use this scope; its admins change it.</p>}
      {!admin && (d.hidden ?? 0) > 0 && (
        <p className="text-sm text-muted-foreground">
          {d.hidden === 1 ? 'One more source is' : `${d.hidden} more sources are`} in it that you may not read yourself: nothing of {d.hidden === 1 ? 'it' : 'them'} reaches you.
        </p>
      )}
    </div>
  )
}

function Members({ id, members, onSaved }: { id: string; members: ScopeMemberRow[]; onSaved: () => void }) {
  const [rows, setRows] = useState(members)
  const [q, setQ] = useState('')
  const found = useQuery({
    queryKey: ['core-intel', 'principals', q],
    queryFn: ({ signal }) => api<{ people: { id: string; name: string; email: string | null }[]; groups: { id: string; name: string; kind: string }[] }>(`/api/core-intel/principals?q=${encodeURIComponent(q)}`, { signal }),
    enabled: q.trim().length >= 2,
  })
  const save = useMutation({
    mutationFn: () => api(`/api/core-intel/scopes/${id}/members`, { method: 'PUT', body: rows.map((r) => ({ kind: r.kind, id: r.id, role: r.role })) }),
    onSuccess: () => {
      toast.success('Saved')
      onSaved()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const add = (row: ScopeMemberRow) => {
    if (!rows.some((r) => r.kind === row.kind && r.id === row.id)) setRows([...rows, row])
    setQ('')
  }
  return (
    <Card>
      <CardHeader>
        <CardTitle>People</CardTitle>
        <CardDescription>Who may use it (read) and change it (admin): people, and groups (the app's, the directory's, SCIM's and the company sign-in's). Each still sees only what each source lets them read.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        {rows.map((r, n) => (
          <div key={`${r.kind}:${r.id}`} className="flex items-center gap-2">
            <Badge variant="outline">{r.kind}</Badge>
            <span className="min-w-0 flex-1 truncate">{r.name ?? r.id}</span>
            <Select value={r.role} onValueChange={(role: 'read' | 'admin') => setRows(rows.map((x, i) => (i === n ? { ...x, role } : x)))}>
              <SelectTrigger size="sm" className="w-28" aria-label={`Role of ${r.name ?? r.id}`}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="read">read</SelectItem>
                <SelectItem value="admin">admin</SelectItem>
              </SelectContent>
            </Select>
            <Button variant="ghost" size="icon" aria-label={`Remove ${r.name ?? r.id}`} onClick={() => setRows(rows.filter((_, i) => i !== n))}>
              <Trash2 />
            </Button>
          </div>
        ))}
        <div className="grid gap-1">
          <div className="flex items-center gap-2">
            <UserPlus className="size-4 text-muted-foreground" />
            <Input aria-label="Find a person or group" placeholder="Find a person or group" value={q} onChange={(e) => setQ(e.target.value)} />
          </div>
          {found.data && (
            <div className="flex flex-wrap gap-1">
              {found.data.people.map((p) => (
                <Button key={p.id} variant="outline" size="sm" onClick={() => add({ kind: 'person', id: p.id, role: 'read', name: p.name })}>
                  {p.name} {p.email && <span className="text-muted-foreground">{p.email}</span>}
                </Button>
              ))}
              {found.data.groups.map((g) => (
                <Button key={g.id} variant="outline" size="sm" onClick={() => add({ kind: 'group', id: g.id, role: 'read', name: g.name })}>
                  {g.name} <span className="text-muted-foreground">{g.kind} group</span>
                </Button>
              ))}
            </div>
          )}
        </div>
        <div>
          <Button onClick={() => save.mutate()} disabled={save.isPending}>
            Save people
          </Button>
        </div>
      </CardContent>
    </Card>
  )
}

