// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { KeyRound, Play, Plus, Radio, Settings2, TestTube2, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { EmptyState } from '@/components/ui/empty-state'
import { api, errorMessage } from '@/lib/api'
import { feedsKey, kindNames, type FeedRow, type FeedTest } from './feed-api'
import { FeedForm } from './feed-form'
import { pipelinesKey, type PipelineRow } from './pipeline-api'

const when = (t: string | null) => (t ? new Date(t).toLocaleString() : 'never')

/** Admin → Feeds: the streams of events people define, and the pipelines that run on each. */
export function FeedsPage() {
  const cache = useQueryClient()
  const [editing, setEditing] = useState<FeedRow | 'new' | null>(null)
  const [shown, setShown] = useState<{ id: string; text: string } | null>(null)
  const feeds = useQuery({ queryKey: feedsKey, queryFn: ({ signal }) => api<FeedRow[]>('/api/admin/feeds', { signal }), refetchInterval: 5000 })
  const pipelines = useQuery({ queryKey: pipelinesKey, queryFn: ({ signal }) => api<PipelineRow[]>('/api/admin/pipelines', { signal }) })
  const refresh = () => void cache.invalidateQueries({ queryKey: feedsKey })
  const names = new Map((pipelines.data ?? []).map((p) => [p.pipeline.id, p.pipeline.name]))

  const token = useMutation({
    mutationFn: (f: FeedRow) => api<{ token: string }>(`/api/admin/feeds/${f.id}/token`, { method: 'POST' }),
    onSuccess: (r, f) => {
      setShown({ id: f.id, text: `Token (shown once): ${r.token}\nPOST events to ${window.location.origin}/api/feeds/${f.id}/events with the header X-Feed-Token.` })
      refresh()
    },
  })
  const test = useMutation({
    mutationFn: (f: FeedRow) => api<FeedTest>(`/api/admin/feeds/${f.id}/test`, { method: 'POST' }),
    onSuccess: (r, f) => setShown({ id: f.id, text: r.error ?? `${r.lines} new events. The first:\n${r.sample.join('\n')}` }),
  })
  const read = useMutation({
    mutationFn: (f: FeedRow) => api<{ lines: number; error: string | null }>(`/api/admin/feeds/${f.id}/read`, { method: 'POST' }),
    onSuccess: (r, f) => {
      setShown({ id: f.id, text: r.error ?? `${r.lines} events sent to the pipelines.` })
      refresh()
    },
  })
  const remove = useMutation({ mutationFn: (f: FeedRow) => api(`/api/admin/feeds/${f.id}`, { method: 'DELETE' }), onSuccess: refresh })

  if (feeds.isPending) return <PageSkeleton />
  if (feeds.isError) return <QueryError error={feeds.error} retry={() => void feeds.refetch()} />
  const failed = token.error ?? test.error ?? read.error ?? remove.error
  return (
    <>
      <PageHeader
        title="Feeds"
        description="Streams of events from your own systems: read from an address or a database, pushed, or sent by syslog. Pipelines run on them."
        actions={
          <Button onClick={() => setEditing('new')}>
            <Plus /> New feed
          </Button>
        }
      />
      {failed && (
        <p role="alert" className="mb-3 text-sm text-destructive">
          {errorMessage(failed)}
        </p>
      )}
      {feeds.data.length === 0 ? (
        <EmptyState icon={Radio} title="No feeds yet">
          A feed brings events from a SIEM, a log API, a database table, or a device, and hands them to the pipelines you choose.
        </EmptyState>
      ) : (
        <ul className="grid gap-3 md:grid-cols-2">
          {feeds.data.map((f) => (
            <li key={f.id}>
              <Card>
                <CardHeader>
                  <CardTitle className="flex items-center gap-2">
                    {f.name}
                    <Badge variant="outline">{kindNames[f.kind]}</Badge>
                    {!f.enabled && <Badge variant="secondary">Off</Badge>}
                  </CardTitle>
                </CardHeader>
                <CardContent className="grid gap-2 text-sm text-muted-foreground">
                  <p>
                    Last read {when(f.lastRunAt)}: {f.lastLines.toLocaleString()} events. In all: {f.totalLines.toLocaleString()}.
                  </p>
                  <p>Pipelines: {f.targets.map((t) => names.get(t) ?? 'gone').join(', ') || 'none yet'}</p>
                  {f.lastError && <p className="text-destructive">{f.lastError}</p>}
                  {shown?.id === f.id && <pre className="max-h-48 overflow-auto whitespace-pre-wrap rounded bg-muted p-2 text-xs">{shown.text}</pre>}
                  <div className="flex flex-wrap gap-1">
                    <Button size="sm" variant="outline" onClick={() => setEditing(f)}>
                      <Settings2 /> Settings
                    </Button>
                    {f.kind === 'push' && (
                      <Button size="sm" variant="outline" onClick={() => token.mutate(f)}>
                        <KeyRound /> {f.hasToken ? 'New token' : 'Make a token'}
                      </Button>
                    )}
                    {(f.kind === 'http' || f.kind === 'db') && (
                      <>
                        <Button size="sm" variant="outline" onClick={() => test.mutate(f)}>
                          <TestTube2 /> Test
                        </Button>
                        <Button size="sm" variant="outline" onClick={() => read.mutate(f)}>
                          <Play /> Read now
                        </Button>
                      </>
                    )}
                    <Button size="sm" variant="ghost" aria-label={`Delete ${f.name}`} onClick={() => window.confirm(`Delete the feed ${f.name}? Its events already in pipelines stay.`) && remove.mutate(f)}>
                      <Trash2 />
                    </Button>
                  </div>
                </CardContent>
              </Card>
            </li>
          ))}
        </ul>
      )}
      {editing && (
        <FeedForm
          open
          feed={editing === 'new' ? undefined : editing}
          onClose={() => setEditing(null)}
          onSaved={() => {
            setEditing(null)
            refresh()
          }}
        />
      )}
    </>
  )
}
