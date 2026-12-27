// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { api } from '@/lib/api'

/** A Core Intel scope as the person sees it: their role on it ("manager": they manage every scope). */
export interface ScopeSummary {
  id: string
  key: string
  name: string
  description: string
  /** Its parent's key, only when the person may use the parent too. */
  parent: string | null
  role: 'read' | 'admin' | 'manager'
  createdAt: string
  updatedAt: string
  /** What it holds of its own and who may use it: for its admins only (a reader is not told how much it keeps from them). */
  counts?: ScopeCounts | null
}

export interface ScopeCounts {
  repos: number
  /** Branch entries of its repositories (a repository with no refs named counts one: every ref). */
  branches: number
  documents: number
  data: number
  packs: number
  people: number
}

export type SourceKind = 'repo' | 'documents' | 'data' | 'pack'

export interface CoreIntelSource {
  id: string
  kind: SourceKind
  ref: string
  name: string
  detail: string | null
  present: boolean
  seenAt: string
}

export interface ScopeItem {
  source: string
  kind: SourceKind
  name: string
  present: boolean
  refs: string[]
  paths: string[]
  excluded: boolean
}

export interface ScopeMemberRow {
  kind: 'person' | 'group'
  id: string
  role: 'read' | 'admin'
  name: string | null
}

export interface ScopeDetail {
  scope: ScopeSummary
  items: ScopeItem[]
  resolved: {
    repos: { key: string; path: string; refs: string[]; paths: string[] }[]
    documents: { sourceId: string; prefixes: string[] }[]
    data: { sourceId: string; tables: string[] }[]
    packs: string[]
    missing: string[]
  }
  /** For its admins only. */
  members: ScopeMemberRow[] | null
  /** For a reader: how many of its sources are not named, being ones they may not read themselves. */
  hidden?: number
}

/** The branches a repository is indexed at, as its source names them (the detail lists them, comma and space between). */
export const indexedRefs = (detail: string | null) =>
  (detail ?? '')
    .split(',')
    .map((r) => r.trim())
    .filter(Boolean)

/** Where a repository lives, from its key ("gitlab:group/project"). */
export const hostOf = (ref: string) => {
  const i = ref.indexOf(':')
  return i > 0 ? ref.slice(0, i) : 'gitlab'
}

export const hostTitle: Record<string, string> = { github: 'GitHub', gitea: 'Gitea', gitlab: 'GitLab' }

export const kindTitle: Record<SourceKind, string> = { repo: 'Repository', documents: 'Documents', data: 'Data', pack: 'Pack' }

export const scopesQuery = {
  queryKey: ['core-intel', 'scopes'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ scopes: ScopeSummary[]; manage: boolean }>('/api/core-intel/scopes', { signal }),
}

export const scopeQuery = (id: string) => ({
  queryKey: ['core-intel', 'scopes', id] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<ScopeDetail>(`/api/core-intel/scopes/${encodeURIComponent(id)}`, { signal }),
})

export const sourcesQuery = {
  queryKey: ['core-intel', 'sources'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ sources: CoreIntelSource[] }>('/api/core-intel/sources', { signal }),
}

/** A scope's name for the person: its own when they may use it, else that it is one they may not (its name is never sent). */
export function scopeName(scopes: ScopeSummary[] | undefined, id: string | null | undefined): string | null {
  if (!id) return null
  return scopes?.find((s) => s.id === id)?.name ?? 'a scope you may not use'
}

/** Lines of text, one name or glob each, as a list. */
export const lines = (text: string) =>
  text
    .split(/[\n,]/)
    .map((s) => s.trim())
    .filter(Boolean)

/** Locks a chat to a scope by its key (or none): what the chat's scope menu and /scope both do. */
export async function setChatScope(chatId: string, scope: string | null) {
  return api<{ scopeId: string | null; scope: string | null; name: string | null }>(`/api/core-intel/chats/${chatId}/scope`, { method: 'PUT', body: { scope } })
}

/**
 * One entry of a scope: a source, and for a repository ONE branch or tag (null: every ref it is indexed at). A scope holds
 * its repository's several branches as several entries; they are saved together as the one item the server keeps.
 */
export interface Entry {
  key: string
  source: string
  kind: SourceKind
  name: string
  present: boolean
  ref: string | null
  paths: string
  excluded: boolean
}

/** A scope's items as entries: a repository with three refs is three entries, one with none is one ("every ref"). */
export function entriesOf(items: ScopeDetail['items']): Entry[] {
  return items.flatMap<Entry>((i) => {
    const base = { source: i.source, kind: i.kind, name: i.name, present: i.present, paths: i.paths.join('\n'), excluded: i.excluded }
    if (i.kind !== 'repo' || i.refs.length === 0) return [{ ...base, key: `${i.source}|`, ref: null }]
    return i.refs.map((r) => ({ ...base, key: `${i.source}|${r}`, ref: r }))
  })
}

/** Entries as the server's items: the entries of one repository are one item with their refs; an "every ref" entry wins. */
export function itemsOf(entries: Entry[]) {
  const out = new Map<string, { sourceId: string; refs: string[]; paths: string[]; excluded: boolean; all: boolean }>()
  for (const e of entries) {
    const item = out.get(e.source) ?? { sourceId: e.source, refs: [], paths: lines(e.paths), excluded: e.excluded, all: false }
    if (e.kind === 'repo') {
      if (e.ref === null) item.all = true
      else if (!item.refs.includes(e.ref)) item.refs.push(e.ref)
    }
    out.set(e.source, item)
  }
  return [...out.values()].map(({ all, ...i }) => ({ ...i, refs: all ? [] : i.refs }))
}

export interface ScopeRow extends ScopeSummary {
  depth: number
}

/** The scopes in the order of their family: each one's derived scopes right under it. */
export function inFamilies(scopes: ScopeSummary[]): ScopeRow[] {
  const byKey = new Map(scopes.map((s) => [s.key, s]))
  const kids = new Map<string, ScopeSummary[]>()
  const roots: ScopeSummary[] = []
  for (const s of scopes) {
    if (s.parent && byKey.has(s.parent)) kids.set(s.parent, [...(kids.get(s.parent) ?? []), s])
    else roots.push(s)
  }
  const out: ScopeRow[] = []
  const walk = (s: ScopeSummary, depth: number, seen: Set<string>) => {
    if (seen.has(s.key)) return
    seen.add(s.key)
    out.push({ ...s, depth })
    for (const k of kids.get(s.key) ?? []) walk(k, depth + 1, seen)
  }
  for (const r of roots.sort((a, b) => a.name.localeCompare(b.name))) walk(r, 0, new Set())
  return out
}

