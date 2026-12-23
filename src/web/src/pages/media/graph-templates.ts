// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import type { GraphDoc } from './graph-api'
import written from './graph-templates.json'

export interface Template {
  name: string
  category: string
  about: string
  doc: GraphDoc
}

/** A template as written: nodes as [id, type, x, y, settings], links as "from>to" or "from>to.input". */
interface Written {
  name: string
  category: string
  about: string
  nodes: (string | number | Record<string, string>)[][]
  links: string[]
}

/** Graphs to start from: each runs as it is once its words are changed or its picture is chosen (the server's tests check every one). */
export const templates: Template[] = (written as unknown as Written[]).map((t) => ({
  name: t.name,
  category: t.category,
  about: t.about,
  doc: {
    version: 1,
    nodes: t.nodes.map(([id, type, x, y, params]) => ({ id: id as string, type: type as string, x: x as number, y: y as number, params: (params as Record<string, string>) ?? {} })),
    links: t.links.map((l) => {
      const [from, to] = l.split('>')
      const [node, input = 'in'] = to.split('.')
      return { from, out: 'out', to: node, in: input }
    }),
  },
}))

export const templateCategories = [...new Set(templates.map((t) => t.category))]
