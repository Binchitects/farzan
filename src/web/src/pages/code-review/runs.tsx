// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery, useQuery, useQueryClient } from '@tanstack/react-query'
import { Download, FolderGit2, Trash2 } from 'lucide-react'
import { Link, useNavigate, useParams } from 'react-router'
import { AiNotice } from '@/components/app/ai-notice'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { DataTable, type ColumnDef } from '@/components/ui/data-table'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { errorMessage, holds, meQuery } from '@/lib/api'
import { when } from '@/lib/format'
import { Markdown } from '@/pages/chat/markdown'
import { AcrossCard, FindingsCard } from './across'
import { ChecklistCard, TranscriptCard } from './agent'
import { ChangeReportView } from './change-report'
import { Open } from './open'
import { deleteRun, ended, engineTitle, exportHref, going, looseTitle, presetTitle, refLabel, repoName, reviewRunQuery, reviewRunsQuery, runTitle, sinceLabel, type RunBrief, type RunDetail, type RunsOf, type RunStatus } from './tasks-api'

export function RunState({ status, step }: { status: RunStatus; step: string | null }) {
  if (status === 'failed') return <Badge variant="destructive">Failed</Badge>
  if (status === 'queued') return <Badge variant="secondary">Waiting</Badge>
  if (status === 'running') return <Badge variant="secondary">{step ?? 'Running'}…</Badge>
  if (status === 'stopped') return <Badge variant="warning">Stopped early</Badge>
  return <Badge variant="success">Done</Badge>
}

const startedColumn: ColumnDef<RunBrief> = {
  accessorKey: 'createdAt',
  header: 'Started',
  cell: ({ row }) => (
    <Link to={`/code-review/runs/${row.original.id}`} className="font-medium underline-offset-4 hover:underline">
      {when(row.original.createdAt)}
    </Link>
  ),
}

const columns: ColumnDef<RunBrief>[] = [
  startedColumn,
  { accessorKey: 'status', header: 'State', cell: ({ row }) => <RunState status={row.original.status} step={row.original.step} /> },
  {
    id: 'found',
    header: 'Result',
    enableSorting: false,
    cell: ({ row: { original: r } }) =>
      r.status === 'failed' ? <span className="text-xs text-destructive-ink">{r.error}</span> : !ended(r.status) ? '–' : r.preset === 'security' ? <Open open={r.open} /> : <span className="text-xs text-muted-foreground">A report</span>,
  },
  { id: 'by', accessorFn: (r) => r.by ?? 'Someone who left', header: 'By' },
  { id: 'tokens', accessorFn: (r) => r.promptTokens + r.completionTokens, header: 'Tokens', cell: ({ row: { original: r } }) => <span className="tabular-nums">{(r.promptTokens + r.completionTokens).toLocaleString()}</span> },
]

/** Where the runs are of no one task, what each read says which it is. */
const namedColumns: ColumnDef<RunBrief>[] = [
  {
    id: 'what',
    accessorFn: runTitle,
    header: 'Review',
    cell: ({ row: { original: r } }) => (
      <Link to={`/code-review/runs/${r.id}`} className="font-medium underline-offset-4 hover:underline" title={r.repos.map(repoName).join(', ')}>
        {runTitle(r)}
      </Link>
    ),
  },
  { ...startedColumn, cell: ({ row }) => when(row.original.createdAt) } as ColumnDef<RunBrief>,
  ...columns.slice(1),
]

/** Runs, newest first; each opens to what it found. */
export function RunsTable({ of, named, empty }: { of: RunsOf; named?: boolean; empty: string }) {
  const navigate = useNavigate()
  const runs = useInfiniteQuery(reviewRunsQuery(of))
  if (runs.error) return <QueryError error={runs.error} retry={() => runs.refetch()} />
  return (
    <div className="grid gap-3">
      <DataTable columns={named ? namedColumns : columns} data={runs.data?.pages.flat()} noun="runs" loading={!runs.data} getRowId={(r) => r.id} onRowClick={(r) => navigate(`/code-review/runs/${r.id}`)} compact empty={empty} />
      {runs.hasNextPage && (
        <div>
          <Button variant="outline" loading={runs.isFetchingNextPage} onClick={() => void runs.fetchNextPage()}>
            Older ones
          </Button>
        </div>
      )}
    </div>
  )
}

/** What was asked, and the skills it was done with: which the model chose, for which repository, and why. */
function AskedCard({ prompt, skills }: Pick<RunDetail, 'prompt' | 'skills'>) {
  const used = skills?.used ?? []
  const notes = skills?.notes ?? []
  if (!prompt && used.length === 0 && notes.length === 0 && !skills?.offered) return null
  return (
    <Card>
      <CardHeader>
        <CardTitle>What was asked</CardTitle>
        {!!skills?.offered && <CardDescription>The model chose its skills from {skills.offered} by their descriptions.</CardDescription>}
      </CardHeader>
      <CardContent className="grid gap-4 text-sm">
        {prompt && <p className="whitespace-pre-wrap">{prompt}</p>}
        {used.length > 0 ? (
          <ul className="grid gap-1.5" aria-label="Skills used">
            {used.map((s) => (
              <li key={`${s.name}@${s.repo ?? ''}`} className="flex flex-wrap items-center gap-2">
                <Badge variant={s.pinned ? 'secondary' : 'outline'}>{s.title}</Badge>
                <span className="text-muted-foreground">{s.pinned ? 'named by the task' : `chosen for ${s.repo}${s.why ? `: ${s.why}` : ''}`}</span>
              </li>
            ))}
          </ul>
        ) : (
          !!skills?.offered && <p className="text-muted-foreground">None of them fitted.</p>
        )}
        {notes.map((n) => (
          <p key={n} className="text-xs text-muted-foreground">
            {n}
          </p>
        ))}
      </CardContent>
    </Card>
  )
}

/** One run: how far it is, each repository at the commit it was read at, the report, and its files to take away. */
export function ReviewRunPage() {
  const { id = '' } = useParams()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const me = useQuery(meQuery)
  const run = useQuery(reviewRunQuery(id))
  if (run.error) return <QueryError error={run.error} retry={() => run.refetch()} />
  if (!run.data) return <Skeleton className="h-64" />
  const { run: r, summary, scans, checklist, transcript, across, findings, prompt, skills } = run.data
  const from = r.trigger === 'earlier' ? 'earlier' : 'other'
  const back = r.taskId ? `/code-review/tasks/${r.taskId}` : `/code-review/results/${from}`
  // One from before the tasks is a record.
  const mayDelete = r.status !== 'running' && (from === 'other' || holds(me.data, 'reviews.admin'))
  const remove = async () => {
    if (!(await confirm({ title: 'Delete this run?', description: 'Its report and its repositories’ reviews, with every decision on their findings, go too.', confirm: 'Delete', destructive: true }))) return
    try {
      await deleteRun(id)
      queryClient.removeQueries({ queryKey: reviewRunQuery(id).queryKey })
      navigate(back)
      await queryClient.invalidateQueries({ queryKey: ['code'] })
    } catch (e) {
      toast.error(errorMessage(e))
    }
  }
  return (
    <>
      <PageHeader
        title={runTitle(r)}
        description={`${presetTitle[r.preset]}, ${r.mode}${r.engine === 'agentic' ? `, ${engineTitle[r.engine].toLowerCase()}` : ''}; run${r.trigger === 'api' ? ' by an automation' : ''} for ${r.by ?? 'someone who left'} ${when(r.createdAt)}${r.model ? ` with ${r.model}` : ''}. Read with ${r.mine ? 'your' : 'their'} own access; nothing is written to the code host.`}
        actions={
          <>
            <Button variant="outline" asChild>
              <Link to={back}>{r.taskId ? 'The task' : looseTitle[from]}</Link>
            </Button>
            {ended(r.status) &&
              (['md', 'csv', 'json'] as const)
                .filter((f) => f !== 'csv' || r.preset !== 'custom')
                .map((f) => (
                  <Button key={f} variant="outline" asChild>
                    <a href={exportHref(id, f)} download>
                      <Download /> {f === 'md' ? 'Markdown' : f.toUpperCase()}
                    </a>
                  </Button>
                ))}
            {mayDelete && (
              <Button variant="ghost" onClick={() => void remove()}>
                <Trash2 /> Delete
              </Button>
            )}
          </>
        }
      />
      <div className="grid gap-6">
        <div className="flex flex-wrap items-center gap-3" role="status">
          <RunState status={r.status} step={r.step} />
          {r.status === 'queued' && <span className="text-sm text-muted-foreground">Your code reviews run one at a time.</span>}
          {ended(r.status) && r.preset === 'security' && <Open open={r.open} />}
        </div>
        {r.error && <Alert variant={r.status === 'failed' ? 'destructive' : 'warning'}>{r.error}</Alert>}
        <AskedCard prompt={prompt} skills={skills} />
        {checklist && checklist.length > 0 && <ChecklistCard steps={checklist} />}
        {r.preset === 'change-report' && r.status === 'done' && <ChangeReportView run={id} />}
        {summary && r.preset !== 'change-report' && (
          <Card>
            <CardHeader>
              <CardTitle>The report</CardTitle>
            </CardHeader>
            <CardContent className="grid gap-4">
              <Markdown text={summary} />
              <AiNotice className="justify-start" />
            </CardContent>
          </Card>
        )}
        <Card>
          <CardHeader>
            <CardTitle>The repositories</CardTitle>
            <CardDescription>{r.preset === 'security' ? 'Each at the commit its ref was when the run started; each opens to its own findings, to triage.' : 'Each at the commit its ref was when the run started.'}</CardDescription>
          </CardHeader>
          <CardContent>
            <ul className="grid gap-2" aria-label="The repositories">
              {r.repos.map((x) => {
                const named = repoName(x)
                const scan = scans.find((s) => s.project === named && (s.ref ?? null) === (x.ref ?? null))
                const inside = (
                  <>
                    <FolderGit2 className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
                    <span className="min-w-0 flex-1">
                      <span className="block truncate font-medium">{named}</span>
                      <span className="block truncate text-xs text-muted-foreground">
                        {refLabel(x)}
                        {x.commit && (
                          <>
                            {' · read at '}
                            <code>{x.commit.slice(0, 12)}</code>
                          </>
                        )}
                        {x.from && ` · its changes ${sinceLabel(x)}`}
                      </span>
                    </span>
                    {scan && ended(scan.status) && <Open open={scan.open} />}
                    {scan ? <RunState status={scan.status} step={scan.step} /> : !x.commit && !going(r.status) ? <Badge variant="warning">Not read</Badge> : null}
                  </>
                )
                const row = 'flex flex-wrap items-center gap-3 rounded-md border px-3 py-2 text-sm'
                return (
                  <li key={`${named}@${x.ref ?? ''}`}>
                    {scan ? (
                      <Link to={`/code-review/scans/${scan.id}`} className={`${row} hover:bg-accent`}>
                        {inside}
                      </Link>
                    ) : (
                      <div className={row}>{inside}</div>
                    )}
                  </li>
                )
              })}
            </ul>
          </CardContent>
        </Card>
        {across && ended(r.status) && <AcrossCard across={across} />}
        {findings && findings.length > 0 && <FindingsCard findings={findings} />}
        {transcript && <TranscriptCard run={id} />}
      </div>
    </>
  )
}
