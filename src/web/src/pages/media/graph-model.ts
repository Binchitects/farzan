// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import type { GraphDoc, GraphLink, GraphNode, NodeKind, PortType } from './graph-api'

/** The canvas's measures, in canvas pixels: a node's width, its header, and each port's row. Ports sit at fixed places, so links need no measuring. */
export const NODE_W = 220
export const HEAD = 34
export const ROW = 26
export const PREVIEW = 84

export const portColour: Record<PortType | 'any', string> = {
  text: '#d97706',
  picture: '#2563eb',
  video: '#9333ea',
  sound: '#16a34a',
  mesh: '#dc2626',
  any: '#64748b',
}

export function kindOf(kinds: NodeKind[], node: GraphNode): NodeKind | undefined {
  return kinds.find((k) => k.type === node.type)
}

/** A node's rows: its inputs and outputs side by side, so a row holds an input (left) and an output (right). */
export function rows(kind: NodeKind): number {
  return Math.max(kind.inputs.length, kind.outputs.length, 1)
}

export function nodeHeight(kind: NodeKind, preview: boolean): number {
  return HEAD + rows(kind) * ROW + 8 + (preview ? PREVIEW : 0)
}

export function inputAt(node: GraphNode, index: number): { x: number; y: number } {
  return { x: node.x, y: node.y + HEAD + index * ROW + ROW / 2 }
}

export function outputAt(node: GraphNode, index: number): { x: number; y: number } {
  return { x: node.x + NODE_W, y: node.y + HEAD + index * ROW + ROW / 2 }
}

/** A smooth link between two ports. */
export function linkPath(a: { x: number; y: number }, b: { x: number; y: number }): string {
  const pull = Math.max(40, Math.abs(b.x - a.x) / 2)
  return `M ${a.x} ${a.y} C ${a.x + pull} ${a.y}, ${b.x - pull} ${b.y}, ${b.x} ${b.y}`
}

export const joins = (output: PortType, input: PortType | 'any') => input === 'any' || input === output

/** Whether linking would make the links go round in a circle: the target already leads to the source. */
export function wouldCircle(links: GraphLink[], from: string, to: string): boolean {
  if (from === to) return true
  const seen = new Set<string>([to])
  const todo = [to]
  while (todo.length) {
    const at = todo.pop()!
    for (const l of links) {
      if (l.from === at && !seen.has(l.to)) {
        if (l.to === from) return true
        seen.add(l.to)
        todo.push(l.to)
      }
    }
  }
  return false
}

/** The graph with a link added (replacing the one into that input); the same graph when it may not be. */
export function link(doc: GraphDoc, kinds: NodeKind[], from: string, out: string, to: string, input: string): GraphDoc {
  const a = doc.nodes.find((n) => n.id === from)
  const b = doc.nodes.find((n) => n.id === to)
  if (!a || !b) return doc
  const output = kindOf(kinds, a)?.outputs.find((p) => p.name === out)
  const port = kindOf(kinds, b)?.inputs.find((p) => p.name === input)
  if (!output || !port || !joins(output.type, port.type)) return doc
  const rest = doc.links.filter((l) => !(l.to === to && l.in === input))
  if (wouldCircle(rest, from, to)) return doc
  return { ...doc, links: [...rest, { from, out, to, in: input }] }
}

export function nextId(doc: GraphDoc, type: string): string {
  let n = doc.nodes.length + 1
  while (doc.nodes.some((x) => x.id === `${type}${n}`)) n++
  return `${type}${n}`
}

export function addNode(doc: GraphDoc, kind: NodeKind, at: { x: number; y: number }): { doc: GraphDoc; id: string } {
  const id = nextId(doc, kind.type)
  return { doc: { ...doc, nodes: [...doc.nodes, { id, type: kind.type, x: Math.round(at.x), y: Math.round(at.y), params: {} }] }, id }
}

export function removeNodes(doc: GraphDoc, ids: string[]): GraphDoc {
  return { ...doc, nodes: doc.nodes.filter((n) => !ids.includes(n.id)), links: doc.links.filter((l) => !ids.includes(l.from) && !ids.includes(l.to)) }
}

/** Copies of nodes (and the links among them), a little aside, with new ids. */
export function duplicate(doc: GraphDoc, ids: string[]): { doc: GraphDoc; ids: string[] } {
  const map = new Map<string, string>()
  let next = doc
  for (const id of ids) {
    const node = doc.nodes.find((n) => n.id === id)
    if (!node) continue
    const fresh = nextId(next, node.type)
    map.set(id, fresh)
    next = { ...next, nodes: [...next.nodes, { ...node, id: fresh, x: node.x + 32, y: node.y + 32, params: { ...node.params } }] }
  }
  const inner = doc.links.filter((l) => map.has(l.from) && map.has(l.to)).map((l) => ({ ...l, from: map.get(l.from)!, to: map.get(l.to)! }))
  return { doc: { ...next, links: [...next.links, ...inner] }, ids: [...map.values()] }
}

export function setParam(doc: GraphDoc, id: string, key: string, value: string): GraphDoc {
  return { ...doc, nodes: doc.nodes.map((n) => (n.id === id ? { ...n, params: { ...n.params, [key]: value } } : n)) }
}

export function move(doc: GraphDoc, ids: string[], dx: number, dy: number): GraphDoc {
  return { ...doc, nodes: doc.nodes.map((n) => (ids.includes(n.id) ? { ...n, x: Math.round(n.x + dx), y: Math.round(n.y + dy) } : n)) }
}

/** What a run of the whole graph is about to cost in time and GPU memory, as the kinds say (each node held in turn). */
export function estimate(doc: GraphDoc, kinds: NodeKind[]): { seconds: number; gpuMb: number } {
  let seconds = 0
  let gpuMb = 0
  for (const n of doc.nodes) {
    const k = kindOf(kinds, n)
    if (!k) continue
    seconds += k.seconds
    gpuMb = Math.max(gpuMb, k.gpuMb)
  }
  return { seconds, gpuMb }
}

/** A past and a future of graphs, for undo and redo. */
export interface History {
  past: GraphDoc[]
  future: GraphDoc[]
}

export const MOST_UNDO = 100

export function push(h: History, was: GraphDoc): History {
  return { past: [...h.past, was].slice(-MOST_UNDO), future: [] }
}

export function undo(h: History, now: GraphDoc): { history: History; doc: GraphDoc } | null {
  const was = h.past.at(-1)
  return was ? { history: { past: h.past.slice(0, -1), future: [now, ...h.future] }, doc: was } : null
}

export function redo(h: History, now: GraphDoc): { history: History; doc: GraphDoc } | null {
  const next = h.future[0]
  return next ? { history: { past: [...h.past, now], future: h.future.slice(1) }, doc: next } : null
}
