// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Play, Plus } from 'lucide-react'
import { Link, useNavigate } from 'react-router'
import { QueryError } from '@/components/app/query-state'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { DataTable, type ColumnDef } from '@/components/ui/data-table'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { when } from '@/lib/format'
import { describe } from '@/lib/schedule'
import { Open } from './open'
import { RunState } from './runs'
import { ended, engineTitle, going, presetTitle, reviewTasksKey, reviewTasksQuery, runTask, type ReviewTask } from './tasks-api'

/** Runs a task now and goes to the run. */
function RunButton({ task: t }: { task: ReviewTask }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const run = useMutation({
    mutationFn: () => runTask(t.id),
    onSuccess: async (made) => {
      await queryClient.invalidateQueries({ queryKey: reviewTasksKey })
      navigate(`/code-review/runs/${made.id}`)
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <Button variant="outline" size="sm" aria-label={`Run ${t.name}`} loading={run.isPending} disabled={going(t.lastRun?.status)} onClick={() => run.mutate()}>
      <Play /> Run
    </Button>
  )
}

// Outside the component: columns made anew on each render would mount every cell again, and a poll would take the focus away.
const columns: ColumnDef<ReviewTask>[] = [
  {
    accessorKey: 'name',
    header: 'Task',
    cell: ({ row: { original: t } }) => (
      <span className="flex flex-wrap items-center gap-2">
        <Link to={`/code-review/tasks/${t.id}`} className="font-medium underline-offset-4 hover:underline">
          {t.name}
        </Link>
        {t.shared && <Badge variant="outline">{t.mine ? 'Shared' : `By ${t.owner ?? 'someone'}`}</Badge>}
      </span>
    ),
  },
  { id: 'preset', accessorFn: (t) => `${presetTitle[t.preset]}${t.engine === 'agentic' ? `, ${engineTitle[t.engine].toLowerCase()}` : ''}`, header: 'Preset' },
  {
    id: 'repositories',
    accessorFn: (t) => t.repos.map((r) => r.project).join(', '),
    header: 'Repositories',
    cell: ({ row: { original: t } }) => <span title={t.repos.map((r) => r.project).join(', ')}>{t.repos.length === 1 ? t.repos[0]!.project : `${t.repos.length}, ${t.mode}`}</span>,
  },
  {
    id: 'schedule',
    accessorFn: (t) => t.nextRunAt ?? '',
    header: 'Runs',
    cell: ({ row: { original: t } }) => <span title={t.nextRunAt ? `Next on ${when(t.nextRunAt)}` : undefined}>{!t.schedule ? 'When asked' : t.enabled ? `${describe(t.schedule)} UTC` : 'Schedule off'}</span>,
  },
  {
    id: 'last',
    accessorFn: (t) => t.lastRun?.createdAt ?? '',
    header: 'Last run',
    cell: ({ row: { original: t } }) =>
      !t.lastRun ? (
        <span className="text-muted-foreground">Not run yet</span>
      ) : (
        <Link to={`/code-review/runs/${t.lastRun.id}`} className="flex flex-wrap items-center gap-2 underline-offset-4 hover:underline">
          <span>{when(t.lastRun.createdAt)}</span>
          <RunState status={t.lastRun.status} step={t.lastRun.step} />
          {ended(t.lastRun.status) && t.preset === 'security' && <Open open={t.lastRun.open} />}
        </Link>
      ),
  },
]

const withRun: ColumnDef<ReviewTask>[] = [
  ...columns,
  { id: 'run', header: () => <span className="sr-only">Run</span>, enableSorting: false, cell: ({ row }) => <RunButton task={row.original} /> },
]

/** The person's code review tasks and those shared: what each reads, when it runs, and how its last run ended. */
export function TasksTable({ mayRun }: { mayRun: boolean }) {
  const tasks = useQuery(reviewTasksQuery)
  return (
    <section aria-labelledby="tasks-title" className="grid gap-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 id="tasks-title" className="text-lg font-semibold">
          Tasks
        </h2>
        {mayRun && (
          <Button asChild>
            <Link to="/code-review/tasks/new">
              <Plus /> New task
            </Link>
          </Button>
        )}
      </div>
      {tasks.error ? (
        <QueryError error={tasks.error} retry={() => tasks.refetch()} />
      ) : (
        <DataTable columns={mayRun ? withRun : columns} data={tasks.data} noun="tasks" loading={!tasks.data} pageSize={10} getRowId={(t) => t.id} empty={mayRun ? 'No task yet: a task keeps a review to run again, by hand or on a schedule.' : 'No task yet.'} />
      )}
    </section>
  )
}
