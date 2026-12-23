// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { describe, expect, it } from 'vitest'
import type { GraphDoc, NodeKind } from './graph-api'
import { addNode, duplicate, estimate, link, push, redo, removeNodes, setParam, undo, wouldCircle } from './graph-model'

const kind = (type: string, inputs: NodeKind['inputs'], outputs: NodeKind['outputs'], seconds = 10, gpuMb = 1000): NodeKind => ({
  type, label: type, group: 'g', module: null, seconds, gpuMb, item: null, about: '', settings: [], inputs, outputs,
})
const kinds = [
  kind('text', [], [{ name: 'out', type: 'text' }], 0, 0),
  kind('make', [{ name: 'prompt', type: 'text', required: false }], [{ name: 'out', type: 'picture' }], 25, 12000),
  kind('cutout', [{ name: 'in', type: 'picture', required: true }], [{ name: 'out', type: 'picture' }], 5, 2000),
  kind('result', [{ name: 'in', type: 'any', required: true }], []),
]
const empty: GraphDoc = { version: 1, nodes: [], links: [] }

function built() {
  let doc = empty
  for (const k of ['text', 'make', 'cutout', 'result']) doc = addNode(doc, kinds.find((x) => x.type === k)!, { x: 0, y: 0 }).doc
  return doc
}

describe('the graph model', () => {
  it('joins an output to an input of the same type, any taking all, and replaces the link into an input', () => {
    let doc = built()
    expect(link(doc, kinds, 'text1', 'out', 'cutout3', 'in')).toBe(doc) // words into a picture: refused
    doc = link(doc, kinds, 'text1', 'out', 'make2', 'prompt')
    doc = link(doc, kinds, 'make2', 'out', 'cutout3', 'in')
    doc = link(doc, kinds, 'cutout3', 'out', 'result4', 'in')
    expect(doc.links).toHaveLength(3)
    const replaced = link(doc, kinds, 'make2', 'out', 'result4', 'in')
    expect(replaced.links).toHaveLength(3)
    expect(replaced.links.find((l) => l.to === 'result4')?.from).toBe('make2')
  })

  it('refuses a link that would make the links go round', () => {
    const doc = { ...built(), links: [{ from: 'make2', out: 'out', to: 'cutout3', in: 'in' }] }
    expect(wouldCircle(doc.links, 'cutout3', 'make2')).toBe(true)
    expect(wouldCircle(doc.links, 'make2', 'make2')).toBe(true)
    expect(wouldCircle(doc.links, 'make2', 'result4')).toBe(false)
  })

  it('removes nodes with their links, copies nodes with the links among them, and sets a setting', () => {
    let doc = built()
    doc = link(doc, kinds, 'make2', 'out', 'cutout3', 'in')
    doc = link(doc, kinds, 'cutout3', 'out', 'result4', 'in')
    expect(removeNodes(doc, ['cutout3']).links).toEqual([])
    const copy = duplicate(doc, ['make2', 'cutout3'])
    expect(copy.ids).toHaveLength(2)
    expect(copy.doc.nodes).toHaveLength(6)
    expect(copy.doc.links).toHaveLength(3) // the two, and the one between the copies
    expect(setParam(doc, 'text1', 'text', 'tea').nodes[0].params).toEqual({ text: 'tea' })
  })

  it('estimates a run from its nodes: their times added, the most GPU memory held at once', () => {
    expect(estimate(built(), kinds)).toEqual({ seconds: 40, gpuMb: 12000 })
  })

  it('undoes and redoes', () => {
    const a = built()
    const b = removeNodes(a, ['text1'])
    const h = push({ past: [], future: [] }, a)
    const back = undo(h, b)!
    expect(back.doc).toBe(a)
    expect(redo(back.history, a)!.doc).toBe(b)
    expect(undo({ past: [], future: [] }, a)).toBeNull()
  })
})
