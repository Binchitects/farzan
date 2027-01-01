// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { Archive, ChevronRight } from 'lucide-react'
import { Link, Navigate, useParams } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { RunsTable } from './runs'
import { looseRunsQuery, looseTitle, type Loose } from './tasks-api'

const about: Record<Loose, string> = {
  earlier: 'The security reviews from before there were tasks: what each read and found, to open and to export. They are records: nothing new is added here, and who manages all reviews may delete one.',
  other: 'What an automation asked for, and the runs of tasks that were deleted.',
}

/** The results that belong to no task, as lines under the tasks: each only when there are any. */
export function LooseLinks() {
  const loose = useQuery(looseRunsQuery)
  const there = (['earlier', 'other'] as const).filter((k) => loose.data?.[k])
  if (there.length === 0) return null
  return (
    <nav aria-label="Results of no task" className="grid gap-2">
      {there.map((k) => (
        <Link key={k} to={`/code-review/results/${k}`} className="flex items-center gap-3 rounded-lg border px-4 py-3 text-sm outline-none hover:bg-accent focus-visible:ring-[3px] focus-visible:ring-ring">
          <Archive className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
          <span className="min-w-0 flex-1 font-medium">{looseTitle[k]}</span>
          <span className="text-xs text-muted-foreground">{loose.data![k] === 1 ? '1 result' : `${loose.data![k]} results`}</span>
          <ChevronRight className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
        </Link>
      ))}
    </nav>
  )
}

/** The results of no task, by where they are from. */
export function LooseResultsPage() {
  const { from = '' } = useParams()
  if (from !== 'earlier' && from !== 'other') return <Navigate to="/code-review" replace />
  return (
    <>
      <PageHeader title={looseTitle[from]} description={about[from]} />
      <RunsTable key={from} of={{ from }} named empty="There are none." />
    </>
  )
}
