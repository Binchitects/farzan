// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects

export type FeedKind = 'http' | 'db' | 'push' | 'syslog'

export interface FeedSpec {
  format?: 'lines' | 'json' | 'csv'
  path?: string | null
  everySeconds?: number
  cursorField?: string | null
  startAt?: string | null
  url?: string | null
  method?: 'GET' | 'POST' | null
  body?: string | null
  fresh?: boolean
  secretHeader?: string | null
  secretPrefix?: string | null
  sourceId?: string | null
  query?: string | null
  from?: string[]
}

export interface FeedRow {
  id: string
  name: string
  kind: FeedKind
  enabled: boolean
  spec: FeedSpec
  targets: string[]
  hasSecret: boolean
  hasToken: boolean
  cursor: string | null
  nextRunAt: string | null
  lastRunAt: string | null
  lastError: string | null
  lastLines: number
  totalLines: number
  createdAt: string
}

export interface FeedTest {
  lines: number
  sample: string[]
  error: string | null
}

export const feedsKey = ['admin', 'feeds'] as const

export const kindNames: Record<FeedKind, string> = {
  http: 'Read an address',
  db: 'Query a database',
  push: 'Pushed to Arena',
  syslog: 'Syslog',
}
