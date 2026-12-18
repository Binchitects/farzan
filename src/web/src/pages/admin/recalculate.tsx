// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Calculator, Download, Pause, Play } from 'lucide-react'
import { useState } from 'react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { useConfirm } from '@/components/ui/confirm'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Switch } from '@/components/ui/switch'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { formatValue, money } from '@/lib/format'

interface Totals {
  rows: number
  before: number
  after: number
}

export interface RecalculationJob {
  id: string
  from: string
  to: string
  onlyFree: boolean
  apply: boolean
  state: 'queued' | 'running' | 'stopped' | 'done' | 'failed'
  cursor: string
  done: number
  createdAt: string
  finishedAt: string | null
  error: string | null
  requestRows: number
  requestsBefore: number
  requestsAfter: number
  answerRows: number
  answersBefore: number
  answersAfter: number
  unpriced: number
  breakdown: { months: Record<string, Totals>; models: Record<string, Totals>; people: Record<string, Totals> }
}

const day = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
const jobsKey = ['admin', 'costs', 'recalculations'] as const
const active = (j: RecalculationJob) => j.state === 'queued' || j.state === 'running'

/**
 * Settings → Prices → Recalculate costs: past costs worked out again at today's prices, the whole history unless a time is
 * chosen, a day at a time on the server (it goes on after a restart; stopped, it is resumed from where it got to). A dry run
 * counts first; a run changes the gateway's requests (what usage, credit and the dashboards count) and the chats' answers
 * (what each answer shows). Each has its report before and after, by month, model and person. All of it audited.
 */
export function RecalculatePanel() {
  const confirm = useConfirm()
  const queryClient = useQueryClient()
  const [whole, setWhole] = useState(true)
  const [from, setFrom] = useState(() => day(new Date(Date.now() - 30 * 86_400_000)))
  const [to, setTo] = useState(() => day(new Date()))
  const [onlyFree, setOnlyFree] = useState(false)
  const jobs = useQuery({
    queryKey: jobsKey,
    queryFn: ({ signal }) => api<RecalculationJob[]>('/api/admin/costs/recalculations', { signal }),
    refetchInterval: (q) => (q.state.data?.some(active) ? 2000 : false),
  })
  const refresh = () => queryClient.invalidateQueries({ queryKey: jobsKey })
  const start = useMutation({
    mutationFn: (apply: boolean) =>
      api<RecalculationJob>('/api/admin/costs/recalculations', {
        body: {
          onlyFree,
          apply,
          ...(whole ? {} : { from: new Date(`${from}T00:00:00`).toISOString(), to: new Date(new Date(`${to}T00:00:00`).getTime() + 86_400_000).toISOString() }),
        },
      }),
    onSuccess: refresh,
    onError: (e) => toast.error(errorMessage(e)),
  })
  const move = useMutation({
    mutationFn: ({ id, to }: { id: string; to: 'stop' | 'resume' }) => api<RecalculationJob>(`/api/admin/costs/recalculations/${id}/${to}`, { body: {} }),
    onSuccess: refresh,
    onError: (e) => toast.error(errorMessage(e)),
  })
  const list = jobs.data ?? []
  const busy = list.some(active)
  const latest = list[0]
  return (
    <section className="grid gap-3 pt-4" aria-labelledby="recalculate-title">
      <div>
        <h3 id="recalculate-title" className="text-sm font-medium">
          Recalculate costs
        </h3>
        <p className="mt-1 text-sm text-muted-foreground">
          Work past costs out again at today's prices and settings: requests at the gateway (what usage, credit, chargeback and the dashboards count) and the parts of chat answers (what
          each answer shows). The whole history, or a time you choose, a day at a time on the server: it goes on after a restart, and a stopped one resumes where it got to. Count first
          with a dry run; nothing changes until you run it. Each has a report before and after, by month, model and person. It never runs by itself.
        </p>
        <p className="mt-1 text-sm text-muted-foreground">
          A picture request at the gateway booked as free counts as one picture; one that has a cost keeps it (the gateway's log does not say how many pictures it made). Speech and
          transcriptions at the gateway, and media whose files were deleted, cannot be priced again.
        </p>
      </div>
      <div className="flex flex-wrap items-end gap-3">
        <Label className="flex items-center gap-2 pb-2 font-normal">
          <Switch checked={whole} onCheckedChange={setWhole} />
          The whole history
        </Label>
        {!whole && (
          <>
            <Label className="grid gap-1 text-xs font-normal">
              From
              <Input type="date" className="h-9 w-40" value={from} max={to} onChange={(e) => setFrom(e.target.value)} />
            </Label>
            <Label className="grid gap-1 text-xs font-normal">
              To (inclusive)
              <Input type="date" className="h-9 w-40" value={to} min={from} onChange={(e) => setTo(e.target.value)} />
            </Label>
          </>
        )}
        <Label className="flex items-center gap-2 pb-2 font-normal">
          <Switch checked={onlyFree} onCheckedChange={setOnlyFree} />
          Only costs booked as free
        </Label>
        <Button variant="outline" disabled={busy} loading={start.isPending && start.variables === false} onClick={() => start.mutate(false)}>
          <Calculator /> Dry run
        </Button>
        <Button
          disabled={busy}
          loading={start.isPending && start.variables === true}
          onClick={async () => {
            if (
              await confirm({
                title: 'Recalculate costs?',
                description: `${whole ? 'Every' : "The chosen days'"} ${onlyFree ? 'cost booked as free' : 'cost'} will be what today's prices say. People's spend, and their credit left, change with them. It is audited, with the totals before and after.`,
                confirm: 'Recalculate',
              })
            )
              start.mutate(true)
          }}
        >
          Recalculate
        </Button>
      </div>
      {latest && <Job job={latest} onMove={(to) => move.mutate({ id: latest.id, to })} moving={move.isPending} />}
      {list.length > 1 && (
        <details>
          <summary className="cursor-pointer text-sm text-muted-foreground">Earlier recalculations</summary>
          <ul className="mt-2 grid gap-2">
            {list.slice(1).map((j) => (
              <li key={j.id}>
                <Job job={j} />
              </li>
            ))}
          </ul>
        </details>
      )}
    </section>
  )
}

const STATES: Record<RecalculationJob['state'], { label: string; variant: 'default' | 'secondary' | 'success' | 'warning' | 'destructive' }> = {
  queued: { label: 'Waiting', variant: 'secondary' },
  running: { label: 'Running', variant: 'default' },
  stopped: { label: 'Stopped', variant: 'warning' },
  done: { label: 'Done', variant: 'success' },
  failed: { label: 'Failed', variant: 'destructive' },
}

function Job({ job: j, onMove, moving }: { job: RecalculationJob; onMove?: (to: 'stop' | 'resume') => void; moving?: boolean }) {
  const s = STATES[j.state]
  const before = j.requestsBefore + j.answersBefore
  const after = j.requestsAfter + j.answersAfter
  return (
    <article className="grid gap-2 rounded-xl border bg-card px-4 py-3 text-sm" aria-label={`${j.apply ? 'Recalculation' : 'Dry run'}, ${s.label.toLowerCase()}`}>
      <div className="flex flex-wrap items-center gap-2">
        <Badge variant={s.variant}>{s.label}</Badge>
        <span className="font-medium">{j.apply ? 'Recalculation' : 'Dry run'}</span>
        <span className="text-muted-foreground">
          {new Date(j.from).toLocaleDateString()} to {new Date(j.to).toLocaleDateString()} · {j.onlyFree ? 'costs booked as free' : 'every cost'}
        </span>
        {onMove && (j.state === 'running' || j.state === 'queued') && (
          <Button size="sm" variant="outline" loading={moving} onClick={() => onMove('stop')}>
            <Pause /> Stop
          </Button>
        )}
        {onMove && j.state === 'stopped' && (
          <Button size="sm" variant="outline" loading={moving} onClick={() => onMove('resume')}>
            <Play /> Resume
          </Button>
        )}
      </div>
      {j.state !== 'done' && (
        <div className="h-2 overflow-hidden rounded-full bg-muted" role="progressbar" aria-label="How far it got" aria-valuenow={Math.round(j.done * 100)} aria-valuemin={0} aria-valuemax={100}>
          <div className="h-full bg-primary" style={{ width: `${Math.round(j.done * 100)}%` }} />
        </div>
      )}
      <ul className="grid gap-0.5">
        <li>
          {formatValue(j.requestRows)} requests at the gateway: {money(j.requestsBefore)} → {money(j.requestsAfter)}
        </li>
        <li>
          {formatValue(j.answerRows)} parts of chat answers: {money(j.answersBefore)} → {money(j.answersAfter)}
        </li>
        <li className="font-medium">
          {j.apply ? 'Changed' : 'Would change'}: {money(before)} → {money(after)}
        </li>
        {j.unpriced > 0 && <li className="text-muted-foreground">{formatValue(j.unpriced)} cannot be priced again.</li>}
        {j.error && <li className="text-destructive-ink">{j.error}</li>}
      </ul>
      <div className="flex flex-wrap gap-2">
        {(['pdf', 'xlsx', 'csv'] as const).map((f) => (
          <a key={f} className="inline-flex items-center gap-1 rounded-md border px-2.5 py-1 hover:bg-muted" href={`/api/admin/costs/recalculations/${j.id}/file?format=${f}`} download>
            <Download className="size-4" aria-hidden /> {f === 'xlsx' ? 'Excel' : f.toUpperCase()}
          </a>
        ))}
      </div>
    </article>
  )
}
