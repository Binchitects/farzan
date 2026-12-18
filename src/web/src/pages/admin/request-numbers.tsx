// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Download } from 'lucide-react'
import { QueryError } from '@/components/app/query-state'
import { Skeleton } from '@/components/ui/skeleton'
import { api } from '@/lib/api'

export interface LogCount {
  name: string
  requests: number
  input: number
  cached: number
  output: number
  cost: number
}

export interface LogNumbers {
  from: string
  to: string
  requests: number
  people: number
  input: number
  cached: number
  output: number
  cost: number
  models: LogCount[]
  persons: LogCount[]
  days: { day: string; requests: number; tokens: number; cost: number }[]
  safeguards: { detector: string; outcome: string; count: number }[]
  blocked: number
  injectionAttempts: number
  /** How requests got their project, or why they have none (the project judge's reading). */
  fits?: { project: string; how: string; requests: number; cost: number }[] | null
}

/** The plan, as the numbers are narrowed by it: in a project, or not and why. */
const PLAN: Record<string, string> = {
  all: 'Any',
  'in-project': 'In a project',
  inferred: 'Put in a project by the judge',
  unrelated: 'Not project related',
  unjudged: 'Not judged (words not kept)',
  'no-project': 'Of people in no project',
  unread: 'Not read yet',
}

/** The filters the numbers follow: the ledger has no words, tags or tools. */
export interface NumbersFilters {
  person: string
  model: string
  source: string
  verdict: string
  run: string
}

const money = (v: number) => (v > 0 && v < 0.01 ? `$${v.toFixed(4)}` : `$${v.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`)
const n = (v: number) => v.toLocaleString()

/**
 * Admin → Request log → Numbers: every request the person, model, place and time chosen match, counted from the ledger (what
 * usage and accounting count, never only the lines a model reads): tokens in, cached and out, cost, by model and person,
 * and what the safeguards did. Saved as PDF, Excel or CSV. Each look is audited.
 */
export function PromptNumbers({ filters, query }: { filters: NumbersFilters; query: URLSearchParams }) {
  const [plan, setPlan] = useState('all')
  const p = new URLSearchParams(query)
  if (plan !== 'all') p.set('fit', plan)
  if (filters.person) p.set('person', filters.person)
  if (filters.model) p.set('model', filters.model)
  if (filters.source !== 'all') p.set('source', filters.source)
  if (filters.run) p.set('run', filters.run)
  const numbers = useQuery({
    queryKey: ['admin', 'requests', 'numbers', p.toString()],
    queryFn: ({ signal }) => api<LogNumbers>(`/api/admin/requests/numbers?${p}`, { signal }),
  })
  if (numbers.isPending) return <Skeleton className="h-40" />
  if (numbers.error) return <QueryError error={numbers.error} retry={() => numbers.refetch()} />
  const d = numbers.data
  const figures: [string, string, string][] = [
    ['Requests', n(d.requests), `${n(d.people)} people`],
    ['Tokens in', n(d.input), `${n(d.cached)} cached`],
    ['Tokens out', n(d.output), ''],
    ['Cost', money(d.cost), ''],
    ['Blocked', n(d.blocked), 'by the safeguards'],
    ['Injection signs', n(d.injectionAttempts), 'found'],
  ]
  return (
    <div className="grid gap-5">
      <p className="text-sm text-muted-foreground">
        Every request of {filters.person || 'everyone'}
        {filters.model ? ` on ${filters.model}` : ''}
        {filters.source !== 'all' ? ` in the ${filters.source === 'api' ? 'API' : 'chat'}` : ''}, {new Date(d.from).toLocaleDateString()} to {new Date(d.to).toLocaleDateString()}.
        Words, tags and tools are not in the ledger: these numbers do not follow those filters.
      </p>
      <Field label="Plan" className="w-64">
        <Select value={plan} onValueChange={setPlan}>
          <SelectTrigger aria-label="Plan">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {Object.entries(PLAN).map(([v, label]) => (
              <SelectItem key={v} value={v}>
                {label}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </Field>
      <dl className="grid gap-3 sm:grid-cols-3 lg:grid-cols-6">
        {figures.map(([label, value, note]) => (
          <div key={label} className="rounded-lg border bg-card p-3">
            <dt className="text-sm text-muted-foreground">{label}</dt>
            <dd className="text-2xl font-bold tabular-nums">{value}</dd>
            {note && <dd className="text-xs text-muted-foreground">{note}</dd>}
          </div>
        ))}
      </dl>
      <div className="flex flex-wrap gap-2">
        {(['pdf', 'xlsx', 'csv'] as const).map((f) => (
          <a key={f} className="inline-flex items-center gap-1 rounded-md border px-2.5 py-1 text-sm hover:bg-muted" href={`/api/admin/requests/numbers/file?${p}&format=${f}`} download>
            <Download className="size-4" aria-hidden /> {f === 'xlsx' ? 'Excel' : f.toUpperCase()}
          </a>
        ))}
      </div>
      <Counts title="By model" first="Model" rows={d.models} />
      <Counts title="By person" first="Person" rows={d.persons} />
      {d.fits && d.fits.length > 0 && (
        <table className="w-full text-sm" aria-label="Projects">
          <caption className="mb-1 text-left font-medium">Projects: how each request got its own, or why it has none</caption>
          <thead>
            <tr className="text-left text-muted-foreground">
              <th className="py-1">Project</th>
              <th>How</th>
              <th className="text-right">Requests</th>
              <th className="text-right">Cost</th>
            </tr>
          </thead>
          <tbody>
            {d.fits.map((x) => (
              <tr key={`${x.project}-${x.how}`} className="border-t">
                <td className="py-1">{x.project}</td>
                <td>{x.how}</td>
                <td className="text-right tabular-nums">{n(x.requests)}</td>
                <td className="text-right tabular-nums">{money(x.cost)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {d.safeguards.length > 0 && (
        <table className="w-full text-sm" aria-label="What the safeguards did">
          <caption className="mb-1 text-left font-medium">What the safeguards did</caption>
          <thead>
            <tr className="text-left text-muted-foreground">
              <th className="py-1">Detector</th>
              <th>Outcome</th>
              <th className="text-right">Times</th>
            </tr>
          </thead>
          <tbody>
            {d.safeguards.map((s) => (
              <tr key={`${s.detector}-${s.outcome}`} className="border-t">
                <td className="py-1">{s.detector}</td>
                <td>{s.outcome}</td>
                <td className="text-right tabular-nums">{n(s.count)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  )
}

function Counts({ title, first, rows }: { title: string; first: string; rows: LogCount[] }) {
  return (
    <table className="w-full text-sm" aria-label={title}>
      <caption className="mb-1 text-left font-medium">{title}</caption>
      <thead>
        <tr className="text-left text-muted-foreground">
          <th className="py-1">{first}</th>
          <th className="text-right">Requests</th>
          <th className="text-right">Tokens in</th>
          <th className="text-right">Cached</th>
          <th className="text-right">Tokens out</th>
          <th className="text-right">Cost</th>
        </tr>
      </thead>
      <tbody>
        {rows.map((r) => (
          <tr key={r.name} className="border-t">
            <td className="py-1">{r.name}</td>
            <td className="text-right tabular-nums">{n(r.requests)}</td>
            <td className="text-right tabular-nums">{n(r.input)}</td>
            <td className="text-right tabular-nums">{n(r.cached)}</td>
            <td className="text-right tabular-nums">{n(r.output)}</td>
            <td className="text-right tabular-nums">{money(r.cost)}</td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}
