// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query'
import { Gauge, Play, Square, Trash2 } from 'lucide-react'
import { useId, useState } from 'react'
import { QueryError } from '@/components/app/query-state'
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
import { cn } from '@/lib/utils'
import { LoadChart } from './load-chart'
import { defaults, errorPercent, kindsText, kneeOf, latencyAt, ms, num, rampOf, type LoadParameters, type LoadStep } from './load-math'

interface Estimate {
  steps: number[]
  peakUsers: number
  seconds: number
  requests: number
  outputTokens: number
  filesSoft: number | null
  filesOpen: number | null
  filesNeeded: number
  connections: number
  needsConfirm: boolean
  reasons: string[]
  problems: string[]
}

interface LoadRunRow {
  id: string
  model: string
  target: 'gateway' | 'engine'
  status: 'running' | 'done' | 'failed' | 'stopped' | 'interrupted'
  error: string | null
  stepsDone: number
  peakTokensPerSecond: number | null
  peakUsers: number | null
  kneeUsers: number | null
  by: string
  startedAt: string
  finishedAt: string | null
  parameters: LoadParameters
  preflight: Estimate
  steps?: LoadStep[]
}

const runsKey = ['admin', 'benchmarks', 'load', 'runs'] as const
const runKey = (id: string) => ['admin', 'benchmarks', 'load', 'run', id] as const
const getRun = (id: string, signal: AbortSignal) => api<LoadRunRow>(`/api/admin/benchmarks/load/runs/${id}`, { signal })
const statusText: Record<LoadRunRow['status'], string> = { running: 'Running', done: 'Done', failed: 'Failed', stopped: 'Stopped', interrupted: 'Interrupted' }
const targetText = (t: LoadRunRow['target']) => (t === 'gateway' ? 'Through the gateway' : 'Straight to the engine')
const minutes = (s: number) => (s >= 120 ? `${Math.round(s / 60)} minutes` : `${s} seconds`)

type Form = Record<keyof Omit<LoadParameters, 'stream' | 'promptSet' | 'kneePercentile'>, string> & { promptSet: string; kneePercentile: string; stream: boolean }
const initial: Form = {
  startUsers: String(defaults.startUsers), stepUsers: String(defaults.stepUsers), maxUsers: String(defaults.maxUsers), stepSeconds: String(defaults.stepSeconds),
  thinkSeconds: String(defaults.thinkSeconds), promptSet: defaults.promptSet, promptTokens: String(defaults.promptTokens), maxTokens: String(defaults.maxTokens),
  stream: true, requestTimeoutSeconds: String(defaults.requestTimeoutSeconds), stopErrorPercent: String(defaults.stopErrorPercent),
  kneeLatencyMs: String(defaults.kneeLatencyMs / 1000), kneeErrorPercent: String(defaults.kneeErrorPercent), kneePercentile: String(defaults.kneePercentile),
}

const toParameters = (f: Form): LoadParameters => ({
  startUsers: Number(f.startUsers), stepUsers: Number(f.stepUsers), maxUsers: Number(f.maxUsers), stepSeconds: Number(f.stepSeconds), thinkSeconds: Number(f.thinkSeconds),
  promptSet: f.promptSet, promptTokens: Number(f.promptTokens), maxTokens: Number(f.maxTokens), stream: f.stream, requestTimeoutSeconds: Number(f.requestTimeoutSeconds),
  stopErrorPercent: Number(f.stopErrorPercent), kneeLatencyMs: Number(f.kneeLatencyMs) * 1000, kneeErrorPercent: Number(f.kneeErrorPercent), kneePercentile: Number(f.kneePercentile) as 50 | 95 | 99,
})

/** Admin → Benchmarks → Load test: more and more users at once on a model, step by step, and what each step cost the answers. */
export function LoadTestPanel() {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const models = useQuery({
    queryKey: ['admin', 'models'],
    queryFn: ({ signal }) => api<{ models: { name: string; mode: string }[] }>('/api/admin/models', { signal }),
  })
  const runs = useQuery({
    queryKey: runsKey,
    queryFn: ({ signal }) => api<LoadRunRow[]>('/api/admin/benchmarks/load/runs', { signal }),
    refetchInterval: (q) => (q.state.data?.some((r) => r.status === 'running') ? 2000 : false),
  })
  const [model, setModel] = useState('')
  const [target, setTarget] = useState<'gateway' | 'engine'>('gateway')
  const [copy, setCopy] = useState('')
  const [form, setForm] = useState<Form>(initial)
  const [review, setReview] = useState<{ estimate: Estimate; confirmed: boolean } | null>(null)
  const [opened, setOpened] = useState<string | null>(null)
  const [compared, setCompared] = useState<string[]>([])
  const modelId = useId()
  const targetId = useId()
  const promptsId = useId()
  const percentileId = useId()
  const chat = (models.data?.models ?? []).filter((m) => m.mode === 'chat').map((m) => m.name)
  const set = (k: keyof Form) => (e: { target: { value: string } }) => setForm((f) => ({ ...f, [k]: e.target.value }))
  const asked = target === 'engine' && Number(copy) >= 1 ? `${model}@${Number(copy)}` : model
  const body = (confirmed: boolean) => ({ model: asked, target, confirm: confirmed, parameters: { ...toParameters(form), stream: target === 'gateway' ? true : form.stream } })

  const estimate = useMutation({
    mutationFn: () => api<Estimate>('/api/admin/benchmarks/load/estimate', { body: body(false) }),
    onSuccess: (e) => setReview({ estimate: e, confirmed: false }),
    onError: (e) => toast.error(errorMessage(e)),
  })
  const start = useMutation({
    mutationFn: (confirmed: boolean) => api<{ id: string }>('/api/admin/benchmarks/load/runs', { body: body(confirmed) }),
    onSuccess: ({ id }) => {
      setReview(null)
      setOpened(id)
      void queryClient.invalidateQueries({ queryKey: runsKey })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const act = useMutation({
    mutationFn: ({ path, method }: { path: string; method: 'POST' | 'DELETE' }) => api(path, { method }),
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: runsKey }),
    onError: (e) => toast.error(errorMessage(e)),
  })

  const ramp = rampOf(toParameters(form))
  const invalid = !model || !(Number(form.startUsers) >= 1) || !(Number(form.maxUsers) >= Number(form.startUsers)) || Number(form.maxUsers) > 1024 || ramp.length > 64 || !(Number(form.stepUsers) >= 1)

  return (
    <div className="grid gap-6">
      <Card>
        <CardHeader>
          <CardTitle className="flex items-center gap-2 text-base">
            <Gauge className="size-4" /> Load test
          </CardTitle>
          <CardDescription>
            Users ask a model at once, more of them at each step. Each step reports how fast the first word and the whole answer came, the tokens a second, the errors, and the GPUs. The test runs in the service, not in this page: closing the page does not stop it.
          </CardDescription>
        </CardHeader>
        <CardContent>
          <form
            className="grid gap-4"
            onSubmit={(e) => {
              e.preventDefault()
              estimate.mutate()
            }}
          >
            <div className="grid gap-3 sm:grid-cols-2">
              <div className="grid gap-1.5">
                <span id={modelId} className="text-sm font-medium">Model</span>
                <Select value={model} onValueChange={setModel}>
                  <SelectTrigger aria-labelledby={modelId}>
                    <SelectValue placeholder="The model to test" />
                  </SelectTrigger>
                  <SelectContent>
                    {chat.map((m) => (
                      <SelectItem key={m} value={m}>{m}</SelectItem>
                    ))}
                  </SelectContent>
                </Select>
                {target === 'engine' && (
                  <Field label="Copy" hint="A model of several copies is asked one copy at a time: its number (1, 2 …). Leave empty for a model with one.">
                    <Input type="number" min={1} value={copy} onChange={(e) => setCopy(e.target.value)} />
                  </Field>
                )}
              </div>
              <div className="grid gap-1.5">
                <span id={targetId} className="text-sm font-medium">Ask</span>
                <Select value={target} onValueChange={(v) => setTarget(v as 'gateway' | 'engine')}>
                  <SelectTrigger aria-labelledby={targetId}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="gateway">Through the gateway, as people ask</SelectItem>
                    <SelectItem value="engine">Straight to the engine</SelectItem>
                  </SelectContent>
                </Select>
                <p className="text-xs text-muted-foreground">
                  {target === 'gateway' ? 'Booked in the ledger, tagged benchmark, and held back when the engine is busy, as for anyone. At most 128 users: the bookings share the app\'s database.' : 'Past the gateway: the engine alone, not booked. One copy of the model.'}
                </p>
              </div>
            </div>
            <fieldset className="grid gap-3 sm:grid-cols-4">
              <legend className="mb-1.5 text-sm font-medium">Users</legend>
              <Field label="Start with"><Input type="number" min={1} max={1024} value={form.startUsers} onChange={set('startUsers')} /></Field>
              <Field label="Add each step"><Input type="number" min={1} value={form.stepUsers} onChange={set('stepUsers')} /></Field>
              <Field label="Up to" hint="At most 1024"><Input type="number" min={1} max={1024} value={form.maxUsers} onChange={set('maxUsers')} /></Field>
              <Field label="Seconds a step"><Input type="number" min={1} value={form.stepSeconds} onChange={set('stepSeconds')} /></Field>
            </fieldset>
            <fieldset className="grid gap-3 sm:grid-cols-4">
              <legend className="mb-1.5 text-sm font-medium">What they ask</legend>
              <Field label="Think time, seconds"><Input type="number" min={0} step="any" value={form.thinkSeconds} onChange={set('thinkSeconds')} /></Field>
              <div className="grid gap-1.5">
                <span id={promptsId} className="text-sm font-medium">Prompts</span>
                <Select value={form.promptSet} onValueChange={(v) => setForm((f) => ({ ...f, promptSet: v }))}>
                  <SelectTrigger aria-labelledby={promptsId}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="questions">Short questions</SelectItem>
                    <SelectItem value="stories">Stories (long answers)</SelectItem>
                    <SelectItem value="code">Code</SelectItem>
                  </SelectContent>
                </Select>
              </div>
              <Field label="Prompt length, tokens"><Input type="number" min={1} value={form.promptTokens} onChange={set('promptTokens')} /></Field>
              <Field label="Answer, most tokens"><Input type="number" min={1} value={form.maxTokens} onChange={set('maxTokens')} /></Field>
              <label className="flex items-center gap-2 text-sm sm:col-span-2">
                <Checkbox checked={target === 'gateway' ? true : form.stream} disabled={target === 'gateway'} onCheckedChange={(on) => setForm((f) => ({ ...f, stream: on === true }))} />
                Stream the answers
                {target === 'gateway' && <span className="text-xs text-muted-foreground">(the gateway always does)</span>}
              </label>
              <Field label="A request's limit, seconds"><Input type="number" min={1} value={form.requestTimeoutSeconds} onChange={set('requestTimeoutSeconds')} /></Field>
            </fieldset>
            <fieldset className="grid gap-3 sm:grid-cols-4">
              <legend className="mb-1.5 text-sm font-medium">Limits</legend>
              <Field label="Stop a step at errors, %" hint="The ramp ends there"><Input type="number" min={1} max={100} value={form.stopErrorPercent} onChange={set('stopErrorPercent')} /></Field>
              <Field label="Knee: latency up to, seconds"><Input type="number" min={0} step="any" value={form.kneeLatencyMs} onChange={set('kneeLatencyMs')} /></Field>
              <div className="grid gap-1.5">
                <span id={percentileId} className="text-sm font-medium">Knee: latency at</span>
                <Select value={form.kneePercentile} onValueChange={(v) => setForm((f) => ({ ...f, kneePercentile: v }))}>
                  <SelectTrigger aria-labelledby={percentileId}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="50">The middle (p50)</SelectItem>
                    <SelectItem value="95">p95</SelectItem>
                    <SelectItem value="99">p99</SelectItem>
                  </SelectContent>
                </Select>
              </div>
              <Field label="Knee: errors up to, %"><Input type="number" min={0} max={100} step="any" value={form.kneeErrorPercent} onChange={set('kneeErrorPercent')} /></Field>
            </fieldset>
            <div className="flex flex-wrap items-center gap-3">
              <Button type="submit" disabled={invalid || estimate.isPending}>
                <Play /> Review and start
              </Button>
              <span className="text-sm text-muted-foreground">
                {ramp.length > 64
                  ? 'At most 64 steps: raise the step, or lower the most users.'
                  : ramp.length > 0
                    ? `${ramp.length} ${ramp.length === 1 ? 'step' : 'steps'}: ${ramp.slice(0, 8).join(', ')}${ramp.length > 8 ? ' …' : ''} users`
                    : ''}
              </span>
            </div>
          </form>
        </CardContent>
      </Card>

      <section aria-labelledby="load-runs-title" className="grid gap-2">
        <h2 id="load-runs-title" className="text-lg font-semibold">Load tests</h2>
        {runs.error ? (
          <QueryError error={runs.error} retry={() => runs.refetch()} />
        ) : !runs.data || runs.data.length === 0 ? (
          <EmptyState icon={Gauge} title="No load test yet">Choose a model, set the users, and press <strong>Review and start</strong>.</EmptyState>
        ) : (
          <div className="overflow-x-auto rounded-lg border">
            <table className="w-full text-sm" aria-label="Load tests">
              <thead>
                <tr className="text-left text-xs text-muted-foreground">
                  {['Compare', 'Started', 'Model', 'Asked', 'State', 'Knee, users', 'Most tokens a second', ''].map((h, i) => (
                    <th key={h || i} className="px-2.5 py-2 font-medium">{h || <span className="sr-only">Actions</span>}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {runs.data.map((r) => (
                  <tr key={r.id} className="border-t tabular-nums">
                    <td className="px-2.5 py-1.5">
                      <Checkbox
                        aria-label={`Compare the test of ${r.model} from ${new Date(r.startedAt).toLocaleString()}`}
                        checked={compared.includes(r.id)}
                        disabled={r.stepsDone === 0 || (!compared.includes(r.id) && compared.length >= 4)}
                        onCheckedChange={(on) => setCompared((c) => (on === true ? [...c, r.id] : c.filter((x) => x !== r.id)))}
                      />
                    </td>
                    <td className="px-2.5 py-1.5 whitespace-nowrap">{new Date(r.startedAt).toLocaleString()}</td>
                    <td className="px-2.5 py-1.5 font-medium">{r.model}</td>
                    <td className="px-2.5 py-1.5">{targetText(r.target)}</td>
                    <td className="px-2.5 py-1.5">
                      <span className={cn((r.status === 'failed' || r.status === 'interrupted') && 'text-destructive-ink')}>{statusText[r.status]}</span>
                      {r.status === 'running' && ` ${r.stepsDone}/${r.preflight.steps.length}`}
                      {r.error && <span className="block max-w-xs text-xs text-muted-foreground">{r.error}</span>}
                    </td>
                    <td className="px-2.5 py-1.5">{r.stepsDone === 0 ? '—' : (r.kneeUsers ?? 'none')}</td>
                    <td className="px-2.5 py-1.5">{r.peakTokensPerSecond === null ? '—' : `${num(r.peakTokensPerSecond, 0)} at ${r.peakUsers}`}</td>
                    <td className="px-2.5 py-1.5">
                      <div className="flex justify-end gap-1">
                        <Button size="sm" variant="outline" onClick={() => setOpened(r.id)}>Details</Button>
                        {r.status === 'running' ? (
                          <Button size="sm" variant="destructive" aria-label={`Stop the test of ${r.model}`} onClick={() => act.mutate({ path: `/api/admin/benchmarks/load/runs/${r.id}/stop`, method: 'POST' })}>
                            <Square /> Stop
                          </Button>
                        ) : (
                          <Button
                            size="icon-sm"
                            variant="ghost"
                            aria-label={`Delete the test of ${r.model}`}
                            onClick={async () => {
                              if (await confirm({ title: 'Delete this load test?', description: `${r.model}, ${new Date(r.startedAt).toLocaleString()}, and its numbers.`, confirm: 'Delete', destructive: true })) {
                                setCompared((c) => c.filter((x) => x !== r.id))
                                act.mutate({ path: `/api/admin/benchmarks/load/runs/${r.id}`, method: 'DELETE' })
                              }
                            }}
                          >
                            <Trash2 />
                          </Button>
                        )}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {compared.length >= 2 && <LoadCompare ids={compared} />}

      {review && (
        <Dialog open onOpenChange={(o) => !o && setReview(null)}>
          <DialogContent className="grid-cols-[minmax(0,1fr)] sm:max-w-lg">
            <DialogHeader>
              <DialogTitle>Start this load test on {asked}?</DialogTitle>
              <DialogDescription>What it would take, before anything is asked.</DialogDescription>
            </DialogHeader>
            <ul className="grid gap-1 text-sm" aria-label="What it would take">
              <li>Up to <strong>{review.estimate.peakUsers}</strong> users at once, in {review.estimate.steps.length} {review.estimate.steps.length === 1 ? 'step' : 'steps'}.</li>
              <li>It lasts about <strong>{minutes(review.estimate.seconds)}</strong>.</li>
              <li>At most about {review.estimate.requests.toLocaleString()} questions and {review.estimate.outputTokens.toLocaleString()} tokens of answers.</li>
              <li>
                {review.estimate.connections} connections from the service; open files needed about {review.estimate.filesNeeded.toLocaleString()}, the limit {review.estimate.filesSoft === null ? 'not known' : review.estimate.filesSoft.toLocaleString()}.
              </li>
              <li>{target === 'gateway' ? 'Through the gateway: it counts to you, as any request.' : 'Straight to the engine: not booked.'} Stop works at any time.</li>
            </ul>
            {review.estimate.problems.map((p) => (
              <p key={p} role="alert" className="rounded-md border border-destructive/40 bg-destructive/10 px-3 py-2 text-sm text-destructive-ink">{p}</p>
            ))}
            {review.estimate.needsConfirm && review.estimate.problems.length === 0 && (
              <label className="flex items-start gap-2 rounded-md border border-warning/40 bg-warning/10 px-3 py-2 text-sm">
                <Checkbox className="mt-0.5" checked={review.confirmed} onCheckedChange={(on) => setReview({ ...review, confirmed: on === true })} />
                <span>
                  This is a big test: {review.estimate.reasons.join(' ')} I confirm it may run against {asked}, and that it may slow the answers for everyone who uses it meanwhile.
                </span>
              </label>
            )}
            <DialogFooter>
              <Button type="button" variant="outline" onClick={() => setReview(null)}>Cancel</Button>
              <Button
                type="button"
                disabled={review.estimate.problems.length > 0 || (review.estimate.needsConfirm && !review.confirmed) || start.isPending}
                onClick={() => start.mutate(review.confirmed)}
              >
                Start
              </Button>
            </DialogFooter>
          </DialogContent>
        </Dialog>
      )}
      {opened && <LoadRunDialog id={opened} onClose={() => setOpened(null)} onStop={(id) => act.mutate({ path: `/api/admin/benchmarks/load/runs/${id}/stop`, method: 'POST' })} />}
    </div>
  )
}

/** One test: its curves of throughput and latency by users, the knee (asked again with other limits), and every step's numbers. */
function LoadRunDialog({ id, onClose, onStop }: { id: string; onClose: () => void; onStop: (id: string) => void }) {
  const detail = useQuery({
    queryKey: runKey(id),
    queryFn: ({ signal }) => getRun(id, signal),
    refetchInterval: (q) => (q.state.data?.status === 'running' ? 2000 : false),
  })
  const run = detail.data
  const steps = run?.steps ?? []
  const [latency, setLatency] = useState<string | null>(null)
  const [errors, setErrors] = useState<string | null>(null)
  const [percentile, setPercentile] = useState<50 | 95 | 99 | null>(null)
  const p = run?.parameters
  const limitMs = latency === null ? (p?.kneeLatencyMs ?? defaults.kneeLatencyMs) : Number(latency) * 1000
  const limitErrors = errors === null ? (p?.kneeErrorPercent ?? defaults.kneeErrorPercent) : Number(errors)
  const at = percentile ?? p?.kneePercentile ?? 95
  const knee = kneeOf(steps, limitMs, limitErrors, at)
  const latencyId = useId()
  return (
    <Dialog open onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="grid-cols-[minmax(0,1fr)] sm:max-w-4xl">
        <DialogHeader>
          <DialogTitle>{run ? `Load test of ${run.model}` : 'Load test'}</DialogTitle>
          <DialogDescription>
            {run && `${statusText[run.status]} · ${targetText(run.target)} · started by ${run.by} · ${run.stepsDone} of ${run.preflight.steps.length} steps`}
          </DialogDescription>
        </DialogHeader>
        {detail.error ? (
          <QueryError error={detail.error} retry={() => detail.refetch()} />
        ) : run ? (
          <div className="grid max-h-[70vh] gap-4 overflow-y-auto">
            {run.status === 'running' && (
              <div>
                <Button variant="destructive" size="sm" onClick={() => onStop(run.id)}><Square /> Stop the test</Button>
              </div>
            )}
            {run.error && <p className="text-sm text-destructive-ink">{run.error}</p>}
            <div className="flex flex-wrap items-end gap-3">
              <Field label="Knee: latency up to, seconds"><Input className="w-28" type="number" min={0} step="any" value={latency ?? String(limitMs / 1000)} onChange={(e) => setLatency(e.target.value)} /></Field>
              <Field label="errors up to, %"><Input className="w-24" type="number" min={0} max={100} step="any" value={errors ?? String(limitErrors)} onChange={(e) => setErrors(e.target.value)} /></Field>
              <div className="grid gap-1.5">
                <span id={latencyId} className="text-sm font-medium">at</span>
                <Select value={String(at)} onValueChange={(v) => setPercentile(Number(v) as 50 | 95 | 99)}>
                  <SelectTrigger aria-labelledby={latencyId} className="w-32"><SelectValue /></SelectTrigger>
                  <SelectContent>
                    <SelectItem value="50">p50</SelectItem>
                    <SelectItem value="95">p95</SelectItem>
                    <SelectItem value="99">p99</SelectItem>
                  </SelectContent>
                </Select>
              </div>
              <output className="block pb-2 text-sm">
                {steps.length === 0 ? 'No step has ended yet.' : knee === null ? <strong>Even the first step is past these limits.</strong> : <>The model carries <strong>{knee} users</strong> within these limits.</>}
              </output>
            </div>
            <div className="grid gap-4 lg:grid-cols-2">
              <LoadChart
                title="Tokens a second"
                knee={knee}
                format={(v) => num(v, 0)}
                curves={[
                  { name: 'All users together', points: steps.map((s) => ({ x: s.users, y: s.tokensPerSecond })) },
                  { name: 'One user', dashed: true, points: steps.map((s) => ({ x: s.users, y: s.tokensPerSecondPerUser })) },
                ]}
              />
              <LoadChart
                title="Wait for the whole answer"
                knee={knee}
                format={ms}
                curves={[50, 95, 99].map((q) => ({ name: `p${q}`, dashed: q === 50, points: steps.map((s) => ({ x: s.users, y: latencyAt(s, q as 50 | 95 | 99) })) }))}
              />
              <LoadChart
                title="Wait for the first word"
                knee={knee}
                format={ms}
                curves={[
                  { name: 'p50', dashed: true, points: steps.map((s) => ({ x: s.users, y: s.firstTokenP50Ms })) },
                  { name: 'p95', points: steps.map((s) => ({ x: s.users, y: s.firstTokenP95Ms })) },
                  { name: 'p99', points: steps.map((s) => ({ x: s.users, y: s.firstTokenP99Ms })) },
                ]}
              />
              <LoadChart title="Answers that failed, %" knee={knee} format={(v) => `${num(v, 1)}%`} curves={[{ name: 'Errors', points: steps.map((s) => ({ x: s.users, y: errorPercent(s) })) }]} />
            </div>
            <div className="overflow-x-auto rounded-lg border">
              <table className="w-full text-sm" aria-label="Steps">
                <thead>
                  <tr className="text-left text-xs text-muted-foreground">
                    {['Users', 'Answers', 'Errors', 'First word p50 / p95 / p99', 'Whole answer p50 / p95 / p99', 'Tokens a second', 'Per user', 'GPU', 'VRAM', 'Power', 'Queue'].map((h) => (
                      <th key={h} className="px-2.5 py-2 font-medium">{h}</th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {steps.map((s) => (
                    <tr key={s.users} className={cn('border-t tabular-nums', s.users === knee && 'bg-muted/50')}>
                      <th scope="row" className="px-2.5 py-1.5 text-left font-medium">
                        {s.users}
                        {s.users === knee && <Badge variant="outline" className="ms-2 font-normal">Knee</Badge>}
                        {s.stoppedEarly && <span className="block text-xs font-normal text-destructive-ink">Stopped: too many errors</span>}
                      </th>
                      <td className="px-2.5 py-1.5">{s.requests}</td>
                      <td className="px-2.5 py-1.5">
                        {s.errors}
                        {s.errors > 0 && <span className="block max-w-48 text-xs text-muted-foreground">{kindsText(s.errorKinds)}</span>}
                      </td>
                      <td className="px-2.5 py-1.5">{ms(s.firstTokenP50Ms)} / {ms(s.firstTokenP95Ms)} / {ms(s.firstTokenP99Ms)}</td>
                      <td className="px-2.5 py-1.5">{ms(s.latencyP50Ms)} / {ms(s.latencyP95Ms)} / {ms(s.latencyP99Ms)}</td>
                      <td className="px-2.5 py-1.5">{num(s.tokensPerSecond)}</td>
                      <td className="px-2.5 py-1.5">{num(s.tokensPerSecondPerUser)}</td>
                      <td className="px-2.5 py-1.5">{s.gpuBusyPercent === null ? '—' : `${num(s.gpuBusyPercent, 0)}%`}</td>
                      <td className="px-2.5 py-1.5">{s.vramMiB === null ? '—' : `${num(s.vramMiB / 1024)} GiB`}</td>
                      <td className="px-2.5 py-1.5">{s.powerWatts === null ? '—' : `${num(s.powerWatts, 0)} W`}</td>
                      <td className="px-2.5 py-1.5">{s.queueDepth ?? '—'}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <p className="text-xs text-muted-foreground">
              Asked {run.parameters.startUsers} to {run.parameters.maxUsers} users by {run.parameters.stepUsers}, {run.parameters.stepSeconds} seconds a step, think time {run.parameters.thinkSeconds} s, {run.parameters.promptSet} of about {run.parameters.promptTokens} tokens, answers up to {run.parameters.maxTokens} tokens, {run.parameters.stream ? 'streamed' : 'not streamed'}. GPU, power and queue are blank where monitoring or the engine does not say.
            </p>
          </div>
        ) : null}
      </DialogContent>
    </Dialog>
  )
}

/** Several tests side by side: the same curves, a line each, so a change (a setting, an engine, a model) shows. */
function LoadCompare({ ids }: { ids: string[] }) {
  const details = useQueries({ queries: ids.map((id) => ({ queryKey: runKey(id), queryFn: ({ signal }: { signal: AbortSignal }) => getRun(id, signal) })) })
  const loaded = details.flatMap((d) => (d.data ? [d.data] : []))
  const label = (r: LoadRunRow) => `${r.model}, ${new Date(r.startedAt).toLocaleDateString()} ${new Date(r.startedAt).toLocaleTimeString()}`
  return (
    <section aria-labelledby="load-compare-title" className="grid gap-3">
      <h2 id="load-compare-title" className="text-lg font-semibold">Compare load tests</h2>
      <div className="grid gap-4 lg:grid-cols-2">
        <LoadChart title="Compared: tokens a second" knee={null} format={(v) => num(v, 0)} curves={loaded.map((r) => ({ name: label(r), points: (r.steps ?? []).map((s) => ({ x: s.users, y: s.tokensPerSecond })) }))} />
        <LoadChart title="Compared: whole answer, p95" knee={null} format={ms} curves={loaded.map((r) => ({ name: label(r), points: (r.steps ?? []).map((s) => ({ x: s.users, y: s.latencyP95Ms })) }))} />
      </div>
      <div className="overflow-x-auto rounded-lg border">
        <table className="w-full text-sm" aria-label="Load tests compared">
          <thead>
            <tr className="text-left text-xs text-muted-foreground">
              {['Test', 'Knee, users', 'Most tokens a second', 'Limits of its knee'].map((h) => (
                <th key={h} className="px-2.5 py-2 font-medium">{h}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {loaded.map((r) => (
              <tr key={r.id} className="border-t tabular-nums">
                <th scope="row" className="px-2.5 py-1.5 text-left font-medium">{label(r)}</th>
                <td className="px-2.5 py-1.5">{r.kneeUsers ?? 'none'}</td>
                <td className="px-2.5 py-1.5">{r.peakTokensPerSecond === null ? '—' : `${num(r.peakTokensPerSecond, 0)} at ${r.peakUsers}`}</td>
                <td className="px-2.5 py-1.5">p{r.parameters.kneePercentile} ≤ {ms(r.parameters.kneeLatencyMs)}, errors ≤ {r.parameters.kneeErrorPercent}%</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  )
}
