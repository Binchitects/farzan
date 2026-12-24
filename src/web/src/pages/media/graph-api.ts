// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { queryOptions } from '@tanstack/react-query'
import { api } from '@/lib/api'

export type PortType = 'text' | 'picture' | 'video' | 'sound' | 'mesh' | 'vector' | 'lora'

/** One setting of a node, as the server says to show it. An empty value is the default. */
export interface NodeSetting {
  key: string
  label: string
  field: 'words' | 'line' | 'number' | 'choice' | 'colour' | 'item' | 'model3d' | 'refiner3d' | 'picturemodel' | 'videomodel' | 'upscaler' | 'lora' | 'strokes'
  choices: string[] | null
  default: string | null
  min: number | null
  max: number | null
  step: number | null
  hint: string | null
  /** For who wants it: shown in the panel only. */
  more?: boolean
}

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
  /** What it does, for the palette and its search. */
  about: string
  settings: NodeSetting[]
  inputs: { name: string; type: PortType | 'any'; required: boolean }[]
  /** An output of "any" passes on what comes in, and has its type. */
  outputs: { name: string; type: PortType | 'any' }[]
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
  /** In the list: the graph's shape, for its card. */
  doc?: GraphDoc | null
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
  /** One of several: the run that followed it. */
  next?: string | null
  status: 'working' | 'done' | 'failed' | 'stopped'
  error: string | null
  nodes: Record<string, NodeRun>
  /** What each made item is: its kind and file. */
  files: Record<string, { kind: string; attachmentId: string; thumb?: boolean }>
}

export const nodeKindsQuery = queryOptions({ queryKey: ['media', 'graph-nodes'], queryFn: ({ signal }) => api<NodeKind[]>('/api/media/graphs/nodes', { signal }), staleTime: 300_000 })

export const graphsQuery = queryOptions({ queryKey: ['media', 'graphs'], queryFn: ({ signal }) => api<GraphSummary[]>('/api/media/graphs', { signal }) })

/** The saves of each graph still on their way: sent one after another, so an older one cannot land on a newer one. */
const saving = new Map<string, Promise<unknown>>()

/** Read from the server each time it is opened (never from a copy kept here), after any save still on its way. */
export const graphQuery = (id: string) =>
  queryOptions({
    queryKey: ['media', 'graphs', id],
    queryFn: async ({ signal }) => {
      await saving.get(id)?.catch(() => undefined)
      return api<{ graph: GraphSummary & { doc: GraphDoc }; run: GraphRun | null }>(`/api/media/graphs/${id}`, { signal })
    },
    staleTime: Infinity,
    gcTime: 0,
  })

export const addGraph = (name: string, doc?: GraphDoc) => api<GraphSummary & { doc: GraphDoc }>('/api/media/graphs', { body: { name, doc } })
export function saveGraph(id: string, body: { name?: string; doc?: GraphDoc }) {
  const send = () => api<GraphSummary>(`/api/media/graphs/${id}`, { method: 'PUT', body })
  const before = saving.get(id)
  const next = before ? before.then(send, send) : send()
  saving.set(id, next)
  const done = () => {
    if (saving.get(id) === next) saving.delete(id)
  }
  next.then(done, done)
  return next
}
export const removeGraph = (id: string) => api<void>(`/api/media/graphs/${id}`, { method: 'DELETE' })
export const runGraph = (id: string, body: { node?: string; fresh?: boolean; times?: number }) => api<GraphRun>(`/api/media/graphs/${id}/runs`, { body })
export const graphRunQuery = (id: string, run: string) =>
  queryOptions({
    queryKey: ['media', 'graphs', id, 'runs', run],
    queryFn: ({ signal }) => api<GraphRun>(`/api/media/graphs/${id}/runs/${run}`, { signal }),
    refetchInterval: (q) => (q.state.data?.status === 'working' ? 1500 : false),
  })
export const stopGraphRun = (id: string, run: string) => api<void>(`/api/media/graphs/${id}/runs/${run}/stop`, { method: 'POST' })

/** A run of before: how it went and what it made at the end of its lines. */
export interface PastRun {
  id: string
  target: string | null
  status: GraphRun['status']
  error: string | null
  createdAt: string
  finishedAt: string | null
  /** Whether the graph it ran was kept, to go back to. */
  graph: boolean
  made: { id: string; kind: string; attachmentId: string; thumb: boolean }[]
}
export const graphRunsQuery = (id: string) =>
  queryOptions({ queryKey: ['media', 'graphs', id, 'history'], queryFn: ({ signal }) => api<PastRun[]>(`/api/media/graphs/${id}/runs`, { signal }) })
export const pastGraph = (id: string, run: string) => api<GraphDoc>(`/api/media/graphs/${id}/runs/${run}/graph`)

/** A graph the chat model builds from what should be made, saved and ready to open. */
export const makeGraph = (words: string) => api<GraphSummary>('/api/media/graphs/make', { body: { words } })
