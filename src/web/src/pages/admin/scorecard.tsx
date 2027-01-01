// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { FileSpreadsheet, Gauge, Presentation, RefreshCw } from 'lucide-react'
import { useState } from 'react'
import { useOutletContext } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { EmptyState } from '@/components/ui/empty-state'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage, holds, type Me } from '@/lib/api'
import { CodeKnowledge } from '@/pages/code-metrics'
import { amount, bandText, bandVariant, scorecardKey, sourceText, weekText, type Band, type Card as Week, type CardKpi, type Domain, type ScorecardView } from './scorecard-api'
import { ScorecardSettings } from './scorecard-settings'

const PREVIEW = 'now'
const COMPANY = 'company'

const BandBadge = ({ band }: { band: Band }) => <Badge variant={bandVariant[band]}>{bandText[band]}</Badge>
const points = (v: number | null) => (v === null ? '—' : Math.round(v).toString())

/** Admin → Scorecard: a week's score, its domains and KPIs, how it moved, and what to do. */
export function ScorecardPage() {
  const me = useOutletContext<Me>()
  const manage = holds(me, 'scorecard.manage')
  const queryClient = useQueryClient()
  const [view, setView] = useState<'card' | 'settings'>('card')
  const [week, setWeek] = useState('')
  const [group, setGroup] = useState(COMPANY)
  const [domain, setDomain] = useState('all')
  const scope = group === COMPANY ? '' : `group=${group}`
  const params = [week && week !== PREVIEW ? `week=${week}` : '', scope].filter(Boolean).join('&')
  const data = useQuery({
    queryKey: [...scorecardKey, 'view', params],
    queryFn: ({ signal }) => api<ScorecardView>(`/api/admin/scorecard${params ? `?${params}` : ''}`, { signal }),
  })
  const preview = useQuery({
    queryKey: [...scorecardKey, 'preview', scope],
    queryFn: ({ signal }) => api<Week>(`/api/admin/scorecard/preview${scope ? `?${scope}` : ''}`, { signal }),
    enabled: week === PREVIEW,
  })
  const measure = useMutation({
    mutationFn: () => api<{ week: string; measured: number }>('/api/admin/scorecard/measure', { method: 'POST' }),
    onSuccess: (r) => {
      void queryClient.invalidateQueries({ queryKey: scorecardKey })
      toast.success(r.measured > 0 ? `Measured ${weekText(r.week)}` : 'Last week is measured already')
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  if (data.isPending) return <PageSkeleton />
  if (data.error) return <QueryError error={data.error} retry={() => data.refetch()} />
  const card = week === PREVIEW ? preview.data ?? null : data.data.card
  const shownWeek = week || data.data.card?.week || ''

  return (
    <>
      <PageHeader
        title="Scorecard"
        description="How using AI is going, week by week: each number scored between a floor and a target. What cannot be measured is left out, never counted as zero."
        actions={
          manage && (
            <>
              <Segmented label="View" value={view} onChange={setView} options={[{ value: 'card', label: 'Scorecard' }, { value: 'settings', label: 'Settings' }]} />
              <Button variant="outline" onClick={() => measure.mutate()} disabled={measure.isPending}>
                <RefreshCw /> Measure last week
              </Button>
            </>
          )
        }
      />
      {view === 'settings' ? (
        <ScorecardSettings />
      ) : (
        <div className="grid gap-4">
          <div className="flex flex-wrap items-center gap-2">
            <Select value={shownWeek} onValueChange={setWeek}>
              <SelectTrigger aria-label="Week" className="min-w-56">
                <SelectValue placeholder="No week measured yet" />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={PREVIEW}>This week so far</SelectItem>
                {data.data.weeks.map((w) => (
                  <SelectItem key={w} value={w}>{weekText(w)}</SelectItem>
                ))}
              </SelectContent>
            </Select>
            {data.data.groups.length > 0 && (
              <Select value={group} onValueChange={(g) => { setGroup(g); setWeek(week === PREVIEW ? PREVIEW : '') }}>
                <SelectTrigger aria-label="Who">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={COMPANY}>Whole company</SelectItem>
                  {data.data.groups.map((g) => (
                    <SelectItem key={g.id} value={g.id}>{g.name}</SelectItem>
                  ))}
                </SelectContent>
              </Select>
            )}
            <Segmented label="Domain" value={domain} onChange={setDomain} options={[{ value: 'all', label: 'All' }, ...data.data.domains.map((d) => ({ value: d.key, label: d.name }))]} />
            {week !== PREVIEW && data.data.card && <Downloads week={data.data.card.week} scope={scope} />}
          </div>
          {week === PREVIEW && preview.error ? (
            <QueryError error={preview.error} retry={() => preview.refetch()} />
          ) : week === PREVIEW && preview.isPending ? (
            <PageSkeleton />
          ) : card ? (
            <Sheet card={card} view={data.data} domain={domain} />
          ) : (
            <EmptyState icon={Gauge} title="No week measured yet">
              A week is measured soon after it ends. {manage ? 'Press Measure last week, or look at this week so far.' : 'Look at this week so far.'}
            </EmptyState>
          )}
          {holds(me, 'reviews.admin') && <CodeKnowledge />}
        </div>
      )}
    </>
  )
}

/** A measured week as files. The week under way is not kept, so it is not exported. */
function Downloads({ week, scope }: { week: string; scope: string }) {
  const href = (format: string) => `/api/admin/scorecard/export?format=${format}&week=${week}${scope ? `&${scope}` : ''}`
  return (
    <div className="ms-auto flex gap-2">
      <Button variant="outline" asChild>
        <a href={href('pptx')} download>
          <Presentation /> Slides
        </a>
      </Button>
      <Button variant="outline" asChild>
        <a href={href('xlsx')} download>
          <FileSpreadsheet /> Workbook
        </a>
      </Button>
    </div>
  )
}

/** A line of the weeks' scores, with its last value said in words for who cannot see it. */
function Trend({ values, label }: { values: (number | null)[]; label: string }) {
  const known = values.map((v, i) => [i, v] as const).filter((p): p is readonly [number, number] => p[1] !== null)
  if (known.length < 2) return null
  const x = (i: number) => (i / (values.length - 1)) * 100
  return (
    <svg viewBox="0 0 100 32" preserveAspectRatio="none" className="h-8 w-full text-primary" role="img" aria-label={`${label}: ${known.map(([, v]) => Math.round(v)).join(', ')}`}>
      <polyline fill="none" stroke="currentColor" strokeWidth="2" vectorEffect="non-scaling-stroke" points={known.map(([i, v]) => `${x(i)},${30 - (v / 100) * 28}`).join(' ')} />
    </svg>
  )
}

function Sheet({ card, view, domain }: { card: Week; view: ScorecardView; domain: string }) {
  const names = new Map(view.domains.map((d) => [d.key, d.name]))
  const shown: Domain[] = domain === 'all' ? view.domains : view.domains.filter((d) => d.key === domain)
  const kpis = card.kpis.filter((k) => shown.some((d) => d.key === k.domain))
  const gates = card.score.domains.filter((d) => shown.some((s) => s.key === d.domain)).flatMap((d) => d.gates)
  const behind = kpis.filter((k) => k.band === 'off_track' || k.band === 'at_risk').sort((a, b) => a.score! - b.score!)
  const missing = kpis.filter((k) => k.value === null)
  const history = view.history.filter((h) => h.week <= card.week)
  return (
    <>
      <Card>
        <CardHeader>
          <CardTitle className="flex flex-wrap items-center gap-3">
            <span className="text-4xl tabular-nums" aria-label="Score">{points(card.score.score)}</span>
            <span className="text-base font-normal text-muted-foreground">of 100</span>
            <BandBadge band={card.score.band} />
          </CardTitle>
          <CardDescription>
            {card.preview ? 'This week so far: not kept.' : `${weekText(card.week)}.`} From {Math.round(card.score.covered * 100)}% of what it covers. On track from {card.onTrack}, at risk from {card.atRisk}.
          </CardDescription>
        </CardHeader>
        {history.length > 1 && (
          <CardContent>
            <Trend values={history.map((h) => h.score)} label="Score over the weeks" />
          </CardContent>
        )}
      </Card>

      {gates.length > 0 && (
        <Alert variant="destructive" title="Off track whatever the score">
          <ul className="list-disc ps-4">
            {gates.map((g) => (
              <li key={g}>{g}</li>
            ))}
          </ul>
        </Alert>
      )}

      <ul className="grid gap-3 sm:grid-cols-2 xl:grid-cols-5" aria-label="Domains">
        {card.score.domains.filter((d) => shown.some((s) => s.key === d.domain)).map((d) => (
          <li key={d.domain}>
            <Card className="h-full">
              <CardHeader>
                <CardTitle className="text-sm">{names.get(d.domain)}</CardTitle>
                <CardDescription className="flex items-center gap-2">
                  <span className="text-2xl font-semibold text-foreground tabular-nums">{points(d.score)}</span>
                  <BandBadge band={d.band} />
                </CardDescription>
              </CardHeader>
              <CardContent className="grid gap-1">
                <Trend values={history.map((h) => h.domains[d.domain] ?? null)} label={`${names.get(d.domain)} over the weeks`} />
                <span className="text-xs text-muted-foreground">{Math.round(d.covered * 100)}% measured</span>
              </CardContent>
            </Card>
          </li>
        ))}
      </ul>

      <section aria-labelledby="actions-title" className="grid gap-2">
        <h2 id="actions-title" className="text-lg font-semibold">What to do</h2>
        {behind.length === 0 && gates.length === 0 && <p className="text-sm text-muted-foreground">Nothing measured is behind.</p>}
        <ul className="grid gap-1.5" aria-label="Actions">
          {behind.map((k) => (
            <li key={k.key} className="flex flex-wrap items-baseline gap-x-2 gap-y-1 rounded-md border px-3 py-2 text-sm">
              <BandBadge band={k.band} />
              <span className="font-medium">{k.name}: {amount(k.value, k.unit)}</span>
              <span className="text-muted-foreground">target {amount(k.target, k.unit)}.</span>
              {k.advice && <span className="basis-full text-muted-foreground">{k.advice}</span>}
            </li>
          ))}
        </ul>
        {missing.length > 0 && (
          <p className="text-sm text-muted-foreground">Not measured, so left out: {missing.map((k) => k.name).join(', ')}.</p>
        )}
      </section>

      <section aria-labelledby="kpis-title" className="grid gap-2">
        <h2 id="kpis-title" className="text-lg font-semibold">The numbers</h2>
        <div className="overflow-x-auto rounded-lg border">
          <table className="w-full text-sm" aria-label="KPIs">
            <thead>
              <tr className="text-left text-xs text-muted-foreground">
                {['KPI', 'Value', 'Floor', 'Target', 'Score', 'State', 'From'].map((h) => (
                  <th key={h} className="px-2.5 py-2 font-medium">{h}</th>
                ))}
              </tr>
            </thead>
            {shown.map((d) => (
              <tbody key={d.key}>
                <tr className="border-t bg-muted/40">
                  <th colSpan={7} scope="rowgroup" className="px-2.5 py-1.5 text-left text-xs font-semibold">{d.name}</th>
                </tr>
                {kpis.filter((k) => k.domain === d.key).map((k) => (
                  <Row key={k.key} k={k} />
                ))}
              </tbody>
            ))}
          </table>
        </div>
      </section>
    </>
  )
}

function Row({ k }: { k: CardKpi }) {
  return (
    <tr className="border-t align-top">
      <th scope="row" className="px-2.5 py-1.5 text-left font-medium">
        {k.name}
        <span className="block max-w-md text-xs font-normal text-muted-foreground">{k.description}</span>
      </th>
      <td className="px-2.5 py-1.5 tabular-nums">{amount(k.value, k.unit)}</td>
      <td className="px-2.5 py-1.5 tabular-nums text-muted-foreground">{amount(k.floor, k.unit)}</td>
      <td className="px-2.5 py-1.5 tabular-nums text-muted-foreground">{amount(k.target, k.unit)}</td>
      <td className="px-2.5 py-1.5 tabular-nums">{points(k.score)}</td>
      <td className="px-2.5 py-1.5"><BandBadge band={k.band} /></td>
      <td className="px-2.5 py-1.5 text-xs text-muted-foreground">
        {sourceText[k.source]}
        {k.enteredBy && ` by ${k.enteredBy}`}
        {k.sample !== null && k.source !== 'entered' && ` · from ${k.sample}`}
      </td>
    </tr>
  )
}
