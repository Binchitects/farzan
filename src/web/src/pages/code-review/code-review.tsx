// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { PageHeader } from '@/components/app/page-header'
import { mayUse, meQuery } from '@/lib/api'
import { LooseLinks } from './results'
import { TasksTable } from './tasks-table'

/** Code review: the tasks, and nothing else but the way to results that have none. */
export function CodeReviewPage() {
  const me = useQuery(meQuery)
  return (
    <>
      <PageHeader
        title="Code review"
        description="Tasks that review repositories of the connected GitLab whenever you run them: their security, what changed and who changed it, or a question of your own. Read with your own access; nothing is written to GitLab."
      />
      <div className="grid gap-6">
        <TasksTable mayRun={mayUse(me.data, 'review.run')} />
        <LooseLinks />
      </div>
    </>
  )
}
