// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery, useQuery } from '@tanstack/react-query'
import { Coins, Hash, MessageSquareText, TextCursorInput } from 'lucide-react'
import { useId, useState, type FormEvent } from 'react'
import { Link } from 'react-router'
import { QueryError } from '@/components/app/query-state'
import { Stat, StatGrid } from '@/components/app/stat'
import { TimeWindow } from '@/components/app/time-window'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Skeleton } from '@/components/ui/skeleton'
import { api } from '@/lib/api'
import { formatValue, money, when } from '@/lib/format'
import { sourceKinds, useStatuses, type ModelUseData, type ModelUseRow, type UseStatus } from '@/lib/model-use'
import { useFilters } from '@/lib/use-filters'
import { useTimeWindow, type TimeWindowState } from '@/lib/use-time-window'

const ANY = 'any'
const variants: Record<UseStatus, 'success' | 'destructive' | 'warning' | 'secondary'> = { done: 'success', failed: 'destructive', refused: 'destructive', stopped: 'warning', cached: 'secondary' }

/** What it was for: the agent's, automation's or feature's name, its kind, and the way to it when this person may open it. */
function Source({ row: r }: { row: ModelUseRow }) {
  const kind = sourceKinds[r.kind] ?? r.kind
  return (
    <div className="grid min-w-40 gap-0.5">
      <span className="flex flex-wrap items-center gap-1.5">
        {r.name && (
          <span dir="auto" className="font-medium [overflow-wrap:anywhere]">
            {r.name}
          </span>
        )}
        <Badge variant="outline">{kind}</Badge>
      </span>
      {!r.sourceSent && <span className="text-xs text-muted-foreground">source not sent</span>}
      {r.memories.length > 0 && (
        <span className="text-xs text-muted-foreground" title={r.memories.join(', ')}>
          {r.memories.length} company {r.memories.length === 1 ? 'memory' : 'memories'}
        </span>
      )}
      {r.link && (
        <Link to={r.link.to} className="w-fit text-xs underline underline-offset-2" aria-label={`${r.link.label} of ${r.name || kind}, ${when(r.at)}`}>
          {r.link.label}
        </Link>
      )}
    </div>
  )
}

function Row({ row: r, people }: { row: ModelUseRow; people: boolean }) {
  const why = r.refusal ? r.refusal.replaceAll('_', ' ') : r.status === 'failed' && r.httpStatus > 0 ? `HTTP ${r.httpStatus}` : null
  return (
    <tr className="border-t align-top">
      <td className="px-3 py-2 whitespace-nowrap text-muted-foreground">
        <time dateTime={r.at} title={new Date(r.at).toLocaleString()}>
          {when(r.at)}
        </time>
      </td>
      {people && (
        <td className="px-3 py-2">
          {r.person ? (
            <Link to={`/admin/people/${r.person.id}`} className="underline-offset-2 hover:underline">
              {r.person.displayName || r.person.userName}
            </Link>
          ) : (
            <span className="text-muted-foreground">no one</span>
          )}
        </td>
      )}
      <td className="px-3 py-2">
        <Source row={r} />
      </td>
      <td className="px-3 py-2">
        <div className="[overflow-wrap:anywhere]">{r.model}</div>
        <div className="text-xs text-muted-foreground">
          {r.call}
          {r.fallbackFrom && `, in place of ${r.fallbackFrom}`}
        </div>
      </td>
      <td className="px-3 py-2 text-right whitespace-nowrap tabular-nums" title={r.estimated ? 'Estimated: the engine did not count them' : r.cachedTokens ? `${r.cachedTokens.toLocaleString()} of its input from the cache` : undefined}>
        {r.estimated && '~'}
        {formatValue(r.promptTokens)} / {formatValue(r.completionTokens)}
      </td>
      <td className="px-3 py-2 text-right whitespace-nowrap tabular-nums">{money(r.cost)}</td>
      <td className="px-3 py-2 text-right whitespace-nowrap tabular-nums" title={r.firstTokenMs !== null ? `First word after ${formatValue(r.firstTokenMs, 'ms')}` : undefined}>
        {formatValue(r.durationMs, 'ms')}
      </td>
      <td className="px-3 py-2">
        <Badge variant={variants[r.status] ?? 'secondary'} className="whitespace-nowrap">{useStatuses[r.status] ?? r.status}</Badge>
        {why && <div className="text-xs whitespace-nowrap text-muted-foreground">{why}</div>}
      </td>
    </tr>
  )
}

/**
 * What the models were used for, newest first, with what it came to: everyone's (Admin → Request log), a person's own (Usage), or
 * the history of one agent or automation. Numbers, sources and links; never what was asked or answered. The filters are in the
 * page's address.
 */
export function ModelUse({ path, people = false, one = false, names, label, time: given }: {
  path: string
  /** A reviewer's: whose each request is, and the filter by person. */
  people?: boolean
  /** One agent's or automation's history: no filter by its kind or name. */
  one?: boolean
  /** Where the names to choose from are read; without it, those on the page are offered. */
  names?: string
  label: string
  /** The page's own time window, when it has one. */
  time?: TimeWindowState
}) {
  const filters = useFilters(['kind', 'name', 'person', 'model', 'status'] as const)
  const search = filters.values
  const own = useTimeWindow({ from: 'now-7d', to: 'now' })
  const time = given ?? own
  const [form, setForm] = useState({ name: search.name, person: search.person, model: search.model })
  const list = useId()
  const data = useInfiniteQuery({
    queryKey: ['model-use', path, search, time.key],
    initialPageParam: null as string | null,
    queryFn: ({ pageParam, signal }) => {
      const { from, to } = time.resolved()
      const q = new URLSearchParams({ from: from.toISOString(), to: to.toISOString() })
      if (!one && search.kind) q.set('kind', search.kind)
      if (!one && search.name) q.set('name', search.name)
      if (people && search.person) q.set('person', search.person)
      if (search.model) q.set('model', search.model)
      if (search.status) q.set('status', search.status)
      if (pageParam) q.set('before', pageParam)
      return api<ModelUseData>(`${path}?${q}`, { signal })
    },
    getNextPageParam: (last) => last.next,
  })
  const known = useQuery({ queryKey: ['model-use', 'names', names], enabled: !!names, queryFn: ({ signal }) => api<string[]>(names!, { signal }) })
  const rows = data.data?.pages.flatMap((p) => p.items) ?? []
  const first = data.data?.pages[0]
  const t = first?.totals
  const whose = people || !!first?.everyone
  const offered = known.data ?? [...new Set(rows.map((r) => r.name).filter(Boolean))]
  const submit = (e: FormEvent) => {
    e.preventDefault()
    filters.set({ name: form.name.trim(), person: form.person.trim(), model: form.model.trim() })
  }
  const clear = () => {
    filters.clear()
    setForm({ name: '', person: '', model: '' })
  }
  return (
    <div className="grid min-w-0 gap-4">
      <form onSubmit={submit} className="flex flex-wrap items-end gap-3">
        {!one && (
          <>
            <Field label="Used by" className="w-48">
              <Select value={search.kind || ANY} onValueChange={(kind) => filters.set({ kind: kind === ANY ? '' : kind })}>
                <SelectTrigger aria-label="Used by">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={ANY}>Anything</SelectItem>
                  {Object.entries(sourceKinds).map(([kind, text]) => (
                    <SelectItem key={kind} value={kind}>
                      {text}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
            <Field label="Agent or automation" className="w-56">
              <Input value={form.name} list={list} onChange={(e) => setForm({ ...form, name: e.target.value })} placeholder="its whole name" />
            </Field>
            <datalist id={list}>
              {offered.map((n) => (
                <option key={n} value={n}>
                  {n}
                </option>
              ))}
            </datalist>
          </>
        )}
        {people && (
          <Field label="Person" className="w-48">
            <Input value={form.person} onChange={(e) => setForm({ ...form, person: e.target.value })} placeholder="user name or email" />
          </Field>
        )}
        <Field label="Model" className="w-44">
          <Input value={form.model} onChange={(e) => setForm({ ...form, model: e.target.value })} placeholder="its whole name" />
        </Field>
        <Field label="Status" className="w-40">
          <Select value={search.status || ANY} onValueChange={(status) => filters.set({ status: status === ANY ? '' : status })}>
            <SelectTrigger aria-label="Status">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={ANY}>Any status</SelectItem>
              {Object.entries(useStatuses).map(([status, text]) => (
                <SelectItem key={status} value={status}>
                  {text}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>
        {!given && <TimeWindow value={time.range} onChange={time.set} />}
        <Button type="submit">Search</Button>
        {filters.active > 0 && (
          <Button type="button" variant="ghost" onClick={clear}>
            Clear the filters
          </Button>
        )}
      </form>
      {data.error && <QueryError error={data.error} retry={() => data.refetch()} />}
      {data.isPending && <Skeleton className="h-40" />}
      {t && (
        <StatGrid className="xl:grid-cols-4">
          <Stat icon={Hash} label="Requests" value={formatValue(t.requests)} hint={t.failed > 0 ? `${formatValue(t.failed)} failed` : undefined} />
          <Stat icon={TextCursorInput} label="Tokens in" value={formatValue(t.promptTokens)} />
          <Stat icon={MessageSquareText} label="Tokens out" value={formatValue(t.completionTokens)} />
          <Stat icon={Coins} label="Cost" value={money(t.cost)} />
        </StatGrid>
      )}
      {t && !one && t.kinds.length > 1 && (
        <ul className="flex flex-wrap gap-2" aria-label="By what used them">
          {t.kinds.map((k) => (
            <li key={k.kind}>
              <Button type="button" size="sm" variant="outline" onClick={() => filters.set({ kind: k.kind })} title={`${formatValue(k.tokens)} tokens`}>
                {sourceKinds[k.kind] ?? k.kind}
                <span className="text-muted-foreground tabular-nums">
                  {formatValue(k.requests)}, {money(k.cost)}
                </span>
              </Button>
            </li>
          ))}
        </ul>
      )}
      {first && first.blind > 0 && (
        <p className="text-sm text-muted-foreground">
          {formatValue(first.blind)} {first.blind === 1 ? 'request' : 'requests'} of comparisons you have not voted on yet {first.blind === 1 ? 'is' : 'are'} left out: they show once you vote.
        </p>
      )}
      {one && first && (
        <p className="text-sm text-muted-foreground">{first.everyone ? 'Everyone’s requests; reading them here is in the audit log.' : 'Your own requests: other people’s are not shown.'}</p>
      )}
      {data.data && rows.length === 0 && <p className="text-sm text-muted-foreground">No request matches.</p>}
      {rows.length > 0 && (
        <div className="overflow-x-auto rounded-xl border bg-card shadow-xs">
          <table className="w-full text-sm" aria-label={label}>
            <thead className="bg-muted/30 text-left text-xs text-muted-foreground">
              <tr>
                <th className="px-3 py-2 font-medium">When</th>
                {whose && <th className="px-3 py-2 font-medium">Person</th>}
                <th className="px-3 py-2 font-medium">Used by</th>
                <th className="px-3 py-2 font-medium">Model</th>
                <th className="px-3 py-2 text-right font-medium whitespace-nowrap">Tokens in / out</th>
                <th className="px-3 py-2 text-right font-medium">Cost</th>
                <th className="px-3 py-2 text-right font-medium">Took</th>
                <th className="px-3 py-2 font-medium">Status</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => (
                <Row key={r.id} row={r} people={whose} />
              ))}
            </tbody>
          </table>
        </div>
      )}
      {data.hasNextPage && (
        <Button variant="outline" className="w-fit" loading={data.isFetchingNextPage} onClick={() => void data.fetchNextPage()}>
          Older
        </Button>
      )}
    </div>
  )
}
