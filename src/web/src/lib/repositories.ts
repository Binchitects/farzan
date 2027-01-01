// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects

export type RefKind = 'branch' | 'tag' | 'commit'

/** A repository as someone typed or pasted it. */
export interface NamedRepository {
  project: string
  /** The code host's name, when an address was pasted. */
  host: string | null
  refKind: RefKind | null
  ref: string | null
}

const path = (text: string) => {
  const project = text.replace(/^\/+|\/+$/g, '').replace(/\.git$/, '')
  return /^[\w.][\w.-]*(\/[\w.][\w.-]*)+$/.test(project) ? project : null
}

const pages: Record<string, RefKind> = { tree: 'branch', commits: 'branch', tags: 'tag', commit: 'commit' }

/**
 * A repository from its path (group/project), its address in the browser (the page of a branch, a tag or a commit names that too),
 * or the address it is cloned from; null when it is none of them.
 */
export function readRepository(text: string): NamedRepository | null {
  const t = text.trim()
  const cloned = /^(?:ssh:\/\/)?git@([^:/]+)(?::\d+)?[:/](.+)$/.exec(t)
  if (cloned) {
    const project = path(cloned[2]!)
    return project ? { project, host: cloned[1]!, refKind: null, ref: null } : null
  }
  if (!/^https?:\/\//i.test(t)) {
    const project = path(t)
    return project ? { project, host: null, refKind: null, ref: null } : null
  }
  let url: URL
  try {
    url = new URL(t)
  } catch {
    return null
  }
  const [repository = '', page = ''] = url.pathname.split('/-/')
  const project = path(repository)
  if (!project) return null
  const at = page.indexOf('/')
  const refKind = at > 0 ? (pages[page.slice(0, at)] ?? null) : null
  const ref = refKind ? decodeURIComponent(page.slice(at + 1)).replace(/\/+$/, '') : ''
  return { project, host: url.host, refKind: ref ? refKind : null, ref: ref || null }
}
