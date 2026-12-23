// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import type { GraphDoc, GraphLink, GraphNode, NodeKind, PortType } from './graph-api'

/** The canvas's measures, in canvas pixels: a node's width, its header, and each port's row. Ports sit at fixed places, so links need no measuring. */
export const NODE_W = 240
export const HEAD = 32
export const ROW = 24
export const PREVIEW = 148
/** A setting on the node itself: words take more room than a line. */
export const FIELD = 30
export const AREA = 68
/** The settings any node may have that change only how it looks or whether it runs. */
export const OFF = '_off'
export const CLOSED = '_closed'
export const TITLE = '_title'
export const COLOUR = '_color'
/** A group's size: a frame around nodes, which move with it. */
export const GROUP = 'group'
export const WIDTH = '_w'
export const TALL = '_h'
export const nodeColours = ['', '#64748b', '#b45309', '#15803d', '#0f766e', '#1d4ed8', '#7e22ce', '#be123c']

export const portColour: Record<PortType | 'any', string> = {
  text: '#d97706',
  picture: '#2563eb',
  video: '#9333ea',
  sound: '#16a34a',
  mesh: '#dc2626',
  vector: '#0d9488',
  lora: '#db2777',
  any: '#64748b',
}

export function kindOf(kinds: NodeKind[], node: GraphNode): NodeKind | undefined {
  return kinds.find((k) => k.type === node.type)
}

/** A node's rows: its inputs and outputs side by side, so a row holds an input (left) and an output (right). */
export function rows(kind: NodeKind): number {
  return Math.max(kind.inputs.length, kind.outputs.length, 1)
}

/** The settings on the node itself; the others are in the side panel. */
export const onNode = (kind: NodeKind) => kind.settings.filter((s) => !s.more)

export const nodeWidth = (n: GraphNode) => (n.type === GROUP ? Math.max(120, Number(n.params[WIDTH]) || 480) : NODE_W)
export const groupHeight = (n: GraphNode) => Math.max(80, Number(n.params[TALL]) || 320)

/** The room a node's settings take on it; the gallery pick and the model are chosen in the side panel. */
export function fieldsHeight(kind: NodeKind): number {
  return onNode(kind).reduce((h, s) => h + (s.field === 'words' ? AREA : FIELD), 0)
}

export function nodeHeight(kind: NodeKind, preview: boolean, closed = false): number {
  const ports = kind.inputs.length || kind.outputs.length ? rows(kind) * ROW : 0
  return HEAD + ports + (closed ? 0 : fieldsHeight(kind) + (preview ? PREVIEW : 0)) + 8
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

export const joins = (output: PortType | 'any', input: PortType | 'any') => input === 'any' || output === 'any' || input === output

/** The type that leaves a node: its kind's, or, of one that passes on what it takes, that of what comes in ("any" while nothing does). */
export function typeOf(doc: GraphDoc, kinds: NodeKind[], id: string, out = 'out'): PortType | 'any' {
  const seen = new Set<string>()
  let at: string | undefined = id
  while (at && !seen.has(at)) {
    seen.add(at)
    const node = doc.nodes.find((n) => n.id === at)
    const outputs = node && kindOf(kinds, node)?.outputs
    const type = (outputs?.find((p) => p.name === out) ?? outputs?.[0])?.type
    if (type && type !== 'any') return type
    at = doc.links.find((l) => l.to === at)?.from
  }
  return 'any'
}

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
  if (!output || !port || !joins(typeOf(doc, kinds, from, out), port.type)) return doc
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

/** The kinds that fit what is searched for, best first: a name that starts with it, then one that holds it, then what it does. */
export function search(kinds: NodeKind[], words: string): NodeKind[] {
  const q = words.trim().toLowerCase()
  if (!q) return kinds
  const score = (k: NodeKind) => {
    const label = k.label.toLowerCase()
    return label.startsWith(q) ? 0 : label.includes(q) ? 1 : `${k.group} ${k.about}`.toLowerCase().includes(q) ? 2 : 3
  }
  return kinds.map((k) => ({ k, s: score(k) })).filter((x) => x.s < 3).sort((a, b) => a.s - b.s).map((x) => x.k)
}

/** The kinds that can take a link dragged from an output of this type, with the input it would go into. */
export function taking(kinds: NodeKind[], type: PortType | 'any'): NodeKind[] {
  return kinds.filter((k) => k.inputs.some((p) => joins(type, p.type)))
}

/** The kinds whose output can go into an input of this type. */
export function giving(kinds: NodeKind[], type: PortType | 'any'): NodeKind[] {
  return kinds.filter((k) => k.outputs.some((p) => joins(p.type, type)))
}

/** Where a link runs, as points along its curve. */
export function linkPoints(a: { x: number; y: number }, b: { x: number; y: number }, count = 24): { x: number; y: number }[] {
  const pull = Math.max(40, Math.abs(b.x - a.x) / 2)
  return Array.from({ length: count + 1 }, (_, i) => {
    const t = i / count
    const u = 1 - t
    return {
      x: u * u * u * a.x + 3 * u * u * t * (a.x + pull) + 3 * u * t * t * (b.x - pull) + t * t * t * b.x,
      y: u * u * u * a.y + 3 * u * u * t * a.y + 3 * u * t * t * b.y + t * t * t * b.y,
    }
  })
}

/** The ends of a link on the canvas; null when a node or its kind is not known. */
export function linkEnds(doc: GraphDoc, kinds: NodeKind[], l: GraphLink) {
  const a = doc.nodes.find((n) => n.id === l.from)
  const b = doc.nodes.find((n) => n.id === l.to)
  const ka = a && kindOf(kinds, a)
  const kb = b && kindOf(kinds, b)
  if (!a || !b || !ka || !kb) return null
  return {
    from: outputAt(a, Math.max(0, ka.outputs.findIndex((p) => p.name === l.out))),
    to: inputAt(b, Math.max(0, kb.inputs.findIndex((p) => p.name === l.in))),
  }
}

/** The link that a node put down lies on and could stand in: the node must have nothing linked, take what the link carries and give what it goes into. */
export function linkUnder(doc: GraphDoc, kinds: NodeKind[], id: string, height: number): number {
  const node = doc.nodes.find((n) => n.id === id)
  const kind = node && kindOf(kinds, node)
  if (!node || !kind || node.type === GROUP || doc.links.some((l) => l.from === id || l.to === id)) return -1
  return doc.links.findIndex((l) => {
    const ends = linkEnds(doc, kinds, l)
    return !!ends && insertOn(doc, kinds, id, l) !== doc
      && linkPoints(ends.from, ends.to).some((p) => p.x > node.x + 12 && p.x < node.x + NODE_W - 12 && p.y > node.y && p.y < node.y + Math.min(height, 120))
  })
}

/** The node put into a link: what came through the link goes into the node, and what the node gives goes on; the same graph when it cannot. */
export function insertOn(doc: GraphDoc, kinds: NodeKind[], id: string, l: GraphLink): GraphDoc {
  const node = doc.nodes.find((n) => n.id === id)
  const target = doc.nodes.find((n) => n.id === l.to)
  const kind = node && kindOf(kinds, node)
  const type = typeOf(doc, kinds, l.from, l.out)
  const input = kind?.inputs.find((p) => p.type === type) ?? kind?.inputs.find((p) => joins(type, p.type))
  const output = kind?.outputs[0]
  const into = target && kindOf(kinds, target)?.inputs.find((p) => p.name === l.in)
  if (!input || !output || !into || !joins(output.type === 'any' ? type : output.type, into.type)) return doc
  const first = link(doc, kinds, l.from, l.out, id, input.name)
  const both = first === doc ? doc : link(first, kinds, id, output.name, l.to, l.in)
  return both === first ? doc : both
}

/** A node taken out of its lines, what came into it going on to what took from it where the types allow. */
export function bypass(doc: GraphDoc, kinds: NodeKind[], id: string): GraphDoc {
  const into = doc.links.filter((l) => l.to === id)
  let next: GraphDoc = { ...doc, links: doc.links.filter((l) => l.from !== id && l.to !== id) }
  for (const l of doc.links.filter((x) => x.from === id)) {
    for (const i of into) {
      const joined = link(next, kinds, i.from, i.out, l.to, l.in)
      if (joined !== next) {
        next = joined
        break
      }
    }
  }
  return next
}

/** A move of nodes put in line with the others near it: how far they really move, and the lines they came to. */
export function snap(doc: GraphDoc, ids: string[], dx: number, dy: number, near: number, height: (n: GraphNode) => number): { dx: number; dy: number; x: number | null; y: number | null } {
  const lead = doc.nodes.find((n) => n.id === ids[0])
  const others = doc.nodes.filter((n) => !ids.includes(n.id) && n.type !== GROUP)
  if (!lead) return { dx, dy, x: null, y: null }
  const nearest = (at: number, lines: number[]) => {
    const best = lines.reduce<number | null>((b, l) => (Math.abs(l - at) <= near && (b === null || Math.abs(l - at) < Math.abs(b - at)) ? l : b), null)
    return best
  }
  const x = nearest(lead.x + dx, others.map((n) => n.x))
  const y = nearest(lead.y + dy, others.flatMap((n) => [n.y, n.y + height(n) + 28]))
  return { dx: x === null ? dx : x - lead.x, dy: y === null ? dy : y - lead.y, x, y }
}

/** The nodes that lie in a group: they move with it. */
export function membersOf(doc: GraphDoc, group: GraphNode, height: (n: GraphNode) => number): string[] {
  return doc.nodes
    .filter((n) => n.id !== group.id && n.x >= group.x && n.x + nodeWidth(n) <= group.x + nodeWidth(group) && n.y >= group.y && n.y + height(n) / 2 <= group.y + groupHeight(group))
    .map((n) => n.id)
}

/** A frame that holds these nodes. */
function around(nodes: GraphNode[], height: (n: GraphNode) => number) {
  const x = Math.min(...nodes.map((n) => n.x)) - 24
  const y = Math.min(...nodes.map((n) => n.y)) - 52
  return { x, y, w: Math.max(...nodes.map((n) => n.x + nodeWidth(n))) + 24 - x, h: Math.max(...nodes.map((n) => n.y + height(n))) + 24 - y }
}

/** The nodes put in a new group. */
export function groupUp(doc: GraphDoc, ids: string[], height: (n: GraphNode) => number): { doc: GraphDoc; id: string } | null {
  const inside = doc.nodes.filter((n) => ids.includes(n.id))
  if (inside.length === 0) return null
  const id = nextId(doc, GROUP)
  const box = around(inside, height)
  return { id, doc: { ...doc, nodes: [{ id, type: GROUP, x: Math.round(box.x), y: Math.round(box.y), params: { [WIDTH]: String(Math.round(box.w)), [TALL]: String(Math.round(box.h)) } }, ...doc.nodes] } }
}

/** A part of a graph as copied: its nodes and the links among them. */
export interface Clip {
  nodes: GraphNode[]
  links: GraphLink[]
}

export function copy(doc: GraphDoc, ids: string[]): Clip {
  return { nodes: doc.nodes.filter((n) => ids.includes(n.id)), links: doc.links.filter((l) => ids.includes(l.from) && ids.includes(l.to)) }
}

/** What was copied, put into the graph with new ids, its top left at `at`. */
export function paste(doc: GraphDoc, clip: Clip, at: { x: number; y: number }): { doc: GraphDoc; ids: string[] } {
  if (clip.nodes.length === 0) return { doc, ids: [] }
  const left = Math.min(...clip.nodes.map((n) => n.x))
  const top = Math.min(...clip.nodes.map((n) => n.y))
  const map = new Map<string, string>()
  let next = doc
  for (const node of clip.nodes) {
    const id = nextId(next, node.type)
    map.set(node.id, id)
    next = { ...next, nodes: [...next.nodes, { ...node, id, x: Math.round(at.x + node.x - left), y: Math.round(at.y + node.y - top), params: { ...node.params } }] }
  }
  const links = clip.links.filter((l) => map.has(l.from) && map.has(l.to)).map((l) => ({ ...l, from: map.get(l.from)!, to: map.get(l.to)! }))
  return { doc: { ...next, links: [...next.links, ...links] }, ids: [...map.values()] }
}

/** Lays the nodes out in columns: each to the right of all it takes from, in each column in the order they are now from the top. */
export function arrange(doc: GraphDoc, kinds: NodeKind[], height: (n: GraphNode) => number): GraphDoc {
  const groups = doc.nodes.filter((n) => n.type === GROUP).map((g) => ({ id: g.id, members: membersOf(doc, g, height) }))
  const depth = new Map<string, number>()
  const of = (id: string, seen: Set<string>): number => {
    const known = depth.get(id)
    if (known !== undefined) return known
    if (seen.has(id)) return 0
    seen.add(id)
    const d = Math.max(0, ...doc.links.filter((l) => l.to === id).map((l) => of(l.from, seen) + 1))
    depth.set(id, d)
    return d
  }
  const tops = new Map<number, number>()
  const placed = new Map<string, { x: number; y: number }>()
  for (const node of [...doc.nodes].sort((a, b) => a.y - b.y || a.x - b.x)) {
    if (!kindOf(kinds, node) || node.type === GROUP) continue
    const column = of(node.id, new Set())
    const y = tops.get(column) ?? 0
    placed.set(node.id, { x: column * (NODE_W + 90), y })
    tops.set(column, y + height(node) + 28)
  }
  const laid = doc.nodes.map((n) => ({ ...n, ...placed.get(n.id) }))
  // Each group goes around what it held; one that held nothing stays where it was.
  return {
    ...doc,
    nodes: laid.map((n) => {
      const inside = laid.filter((m) => groups.find((g) => g.id === n.id)?.members.includes(m.id) && m.type !== GROUP)
      if (n.type !== GROUP || inside.length === 0) return n
      const box = around(inside, height)
      return { ...n, x: box.x, y: box.y, params: { ...n.params, [WIDTH]: String(Math.round(box.w)), [TALL]: String(Math.round(box.h)) } }
    }),
  }
}

/** The view that shows all the nodes in a canvas of this size. */
export function fitView(doc: GraphDoc, height: (n: GraphNode) => number, width: number, tall: number): { x: number; y: number; k: number } {
  if (doc.nodes.length === 0 || width <= 0 || tall <= 0) return { x: 40, y: 40, k: 1 }
  const left = Math.min(...doc.nodes.map((n) => n.x))
  const top = Math.min(...doc.nodes.map((n) => n.y))
  const right = Math.max(...doc.nodes.map((n) => n.x + nodeWidth(n)))
  const bottom = Math.max(...doc.nodes.map((n) => n.y + height(n)))
  const k = Math.min(1.1, Math.max(0.2, Math.min((width - 80) / (right - left), (tall - 80) / (bottom - top))))
  return { k, x: (width - (right - left) * k) / 2 - left * k, y: (tall - (bottom - top) * k) / 2 - top * k }
}

/** A graph read from a file the person chose: its shape checked here, the rest by the server when saved. */
export function readDoc(text: string): GraphDoc | null {
  try {
    const d = JSON.parse(text) as GraphDoc
    return d.version === 1 && Array.isArray(d.nodes) && Array.isArray(d.links) && d.nodes.every((n) => n.id && n.type && n.params) ? d : null
  } catch {
    return null
  }
}
