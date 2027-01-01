// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Boxes, GitBranch, Plus, RefreshCw, Trash2, UserPlus } from 'lucide-react'
import { useId, useMemo, useState } from 'react'
import { useLocation, useNavigate, useParams } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { useConfirm } from '@/components/ui/confirm'
import { DataTable, SortHeader, type ColumnDef } from '@/components/ui/data-table'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { EmptyState } from '@/components/ui/empty-state'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { coreIntelName } from '@/lib/brand'
import { readRepository } from '@/lib/repositories'
import {
  entriesOf,
  hostOf,
  hostTitle,
  indexedRefs,
  inFamilies,
  itemsOf,
  kindTitle,
  lines,
  scopeQuery,
  scopesQuery,
  sourcesQuery,
  type CoreIntelSource,
  type Entry,
  type ScopeDetail,
  type ScopeMemberRow,
  type ScopeRow,
  type ScopeSummary,
  type SourceKind,
} from '@/lib/scopes'

const textArea = 'min-h-16 w-full rounded-md border bg-background px-2 py-1 font-mono text-xs'

const when = (iso: string) => (iso ? new Date(iso).toLocaleDateString() : '')

/**
 * Admin → Core Intel → Scopes: named sets of repositories at their branches or tags, document sources, data connections and
 * packs, each with who may use it (read) and change it (admin). A scope may derive from another. A table of them; a row opens
 * the scope's own page. Someone who manages every scope (core-intel.scopes) makes and deletes them; a scope's admins change it.
 */
export function ScopesPage() {
  const { id } = useParams()
  const { pathname } = useLocation()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const list = useQuery(scopesQuery)
  const [making, setMaking] = useState(false)
  const base = pathname.replace(/\/scopes(\/.*)?$/, '/scopes')
  const sync = useMutation({
    mutationFn: () => api<{ present: number }>('/api/core-intel/sources/sync', { method: 'POST' }),
    onSuccess: (r) => {
      toast.success(`${r.present} sources`)
      void queryClient.invalidateQueries({ queryKey: ['core-intel', 'sources'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const rows = useMemo(() => inFamilies(list.data?.scopes ?? []), [list.data])

  if (list.isPending) return <PageSkeleton />
  if (list.isError) return <QueryError error={list.error} retry={() => void list.refetch()} />
  if (id) return <ScopePage id={id} manage={list.data.manage} back={() => navigate(base)} />
  const columns: ColumnDef<ScopeRow>[] = [
    {
      id: 'name',
      accessorFn: (r) => `${r.name} ${r.key}`,
      header: ({ column }) => <SortHeader column={column} title="Scope" />,
      cell: ({ row: { original: r } }) => (
        <div style={{ paddingLeft: `${r.depth * 1.25}rem` }} className="min-w-0">
          <div className="truncate font-medium">{r.depth > 0 && <span aria-hidden className="mr-1 text-muted-foreground">↳</span>}{r.name}</div>
          <code className="text-xs text-muted-foreground">{r.key}</code>
        </div>
      ),
    },
    { id: 'parent', header: 'Derives from', accessorFn: (r) => r.parent ?? '', cell: ({ row: { original: r } }) => r.parent ?? <span className="text-muted-foreground">—</span> },
    { id: 'repos', header: 'Repositories', accessorFn: (r) => r.counts?.repos ?? -1, cell: ({ row: { original: r } }) => count(r.counts && `${r.counts.repos}${r.counts.branches ? ` · ${r.counts.branches} ${r.counts.branches === 1 ? 'branch' : 'branches'}` : ''}`) },
    { id: 'documents', header: 'Documents', accessorFn: (r) => r.counts?.documents ?? -1, cell: ({ row: { original: r } }) => count(r.counts?.documents) },
    { id: 'data', header: 'Data', accessorFn: (r) => r.counts?.data ?? -1, cell: ({ row: { original: r } }) => count(r.counts?.data) },
    { id: 'packs', header: 'Packs', accessorFn: (r) => r.counts?.packs ?? -1, cell: ({ row: { original: r } }) => count(r.counts?.packs) },
    { id: 'people', header: 'People', accessorFn: (r) => r.counts?.people ?? -1, cell: ({ row: { original: r } }) => count(r.counts?.people) },
    { id: 'role', header: 'You', accessorFn: (r) => r.role, cell: ({ row: { original: r } }) => <Badge variant="outline">{r.role}</Badge> },
    { id: 'updated', accessorFn: (r) => r.updatedAt, header: ({ column }) => <SortHeader column={column} title="Changed" />, cell: ({ row: { original: r } }) => <span className="tabular-nums">{when(r.updatedAt)}</span> },
  ]
  return (
    <div>
      <PageHeader
        title="Scopes"
        description={`Named sets of ${coreIntelName}'s sources (repositories at their branches or tags, documents, data and packs), each with its own people. A chat, a project or a coding session locked to one answers only from it, and only from what each person may read there. Open one to change it.`}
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
      {rows.length === 0 ? (
        <EmptyState icon={Boxes} title="No scopes yet">
          {list.data.manage ? 'Make one: a product version, its repositories at its branches, its documents and its data.' : 'None you may use.'}
        </EmptyState>
      ) : (
        <DataTable
          columns={columns}
          data={rows}
          noun="scopes"
          label="Scopes"
          getRowId={(r) => r.id}
          searchPlaceholder="Find a scope"
          onRowClick={(r) => navigate(`${base}/${r.id}`)}
          initialSorting={[]}
        />
      )}
      <NewScope open={making} scopes={list.data.scopes} onClose={() => setMaking(false)} onMade={(sid) => navigate(`${base}/${sid}`)} />
    </div>
  )
}

const count = (n: number | string | null | undefined) => (n === null || n === undefined ? <span className="text-muted-foreground">—</span> : <span className="tabular-nums">{n}</span>)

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

function ScopePage({ id, manage, back }: { id: string; manage: boolean; back: () => void }) {
  const detail = useQuery(scopeQuery(id))
  return (
    <div className="grid gap-4">
      <div>
        <Button variant="ghost" size="sm" onClick={back}>
          <ArrowLeft /> All scopes
        </Button>
      </div>
      {detail.isPending ? <PageSkeleton /> : detail.isError ? <QueryError error={detail.error} retry={() => void detail.refetch()} /> : <ScopeForm id={detail.data.scope.id} d={detail.data} manage={manage} onDeleted={back} />}
    </div>
  )
}

function ScopeForm({ id, d, manage, onDeleted }: { id: string; d: ScopeDetail; manage: boolean; onDeleted: () => void }) {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const checkId = useId()
  const admin = d.scope.role === 'admin' || d.scope.role === 'manager'
  const sources = useQuery({ ...sourcesQuery, enabled: admin })
  const first = useMemo(() => entriesOf(d.items), [d.items])
  const [entries, setEntries] = useState<Entry[]>(first)
  const [adding, setAdding] = useState<{ source?: string } | null>(null)
  const dirty = JSON.stringify(itemsOf(entries)) !== JSON.stringify(itemsOf(first))
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ['core-intel', 'scopes'] })
  const save = useMutation({
    mutationFn: () => api(`/api/core-intel/scopes/${id}`, { method: 'PATCH', body: { items: itemsOf(entries).map((i) => ({ sourceId: i.sourceId, refs: i.refs, paths: i.paths, excluded: i.excluded })) } }),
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
  const patch = (key: string, change: Partial<Entry>) => setEntries((list) => list.map((x) => (x.key === key ? { ...x, ...change } : x)))
  // "Taken out" is of the source, however many branches of it are listed.
  const takeOut = (source: string, excluded: boolean) => setEntries((list) => list.map((x) => (x.source === source ? { ...x, excluded } : x)))
  const columns: ColumnDef<Entry>[] = [
    {
      id: 'source',
      accessorFn: (e) => e.name,
      header: ({ column }) => <SortHeader column={column} title="Source" />,
      cell: ({ row: { original: e } }) => {
        const s = byId.get(e.source)
        return (
          <div className="min-w-0">
            <div className="flex items-center gap-2">
              <Badge variant="secondary">{e.kind === 'repo' && s ? (hostTitle[hostOf(s.ref)] ?? 'Repository') : kindTitle[e.kind]}</Badge>
              <span className="truncate font-medium" title={e.name}>
                {e.name}
              </span>
              {(!e.present || (s && !s.present)) && <Badge variant="warning">gone</Badge>}
            </div>
          </div>
        )
      },
    },
    {
      id: 'part',
      header: 'Branch or paths',
      accessorFn: (e) => e.ref ?? e.paths,
      cell: ({ row: { original: e } }) =>
        e.kind === 'repo' ? (
          e.ref === null ? (
            <span className="text-muted-foreground">every indexed branch</span>
          ) : (
            <span className="inline-flex items-center gap-1 font-mono text-xs">
              <GitBranch className="size-3" /> {e.ref}
            </span>
          )
        ) : e.kind === 'documents' || e.kind === 'data' ? (
          <textarea aria-label={`Paths of ${e.name}`} className={textArea} disabled={!admin} value={e.paths} onChange={(ev) => patch(e.key, { paths: ev.target.value })} placeholder="all of it" />
        ) : (
          <span className="text-muted-foreground">the whole pack</span>
        ),
    },
    {
      id: 'actions',
      header: '',
      enableSorting: false,
      cell: ({ row: { original: e } }) => (
        <div className="flex items-center justify-end gap-2">
          {d.scope.parent && (
            <span className="flex items-center gap-1 text-xs">
              <Checkbox id={`${checkId}-${e.key}`} checked={e.excluded} disabled={!admin} onCheckedChange={(v) => takeOut(e.source, v === true)} />
              <label htmlFor={`${checkId}-${e.key}`}>taken out</label>
            </span>
          )}
          {admin && e.kind === 'repo' && (
            <Button variant="ghost" size="sm" onClick={() => setAdding({ source: e.source })}>
              <Plus /> Another branch
            </Button>
          )}
          {admin && (
            <Button variant="ghost" size="icon" aria-label={`Remove ${e.name}${e.ref ? ` at ${e.ref}` : ''}`} onClick={() => setEntries((list) => list.filter((x) => x.key !== e.key))}>
              <Trash2 />
            </Button>
          )}
        </div>
      ),
    },
  ]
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
          <CardDescription>
            A repository is in a scope at one branch or tag a line here; to hold several, add it again. Paths narrow documents and data: the start of a document's key (a space, a folder), a connection's tables.
          </CardDescription>
        </CardHeader>
        <CardContent className="grid gap-3">
          <DataTable
            columns={columns}
            data={entries}
            noun="sources"
            label="Sources of the scope"
            compact
            pageSize={50}
            getRowId={(e) => e.key}
            searchPlaceholder="Filter its sources"
            empty={`No sources of its own${d.scope.parent ? ": its parent's apply" : ''}.`}
            toolbar={
              admin && (
                <div className="flex items-center gap-2">
                  <Button variant="outline" onClick={() => setAdding({})}>
                    <Plus /> Add a source
                  </Button>
                  <Button onClick={() => save.mutate()} disabled={save.isPending || !dirty}>
                    Save sources
                  </Button>
                  {dirty && <span className="text-xs text-muted-foreground">Not saved yet</span>}
                </div>
              )
            }
          />
        </CardContent>
      </Card>
      {adding && (
        <AddSource
          sources={all}
          entries={entries}
          start={adding.source}
          onClose={() => setAdding(null)}
          onAdd={(e) => {
            setEntries((list) => [...list.filter((x) => !(x.source === e.source && e.kind === 'repo' && x.ref === null)), e])
          }}
        />
      )}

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

const most = 100
const typeOf = (s: CoreIntelSource) => (s.kind === 'repo' ? hostOf(s.ref) : s.kind)
const titleOf = (t: string) => hostTitle[t] ?? kindTitle[t as SourceKind] ?? t

/**
 * Adding a source, all of it in one dialog: a search over what is there (a repository's path or address pasted chooses it, and its
 * branch), the kinds to narrow it by, and under what is chosen its branch, tag or commit, or its paths. What is added is said beside the
 * button, and another can follow without leaving.
 */
function AddSource({ sources, entries, start, onClose, onAdd }: { sources: CoreIntelSource[]; entries: Entry[]; start?: string; onClose: () => void; onAdd: (e: Entry) => void }) {
  const usedOf = (s: CoreIntelSource | null) => new Set(entries.filter((e) => e.source === s?.id).map((e) => e.ref))
  /** The branch a repository starts at: the first it is indexed at that the scope has not. */
  const firstRef = (s: CoreIntelSource) => indexedRefs(s.detail ?? null).find((r) => !usedOf(s).has(r)) ?? ''
  const first = sources.find((s) => s.id === start) ?? null
  const [type, setType] = useState('all')
  const [q, setQ] = useState(first?.name ?? '')
  const [chosen, setChosen] = useState<CoreIntelSource | null>(first)
  const [mode, setMode] = useState<'indexed' | 'any' | 'typed'>(first && !firstRef(first) ? 'typed' : 'indexed')
  const [picked, setPicked] = useState(first ? firstRef(first) : '')
  const [typed, setTyped] = useState('')
  const [paths, setPaths] = useState('')
  const [added, setAdded] = useState<string | null>(null)
  const present = sources.filter((s) => s.present)
  const types = [...present.reduce((n, s) => n.set(typeOf(s), (n.get(typeOf(s)) ?? 0) + 1), new Map<string, number>())].sort(([a], [b]) => a.localeCompare(b))
  const taken = (s: CoreIntelSource) => s.kind !== 'repo' && usedOf(s).size > 0
  const named = readRepository(q)
  // An address is looked for by its path.
  const w = (named?.host ? named.project : q).trim().toLowerCase()
  const found = present.filter((s) => (type === 'all' || typeOf(s) === type) && !taken(s) && (!w || `${s.name} ${s.detail ?? ''}`.toLowerCase().includes(w)))
  const refs = indexedRefs(chosen?.detail ?? null)
  const used = usedOf(chosen)
  const ref = chosen?.kind !== 'repo' || mode === 'any' ? null : mode === 'typed' ? typed.trim() : picked
  const problem = !chosen ? 'Choose a source.' : chosen.kind !== 'repo' ? null : ref === '' ? 'Name its branch, tag or commit.' : used.has(ref) ? 'The scope has that already.' : null

  const choose = (s: CoreIntelSource, at?: string | null) => {
    const indexed = at ? indexedRefs(s.detail ?? null).includes(at) : !!firstRef(s)
    setChosen(s)
    setMode(indexed ? 'indexed' : 'typed')
    setPicked(at && indexed ? at : firstRef(s))
    setTyped(at && !indexed ? at : '')
    setPaths('')
    setAdded(null)
  }
  const search = (text: string) => {
    setQ(text)
    setAdded(null)
    // The whole name of one, typed or pasted, is the one meant; a repository's may be on two code hosts.
    const r = readRepository(text)
    const these = r ? present.filter((s) => s.kind === 'repo' && s.name.toLowerCase() === r.project.toLowerCase() && (type === 'all' || typeOf(s) === type)) : []
    if (these.length === 1) choose(these[0]!, r!.ref)
  }
  const add = (more: boolean) => {
    if (!chosen || problem) return
    onAdd({
      key: `${chosen.id}|${ref ?? ''}`,
      source: chosen.id,
      kind: chosen.kind,
      name: chosen.name,
      present: true,
      ref,
      paths: chosen.kind === 'documents' || chosen.kind === 'data' ? paths : '',
      excluded: false,
    })
    if (!more) return onClose()
    setAdded(`${chosen.name}${ref ? ` at ${ref}` : ''}`)
    setChosen(null)
    setQ('')
  }
  const what = !chosen
    ? null
    : chosen.kind === 'repo'
      ? `${titleOf(typeOf(chosen))}: ${chosen.name} at ${ref ?? 'every indexed branch'}`
      : `${titleOf(chosen.kind)}: ${chosen.name}${chosen.kind === 'pack' ? '' : `, ${paths.trim() ? lines(paths).join(', ') : 'all of it'}`}`
  return (
    <Dialog open onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="max-h-[90dvh] max-w-xl overflow-y-auto">
        <form
          className="grid gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            add(false)
          }}
        >
          <DialogHeader>
            <DialogTitle>Add a source</DialogTitle>
            <DialogDescription>Search, or paste a repository&apos;s path or address. It is saved with Save sources.</DialogDescription>
          </DialogHeader>
          <div className="grid gap-2">
            <Input aria-label="Search sources" placeholder="A name, group/project, or an address" value={q} onChange={(e) => search(e.target.value)} autoFocus />
            {types.length > 1 && (
              <Segmented label="Kind" value={type} onChange={setType} options={[{ value: 'all', label: 'All' }, ...types.map(([t, n]) => ({ value: t, label: `${titleOf(t)} (${n})` }))]} />
            )}
            <div role="radiogroup" aria-label="Sources" className="grid max-h-48 gap-1 overflow-y-auto">
              {found.slice(0, most).map((s) => (
                <label key={s.id} className={`flex cursor-pointer items-center gap-2 rounded-md border px-3 py-1.5 text-sm hover:bg-accent ${chosen?.id === s.id ? 'border-primary bg-accent' : ''}`}>
                  <input type="radio" name="source" checked={chosen?.id === s.id} onChange={() => choose(s, named?.project.toLowerCase() === s.name.toLowerCase() ? named.ref : null)} />
                  <span className="min-w-0 flex-1">
                    <span className="block truncate font-medium">{s.name}</span>
                    {s.detail && <span className="block truncate text-xs text-muted-foreground">{s.detail}</span>}
                  </span>
                  {types.length > 1 && <span className="shrink-0 text-xs text-muted-foreground">{titleOf(typeOf(s))}</span>}
                </label>
              ))}
              {found.length === 0 && (
                <p className="text-sm text-muted-foreground">{present.length === 0 ? 'Nothing to add yet: refresh the sources, or index a repository first.' : named ? `${named.project} is not among them: it has to be indexed first.` : 'None found.'}</p>
              )}
              {found.length > most && (
                <p className="text-xs text-muted-foreground">
                  The first {most} of {found.length}: search to narrow them.
                </p>
              )}
            </div>
          </div>
          {chosen?.kind === 'repo' && (
            <fieldset className="grid gap-2">
              <legend className="mb-2 text-sm font-medium">Branch, tag or commit of {chosen.name}</legend>
              <div role="radiogroup" aria-label="Branch" className="grid max-h-48 gap-1 overflow-y-auto">
                {refs.map((r) => (
                  <label key={r} className={`flex items-center gap-2 rounded-md border px-3 py-1.5 text-sm ${used.has(r) ? 'opacity-50' : 'cursor-pointer hover:bg-accent'}`}>
                    <input
                      type="radio"
                      name="branch"
                      disabled={used.has(r)}
                      checked={mode === 'indexed' && picked === r}
                      onChange={() => {
                        setMode('indexed')
                        setPicked(r)
                      }}
                    />
                    <span className="font-mono text-xs">{r}</span>
                    {used.has(r) && <span className="text-xs text-muted-foreground">already in</span>}
                  </label>
                ))}
                {refs.length === 0 && <p className="text-xs text-muted-foreground">No branch is indexed yet: type the one that will be.</p>}
                <label className="flex cursor-pointer items-center gap-2 rounded-md border px-3 py-1.5 text-sm hover:bg-accent">
                  <input type="radio" name="branch" checked={mode === 'typed'} onChange={() => setMode('typed')} />
                  <Input
                    aria-label="Another branch, tag or commit"
                    className="h-7 font-mono text-xs"
                    placeholder="another branch, tag or commit, or a pattern (release/3.*)"
                    value={typed}
                    onFocus={() => setMode('typed')}
                    onChange={(e) => {
                      setTyped(e.target.value)
                      setMode('typed')
                    }}
                  />
                </label>
                <label className={`flex items-center gap-2 rounded-md border px-3 py-1.5 text-sm ${used.has(null) ? 'opacity-50' : 'cursor-pointer hover:bg-accent'}`}>
                  <input type="radio" name="branch" disabled={used.has(null)} checked={mode === 'any'} onChange={() => setMode('any')} />
                  Every branch it is indexed at
                </label>
              </div>
            </fieldset>
          )}
          {(chosen?.kind === 'documents' || chosen?.kind === 'data') && (
            <Field label={`Paths of ${chosen.name}`} hint="One a line: the start of a document's key, or a connection's tables.">
              <textarea aria-label={`Paths of ${chosen.name}`} className={textArea} value={paths} onChange={(e) => setPaths(e.target.value)} placeholder="all of it" />
            </Field>
          )}
          <output className="text-sm text-muted-foreground">
            {added && !chosen ? `Added ${added}. ` : ''}
            {problem ?? (
              <>
                Adds <span className="font-medium text-foreground">{what}</span>
              </>
            )}
          </output>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={onClose}>
              {added ? 'Close' : 'Cancel'}
            </Button>
            <Button type="button" variant="outline" disabled={!!problem} onClick={() => add(true)}>
              Add, then another
            </Button>
            <Button type="submit" disabled={!!problem}>
              Add to scope
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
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

