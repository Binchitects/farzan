// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Pencil, Play, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { errorMessage, holds, mayUse, meQuery } from '@/lib/api'
import { RunsTable } from './runs'
import { deleteTask, going, reviewTaskQuery, reviewTasksKey, runTask } from './tasks-api'
import { Overview } from './wizard'

/** One task: its runs, each a press from its report; run it, change it, or read what it does. */
export function ReviewTaskPage() {
  const { id = '' } = useParams()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const me = useQuery(meQuery)
  const task = useQuery(reviewTaskQuery(id))
  const [busy, setBusy] = useState(false)
  if (task.error) return <QueryError error={task.error} retry={() => task.refetch()} />
  if (!task.data) return <Skeleton className="h-64" />
  const t = task.data
  const mayRun = mayUse(me.data, 'review.run')
  const run = async () => {
    setBusy(true)
    try {
      const made = await runTask(id)
      await queryClient.invalidateQueries({ queryKey: reviewTasksKey })
      navigate(`/code-review/runs/${made.id}`)
    } catch (e) {
      toast.error(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }
  const remove = async () => {
    if (!(await confirm({ title: `Delete ${t.name}?`, description: 'Its runs and what they found are kept, under Other results.', confirm: 'Delete', destructive: true }))) return
    try {
      await deleteTask(id)
      queryClient.removeQueries({ queryKey: reviewTaskQuery(id).queryKey })
      navigate('/code-review')
      await queryClient.invalidateQueries({ queryKey: reviewTasksKey })
    } catch (e) {
      toast.error(errorMessage(e))
    }
  }
  return (
    <>
      <PageHeader
        title={t.name}
        description={t.mine ? (t.shared ? 'Your task, shared with everyone who may run reviews.' : 'Your task.') : `${t.owner ?? 'Someone'}’s task, shared. Running it reads as you; only its owner changes it.`}
        actions={
          <>
            {mayRun && (
              <Button onClick={() => void run()} loading={busy} disabled={going(t.lastRun?.status)}>
                <Play /> {going(t.lastRun?.status) ? 'Running' : 'Run now'}
              </Button>
            )}
            {t.mine && mayRun && (
              <Button variant="outline" asChild>
                <Link to={`/code-review/tasks/${id}/edit`}>
                  <Pencil /> Edit
                </Link>
              </Button>
            )}
            {(t.mine || holds(me.data, 'reviews.admin')) && (
              <Button variant="ghost" onClick={() => void remove()}>
                <Trash2 /> Delete
              </Button>
            )}
          </>
        }
      />
      <div className="grid gap-6">
        <section aria-labelledby="runs-title" className="grid gap-3">
          <h2 id="runs-title" className="text-lg font-semibold">
            Run history
          </h2>
          <RunsTable of={{ task: id }} empty="Not run yet." />
        </section>
        <Card>
          <CardHeader>
            <CardTitle>What it does</CardTitle>
          </CardHeader>
          <CardContent>
            <Overview task={t} />
          </CardContent>
        </Card>
      </div>
    </>
  )
}
