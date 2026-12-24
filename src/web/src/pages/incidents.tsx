// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { FileSignature, Search, Share2, Siren, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { useLocation } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Input } from '@/components/ui/input'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { ago } from '@/lib/format'
import {
  changeIncident, deleteIncident, draftPostmortem, editPostmortem, incidentsQuery, logIncident, reopenPostmortem, shareIncident, signPostmortem, similarIncidents,
  type Incident, type IncidentLog,
} from '@/lib/incidents'

const fieldClass = 'min-h-16 w-full rounded-md border bg-transparent px-3 py-2 text-sm'

function Summary({ i }: { i: Incident }) {
  return (
    <div className="grid gap-1 text-sm">
      {i.symptoms && <p dir="auto" className="[overflow-wrap:anywhere]"><span className="text-muted-foreground">Seen: </span>{i.symptoms}</p>}
      {i.cause && <p dir="auto" className="[overflow-wrap:anywhere]"><span className="text-muted-foreground">Cause: </span>{i.cause}</p>}
      {i.fix && <p dir="auto" className="[overflow-wrap:anywhere]"><span className="text-muted-foreground">Fix: </span>{i.fix}</p>}
    </div>
  )
}

const stateWords = { none: 'No postmortem', draft: 'Postmortem: draft, not signed', signed: 'Postmortem signed' } as const

function IncidentCard({ i, log, onChanged }: { i: Incident; log: IncidentLog; onChanged: () => Promise<unknown> }) {
  const [text, setText] = useState(i.postmortem)
  const done = (words?: string) => async () => {
    if (words) toast.success(words)
    await onChanged()
  }
  const failed = (e: unknown) => toast.error(errorMessage(e))
  const draft = useMutation({ mutationFn: () => draftPostmortem(i.id), onSuccess: (r) => { setText(r.postmortem); return done('Drafted: read it, edit it, then sign it.')() }, onError: failed })
  const save = useMutation({ mutationFn: () => editPostmortem(i.id, text), onSuccess: done('Saved as a draft.'), onError: failed })
  const sign = useMutation({ mutationFn: () => signPostmortem(i.id), onSuccess: done('Signed.'), onError: failed })
  const reopen = useMutation({ mutationFn: () => reopenPostmortem(i.id), onSuccess: done('Reopened: it is a draft again and no longer shared.'), onError: failed })
  const resolve = useMutation({ mutationFn: () => changeIncident(i.id, { status: 'resolved' }), onSuccess: done(), onError: failed })
  const share = useMutation({ mutationFn: (on: boolean) => shareIncident(i.id, on), onSuccess: done(), onError: failed })
  const remove = useMutation({ mutationFn: () => deleteIncident(i.id), onSuccess: done(), onError: failed })
  return (
    <li className="grid gap-2 rounded-lg border bg-card p-3" aria-label={i.title}>
      <div className="flex flex-wrap items-center gap-2">
        <span dir="auto" className="font-medium">{i.title}</span>
        <Badge variant="secondary">{i.severity}</Badge>
        <Badge variant="outline">{i.status}</Badge>
        {i.scope === 'company' && <Badge variant="secondary">The company's</Badge>}
        <span className="text-xs text-muted-foreground">{i.services}</span>
        <span className="flex-1" />
        <span className="text-xs text-muted-foreground">{ago(i.startedAt)}</span>
      </div>
      <Summary i={i} />
      <p className="text-xs text-muted-foreground">{stateWords[i.postmortemState]}</p>
      {i.postmortemState !== 'none' && !i.mine && (
        <pre className="max-h-80 overflow-auto whitespace-pre-wrap rounded-md bg-muted p-2 text-xs" dir="auto">{i.postmortem}</pre>
      )}
      {i.mine && (
        <div className="grid gap-2">
          {i.postmortemState !== 'none' && (
            <textarea
              dir="auto"
              aria-label={`Postmortem: ${i.title}`}
              className={fieldClass + ' min-h-40 font-mono text-xs'}
              value={text}
              readOnly={i.postmortemState === 'signed'}
              onChange={(e) => setText(e.target.value)}
            />
          )}
          <div className="flex flex-wrap items-center gap-2">
            {i.status !== 'resolved' && i.postmortemState !== 'signed' && (
              <Button size="sm" variant="outline" className="h-7" aria-label={`Mark resolved: ${i.title}`} loading={resolve.isPending} onClick={() => resolve.mutate()}>Mark resolved</Button>
            )}
            {i.postmortemState !== 'signed' && (
              <Button size="sm" variant="outline" className="h-7" aria-label={`Draft the postmortem: ${i.title}`} loading={draft.isPending} onClick={() => draft.mutate()}>
                <FileSignature /> {i.postmortemState === 'none' ? 'Draft the postmortem' : 'Draft again'}
              </Button>
            )}
            {i.postmortemState === 'draft' && (
              <>
                <Button size="sm" variant="outline" className="h-7" aria-label={`Save the draft: ${i.title}`} loading={save.isPending} onClick={() => save.mutate()}>Save the draft</Button>
                <Button size="sm" className="h-7" aria-label={`Sign the postmortem: ${i.title}`} loading={sign.isPending} disabled={i.status !== 'resolved'} onClick={() => sign.mutate()}>Sign it</Button>
              </>
            )}
            {i.postmortemState === 'signed' && (
              <Button size="sm" variant="outline" className="h-7" aria-label={`Reopen the postmortem: ${i.title}`} loading={reopen.isPending} onClick={() => reopen.mutate()}>Reopen</Button>
            )}
            {i.postmortemState === 'signed' && log.keepsCompany && (
              <Button size="sm" variant="ghost" className="h-7" aria-label={`${i.scope === 'company' ? 'Take back from the company' : 'Share with the company'}: ${i.title}`} onClick={() => share.mutate(i.scope !== 'company')}>
                <Share2 /> {i.scope === 'company' ? 'Take back from the company' : 'Share with the company'}
              </Button>
            )}
            <span className="flex-1" />
            <Button size="icon-sm" variant="ghost" aria-label={`Delete: ${i.title}`} onClick={() => remove.mutate()}><Trash2 /></Button>
          </div>
          {i.postmortemState === 'draft' && i.status !== 'resolved' && <p className="text-xs text-muted-foreground">Mark the incident resolved before signing.</p>}
        </div>
      )}
    </li>
  )
}

/** Incident memory: past incidents with their cause and fix, found again from an alert's or a ticket's words, and postmortems drafted for you to sign. */
export function IncidentsPage() {
  const queryClient = useQueryClient()
  const view = useQuery(incidentsQuery)
  // Sent here from a security incident: its facts start the form.
  const from = (useLocation().state ?? {}) as Partial<{ title: string; severity: string; symptoms: string; sourceRef: string }>
  const [form, setForm] = useState({ title: from.title ?? '', severity: from.severity ?? 'sev3', symptoms: from.symptoms ?? '', cause: '', fix: '', services: '', sourceRef: from.sourceRef ?? '' })
  const [alertText, setAlertText] = useState('')
  const [ticketLink, setTicketLink] = useState('')
  const [similar, setSimilar] = useState<Incident[] | null>(null)
  const changed = () => queryClient.invalidateQueries({ queryKey: incidentsQuery.queryKey })
  const failed = (e: unknown) => toast.error(errorMessage(e))
  const add = useMutation({
    mutationFn: () => logIncident({ ...form, sourceRef: form.sourceRef || undefined }),
    onSuccess: async () => {
      setForm({ title: '', severity: 'sev3', symptoms: '', cause: '', fix: '', services: '', sourceRef: '' })
      await changed()
    },
    onError: failed,
  })
  const look = useMutation({ mutationFn: () => similarIncidents(alertText.trim(), ticketLink.trim()), onSuccess: (r) => setSimilar(r.similar), onError: failed })
  if (view.isPending) return <PageSkeleton />
  if (view.error) return <QueryError error={view.error} retry={() => view.refetch()} />
  const v = view.data
  const set = (key: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [key]: e.target.value })
  return (
    <>
      <PageHeader title="Incidents" description="What happened, what caused it and what fixed it. Paste an alert or a ticket to find a similar past incident; the chat does the same (find_similar_incidents). Postmortems are drafted for you to sign." />
      <Card className="mb-6">
        <CardHeader>
          <CardTitle className="text-base">Has this happened before?</CardTitle>
          <CardDescription>Paste an alert or a ticket, or give a ticket's link when it is in a company knowledge source you may read (it is read from there, never fetched). Only incidents you may read are compared.</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-2">
          <textarea dir="auto" aria-label="Alert or ticket" className={fieldClass} placeholder="HighLatency: checkout p99 above 8s …" value={alertText} onChange={(e) => setAlertText(e.target.value)} />
          <Input dir="auto" aria-label="Ticket link" placeholder="Ticket link (optional)" value={ticketLink} onChange={(e) => setTicketLink(e.target.value)} />
          <div>
            <Button size="sm" loading={look.isPending} disabled={!alertText.trim() && !ticketLink.trim()} onClick={() => look.mutate()}><Search /> Find similar incidents</Button>
          </div>
          {similar && (similar.length === 0 ? (
            <p className="text-sm text-muted-foreground">No incident here is like that.</p>
          ) : (
            <ul className="grid gap-2" aria-label="Similar incidents">
              {similar.map((s) => (
                <li key={s.id} className="grid gap-1 rounded-lg border p-2.5 text-sm" aria-label={s.title}>
                  <span className="font-medium" dir="auto">{s.title} <span className="text-xs font-normal text-muted-foreground">{ago(s.startedAt)} · {stateWords[s.postmortemState]}</span></span>
                  <Summary i={s} />
                </li>
              ))}
            </ul>
          ))}
        </CardContent>
      </Card>
      <Card className="mb-6">
        <CardHeader>
          <CardTitle className="text-base">Log an incident</CardTitle>
          <CardDescription>It stays yours. Leave the cause and fix empty while they are not known; never write secrets here.</CardDescription>
        </CardHeader>
        <CardContent>
          <form className="grid gap-2" onSubmit={(e) => { e.preventDefault(); if (form.title.trim()) add.mutate() }}>
            <div className="grid gap-2 sm:grid-cols-[1fr_8rem]">
              <Input dir="auto" aria-label="Title" placeholder="Checkout timeouts" value={form.title} onChange={set('title')} />
              <select aria-label="Severity" className="h-9 rounded-md border bg-transparent px-2 text-sm" value={form.severity} onChange={set('severity')}>
                {v.severities.map((s) => <option key={s} value={s}>{s}</option>)}
              </select>
            </div>
            <Input dir="auto" aria-label="Services" placeholder="Services (checkout, payments)" value={form.services} onChange={set('services')} />
            <textarea dir="auto" aria-label="What was seen" className={fieldClass} placeholder="What was seen: the alert's words, the impact" value={form.symptoms} onChange={set('symptoms')} />
            <Input dir="auto" aria-label="Cause" placeholder="Cause (when known)" value={form.cause} onChange={set('cause')} />
            <Input dir="auto" aria-label="Fix" placeholder="What fixed it (when known)" value={form.fix} onChange={set('fix')} />
            <Input dir="auto" aria-label="Ticket" placeholder="Ticket link (optional)" value={form.sourceRef} onChange={set('sourceRef')} />
            <div>
              <Button type="submit" size="sm" loading={add.isPending} disabled={!form.title.trim()}><Siren /> Log incident</Button>
            </div>
          </form>
        </CardContent>
      </Card>
      {v.incidents.length === 0 ? (
        <p className="text-sm text-muted-foreground">No incident is logged yet.</p>
      ) : (
        <ul className="grid gap-2" aria-label="Incidents">
          {v.incidents.map((i) => <IncidentCard key={i.id + i.postmortemState + i.status} i={i} log={v} onChanged={changed} />)}
        </ul>
      )}
    </>
  )
}
