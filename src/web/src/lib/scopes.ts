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
