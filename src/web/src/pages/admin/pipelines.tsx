// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Plus, Workflow } from 'lucide-react'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { EmptyState } from '@/components/ui/empty-state'
import { api } from '@/lib/api'
import { pipelinesKey, type PipelineRow } from './pipeline-api'
import { PipelineForm } from './pipeline-form'

export function PipelinesPage() {
  const [making, setMaking] = useState(false)
  const navigate = useNavigate()
  const cache = useQueryClient()
  const rows = useQuery({ queryKey: pipelinesKey, queryFn: ({ signal }) => api<PipelineRow[]>('/api/admin/pipelines', { signal }), refetchInterval: 5000 })
  if (rows.isPending) return <PageSkeleton />
  if (rows.isError) return <QueryError error={rows.error} retry={() => void rows.refetch()} />
  return (
    <>
      <PageHeader
        title="Pipelines"
        description="Streams of log lines or tasks: each checked by rules and the decision model, counted, and reported."
        actions={
          <Button onClick={() => setMaking(true)}>
            <Plus /> New pipeline
          </Button>
        }
      />
      {rows.data.length === 0 ? (
        <EmptyState icon={Workflow} title="No pipelines yet">
          Make one to check a log file, or a stream a system pushes.
        </EmptyState>
      ) : (
        <ul className="grid gap-3 md:grid-cols-2">
          {rows.data.map(({ pipeline: p, events, flagged }) => (
            <li key={p.id}>
              <Card>
                <CardHeader>
                  <CardTitle className="flex items-center gap-2">
                    <Link to={`/admin/pipelines/${p.id}`} className="hover:underline">
                      {p.name}
                    </Link>
                    {!p.enabled && <Badge variant="secondary">Off</Badge>}
                  </CardTitle>
                </CardHeader>
                <CardContent className="text-sm text-muted-foreground">
                  <p>
                    Last 24 hours: {events.toLocaleString()} events, {flagged.toLocaleString()} flagged. Waiting: {p.queued.toLocaleString()}.
                  </p>
                  {p.problem && <p className="text-destructive">{p.problem}</p>}
                </CardContent>
              </Card>
            </li>
          ))}
        </ul>
      )}
      {making && (
        <PipelineForm
          open
          onClose={() => setMaking(false)}
          onSaved={(p) => {
            void cache.invalidateQueries({ queryKey: pipelinesKey })
            void navigate(`/admin/pipelines/${p.id}`)
          }}
        />
      )}
    </>
  )
}
