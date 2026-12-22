// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { queryOptions } from '@tanstack/react-query'
import { api } from '@/lib/api'

export type PortType = 'text' | 'picture' | 'video' | 'sound' | 'mesh'

export interface NodeKind {
  type: string
  label: string
  group: string
  /** The module of this install the node needs to run (imagegen, videogen, studio); null: none. */
  module: string | null
  /** About how long it takes and how much GPU memory it holds. */
  seconds: number
  gpuMb: number
  /** A node that holds one item of the gallery: its type. */
  item: PortType | null
  settings: string[]
  inputs: { name: string; type: PortType | 'any'; required: boolean }[]
  outputs: { name: string; type: PortType }[]
}

export interface GraphNode {
  id: string
  type: string
  x: number
  y: number
  params: Record<string, string>
}

export interface GraphLink {
  from: string
  out: string
  to: string
  in: string
}

export interface GraphDoc {
  version: 1
  nodes: GraphNode[]
  links: GraphLink[]
}

export interface GraphSummary {
  id: string
  name: string
  createdAt: string
  updatedAt: string
}

export interface NodeRun {
  state: 'waiting' | 'running' | 'done' | 'cached' | 'failed' | 'skipped'
  job: string | null
  items: string[] | null
  text: string | null
  error: string | null
  seconds: number | null
  phase: string | null
  progress: number | null
}

export interface GraphRun {
  id: string
  graphId: string
  target: string | null
  status: 'working' | 'done' | 'failed' | 'stopped'
  error: string | null
  nodes: Record<string, NodeRun>
  /** What each made item is: its kind and file. */
  files: Record<string, { kind: string; attachmentId: string }>
}

export const nodeKindsQuery = queryOptions({ queryKey: ['media', 'graph-nodes'], queryFn: ({ signal }) => api<NodeKind[]>('/api/media/graphs/nodes', { signal }), staleTime: 300_000 })

export const graphsQuery = queryOptions({ queryKey: ['media', 'graphs'], queryFn: ({ signal }) => api<GraphSummary[]>('/api/media/graphs', { signal }) })

export const graphQuery = (id: string) =>
  queryOptions({ queryKey: ['media', 'graphs', id], queryFn: ({ signal }) => api<{ graph: GraphSummary & { doc: GraphDoc }; run: GraphRun | null }>(`/api/media/graphs/${id}`, { signal }), staleTime: Infinity })

export const addGraph = (name: string, doc?: GraphDoc) => api<GraphSummary & { doc: GraphDoc }>('/api/media/graphs', { body: { name, doc } })
export const saveGraph = (id: string, body: { name?: string; doc?: GraphDoc }) => api<GraphSummary>(`/api/media/graphs/${id}`, { method: 'PUT', body })
export const removeGraph = (id: string) => api<void>(`/api/media/graphs/${id}`, { method: 'DELETE' })
export const runGraph = (id: string, body: { node?: string; fresh?: boolean }) => api<GraphRun>(`/api/media/graphs/${id}/runs`, { body })
export const graphRunQuery = (id: string, run: string) =>
  queryOptions({
    queryKey: ['media', 'graphs', id, 'runs', run],
    queryFn: ({ signal }) => api<GraphRun>(`/api/media/graphs/${id}/runs/${run}`, { signal }),
    refetchInterval: (q) => (q.state.data?.status === 'working' ? 1500 : false),
  })
export const stopGraphRun = (id: string, run: string) => api<void>(`/api/media/graphs/${id}/runs/${run}/stop`, { method: 'POST' })
