// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { UserRound } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Skeleton } from '@/components/ui/skeleton'
import { Switch } from '@/components/ui/switch'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { ago } from '@/lib/format'

interface Line {
  kind: string
  what: string
  url: string | null
  at: string | null
}
interface Expert {
  userId: string
  login: string
  name: string
  score: number
  evidence: Line[]
}
interface Held {
  kind: string
  title: string
  url: string | null
  at: string | null
}
interface Mine {
  findable: boolean
  restricted: boolean
  knownBy: string[]
  held: Held[]
}

const kindWords: Record<string, string> = { owner: 'Code owner', assignee: 'Assigned', author: 'Wrote', contributor: 'Wrote an issue' }

/** Wiki → People: who knows the searched subject (document authors, code owners, issue assignees), and the person's own control over being found. */
export function PeoplePanel({ q }: { q: string }) {
  const queryClient = useQueryClient()
  const found = useQuery({
    queryKey: ['experts', q],
    queryFn: ({ signal }) => api<{ experts: Expert[]; notes: string[] }>(`/api/experts?${new URLSearchParams({ q })}`, { signal }),
    enabled: q.length > 0,
  })
  const mine = useQuery({ queryKey: ['experts', 'me'], queryFn: ({ signal }) => api<Mine>('/api/experts/me', { signal }) })
  const turn = useMutation({
    mutationFn: (findable: boolean) => api<{ findable: boolean; forgotten: number }>('/api/experts/me', { method: 'PUT', body: { findable } }),
    onSuccess: (r) => {
      toast.success(r.findable ? 'People can find you again.' : 'You are no longer named, and what was kept about you is forgotten.')
      return queryClient.invalidateQueries({ queryKey: ['experts'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <div className="grid gap-4">
      {q.length === 0 ? (
        <p className="text-sm text-muted-foreground">Search for a subject to see who knows it: its code owners, those its issues are assigned to, and the authors of documents about it, from what you may read.</p>
      ) : found.isPending ? (
        <Skeleton className="h-24" />
      ) : found.error ? (
        <Alert>{errorMessage(found.error)}</Alert>
      ) : found.data.experts.length === 0 ? (
        <p className="text-sm text-muted-foreground">{found.data.notes.join(' ') || 'No one is named for that in what you may read.'}</p>
      ) : (
        <ul className="grid gap-2" aria-label="People">
          {found.data.experts.map((e) => (
            <li key={e.userId} className="grid gap-1.5 rounded-lg border bg-card p-3 text-sm" aria-label={e.name}>
              <div className="flex items-center gap-2">
                <UserRound className="size-4 text-muted-foreground" aria-hidden="true" />
                <span className="font-medium">{e.name}</span>
                <span className="text-xs text-muted-foreground">{e.login}</span>
              </div>
              <ul className="grid gap-1 text-xs text-muted-foreground" aria-label={`Why ${e.name}`}>
                {e.evidence.map((l, i) => (
                  <li key={i} className="flex flex-wrap items-center gap-2">
                    <Badge variant="secondary">{kindWords[l.kind] ?? l.kind}</Badge>
                    {l.url ? (
                      <a href={l.url} target="_blank" rel="noreferrer" className="underline-offset-2 hover:underline">
                        {l.what}
                      </a>
                    ) : (
                      <span>{l.what}</span>
                    )}
                    {l.at && <span>{ago(l.at)}</span>}
                  </li>
                ))}
              </ul>
            </li>
          ))}
        </ul>
      )}
      {mine.data && (
        <Card aria-label="You in the finder">
          <CardHeader>
            <CardTitle className="text-base">You in the finder</CardTitle>
            <CardDescription>
              People who search here can see your name beside the documents, code and issues that name you. Turn this off and you are never named, what was kept about you is forgotten, and nothing is kept again.
            </CardDescription>
          </CardHeader>
          <CardContent className="grid gap-3">
            {mine.data.restricted && <Alert>The processing of your data is restricted at your request, so you are not named.</Alert>}
            <div className="flex items-center gap-2">
              <Switch id="findable" checked={mine.data.findable} disabled={turn.isPending || mine.data.restricted} onCheckedChange={(on) => turn.mutate(on)} />
              <label htmlFor="findable" className="text-sm">
                Let people find me
              </label>
            </div>
            <div className="text-xs text-muted-foreground">
              <p>Known as: {mine.data.knownBy.join(', ')}.</p>
              {mine.data.held.length === 0 ? (
                <p>Nothing is kept about you for the finder.</p>
              ) : (
                <ul aria-label="Kept about you" className="mt-1 grid gap-0.5">
                  {mine.data.held.map((h, i) => (
                    <li key={i}>
                      {kindWords[h.kind] ?? h.kind}: {h.title}
                    </li>
                  ))}
                </ul>
              )}
            </div>
          </CardContent>
        </Card>
      )}
    </div>
  )
}
