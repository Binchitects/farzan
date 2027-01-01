// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { DataTable, type ColumnDef } from '@/components/ui/data-table'
import { Label } from '@/components/ui/label'
import { Switch } from '@/components/ui/switch'
import { toast } from '@/components/ui/toaster'
import { api, ApiError, errorMessage } from '@/lib/api'
import { Commits } from './code-review/change-report'

interface Metric {
  metric: string
  window: number
  value: number
  at: string
  /** The server makes no metric without one. */
  basis: { text: string; evidence: number; commits: string[]; judgements: { name: string; score: number; why: string; commits: string[]; run: string }[] }
}

interface Rule {
  /** The metric, or the start of it where each has a name of its own ("knowledge:"). */
  metric: string
  name: string
  unit: string
  rule: string
}

interface Person {
  id: string
  name: string
  metrics: Metric[]
}

interface Everyone {
  window: number
  windows: number[]
  rules: Rule[]
  people: Person[]
}

const metricsKey = ['code-metrics'] as const
/** Read once and kept: each reading of other people's metrics is in the audit log. */
const everyoneQuery = (window: number) => ({
  queryKey: [...metricsKey, 'everyone', window] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<Everyone>(`/api/arena/people/metrics?window=${window}`, { signal }),
  staleTime: 5 * 60_000,
  retry: false,
  refetchOnWindowFocus: false,
})

const windowText = (days: number) => (days === 365 ? 'A year' : `${days} days`)
const of = (p: Person, metric: string) => p.metrics.find((m) => m.metric === metric)
const kind = (p: Person, start: string) => p.metrics.filter((m) => m.metric.startsWith(start)).sort((a, b) => b.value - a.value || a.metric.localeCompare(b.metric))
const nameOf = (m: Metric) => m.metric.slice(m.metric.indexOf(':') + 1)
const one: Record<string, string> = { commits: 'commit', reviews: 'review', fixes: 'fix', days: 'day' }
const shown = (m: Metric, unit: string) => (unit === '%' ? `${Math.round(m.value)}%` : unit === '1 to 5' ? `${m.value.toFixed(1)} of 5` : `${m.value} ${m.value === 1 ? one[unit] : unit}`)
const ruleOf = (rules: Rule[], metric: string) => rules.find((r) => (r.metric.endsWith(':') ? metric.startsWith(r.metric) : r.metric === metric))

function WindowChoice({ value, windows, onChange }: { value: number; windows: number[]; onChange: (v: number) => void }) {
  return <Segmented label="Over" value={String(value)} onChange={(v) => onChange(Number(v))} options={windows.map((w) => ({ value: String(w), label: windowText(w) }))} />
}

/** A person's metrics, each with what it rests on and the rule it follows. */
export function MetricList({ metrics, rules, label }: { metrics: Metric[]; rules: Rule[]; label: string }) {
  const order = (m: Metric) => rules.findIndex((r) => ruleOf([r], m.metric))
  return (
    <ul className="grid gap-2 text-sm" aria-label={label}>
      {[...metrics].sort((a, b) => order(a) - order(b) || b.value - a.value).map((m) => {
        const rule = ruleOf(rules, m.metric)
        return (
          <li key={m.metric} className="grid gap-0.5">
            <div className="flex items-baseline justify-between gap-2">
              <span className="font-medium" title={rule?.rule}>
                {rule?.metric.endsWith(':') ? `${rule.name}: ${nameOf(m)}` : (rule?.name ?? m.metric)}
              </span>
              <span className="tabular-nums">{rule ? shown(m, rule.unit) : m.value}</span>
            </div>
            <p className="text-xs text-muted-foreground">
              {m.basis.text}. <Commits ids={m.basis.commits} />
            </p>
            {m.basis.judgements.length > 0 && (
              <details className="text-xs text-muted-foreground">
                <summary className="cursor-pointer">{m.basis.judgements.length === 1 ? 'The judgement' : `The ${m.basis.judgements.length} judgements`}</summary>
                <ul className="mt-1 grid gap-1 pl-3">
                  {m.basis.judgements.map((j) => (
                    <li key={`${j.run}${j.name}${j.commits.join()}`}>
                      {j.name} {j.score}: {j.why} <Commits ids={j.commits} />
                    </li>
                  ))}
                </ul>
              </details>
            )}
          </li>
        )
      })}
    </ul>
  )
}

function Rules({ rules }: { rules: Rule[] }) {
  return (
    <details className="text-sm">
      <summary className="cursor-pointer font-medium">How each is worked out</summary>
      <dl className="mt-2 grid gap-2">
        {rules.map((r) => (
          <div key={r.metric}>
            <dt className="font-medium">
              {r.name} <span className="font-normal text-muted-foreground">({r.unit})</span>
            </dt>
            <dd className="text-muted-foreground">{r.rule}</dd>
          </div>
        ))}
      </dl>
    </details>
  )
}

const value = (metric: string) => (p: Person) => of(p, metric)?.value ?? -1
/** A number with its basis on it; nothing measured is a dash, never a zero. */
const cell = (metric: string, text: (m: Metric) => string) =>
  function MetricCell({ row: { original: p } }: { row: { original: Person } }) {
    const m = of(p, metric)
    return m ? <span title={m.basis.text}>{text(m)}</span> : <span className="text-muted-foreground">–</span>
  }
const names = (start: string) =>
  function MetricNames({ row: { original: p } }: { row: { original: Person } }) {
    return (
      <span className="flex flex-wrap gap-1">
        {kind(p, start).slice(0, 2).map((m) => (
          <Badge key={m.metric} variant="outline" title={m.basis.text}>{nameOf(m)}</Badge>
        ))}
      </span>
    )
  }

const right = { className: 'text-right tabular-nums' }
const columns: ColumnDef<Person>[] = [
  { id: 'name', header: 'Person', accessorKey: 'name', meta: { className: 'font-medium' } },
  { id: 'programming', header: 'Programming, of 5', accessorFn: value('programming'), cell: cell('programming', (m) => m.value.toFixed(1)), meta: right },
  { id: 'knowledge', header: 'Knows', accessorFn: (p) => kind(p, 'knowledge:').map(nameOf).join(' '), cell: names('knowledge:') },
  { id: 'languages', header: 'Languages', accessorFn: (p) => kind(p, 'language:').map(nameOf).join(' '), cell: names('language:') },
  { id: 'parts', header: 'Works in', accessorFn: (p) => kind(p, 'area:').map(nameOf).join(' '), cell: names('area:') },
  { id: 'tests', header: 'With tests', accessorFn: value('tests'), cell: cell('tests', (m) => `${Math.round(m.value)}%`), meta: right },
  { id: 'arena', header: 'Days with Code Arena', accessorFn: value('code-arena'), cell: cell('code-arena', (m) => String(m.value)), meta: right },
]

/** The leaderboard's people by their code, for reviews admins: in order of their names, not of a number. */
export function PeopleByCode() {
  const [window, setWindow] = useState(90)
  const q = useQuery(everyoneQuery(window))
  // Turned off here: there is nothing to say on the leaderboard.
  if (q.error instanceof ApiError && q.error.http === 403) return null
  return (
    <Card className="mt-6">
      <CardHeader>
        <CardTitle>People by their code</CardTitle>
        <CardDescription>
          From change reports reviews admins ran, and from the use of Code Arena. Programming and knowledge are a model&apos;s judgement of changes, not of the person, and nobody has checked it against people&apos;s own: use it to find whom to ask, not to rate anyone. Only reviews admins see
          this, each reading is in the audit log, and each person can turn theirs off.
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        <WindowChoice value={window} windows={q.data?.windows ?? [30, 90, 365]} onChange={setWindow} />
        {q.error ? (
          <QueryError error={q.error} retry={() => q.refetch()} />
        ) : (
          q.data && (
            <>
              <DataTable columns={columns} data={q.data.people} noun="people" label="People by their code" compact getRowId={(p) => p.id} initialSorting={[{ id: 'name', desc: false }]} empty="Nobody is measured in this time. Run a change report under Code review." />
              {q.data.people.map((p) => (
                <details key={p.id} className="text-sm">
                  <summary className="cursor-pointer font-medium">{p.name}: what each number rests on</summary>
                  <div className="mt-2 border-s ps-4">
                    <MetricList metrics={p.metrics} rules={q.data.rules} label={`${p.name}'s metrics`} />
                  </div>
                </details>
              ))}
              <Rules rules={q.data.rules} />
            </>
          )
        )}
      </CardContent>
    </Card>
  )
}

interface Shared {
  name: string
  kind: string
  people: { name: string; metric: Metric }[]
}

/** The company's side of it, on the scorecard: what is known here, by how many, and what one person alone holds. */
export function CodeKnowledge() {
  const [window, setWindow] = useState(365)
  const q = useQuery(everyoneQuery(window))
  if (q.error instanceof ApiError && q.error.http === 403) return null
  if (q.error) return <QueryError error={q.error} retry={() => q.refetch()} />
  if (!q.data) return null
  const held = new Map<string, Shared>()
  for (const p of q.data.people) {
    for (const m of p.metrics) {
      const k = m.metric.startsWith('knowledge:') ? 'Knowledge' : m.metric.startsWith('language:') ? 'Language' : m.metric.startsWith('area:') ? 'Part' : null
      if (!k) continue
      const s = held.get(m.metric) ?? { name: nameOf(m), kind: k, people: [] }
      s.people.push({ name: p.name, metric: m })
      held.set(m.metric, s)
    }
  }
  const columnsHere: ColumnDef<Shared>[] = [
    { id: 'name', header: 'What', accessorKey: 'name', meta: { className: 'font-medium' } },
    { id: 'kind', header: 'Kind', accessorKey: 'kind' },
    { id: 'count', header: 'People', accessorFn: (s) => s.people.length, meta: right },
    {
      id: 'who',
      header: 'Who',
      accessorFn: (s) => s.people.map((x) => x.name).join(', '),
      cell: ({ row: { original: s } }) => (
        <span className="flex flex-wrap items-center gap-1">
          {[...s.people].sort((a, b) => b.metric.value - a.metric.value).map((x) => (
            <Badge key={x.name} variant="outline" title={x.metric.basis.text}>{x.name}</Badge>
          ))}
          {s.people.length === 1 && <span className="text-xs text-muted-foreground">alone</span>}
        </span>
      ),
    },
  ]
  return (
    <Card>
      <CardHeader>
        <CardTitle>Who knows the code</CardTitle>
        <CardDescription>
          What people&apos;s changes show they work in and know, from change reports: what one person alone holds is a risk to share out. It is no KPI and moves no score here. Someone not shown has not been measured, or turned it off. <Link to="/leaderboard" className="font-medium text-foreground underline-offset-2 hover:underline">Each person&apos;s numbers</Link>
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        <WindowChoice value={window} windows={q.data.windows} onChange={setWindow} />
        <DataTable columns={columnsHere} data={[...held.values()]} noun="rows" label="Who knows the code" compact pageSize={25} getRowId={(s) => `${s.kind}:${s.name}`} initialSorting={[{ id: 'count', desc: false }]} empty="Nothing is measured in this time. Run a change report under Code review." />
      </CardContent>
    </Card>
  )
}

interface Mine {
  available: boolean
  on: boolean
  restricted: boolean
  windows: number[]
  rules: Rule[]
  metrics: Metric[]
}

/** A person's own code metrics, and the switch that turns them off. */
export function YourCodeMetrics() {
  const queryClient = useQueryClient()
  const [window, setWindow] = useState(90)
  const q = useQuery({ queryKey: [...metricsKey, 'mine'], queryFn: ({ signal }) => api<Mine>('/api/account/code-metrics', { signal }), retry: false })
  const turn = useMutation({
    mutationFn: (on: boolean) => api('/api/account/code-metrics', { method: 'PUT', body: { on } }),
    onSuccess: (_, on) => {
      void queryClient.invalidateQueries({ queryKey: metricsKey })
      toast.success(on ? 'Your changes may be judged and measured' : 'Your code metrics are gone')
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const d = q.data
  if (!d?.available) return null
  const here = d.metrics.filter((m) => m.window === window)
  return (
    <Card id="code-metrics">
      <CardHeader>
        <CardTitle>Your code metrics</CardTitle>
        <CardDescription>
          From the change reports reviews admins run on repositories you commit to with your address here, the reviews and fixes you ask for, and the days you use Code Arena. Reviews admins see them, and each reading is in the audit log. Programming and knowledge are a model&apos;s judgement of your
          changes, not of you.
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        {d.restricted ? (
          <p className="text-sm text-muted-foreground">You are not measured: processing of your data is restricted.</p>
        ) : (
          <>
            <div className="flex items-center gap-2">
              <Switch id="code-metrics-on" checked={d.on} disabled={turn.isPending} onCheckedChange={(on) => turn.mutate(on)} />
              <Label htmlFor="code-metrics-on">Judge and measure my changes</Label>
            </div>
            <p className="text-xs text-muted-foreground">Off: these numbers go at once, and change reports, older ones too, show no judgement of your changes. What you committed stays in them, as in the repository.</p>
            {d.on && (
              <>
                <WindowChoice value={window} windows={d.windows} onChange={setWindow} />
                {here.length > 0 ? <MetricList metrics={here} rules={d.rules} label="Your code metrics" /> : <p className="text-sm text-muted-foreground">Nothing is measured in this time.</p>}
                <Rules rules={d.rules} />
              </>
            )}
          </>
        )}
      </CardContent>
    </Card>
  )
}
