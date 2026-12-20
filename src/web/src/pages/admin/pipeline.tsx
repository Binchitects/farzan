// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { FileText, GraduationCap, KeyRound, Settings, Trash2, Upload } from 'lucide-react'
import { useRef, useState } from 'react'
import { useNavigate, useParams } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { when } from '@/lib/format'
import { pipelinesKey, teachable, type Figures, type Note, type Pipeline, type PipelineEvent, type Report, type Row } from './pipeline-api'
import { PipelineForm } from './pipeline-form'
import { TeachDialog } from './pipeline-teach'

const windows: [string, string][] = [['1', 'Last hour'], ['24', 'Last 24 hours'], ['168', 'Last 7 days'], ['0', 'Everything']]

function Top({ title, rows }: { title: string; rows: Row[] }) {
  if (rows.length === 0) return null
  return (
    <div className="min-w-0 rounded-lg border p-3">
      <h3 className="mb-1 text-sm font-medium">{title}</h3>
      <ul className="grid gap-0.5 text-sm">
        {rows.map((r) => (
          <li key={r.value} className="flex justify-between gap-3">
            <span className="truncate" title={r.value}>
              {r.value}
            </span>
            <span className="tabular-nums text-muted-foreground">{r.n.toLocaleString()}</span>
          </li>
        ))}
      </ul>
    </div>
  )
}

export function PipelinePage() {
  const { id = '' } = useParams()
  const navigate = useNavigate()
  const cache = useQueryClient()
  const confirm = useConfirm()
  const file = useRef<HTMLInputElement>(null)
  const [editing, setEditing] = useState(false)
  const [hours, setHours] = useState('24')
  const [status, setStatus] = useState('flagged')
  const [token, setToken] = useState<string>()
  const base = `/api/admin/pipelines/${id}`
  const key = [...pipelinesKey, id]

  const pipeline = useQuery({ queryKey: key, queryFn: ({ signal }) => api<Pipeline>(base, { signal }), refetchInterval: 3000 })
  const figures = useQuery({ queryKey: [...key, 'figures', hours], queryFn: ({ signal }) => api<Figures>(`${base}/figures?hours=${hours}`, { signal }), refetchInterval: 10_000 })
  const events = useQuery({ queryKey: [...key, 'events', status], queryFn: ({ signal }) => api<PipelineEvent[]>(`${base}/events?status=${status}`, { signal }), refetchInterval: 10_000 })
  const reports = useQuery({ queryKey: [...key, 'reports'], queryFn: ({ signal }) => api<Report[]>(`${base}/reports`, { signal }) })
  const refresh = () => cache.invalidateQueries({ queryKey: key })
  const [teaching, setTeaching] = useState(false)
  const [note, setNote] = useState('')
  const [why, setWhy] = useState<Record<number, string>>({})
  const notes = useQuery({ queryKey: [...key, 'notes'], queryFn: ({ signal }) => api<Note[]>(`${base}/notes`, { signal }) })
  const failed = (e: unknown) => toast.error(errorMessage(e))

  const upload = useMutation({
    mutationFn: (f: File) => api<{ queued: number }>(`${base}/upload${f.name.toLowerCase().endsWith('.csv') ? '?format=csv' : ''}`, { body: f }),
    onSuccess: (r) => {
      toast.success(`${r.queued.toLocaleString()} events queued`)
      void refresh()
    },
    onError: failed,
  })
  const newToken = useMutation({ mutationFn: () => api<{ token: string }>(`${base}/token`, { method: 'POST' }), onSuccess: (r) => setToken(r.token), onError: failed })
  const write = useMutation({ mutationFn: () => api<Report>(`${base}/report`, { body: { hours: Number(hours) } }), onSuccess: () => void refresh(), onError: failed })
  const addNote = useMutation({
    mutationFn: () => api(`${base}/notes`, { body: { text: note } }),
    onSuccess: () => {
      setNote('')
      void refresh()
    },
    onError: failed,
  })
  const dropNote = useMutation({ mutationFn: (noteId: string) => api(`${base}/notes/${noteId}`, { method: 'DELETE' }), onSuccess: () => void refresh(), onError: failed })
  const review = useMutation({
    mutationFn: ({ event, flag, answers }: { event: number; flag: boolean; answers?: Record<string, string | boolean> }) =>
      api<{ warning: string | null }>(`${base}/events/${event}/review`, { body: { flag, answers, ...(why[event]?.trim() ? { note: why[event] } : {}) } }),
    onSuccess: (r) => {
      if (r.warning) toast.error(r.warning)
      void refresh()
    },
    onError: failed,
  })
  const remove = useMutation({
    mutationFn: () => api(base, { method: 'DELETE' }),
    onSuccess: () => {
      void cache.invalidateQueries({ queryKey: pipelinesKey })
      void navigate('/admin/pipelines')
    },
    onError: failed,
  })

  if (pipeline.isPending) return <PageSkeleton />
  if (pipeline.isError) return <QueryError error={pipeline.error} retry={() => void pipeline.refetch()} />
  const p = pipeline.data
  const f = figures.data
  const push = `curl -H "X-Pipeline-Token: ${token ?? '<token>'}" --data-binary @events.log ${window.location.origin}/api/pipelines/${p.id}/events`

  return (
    <>
      <PageHeader
        title={p.name}
        description={`${p.queued.toLocaleString()} events waiting${p.enabled ? '' : ' · off'}`}
        actions={
          <>
            <input
              ref={file}
              type="file"
              hidden
              aria-label="Log file"
              onChange={(e) => {
                const chosen = e.target.files?.[0]
                if (chosen) upload.mutate(chosen)
                e.target.value = ''
              }}
            />
            <Button onClick={() => file.current?.click()} disabled={upload.isPending}>
              <Upload /> {upload.isPending ? 'Uploading…' : 'Upload'}
            </Button>
            {teachable(p.spec).length > 0 && (
              <Button variant="outline" onClick={() => setTeaching(true)}>
                <GraduationCap /> Teach
              </Button>
            )}
            <Button variant="outline" onClick={() => setEditing(true)}>
              <Settings /> Settings
            </Button>
            <Button
              variant="outline"
              onClick={async () => {
                if (await confirm({ title: `Delete ${p.name}?`, description: 'Its events, counts and reports are deleted with it.', confirm: 'Delete', destructive: true })) remove.mutate()
              }}
            >
              <Trash2 /> Delete
            </Button>
          </>
        }
      />
      {p.problem && (
        <p role="alert" className="mb-4 rounded-lg border border-destructive p-3 text-sm">
          {p.problem}
        </p>
      )}

      <Card className="mb-6">
        <CardHeader>
          <CardTitle>Push events</CardTitle>
          <CardDescription>A system sends one event a line. It is told to wait (429) when too many are queued.</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-2">
          <pre className="overflow-x-auto rounded-md bg-muted p-2 text-xs">{push}</pre>
          <div className="flex items-center gap-3">
            <Button
              size="sm"
              variant="outline"
              onClick={async () => {
                if (!p.hasToken || (await confirm({ title: 'Make a new token?', description: 'The old one stops working.', confirm: 'Make a new one' }))) newToken.mutate()
              }}
            >
              <KeyRound /> {p.hasToken ? 'New token' : 'Make a token'}
            </Button>
            {token && <span className="text-sm text-muted-foreground">Shown once: copy it now.</span>}
          </div>
        </CardContent>
      </Card>

      <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
        <Select value={hours} onValueChange={setHours}>
          <SelectTrigger aria-label="Time shown" className="w-44">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {windows.map(([v, t]) => (
              <SelectItem key={v} value={v}>
                {t}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <Button variant="outline" onClick={() => write.mutate()} disabled={write.isPending}>
          <FileText /> {write.isPending ? 'Writing…' : 'Write a report'}
        </Button>
      </div>
      {f && (
        <>
          <p className="mb-3 text-sm">
            <strong>{f.events.toLocaleString()}</strong> events · <strong>{f.flagged.toLocaleString()}</strong> flagged · {f.unsure.toLocaleString()} unsure · {f.dropped.toLocaleString()} only counted
          </p>
          <div className="grid gap-3 md:grid-cols-3">
            {Object.entries(f.tags).map(([name, rows]) => (
              <Top key={name} title={name} rows={rows} />
            ))}
            <Top title="Rules matched" rows={f.rules} />
            <Top title="Hosts" rows={f.hosts} />
            <Top title="Users" rows={f.users} />
            <Top title="Commonest messages" rows={f.shapes} />
            <Top title="New since the time before" rows={f.newShapes} />
          </div>
        </>
      )}

      <section aria-labelledby="events-title" className="mt-8 grid gap-2">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <h2 id="events-title" className="text-lg font-semibold">
            Events kept
          </h2>
          <Select value={status} onValueChange={setStatus}>
            <SelectTrigger aria-label="Events shown" className="w-36">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value="flagged">Flagged</SelectItem>
              <SelectItem value="unsure">Unsure</SelectItem>
              <SelectItem value="sampled">Sampled</SelectItem>
            </SelectContent>
          </Select>
        </div>
        {events.data?.length === 0 && <p className="text-sm text-muted-foreground">None.</p>}
        <ul className="grid gap-2">
          {events.data?.map((e) => (
            <li key={e.id} className="rounded-lg border p-3">
              <p className="mb-1 flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
                <span>e{e.id}</span>
                <span>{when(e.at)}</span>
                {e.host && <span>{e.host}</span>}
                {e.user && <span>{e.user}</span>}
                {Object.entries(e.decision?.tags ?? {}).map(([q, a]) => (
                  <Badge key={q} variant="secondary">
                    {q}: {a}
                  </Badge>
                ))}
                {e.decision?.rules.map((r) => (
                  <Badge key={r}>{r}</Badge>
                ))}
              </p>
              <pre className="whitespace-pre-wrap break-all text-xs">{e.text}</pre>
              {e.status === 'unsure' && (
                <div className="mt-2 flex flex-wrap items-center gap-2">
                  <Input aria-label={`Why, for e${e.id}`} className="h-8 basis-full text-xs" placeholder="Why (optional): kept as a note" value={why[e.id] ?? ''} onChange={(x) => setWhy((all) => ({ ...all, [e.id]: x.target.value }))} />
                  {Object.entries(p.spec.questions).flatMap(([name, q]) =>
                    (q.type === 'noul' ? ['yes', 'no'] : Array.isArray(q.criteria) ? q.criteria : Object.keys(q.criteria ?? {})).map((option, index) => (
                      <Button
                        key={`${name}:${option}`}
                        size="sm"
                        variant="outline"
                        onClick={() =>
                          review.mutate({
                            event: e.id,
                            flag: p.spec.flagWhen[name]?.includes(option) ?? false,
                            answers: { [name]: q.type === 'noul' ? option === 'yes' : q.type === 'score' ? String(index) : option },
                          })
                        }
                      >
                        {name}: {option}
                      </Button>
                    )),
                  )}
                </div>
              )}
            </li>
          ))}
        </ul>
      </section>

      <TeachDialog base={base} questions={teachable(p.spec)} open={teaching} onClose={() => setTeaching(false)} />

      <section aria-labelledby="notes-title" className="mt-8 grid gap-2">
        <h2 id="notes-title" className="text-lg font-semibold">
          Notes it remembers
        </h2>
        <p className="text-sm text-muted-foreground">What is normal here, what to watch for. Reports and the workflow it starts are given these.</p>
        <ul className="grid gap-1">
          {notes.data?.map((n) => (
            <li key={n.id} className="flex items-start gap-2 rounded-lg border p-2 text-sm">
              <span className="flex-1">{n.text}</span>
              <Button size="icon-sm" variant="ghost" aria-label={`Remove note: ${n.text}`} onClick={() => dropNote.mutate(n.id)}>
                <Trash2 />
              </Button>
            </li>
          ))}
        </ul>
        <form
          className="flex gap-2"
          onSubmit={(x) => {
            x.preventDefault()
            addNote.mutate()
          }}
        >
          <Input aria-label="New note" value={note} maxLength={500} placeholder="web1’s nightly backup runs as root: expected" onChange={(x) => setNote(x.target.value)} />
          <Button type="submit" variant="outline" disabled={!note.trim() || addNote.isPending}>
            Add
          </Button>
        </form>
      </section>

      <section aria-labelledby="reports-title" className="mt-8 grid gap-3">
        <h2 id="reports-title" className="text-lg font-semibold">
          Reports
        </h2>
        {reports.data?.length === 0 && <p className="text-sm text-muted-foreground">None yet.</p>}
        {reports.data?.map((r) => (
          <article key={r.id} className="rounded-lg border p-3">
            <h3 className="text-sm font-medium">
              {when(r.createdAt)}: {r.figures.flagged.toLocaleString()} flagged of {r.figures.events.toLocaleString()} events
            </h3>
            {r.text && <p className="mt-2 whitespace-pre-wrap text-sm">{r.text}</p>}
            {r.note && <p className="mt-2 text-sm text-muted-foreground">{r.note}</p>}
          </article>
        ))}
      </section>

      {editing && (
        <PipelineForm
          pipeline={p}
          open
          onClose={() => setEditing(false)}
          onSaved={() => {
            setEditing(false)
            void refresh()
          }}
        />
      )}
    </>
  )
}
