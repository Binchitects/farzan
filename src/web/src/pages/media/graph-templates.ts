// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import type { GraphDoc, GraphNode } from './graph-api'

export interface Template {
  name: string
  about: string
  doc: GraphDoc
}

const node = (id: string, type: string, x: number, y: number, params: Record<string, string> = {}): GraphNode => ({ id, type, x, y, params })
const link = (from: string, to: string, input = 'in') => ({ from, out: 'out', to, in: input })
const doc = (nodes: GraphNode[], links: GraphDoc['links']): GraphDoc => ({ version: 1, nodes, links })

/** Graphs to start from: each runs as it is once its words are changed. */
export const templates: Template[] = [
  {
    name: 'Better prompts',
    about: 'Your chat model improves a few words, then a picture is drawn from them.',
    doc: doc(
      [node('text1', 'text', 0, 0, { text: 'a lighthouse at dusk' }), node('write2', 'write', 330, 0, { task: 'improve a picture prompt' }), node('make3', 'make', 660, 0), node('result4', 'result', 990, 0)],
      [link('text1', 'write2'), link('write2', 'make3', 'prompt'), link('make3', 'result4')],
    ),
  },
  {
    name: 'Product shot',
    about: 'A product drawn, cut out, and put on a clean coloured background.',
    doc: doc(
      [
        node('text1', 'text', 0, 0, { text: 'a ceramic coffee mug, studio photograph' }), node('make2', 'make', 330, 0), node('cutout3', 'cutout', 660, 0),
        node('backdrop4', 'backdrop', 990, 0, { colour: '#f4ead9' }), node('result5', 'result', 1320, 0),
      ],
      [link('text1', 'make2', 'prompt'), link('make2', 'cutout3'), link('cutout3', 'backdrop4'), link('backdrop4', 'result5')],
    ),
  },
  {
    name: 'Poster',
    about: 'A styled picture with your title written on it.',
    doc: doc(
      [
        node('style1', 'style', 0, 0, { prompt: 'a mountain village in spring', medium: 'watercolour', light: 'golden hour' }), node('make2', 'make', 330, 0, { width: '768', height: '1024' }),
        node('text3', 'text', 330, 420, { text: 'Spring Fair' }), node('caption4', 'caption', 660, 0, { place: 'top', size: '0.09' }), node('result5', 'result', 990, 0),
      ],
      [link('style1', 'make2', 'prompt'), link('make2', 'caption4'), link('text3', 'caption4', 'words'), link('caption4', 'result5')],
    ),
  },
  {
    name: 'Four to choose from',
    about: 'Four pictures from one prompt, side by side, and one of them enlarged.',
    doc: doc(
      [
        node('text1', 'text', 0, 0, { text: 'a fox reading a book, storybook illustration' }), node('make2', 'make', 330, 0, { count: '4' }),
        node('pick3', 'pick', 660, 0, { number: '1' }), node('enlarge4', 'enlarge', 990, 0), node('result5', 'result', 1320, 0),
      ],
      [link('text1', 'make2', 'prompt'), link('make2', 'pick3'), link('pick3', 'enlarge4'), link('enlarge4', 'result5')],
    ),
  },
  {
    name: 'Picture to clip',
    about: 'A picture drawn and then set moving.',
    doc: doc(
      [node('text1', 'text', 0, 0, { text: 'a sailing boat on a calm sea' }), node('make2', 'make', 330, 0, { width: '1024', height: '576' }), node('move3', 'move', 660, 0, { prompt: 'the boat glides, waves ripple' }), node('result4', 'result', 990, 0)],
      [link('text1', 'make2', 'prompt'), link('make2', 'move3'), link('move3', 'result4')],
    ),
  },
  {
    name: 'Song',
    about: 'Lyrics written by your chat model, then sung.',
    doc: doc(
      [node('text1', 'text', 0, 0, { text: 'a morning walk by the sea' }), node('write2', 'write', 330, 0, { task: 'write song lyrics' }), node('music3', 'music', 660, 0, { prompt: 'soft acoustic folk, warm voice', seconds: '45' }), node('result4', 'result', 990, 0)],
      [link('text1', 'write2'), link('write2', 'music3', 'lyrics'), link('music3', 'result4')],
    ),
  },
  {
    name: '3D from words',
    about: 'An object drawn alone on white, then shaped into a 3D model.',
    doc: doc(
      [node('text1', 'text', 0, 0, { text: 'a wooden toy horse' }), node('model3d2', 'model3d', 330, 0), node('result3', 'result', 660, 0)],
      [link('text1', 'model3d2', 'prompt'), link('model3d2', 'result3')],
    ),
  },
]
