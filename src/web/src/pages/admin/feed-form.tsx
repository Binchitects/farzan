// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery } from '@tanstack/react-query'
import { useId, useState, type FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { api, errorMessage } from '@/lib/api'
import { sourcesQuery } from '../data/data-api'
import { kindNames, type FeedKind, type FeedRow, type FeedSpec } from './feed-api'
import { pipelinesKey, type PipelineRow } from './pipeline-api'

interface Preset {
  name: string
  url: string
  method: 'GET' | 'POST'
  body: string
  path: string
  cursor: string
  fresh: boolean
}

/** Starting points: the address, query and fields of systems people feed from. Their hosts are still theirs to fill in. */
const presets: Preset[] = [
  { name: 'Elasticsearch', url: 'https://elastic.example.com:9200/logs-*/_search', method: 'POST', body: '{"size":500,"sort":[{"@timestamp":"asc"}],"query":{"range":{"@timestamp":{"gt":"{cursor}"}}}}', path: 'hits.hits', cursor: '_source.@timestamp', fresh: false },
  { name: 'Prometheus', url: 'https://prometheus.example.com/api/v1/query?query=up', method: 'GET', body: '', path: 'data.result', cursor: '', fresh: true },
]

const lines = (text: string) => text.split(/[\n,]/).map((s) => s.trim()).filter(Boolean)

/** A data feed's name, where it comes from, how it is read, and the pipelines that run on it. */
export function FeedForm({ feed, open, onClose, onSaved }: { feed?: FeedRow; open: boolean; onClose: () => void; onSaved: (f: FeedRow) => void }) {
  const spec = feed?.spec ?? {}
  const uid = useId()
  const [name, setName] = useState(feed?.name ?? '')
  const [kind, setKind] = useState<FeedKind>(feed?.kind ?? 'http')
  const [format, setFormat] = useState(spec.format ?? 'lines')
  const [path, setPath] = useState(spec.path ?? '')
  const [every, setEvery] = useState(String(spec.everySeconds ?? 60))
  const [cursorField, setCursorField] = useState(spec.cursorField ?? '')
  const [startAt, setStartAt] = useState(spec.startAt ?? '')
  const [url, setUrl] = useState(spec.url ?? 'https://')
  const [method, setMethod] = useState<'GET' | 'POST'>(spec.method === 'POST' ? 'POST' : 'GET')
  const [requestBody, setRequestBody] = useState(spec.body ?? '')
  const [fresh, setFresh] = useState(spec.fresh ?? false)
  const [header, setHeader] = useState(spec.secretHeader ?? '')
  const [prefix, setPrefix] = useState(spec.secretPrefix ?? '')
  const [secret, setSecret] = useState('')
  const [sourceId, setSourceId] = useState(spec.sourceId ?? '')
  const [query, setQuery] = useState(spec.query ?? '')
  const [from, setFrom] = useState((spec.from ?? []).join('\n'))
  const [targets, setTargets] = useState<string[]>(feed?.targets ?? [])
  const [enabled, setEnabled] = useState(feed?.enabled ?? true)

  const pipelines = useQuery({ queryKey: pipelinesKey, enabled: open, queryFn: ({ signal }) => api<PipelineRow[]>('/api/admin/pipelines', { signal }) })
  const sources = useQuery({ ...sourcesQuery, enabled: open && kind === 'db' })

  const save = useMutation({
    mutationFn: () => {
      const body: Record<string, unknown> = {
        name,
        enabled,
        targets,
        spec: {
          ...(kind === 'push' || kind === 'http' ? { format } : {}),
          ...(format === 'json' && kind !== 'syslog' ? { path: path.trim() || null } : {}),
          ...(kind === 'http' || kind === 'db' ? { everySeconds: Number(every), cursorField: cursorField.trim() || null, startAt: startAt.trim() || null } : {}),
          ...(kind === 'http' ? { url, method, body: method === 'POST' ? requestBody : null, fresh, secretHeader: header.trim() || null, secretPrefix: prefix || null } : {}),
          ...(kind === 'db' ? { sourceId, query } : {}),
          ...(kind === 'syslog' ? { from: lines(from) } : {}),
        },
      }
      if (secret) body.secret = secret
      if (!feed) body.kind = kind
      return api<FeedRow>(feed ? `/api/admin/feeds/${feed.id}` : '/api/admin/feeds', { method: feed ? 'PUT' : 'POST', body })
    },
    onSuccess: onSaved,
  })

  const preset = (p: Preset) => {
    setUrl(p.url)
    setMethod(p.method)
    setRequestBody(p.body)
    setFormat('json')
    setPath(p.path)
    setCursorField(p.cursor)
    setFresh(p.fresh)
    if (!name) setName(p.name)
  }
  const toggle = (id: string, on: boolean) => setTargets((all) => (on ? [...all, id] : all.filter((x) => x !== id)))

  return (
    <Dialog open={open} onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="max-h-[85dvh] overflow-y-auto sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>{feed ? 'Feed settings' : 'New feed'}</DialogTitle>
          <DialogDescription>A feed brings events from a system of yours; each pipeline you choose runs on them.</DialogDescription>
        </DialogHeader>
        <form
          className="grid gap-4"
          onSubmit={(e: FormEvent) => {
            e.preventDefault()
            save.mutate()
          }}
        >
          <Field label="Name">
            <Input value={name} maxLength={100} required onChange={(e) => setName(e.target.value)} />
          </Field>
          <Field label="Where the events come from">
            <Select value={kind} disabled={!!feed} onValueChange={(v) => setKind(v as FeedKind)}>
              <SelectTrigger aria-label="Kind of feed">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="http">{kindNames.http} (a log or SIEM API, on a timer)</SelectItem>
                <SelectItem value="db">{kindNames.db} (a data source you may use)</SelectItem>
                <SelectItem value="push">{kindNames.push} (your system posts to an address, or an automation sends)</SelectItem>
                <SelectItem value="syslog">{kindNames.syslog} (devices send to Arena’s port)</SelectItem>
              </SelectContent>
            </Select>
          </Field>

          {kind === 'http' && (
            <>
              <div className="flex flex-wrap gap-1 text-xs">
                <span className="self-center text-muted-foreground">Start from:</span>
                {presets.map((p) => (
                  <Button key={p.name} type="button" size="sm" variant="outline" onClick={() => preset(p)}>
                    {p.name}
                  </Button>
                ))}
              </div>
              <Field label="Address" hint="Put {cursor} where the last value read goes (…?after={cursor}). Only hosts listed in Settings → Feeds: hosts.">
                <Input aria-label="Address" value={url} required onChange={(e) => setUrl(e.target.value)} />
              </Field>
              <div className="grid gap-2 sm:grid-cols-[8rem_1fr]">
                <Field label="Method">
                  <Select value={method} onValueChange={(v) => setMethod(v as 'GET' | 'POST')}>
                    <SelectTrigger aria-label="Method">
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value="GET">GET</SelectItem>
                      <SelectItem value="POST">POST</SelectItem>
                    </SelectContent>
                  </Select>
                </Field>
                {method === 'POST' && (
                  <Field label="Body (JSON)" hint="{cursor} stands for the last value read.">
                    <Textarea aria-label="Body" rows={3} value={requestBody} onChange={(e) => setRequestBody(e.target.value)} />
                  </Field>
                )}
              </div>
              <div className="flex items-center gap-2 text-sm">
                <Checkbox id={`${uid}-fresh`} checked={fresh} onCheckedChange={(on) => setFresh(on === true)} />
                <label htmlFor={`${uid}-fresh`}>Every read is new (metrics: a Prometheus query answers the same series each time)</label>
              </div>
              <div className="grid gap-2 sm:grid-cols-3">
                <Field label="Secret’s header" hint="Authorization, X-Api-Key">
                  <Input value={header} onChange={(e) => setHeader(e.target.value)} />
                </Field>
                <Field label="Starts with" hint="Bearer ">
                  <Input value={prefix} onChange={(e) => setPrefix(e.target.value)} />
                </Field>
                <Field label={feed?.hasSecret ? 'Secret (set; type to replace)' : 'Secret'}>
                  <Input type="password" autoComplete="off" value={secret} onChange={(e) => setSecret(e.target.value)} />
                </Field>
              </div>
            </>
          )}
          {kind === 'db' && (
            <>
              <Field label="Data source" hint="Read as you: the same limits as when you ask it.">
                <Select value={sourceId} onValueChange={setSourceId}>
                  <SelectTrigger aria-label="Data source">
                    <SelectValue placeholder="Choose a data source" />
                  </SelectTrigger>
                  <SelectContent>
                    {(sources.data ?? []).map((s) => (
                      <SelectItem key={s.id} value={s.id}>
                        {s.name}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </Field>
              <Field label="Query" hint="One SELECT, ordered by the column to follow, with {cursor} where its last value goes.">
                <Textarea aria-label="Query" rows={4} value={query} placeholder="SELECT * FROM audit_log WHERE id > {cursor} ORDER BY id LIMIT 1000" onChange={(e) => setQuery(e.target.value)} />
              </Field>
            </>
          )}
          {kind === 'syslog' && (
            <Field label="Senders" hint="Addresses or networks, one a line (10.0.0.5, 10.1.0.0/16). Messages from others are ignored. Arena listens on the syslog port its install opens (Feeds: syslog port).">
              <Textarea aria-label="Senders" rows={3} value={from} onChange={(e) => setFrom(e.target.value)} />
            </Field>
          )}

          {(kind === 'http' || kind === 'push') && (
            <Field label="Format">
              <Select value={format} onValueChange={(v) => setFormat(v as typeof format)}>
                <SelectTrigger aria-label="Format">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value="lines">One event a line (text, syslog, JSON lines)</SelectItem>
                  <SelectItem value="json">JSON (an array, or an object holding one)</SelectItem>
                  <SelectItem value="csv">CSV with a header</SelectItem>
                </SelectContent>
              </Select>
            </Field>
          )}
          {format === 'json' && (kind === 'http' || kind === 'push') && (
            <Field label="Where the events are" hint="Names joined by dots (data.events); empty: the answer itself.">
              <Input value={path} onChange={(e) => setPath(e.target.value)} />
            </Field>
          )}
          {(kind === 'http' || kind === 'db') && (
            <div className="grid gap-2 sm:grid-cols-3">
              <Field label="Read every (seconds)" hint="10 to 86,400">
                <Input type="number" min={10} max={86400} value={every} onChange={(e) => setEvery(e.target.value)} />
              </Field>
              <Field label="Field to follow" hint={kind === 'db' ? 'The column that grows (id, time)' : 'A time or id in each event; empty: lines after the last one seen'}>
                <Input value={cursorField} required={kind === 'db'} onChange={(e) => setCursorField(e.target.value)} />
              </Field>
              <Field label="Start after" hint="Where {cursor} begins">
                <Input value={startAt} onChange={(e) => setStartAt(e.target.value)} />
              </Field>
            </div>
          )}

          <fieldset className="grid gap-1">
            <legend className="mb-1 text-sm font-medium">Pipelines that run on it</legend>
            {(pipelines.data ?? []).length === 0 && <p className="text-sm text-muted-foreground">No pipeline yet. Make one first (Admin → Pipelines).</p>}
            {(pipelines.data ?? []).map(({ pipeline: p }) => (
              <label key={p.id} className="flex items-center gap-2 text-sm">
                <Checkbox checked={targets.includes(p.id)} onCheckedChange={(on) => toggle(p.id, on === true)} aria-label={p.name} />
                {p.name}
                {!p.enabled && <span className="text-muted-foreground">(off)</span>}
              </label>
            ))}
          </fieldset>
          <div className="flex items-center gap-2 text-sm">
            <Checkbox id={`${uid}-on`} checked={enabled} onCheckedChange={(on) => setEnabled(on === true)} />
            <label htmlFor={`${uid}-on`}>On</label>
          </div>
          {save.isError && (
            <p role="alert" className="text-sm text-destructive">
              {errorMessage(save.error)}
            </p>
          )}
          <DialogFooter>
            <Button type="button" variant="outline" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" disabled={save.isPending}>
              Save
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

export type { FeedSpec }
