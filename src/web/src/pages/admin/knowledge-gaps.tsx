// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useOutletContext } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage, holds, type Me } from '@/lib/api'
import { count } from '@/lib/format'

interface Gaps {
  days: number
  questions: number
  trackedSince: string | null
  unanswered: { question: string; times: number; last: string }[]
  ratedDownAnswers: number
  ratedDownBySource: { title: string; answers: number; reasons: string[] }[]
  neverFound: { id: string; title: string; source: string | null; owner: string | null }[]
  asks: { id: string; question: string; owner: string | null; document: string | null; state: string; at: string }[]
}

interface Upkeep {
  day: string
  documents: number
  verified: number
  unverified: number
  stale: number
  reviewOverdue: number
  withoutOwner: number
  needAttention: { id: string; title: string; source: string | null; owner: string | null; status: string; verifiedAt: string | null; reviewBy: string | null }[]
  duplicateGroups: number
  duplicates: { id: string; title: string; source: string | null }[][]
}

interface Triaged {
  results?: { id: string; answers: Record<string, { choice?: string }> | null }[]
}

const gapWords: Record<string, string> = {
  missing_document: 'a document is missing',
  outdated_document: 'a document may be out of date',
  unclear_question: 'the question is unclear',
  out_of_scope: 'not for the documents',
}

/** Admin → Knowledge → Gaps and upkeep: what the documents do not answer, which are never found or rated down, and which need a look. */
export function KnowledgeGapsPage() {
  const me = useOutletContext<Me>()
  const queryClient = useQueryClient()
  const gaps = useQuery({ queryKey: ['admin', 'knowledge', 'gaps'], queryFn: ({ signal }) => api<Gaps>('/api/admin/knowledge/gaps?days=30', { signal }) })
  const upkeep = useQuery({ queryKey: ['admin', 'knowledge', 'report'], queryFn: ({ signal }) => api<Upkeep>('/api/admin/knowledge/report', { signal }) })
  const triage = useMutation({ mutationFn: () => api<Triaged>('/api/admin/knowledge/gaps/triage', { method: 'POST', body: {} }) })
  const answered = useMutation({
    mutationFn: (id: string) => api(`/api/admin/knowledge/gaps/asks/${id}/answered`, { method: 'POST', body: {} }),
    onSuccess: () => {
      toast.success('Marked answered')
      return queryClient.invalidateQueries({ queryKey: ['admin', 'knowledge', 'gaps'] })
    },
  })
  if (gaps.isPending || upkeep.isPending) return <PageSkeleton />
  if (gaps.error) return <QueryError error={gaps.error} retry={() => gaps.refetch()} />
  if (upkeep.error) return <QueryError error={upkeep.error} retry={() => upkeep.refetch()} />
  const g = gaps.data
  const u = upkeep.data
  const sorted = new Map((triage.data?.results ?? []).map((r) => [String(r.id), r.answers?.gap?.choice ?? null]))
  return (
    <>
      <PageHeader
        title="Gaps and upkeep"
        description="What the company's documents do not answer, which documents nobody finds or people rate down, and which need a look. Questions are kept without who asked, for the days set in Settings → Knowledge."
      />
      <div className="grid gap-4">
        <Card>
          <CardHeader>
            <CardTitle>Questions nobody could answer</CardTitle>
            <CardDescription>
              The last {g.days} days: {count(g.questions)} questions to the documents{g.trackedSince ? `, kept since ${g.trackedSince}` : ''}. A question counts here when no passage found held a word of it.
            </CardDescription>
          </CardHeader>
          <CardContent className="grid gap-2">
            {holds(me, 'tools.manage') && g.unanswered.length > 0 && (
              <div>
                <Button variant="outline" size="sm" disabled={triage.isPending} onClick={() => triage.mutate()}>
                  {triage.isPending ? 'Sorting…' : 'Sort with Laya'}
                </Button>
              </div>
            )}
            {triage.error && <Alert variant="destructive">{errorMessage(triage.error)}</Alert>}
            {g.unanswered.length === 0 ? (
              <p className="text-sm text-muted-foreground">None in this time.</p>
            ) : (
              <ul className="grid gap-1 text-sm" aria-label="Unanswered questions">
                {g.unanswered.map((q, i) => {
                  const why = sorted.get(String(i))
                  return (
                    <li key={q.question} className="flex items-center gap-2">
                      <span className="min-w-0 flex-1 truncate">{q.question}</span>
                      {why && <Badge variant="secondary">{gapWords[why] ?? why}</Badge>}
                      <span className="shrink-0 text-xs text-muted-foreground">
                        {q.times}× · {q.last}
                      </span>
                    </li>
                  )
                })}
              </ul>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Sources behind answers rated down</CardTitle>
            <CardDescription>{count(g.ratedDownAnswers)} answers from the documents were given a thumbs down in these days.</CardDescription>
          </CardHeader>
          <CardContent>
            {g.ratedDownBySource.length === 0 ? (
              <p className="text-sm text-muted-foreground">None.</p>
            ) : (
              <ul className="grid gap-1 text-sm" aria-label="Rated down by source">
                {g.ratedDownBySource.map((s) => (
                  <li key={s.title} className="flex items-center gap-2">
                    <span className="min-w-0 flex-1 truncate">{s.title}</span>
                    <span className="shrink-0 text-xs text-muted-foreground">{s.reasons.join(', ')}</span>
                    <Badge variant="warning">{s.answers}</Badge>
                  </li>
                ))}
              </ul>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Documents never found</CardTitle>
            <CardDescription>No search in these days returned a passage of them that held a word of the question. Old, wrong or unneeded: ask their owner or remove them.</CardDescription>
          </CardHeader>
          <CardContent>
            {g.neverFound.length === 0 ? (
              <p className="text-sm text-muted-foreground">Every document was found.</p>
            ) : (
              <ul className="grid max-h-80 gap-1 overflow-y-auto text-sm" aria-label="Documents never found">
                {g.neverFound.map((d) => (
                  <li key={d.id} className="flex items-center gap-2">
                    <span className="min-w-0 flex-1 truncate">{d.title}</span>
                    <span className="shrink-0 text-xs text-muted-foreground">{[d.source, d.owner].filter(Boolean).join(' · ')}</span>
                  </li>
                ))}
              </ul>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Questions sent to owners</CardTitle>
            <CardDescription>Sent from an answer's sources. With no owner named on the document, the admins answer.</CardDescription>
          </CardHeader>
          <CardContent>
            {g.asks.length === 0 ? (
              <p className="text-sm text-muted-foreground">None.</p>
            ) : (
              <ul className="grid gap-2 text-sm" aria-label="Questions to owners">
                {g.asks.map((a) => (
                  <li key={a.id} className="flex items-start gap-2">
                    <span className="min-w-0 flex-1">
                      {a.question}
                      <span className="block text-xs text-muted-foreground">
                        {[a.document, a.owner ? `to ${a.owner}` : 'to the admins', a.at].filter(Boolean).join(' · ')}
                      </span>
                    </span>
                    {a.state === 'open' ? (
                      holds(me, 'knowledge.edit') && (
                        <Button variant="outline" size="sm" disabled={answered.isPending} onClick={() => answered.mutate(a.id)}>
                          Mark answered
                        </Button>
                      )
                    ) : (
                      <Badge variant="success">answered</Badge>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Upkeep</CardTitle>
            <CardDescription>
              {count(u.documents)} documents on {u.day}: {count(u.verified)} verified and recent, {count(u.unverified)} never verified, {count(u.stale)} stale, {count(u.reviewOverdue)} past their review day,{' '}
              {count(u.withoutOwner)} without an owner, {count(u.duplicateGroups)} groups of identical documents. Set owners and review days under Documents on each source.
            </CardDescription>
          </CardHeader>
          <CardContent className="grid gap-3">
            {u.needAttention.length > 0 && (
              <ul className="grid max-h-80 gap-1 overflow-y-auto text-sm" aria-label="Documents needing a look">
                {u.needAttention.map((d) => (
                  <li key={d.id} className="flex items-center gap-2">
                    <span className="min-w-0 flex-1 truncate">{d.title}</span>
                    <span className="shrink-0 text-xs text-muted-foreground">{d.owner ?? 'no owner'}</span>
                    <Badge variant={d.status === 'review overdue' ? 'destructive' : 'warning'}>{d.status}</Badge>
                  </li>
                ))}
              </ul>
            )}
            {u.duplicates.length > 0 && (
              <ul className="grid gap-1 text-sm" aria-label="Identical documents">
                {u.duplicates.map((group, i) => (
                  <li key={i} className="truncate">
                    {group.map((d) => d.title).join(' = ')}
                  </li>
                ))}
              </ul>
            )}
          </CardContent>
        </Card>
      </div>
    </>
  )
}
