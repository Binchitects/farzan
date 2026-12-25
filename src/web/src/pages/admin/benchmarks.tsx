// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query'
import { CheckCircle2, FlaskConical, MinusCircle, Play, RotateCcw, Square, Trash2, Upload, XCircle } from 'lucide-react'
import { useId, useRef, useState, type FormEvent } from 'react'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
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
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { money } from '@/lib/format'
import { cn } from '@/lib/utils'
import { LoadTestPanel } from './load-test'
import { QuickTestPanel } from './quick-test'

interface Benchmark {
  id: string
  key: string
  version: string
  name: string
  description: string
  license: string
  kind: 'quality' | 'guardrail'
  source: string
  tasks: number
}

interface Run {
  id: string
  benchmarkKey: string
  benchmarkVersion: string
  model: string
  judgeModel: string | null
  status: 'queued' | 'running' | 'done' | 'failed' | 'stopped' | 'limit'
  error: string | null
  maxTokens: number
  maxCost: number | null
  by: string
  createdAt: string
  total: number
  scored: number
  passed: number
  score: number | null
  criticalFailed: number
  promptTokens: number
  completionTokens: number
  cost: number
  latencyP50Ms: number | null
  latencyP95Ms: number | null
  firstTokenP95Ms: number | null
  tokensPerSecond: number | null
}

interface TaskResult {
  taskId: string
  category: string
  critical: boolean
  passed: boolean | null
  score: number | null
  answer: string
  why: string | null
  tookMs: number
  promptTokens: number
  completionTokens: number
  cost: number
}

interface RunDetail {
  run: Run
  results: TaskResult[]
}

const listKey = ['admin', 'benchmarks'] as const
const runsKey = ['admin', 'benchmarks', 'runs'] as const
const runKey = (id: string) => ['admin', 'benchmarks', 'run', id] as const
const getRun = (id: string, signal: AbortSignal) => api<RunDetail>(`/api/admin/benchmarks/runs/${id}`, { signal })

/** A run's score is out of 100. */
const percent = (v: number | null) => (v === null ? '—' : `${Math.round(v * 10) / 10}%`)
const seconds = (ms: number | null) => (ms === null ? '—' : `${(ms / 1000).toFixed(1)} s`)
const going = (r: Run) => r.status === 'queued' || r.status === 'running'
const statusText: Record<Run['status'], string> = { queued: 'Waiting', running: 'Running', done: 'Done', failed: 'Failed', stopped: 'Stopped', limit: 'Reached its limit' }
/** Going on after a limit doubles both limits: the one that stopped it would stop it again at once. */
const resumePath = (r: Run) =>
  `/api/admin/benchmarks/runs/${r.id}/resume${r.status === 'limit' ? `?maxTokens=${r.maxTokens * 2}${r.maxCost === null ? '' : `&maxCost=${r.maxCost * 2}`}` : ''}`
const sourceText = (s: string) => (s === 'builtin' ? 'Comes with Arena' : s === 'upload' ? 'Loaded here' : `Plugin ${s.replace(/^plugin:/, '')}`)

/** Admin → Benchmarks: the bundles of tasks, running them on models, and the models' results side by side and over time. */
export function BenchmarksPage() {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const benchmarks = useQuery({ queryKey: listKey, queryFn: ({ signal }) => api<Benchmark[]>('/api/admin/benchmarks', { signal }) })
  const runs = useQuery({
    queryKey: runsKey,
    queryFn: ({ signal }) => api<Run[]>('/api/admin/benchmarks/runs', { signal }),
    refetchInterval: (q) => (q.state.data?.some(going) ? 2000 : false),
  })
  const [starting, setStarting] = useState<Benchmark | null>(null)
  const [opened, setOpened] = useState<string | null>(null)
  const file = useRef<HTMLInputElement>(null)
  const refresh = () => void queryClient.invalidateQueries({ queryKey: listKey })

  const upload = useMutation({
    mutationFn: (f: File) => {
      const form = new FormData()
      form.append('file', f)
      return api<Benchmark>('/api/admin/benchmarks', { body: form })
    },
    onSuccess: (b) => {
      refresh()
      toast.success(`${b.name} ${b.version} is loaded: ${b.tasks} tasks`)
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const act = useMutation({
    mutationFn: ({ path, method }: { path: string; method: 'POST' | 'DELETE' }) => api(path, { method }),
    onSuccess: refresh,
    onError: (e) => toast.error(errorMessage(e)),
  })

  if (benchmarks.isPending || runs.isPending) return <PageSkeleton />
  if (benchmarks.error) return <QueryError error={benchmarks.error} retry={() => benchmarks.refetch()} />
  if (runs.error) return <QueryError error={runs.error} retry={() => runs.refetch()} />

  const names = new Map(benchmarks.data.map((b) => [b.key, b.name]))
  const nameOf = (r: Run) => `${names.get(r.benchmarkKey) ?? r.benchmarkKey} ${r.benchmarkVersion}`

  return (
    <>
      <PageHeader
        title="Benchmarks"
        description="Sets of tasks with a rule for each answer: run one on your models to see what each gets right, how fast, and at what cost. A load test asks a model as more and more users at once; a quick test is one short check."
        actions={
          <>
            <input
              ref={file}
              type="file"
              accept=".yaml,.yml,.zip"
              className="sr-only"
              aria-label="A benchmark's file"
              tabIndex={-1}
              onChange={(e) => {
                const f = e.target.files?.[0]
                if (f) upload.mutate(f)
                e.target.value = ''
              }}
            />
            <Button onClick={() => file.current?.click()} disabled={upload.isPending}>
              <Upload /> Load a benchmark
            </Button>
          </>
        }
      />

      <Tabs defaultValue="benchmarks">
        <TabsList aria-label="Kind of benchmark">
          <TabsTrigger value="benchmarks">Task benchmarks</TabsTrigger>
          <TabsTrigger value="load">Load test</TabsTrigger>
          <TabsTrigger value="quick">Quick test</TabsTrigger>
        </TabsList>
        <TabsContent value="benchmarks">
      <ul className="grid gap-3 lg:grid-cols-2" aria-label="Benchmarks">
        {benchmarks.data.map((b) => (
          <li key={b.id}>
            <Card className="h-full">
              <CardHeader>
                <CardTitle className="flex min-w-0 flex-wrap items-center gap-2 text-base">
                  <span className="truncate">{b.name}</span>
                  <Badge variant="outline" className="font-normal">{b.version}</Badge>
                  {b.kind === 'guardrail' && <Badge variant="outline" className="font-normal">Guardrail</Badge>}
                </CardTitle>
                <CardDescription>
                  {b.tasks} {b.tasks === 1 ? 'task' : 'tasks'} · {sourceText(b.source)} · {b.license}
                </CardDescription>
              </CardHeader>
              <CardContent className="grid gap-3 text-sm">
                {b.description && <p className="text-muted-foreground">{b.description}</p>}
                <div className="flex flex-wrap gap-2">
                  <Button size="sm" onClick={() => setStarting(b)}>
                    <Play /> Run
                  </Button>
                  {b.source === 'upload' && (
                    <Button
                      size="sm"
                      variant="outline"
                      onClick={async () => {
                        if (await confirm({ title: `Remove ${b.name} ${b.version}?`, description: 'Its past runs and their results stay.', confirm: 'Remove', destructive: true }))
                          act.mutate({ path: `/api/admin/benchmarks/${b.id}`, method: 'DELETE' })
                      }}
                    >
                      <Trash2 /> Remove
                    </Button>
                  )}
                </div>
              </CardContent>
            </Card>
          </li>
        ))}
      </ul>

      <section aria-labelledby="runs-title" className="mt-8 grid gap-2">
        <h2 id="runs-title" className="text-lg font-semibold">Runs</h2>
        {runs.data.length === 0 ? (
          <EmptyState icon={FlaskConical} title="Nothing run yet">
            Press <strong>Run</strong> on a benchmark and choose the models.
          </EmptyState>
        ) : (
          <div className="overflow-x-auto rounded-lg border">
            <table className="w-full text-sm" aria-label="Runs">
              <thead>
                <tr className="text-left text-xs text-muted-foreground">
                  {['Started', 'Benchmark', 'Model', 'State', 'Score', 'Passed', 'Time, p95', 'Tokens a second', 'Tokens', 'Cost', ''].map((h, i) => (
                    <th key={h || i} className="px-2.5 py-2 font-medium">{h || <span className="sr-only">Actions</span>}</th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {runs.data.map((r) => (
                  <tr key={r.id} className="border-t tabular-nums">
                    <td className="px-2.5 py-1.5 whitespace-nowrap">{new Date(r.createdAt).toLocaleString()}</td>
                    <td className="px-2.5 py-1.5">{nameOf(r)}</td>
                    <td className="px-2.5 py-1.5 font-medium">{r.model}</td>
                    <td className="px-2.5 py-1.5">
                      <span className={cn(r.status === 'failed' && 'text-destructive-ink', r.status === 'limit' && 'text-warning-ink')}>{statusText[r.status]}</span>
                      {r.status === 'running' && ` ${r.scored}/${r.total}`}
                      {r.error && <span className="block max-w-xs text-xs text-muted-foreground">{r.error}</span>}
                    </td>
                    <td className="px-2.5 py-1.5">
                      {percent(r.score)}
                      {r.criticalFailed > 0 && <span className="block text-xs text-destructive-ink">{r.criticalFailed} critical failed</span>}
                    </td>
                    <td className="px-2.5 py-1.5">{r.passed}/{r.total}</td>
                    <td className="px-2.5 py-1.5">{seconds(r.latencyP95Ms)}</td>
                    <td className="px-2.5 py-1.5">{r.tokensPerSecond === null ? '—' : Math.round(r.tokensPerSecond)}</td>
                    <td className="px-2.5 py-1.5">{(r.promptTokens + r.completionTokens).toLocaleString()}</td>
                    <td className="px-2.5 py-1.5">{money(r.cost)}</td>
                    <td className="px-2.5 py-1.5">
                      <div className="flex justify-end gap-1">
                        <Button size="sm" variant="outline" onClick={() => setOpened(r.id)}>Details</Button>
                        {going(r) ? (
                          <Button size="icon-sm" variant="ghost" aria-label={`Stop ${r.model}`} onClick={() => act.mutate({ path: `/api/admin/benchmarks/runs/${r.id}/stop`, method: 'POST' })}>
                            <Square />
                          </Button>
                        ) : (
                          <>
                            {(r.status !== 'done' || r.scored < r.total) && (
                              <Button
                                size="icon-sm"
                                variant="ghost"
                                aria-label={`Go on with ${r.model}`}
                                title={r.status === 'limit' ? 'Go on, with twice the limits' : 'Go on'}
                                onClick={() => act.mutate({ path: resumePath(r), method: 'POST' })}
                              >
                                <RotateCcw />
                              </Button>
                            )}
                            <Button
                              size="icon-sm"
                              variant="ghost"
                              aria-label={`Delete the run of ${r.model}`}
                              onClick={async () => {
                                if (await confirm({ title: 'Delete this run?', description: `${nameOf(r)} on ${r.model}, and its answers.`, confirm: 'Delete', destructive: true }))
                                  act.mutate({ path: `/api/admin/benchmarks/runs/${r.id}`, method: 'DELETE' })
                              }}
                            >
                              <Trash2 />
                            </Button>
                          </>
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

      <Comparison runs={runs.data} names={names} />
        </TabsContent>
        <TabsContent value="load">
          <LoadTestPanel />
        </TabsContent>
        <TabsContent value="quick">
          <QuickTestPanel />
        </TabsContent>
      </Tabs>

      {starting && <StartDialog benchmark={starting} onClose={() => setStarting(null)} onStarted={refresh} />}
      {opened && <RunDialog id={opened} title={runs.data.find((r) => r.id === opened)} onClose={() => setOpened(null)} />}
    </>
  )
}

function StartDialog({ benchmark, onClose, onStarted }: { benchmark: Benchmark; onClose: () => void; onStarted: () => void }) {
  const judgeId = useId()
  const models = useQuery({
    queryKey: ['admin', 'models'],
    queryFn: ({ signal }) => api<{ models: { name: string; mode: string }[] }>('/api/admin/models', { signal }),
  })
  const detail = useQuery({
    queryKey: ['admin', 'benchmarks', 'content', benchmark.id],
    queryFn: ({ signal }) => api<{ content: { scorer: string }[] }>(`/api/admin/benchmarks/${benchmark.id}`, { signal }),
  })
  const [chosen, setChosen] = useState<string[]>([])
  const [judge, setJudge] = useState('')
  const [maxTokens, setMaxTokens] = useState('2000000')
  const [maxCost, setMaxCost] = useState('')
  const [atOnce, setAtOnce] = useState('1')
  const judged = detail.data?.content.some((t) => t.scorer === 'judge') ?? false
  const chat = (models.data?.models ?? []).filter((m) => m.mode === 'chat').map((m) => m.name)
  const start = useMutation({
    mutationFn: () =>
      api('/api/admin/benchmarks/runs', {
        body: {
          benchmark: benchmark.id,
          models: chosen,
          judge: judged ? judge : null,
          maxTokens: Number(maxTokens) || null,
          maxCost: Number(maxCost) || null,
          concurrency: Number(atOnce) || 1,
        },
      }),
    onSuccess: () => {
      onStarted()
      onClose()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const submit = (e: FormEvent) => {
    e.preventDefault()
    start.mutate()
  }
  return (
    <Dialog open onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="grid-cols-[minmax(0,1fr)] sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>Run {benchmark.name}</DialogTitle>
          <DialogDescription>Each model answers every task through the gateway, one run after another. The requests count to you, and are not counted as your use of Arena.</DialogDescription>
        </DialogHeader>
        <form className="grid gap-4" onSubmit={submit}>
          <fieldset className="grid max-h-52 gap-1.5 overflow-y-auto">
            <legend className="mb-1.5 text-sm font-medium">Models</legend>
            {chat.map((m) => (
              <label key={m} className="flex items-center gap-2 text-sm">
                <Checkbox checked={chosen.includes(m)} onCheckedChange={(on) => setChosen((c) => (on === true ? [...c, m] : c.filter((x) => x !== m)))} />
                {m}
              </label>
            ))}
            {models.data && chat.length === 0 && <span className="text-sm text-muted-foreground">There is no chat model.</span>}
          </fieldset>
          {judged && (
            <div className="grid gap-1.5">
              <span id={judgeId} className="text-sm font-medium">Judge</span>
              <Select value={judge} onValueChange={setJudge}>
                <SelectTrigger aria-labelledby={judgeId}>
                  <SelectValue placeholder="The model that grades" />
                </SelectTrigger>
                <SelectContent>
                  {chat.map((m) => (
                    <SelectItem key={m} value={m}>{m}</SelectItem>
                  ))}
                </SelectContent>
              </Select>
              <p className="text-xs text-muted-foreground">Some tasks are graded by a model. Choose a strong one, and use the same one for runs you compare.</p>
            </div>
          )}
          <div className="grid gap-3 sm:grid-cols-3">
            <Field label="Most tokens a model">
              <Input type="number" min={1} value={maxTokens} onChange={(e) => setMaxTokens(e.target.value)} />
            </Field>
            <Field label="Most cost a model, $">
              <Input type="number" min={0} step="any" value={maxCost} placeholder="No limit" onChange={(e) => setMaxCost(e.target.value)} />
            </Field>
            <Field label="Tasks at once">
              <Input type="number" min={1} max={32} value={atOnce} onChange={(e) => setAtOnce(e.target.value)} />
            </Field>
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={onClose}>Cancel</Button>
            <Button type="submit" disabled={chosen.length === 0 || (judged && !judge) || start.isPending || detail.isPending}>Start</Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

function Mark({ result }: { result: TaskResult | undefined }) {
  if (!result || result.passed === null) return <MinusCircle className="size-4 text-muted-foreground" aria-label="no verdict" />
  return result.passed ? <CheckCircle2 className="size-4 text-success-ink" aria-label="passed" /> : <XCircle className="size-4 text-destructive-ink" aria-label="failed" />
}

function RunDialog({ id, title, onClose }: { id: string; title: Run | undefined; onClose: () => void }) {
  const detail = useQuery({
    queryKey: runKey(id),
    queryFn: ({ signal }) => getRun(id, signal),
    refetchInterval: (q) => (q.state.data && going(q.state.data.run) ? 2000 : false),
  })
  const run = detail.data?.run ?? title
  return (
    <Dialog open onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="grid-cols-[minmax(0,1fr)] sm:max-w-3xl">
        <DialogHeader>
          <DialogTitle>{run ? `${run.benchmarkKey} ${run.benchmarkVersion} on ${run.model}` : 'Run'}</DialogTitle>
          <DialogDescription>
            {run &&
              `${statusText[run.status]} · started by ${run.by}${run.judgeModel ? ` · judged by ${run.judgeModel}` : ''} · first token, p95: ${seconds(run.firstTokenP95Ms)} · time, middle: ${seconds(run.latencyP50Ms)}`}
          </DialogDescription>
        </DialogHeader>
        {detail.error ? (
          <QueryError error={detail.error} retry={() => detail.refetch()} />
        ) : (
          <ul className="grid max-h-[60vh] gap-1 overflow-y-auto text-sm" aria-label="Tasks">
            {detail.data?.results.map((t) => (
              <li key={t.taskId} className="grid gap-0.5 rounded-md border px-2.5 py-1.5">
                <span className="flex items-center gap-2">
                  <Mark result={t} />
                  <span className="flex-1 font-medium">
                    {t.taskId}
                    {t.critical && <Badge variant="outline" className="ms-2 font-normal">Critical</Badge>}
                  </span>
                  <span className="text-xs tabular-nums text-muted-foreground">
                    {t.category && `${t.category} · `}
                    {seconds(t.tookMs)} · {t.promptTokens + t.completionTokens} tokens
                  </span>
                </span>
                {t.why && <span className="text-xs text-muted-foreground">{t.why}</span>}
                <details className="text-xs text-muted-foreground">
                  <summary className="cursor-pointer">The answer</summary>
                  <pre className="mt-1 max-h-40 overflow-auto whitespace-pre-wrap [overflow-wrap:anywhere]">{t.answer}</pre>
                </details>
              </li>
            ))}
          </ul>
        )}
      </DialogContent>
    </Dialog>
  )
}

/** A benchmark's finished runs: each model's latest side by side, task by task, with its earlier scores. */
function Comparison({ runs, names }: { runs: Run[]; names: Map<string, string> }) {
  const labelId = useId()
  const done = runs.filter((r) => r.score !== null && !going(r))
  const keys = [...new Set(done.map((r) => r.benchmarkKey))]
  const [picked, setPicked] = useState('')
  const key = keys.includes(picked) ? picked : keys[0]
  const ofKey = done.filter((r) => r.benchmarkKey === key)
  // Only one version's runs are compared: another version's tasks are not the same tasks.
  const version = ofKey[0]?.benchmarkVersion
  const same = ofKey.filter((r) => r.benchmarkVersion === version)
  // The runs come newest first, so a model's first is its latest.
  const latest = [...new Set(same.map((r) => r.model))].map((m) => same.find((r) => r.model === m)!).sort((a, b) => b.score! - a.score!)
  const details = useQueries({ queries: latest.map((r) => ({ queryKey: runKey(r.id), queryFn: ({ signal }: { signal: AbortSignal }) => getRun(r.id, signal) })) })
  if (!key) return null
  const results = details.map((d) => new Map(d.data?.results.map((t) => [t.taskId, t])))
  const tasks = [...new Set(details.flatMap((d) => d.data?.results.map((t) => t.taskId) ?? []))]
  return (
    <section aria-labelledby="compare-title" className="mt-8 grid gap-3">
      <div className="flex flex-wrap items-center gap-3">
        <h2 id="compare-title" className="text-lg font-semibold">Compare</h2>
        <span id={labelId} className="sr-only">Benchmark to compare</span>
        <Select value={key} onValueChange={setPicked}>
          <SelectTrigger aria-labelledby={labelId} size="sm">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {keys.map((k) => (
              <SelectItem key={k} value={k}>{names.get(k) ?? k}</SelectItem>
            ))}
          </SelectContent>
        </Select>
        <span className="text-sm text-muted-foreground">Version {version}: each model's latest run.</span>
      </div>
      <ul className="grid gap-1.5" aria-label="Models compared">
        {latest.map((r) => {
          const earlier = same.filter((x) => x.model === r.model && x.id !== r.id).slice(0, 6)
          return (
            <li key={r.id} className="grid gap-1 rounded-md border px-2.5 py-2 text-sm sm:grid-cols-[minmax(0,14rem)_minmax(0,1fr)_4rem] sm:items-center sm:gap-3">
              <span className="truncate font-medium">{r.model}</span>
              <span className="h-2 overflow-hidden rounded-full bg-muted" aria-hidden="true">
                <span className="block h-full bg-primary" style={{ width: `${r.score}%` }} />
              </span>
              <span className="text-right tabular-nums">{percent(r.score)}</span>
              {earlier.length > 0 && (
                <span className="text-xs text-muted-foreground sm:col-span-3">
                  Before: {earlier.map((x) => `${percent(x.score)} on ${new Date(x.createdAt).toLocaleDateString()}`).join(' · ')}
                </span>
              )}
            </li>
          )
        })}
      </ul>
      {tasks.length > 0 && (
        <div className="max-h-[60vh] overflow-auto rounded-lg border">
          <table className="w-full text-sm" aria-label="Task by task">
            <thead>
              <tr className="text-left text-xs text-muted-foreground">
                <th className="px-2.5 py-2 font-medium">Task</th>
                {latest.map((r) => (
                  <th key={r.id} className="px-2.5 py-2 font-medium">{r.model}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {tasks.map((t) => (
                <tr key={t} className="border-t">
                  <th scope="row" className="px-2.5 py-1.5 text-left font-normal">{t}</th>
                  {latest.map((r, i) => (
                    <td key={r.id} className="px-2.5 py-1.5">
                      <Mark result={results[i].get(t)} />
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  )
}
