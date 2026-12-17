// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
/** A finding's severity, worst first, and the badge each wears. */
export const severities = ['critical', 'high', 'medium', 'low'] as const

export const severityVariant = { critical: 'destructive', high: 'destructive', medium: 'warning', low: 'secondary' } as const

/** The repositories asked for: one a line (or comma), each a path; the same one twice once. */
export const repositoriesOf = (text: string) => [...new Set(text.split(/[\n,]+/).map((x) => x.trim().replace(/^\/+|\/+$/g, '')).filter(Boolean))]

/** Whether the choice can be started: all of one's own, or 2 to <most> named. */
export const mayStartRepositories = (all: boolean, list: string, most: number) => all || (repositoriesOf(list).length >= 2 && repositoriesOf(list).length <= most)
