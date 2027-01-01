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
import { Open } from './open'
import { RunState } from './runs'
import { ended, engineTitle, going, presetTitle, repoName, reviewTasksKey, reviewTasksQuery, runTask, type ReviewTask } from './tasks-api'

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
        {t.shared && <Badge variant="outline">Shared</Badge>}
      </span>
    ),
  },
  { id: 'type', accessorFn: (t) => `${presetTitle[t.preset]}${t.engine === 'agentic' ? `, ${engineTitle[t.engine].toLowerCase()}` : ''}`, header: 'Type' },
  {
    id: 'repositories',
    accessorFn: (t) => t.repos.length,
    header: 'Repositories',
    cell: ({ row: { original: t } }) => (
      <span className="tabular-nums" title={t.repos.map(repoName).join(', ')}>
        {t.repos.length}
      </span>
    ),
  },
  { id: 'model', accessorFn: (t) => t.model ?? '', header: 'Model', cell: ({ row: { original: t } }) => t.model ?? <span className="text-muted-foreground">Default</span> },
  {
    id: 'last',
    accessorFn: (t) => t.lastRun?.createdAt ?? '',
    header: 'Last run',
    cell: ({ row: { original: t } }) =>
      !t.lastRun ? (
        <span className="text-muted-foreground">Not run yet</span>
      ) : (
        <span className="flex flex-wrap items-center gap-2">
          <span>{when(t.lastRun.createdAt)}</span>
          <RunState status={t.lastRun.status} step={t.lastRun.step} />
          {ended(t.lastRun.status) && t.preset === 'security' && <Open open={t.lastRun.open} />}
        </span>
      ),
  },
  { id: 'owner', accessorFn: (t) => (t.mine ? 'You' : (t.owner ?? 'Someone who left')), header: 'Owner' },
]

const withRun: ColumnDef<ReviewTask>[] = [
  ...columns,
  {
    id: 'run',
    header: () => <span className="sr-only">Run</span>,
    enableSorting: false,
    // Its own press, not the row's.
    cell: ({ row }) => (
      <span onClick={(e) => e.stopPropagation()} role="presentation">
        <RunButton task={row.original} />
      </span>
    ),
  },
]

/** The person's code review tasks and those shared, each with how its last run ended; a row opens the task. */
export function TasksTable({ mayRun }: { mayRun: boolean }) {
  const navigate = useNavigate()
  const tasks = useQuery(reviewTasksQuery)
  if (tasks.error) return <QueryError error={tasks.error} retry={() => tasks.refetch()} />
  return (
    <DataTable
      columns={mayRun ? withRun : columns}
      data={tasks.data}
      noun="tasks"
      label="Code review tasks"
      loading={!tasks.data}
      getRowId={(t) => t.id}
      onRowClick={(t) => navigate(`/code-review/tasks/${t.id}`)}
      searchPlaceholder="Find a task"
      empty={mayRun ? 'No task yet: a task keeps a review to run whenever you want it.' : 'No task yet.'}
      toolbar={
        mayRun && (
          <Button asChild>
            <Link to="/code-review/tasks/new">
              <Plus /> New task
            </Link>
          </Button>
        )
      }
    />
  )
}
