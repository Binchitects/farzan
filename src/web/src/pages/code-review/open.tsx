// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { Badge } from '@/components/ui/badge'
import { severities, severityVariant } from '@/pages/code/severity'
import type { OpenCounts } from './tasks-api'

/** The open findings by severity, as badges, the worst first. */
export function Open({ open }: { open: OpenCounts }) {
  const any = severities.some((v) => open[v])
  if (!any) return <span className="text-xs text-muted-foreground">Nothing open</span>
  return (
    <span className="flex flex-wrap gap-1">
      {severities.map((v) => (open[v] ? <Badge key={v} variant={severityVariant[v]}>{`${open[v]} ${v}`}</Badge> : null))}
    </span>
  )
}
