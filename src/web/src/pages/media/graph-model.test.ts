// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { describe, expect, it } from 'vitest'
import type { GraphDoc, NodeKind } from './graph-api'
import { addNode, arrange, bypass, duplicate, estimate, groupUp, insertOn, link, linkUnder, membersOf, nodeHeight, onNode, push, redo, removeNodes, setParam, snap, typeOf, undo, wouldCircle } from './graph-model'
import { readStrokes } from './graph-paint'
import { templates } from './graph-templates'

const kind = (type: string, inputs: NodeKind['inputs'], outputs: NodeKind['outputs'], seconds = 10, gpuMb = 1000): NodeKind => ({
  type, label: type, group: 'g', module: null, seconds, gpuMb, item: null, about: '', settings: [], inputs, outputs,
})
const kinds = [
  kind('text', [], [{ name: 'out', type: 'text' }], 0, 0),
  kind('make', [{ name: 'prompt', type: 'text', required: false }], [{ name: 'out', type: 'picture' }], 25, 12000),
  kind('cutout', [{ name: 'in', type: 'picture', required: true }], [{ name: 'out', type: 'picture' }], 5, 2000),
  kind('result', [{ name: 'in', type: 'any', required: true }], []),
  kind('pass', [{ name: 'in', type: 'any', required: true }], [{ name: 'out', type: 'any' }], 0, 0),
  kind('group', [], [], 0, 0),
]
const tall = () => 100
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

  it('gives a node that passes on the type of what comes into it, and joins it only to that', () => {
    let doc = built()
    doc = addNode(addNode(doc, kinds[4], { x: 0, y: 0 }).doc, kinds[4], { x: 0, y: 0 }).doc
    expect(typeOf(doc, kinds, 'pass5')).toBe('any')
    doc = link(link(doc, kinds, 'text1', 'out', 'pass5', 'in'), kinds, 'pass5', 'out', 'pass6', 'in')
    expect(typeOf(doc, kinds, 'pass6')).toBe('text')
    expect(link(doc, kinds, 'pass6', 'out', 'cutout3', 'in')).toBe(doc)
    expect(link(doc, kinds, 'pass6', 'out', 'make2', 'prompt').links).toHaveLength(3)
  })

  it('puts a node dropped on a link into it, and takes one out of its lines again', () => {
    let doc = link(built(), kinds, 'make2', 'out', 'result4', 'in')
    doc = { ...doc, nodes: doc.nodes.map((n) => ({ ...n, x: n.id === 'result4' ? 900 : n.id === 'cutout3' ? 450 : 0, y: n.id === 'text1' ? 600 : 0 })) }
    expect(linkUnder(doc, kinds, 'cutout3', 100)).toBe(0)
    expect(linkUnder(doc, kinds, 'text1', 100)).toBe(-1) // words cannot stand between a picture and a result it is not on
    const put = insertOn(doc, kinds, 'cutout3', doc.links[0])
    expect(put.links.map((l) => `${l.from}>${l.to}`)).toEqual(['make2>cutout3', 'cutout3>result4'])
    expect(linkUnder(put, kinds, 'cutout3', 100)).toBe(-1) // it has links already
    expect(bypass(put, kinds, 'cutout3').links.map((l) => `${l.from}>${l.to}`)).toEqual(['make2>result4'])
  })

  it('groups nodes, moves what lies in a group with it, and tidies around it', () => {
    const doc = { ...built(), nodes: built().nodes.map((n, i) => ({ ...n, x: i * 300, y: 0 })) }
    const made = groupUp(doc, ['text1', 'make2'], tall)!
    const group = made.doc.nodes[0]
    expect(group.type).toBe('group')
    expect(membersOf(made.doc, group, tall)).toEqual(['text1', 'make2'])
    const laid = arrange(link(made.doc, kinds, 'text1', 'out', 'make2', 'prompt'), kinds, tall)
    expect(membersOf(laid, laid.nodes[0], tall)).toEqual(expect.arrayContaining(['text1', 'make2']))
    expect(groupUp(doc, [], tall)).toBeNull()
  })

  it('puts a dragged node in line with another near it', () => {
    const doc = { ...built(), nodes: built().nodes.map((n, i) => ({ ...n, x: i * 300, y: i * 200 })) }
    expect(snap(doc, ['text1'], 296, 50, 7, tall)).toEqual({ dx: 300, dy: 50, x: 300, y: null })
    expect(snap(doc, ['text1'], 280, 203, 7, tall)).toEqual({ dx: 280, dy: 200, x: null, y: 200 })
  })

  it('keeps settings for who wants them off the node', () => {
    const setting = { key: 'a', label: 'A', field: 'number' as const, choices: null, default: null, min: null, max: null, step: null, hint: null }
    const k = { ...kinds[1], settings: [setting, { ...setting, key: 'b', more: true }] }
    expect(onNode(k)).toHaveLength(1)
    expect(nodeHeight(k, false)).toBe(nodeHeight({ ...k, settings: [setting] }, false))
  })

  it('reads a painting, and has templates with names of their own', () => {
    expect(readStrokes('80:1,2 3,4;-40:5,6;nonsense')).toEqual([{ width: 80, points: '1,2 3,4' }, { width: -40, points: '5,6' }])
    expect(new Set(templates.map((t) => t.name)).size).toBe(templates.length)
  })
})
