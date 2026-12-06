// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { api } from '@/lib/api'
import type { DataResult } from '../data/data-api'

export type Layout =
  | 'title' | 'section' | 'agenda' | 'bullets' | 'two' | 'comparison' | 'chart' | 'table' | 'timeline' | 'process' | 'stats' | 'cards' | 'picture' | 'quote' | 'closing'

export type ChartType = 'bar' | 'hbar' | 'stacked' | 'line' | 'area' | 'pie' | 'doughnut' | 'scatter'

/** One of a slide's items: an agenda's or timeline's step, a process step, a card, a big number. */
export interface DeckItem {
  title?: string | null
  text?: string | null
  /** A big number's figure, as written ("42%"). */
  value?: string | null
}

/** A deck's look: a built-in design (without a company template), its footer, slide numbers and transition. */
export interface DeckLook {
  design: string
  footer?: string | null
  numbers: boolean
  transition: Transition
  /** How fast a transition runs. */
  speed?: 'slow' | 'med' | 'fast'
}

export type Transition = 'none' | 'fade' | 'push' | 'wipe' | 'split' | 'cover' | 'uncover' | 'zoom' | 'dissolve' | 'blinds' | 'checker' | 'circle' | 'diamond' | 'wheel' | 'comb' | 'bars'
export type Animation = 'none' | 'fade' | 'fly' | 'zoom' | 'wipe' | 'dissolve' | 'blinds' | 'wheel' | 'circle'
export type ShapeKind =
  | 'rect' | 'round' | 'ellipse' | 'triangle' | 'diamond' | 'pentagon' | 'hexagon' | 'star' | 'heart' | 'cloud' | 'arrow-right' | 'arrow-left' | 'arrow-up' | 'arrow-down'
  | 'chevron' | 'callout' | 'plus' | 'donut' | 'line'

/** A shape of the slide's own: its place and size in percent of the slide, colours (a theme colour, #RRGGBB or none), words and turn. */
export interface SlideShape {
  kind: ShapeKind
  x: number
  y: number
  w: number
  h: number
  fill?: string | null
  line?: string | null
  text?: string | null
  rotation?: number
}

export interface DeckChart {
  type: ChartType
  categories: string[]
  series: { name: string; values: (number | null)[] }[]
  /** The question asked of a database for its numbers. */
  ask?: { source: string; question: string } | null
  /** Where its numbers came from, or why there are none. */
  note?: string | null
}

export interface Slide {
  layout: Layout
  title?: string | null
  subtitle?: string | null
  bullets?: string[] | null
  left?: string[] | null
  right?: string[] | null
  leftTitle?: string | null
  rightTitle?: string | null
  items?: DeckItem[] | null
  table?: { columns: string[]; rows: string[][] } | null
  quote?: string | null
  by?: string | null
  chart?: DeckChart | null
  picture?: { prompt: string; fileId?: string | null } | null
  shapes?: SlideShape[] | null
  /** How what it holds comes in on a click. */
  animation?: Animation | null
  /** Together on one click, or its points and shapes one a click. */
  build?: 'together' | 'items' | null
  /** How this slide comes in, over the deck's. */
  transition?: Transition | null
  notes?: string | null
  /** The slide of the PowerPoint file it was read from (a deck opened to revise). */
  origin?: { slide: number; read?: string | null } | null
}

export interface Deck {
  id: string
  title: string
  templateId: string | null
  look: DeckLook
  /** The PowerPoint file it was opened from, to revise; null for a deck made here. */
  source?: string | null
  version: number
  createdAt: string
  updatedAt: string
  slides: Slide[]
}

export interface DeckBrief {
  id: string
  title: string
  templateId: string | null
  look: DeckLook
  version: number
  updatedAt: string
  slides: number
  first: Slide | null
}

/** A template's look as the browser draws it: its theme's colours and fonts. */
export interface DeckTheme {
  colors?: Record<string, string>
  fonts?: { major?: string | null; minor?: string | null }
  width?: number
  height?: number
}

export interface DeckTemplate {
  id: string
  name: string
  isDefault: boolean
  theme: DeckTheme
}

export interface DeckConfig {
  pictures: boolean
  templates: DeckTemplate[]
  sources: string[]
  /** The built-in designs, each with its theme as the browser draws it. */
  designs: { name: string; theme: DeckTheme }[]
}

export interface DeckVersion {
  version: number
  title: string
  note: string
  createdAt: string
}

export const decksQuery = {
  queryKey: ['decks'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<DeckBrief[]>('/api/decks', { signal }),
}

export const deckConfigQuery = {
  queryKey: ['decks', 'config'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<DeckConfig>('/api/decks/config', { signal }),
}

export const deckQuery = (id: string) => ({
  queryKey: ['decks', id] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<Deck>(`/api/decks/${id}`, { signal }),
})

export const deckVersionsQuery = (id: string) => ({
  queryKey: ['decks', id, 'versions'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<DeckVersion[]>(`/api/decks/${id}/versions`, { signal }),
})

export const makeDeck = (body: { about?: string; templateId?: string; look?: DeckLook; fileId?: string; canvasId?: string }) => api<Deck>('/api/decks', { body })

/** A PowerPoint file of one's own opened as a deck, to revise: it comes back as that file, only the changed slides made anew. */
export const importDeck = (file: File) => {
  const form = new FormData()
  form.append('file', file)
  return api<Deck>('/api/decks/import', { body: form })
}

export const changeDeck = (id: string, body: { change: string; slide?: number }) => api<Deck>(`/api/decks/${id}/ask`, { body })

export const editDeck = (id: string, body: { title?: string; slides?: Slide[]; templateId?: string; note?: string; look?: DeckLook }) => api<Deck>(`/api/decks/${id}`, { method: 'PUT', body })

export const removeDeck = (id: string) => api(`/api/decks/${id}`, { method: 'DELETE' })

export const makePicture = (id: string, index: number) => api<Deck>(`/api/decks/${id}/slides/${index}/picture`, { body: {} })

export const refreshDeck = (id: string) => api<Deck>(`/api/decks/${id}/refresh`, { body: {} })

export const restoreDeck = (id: string, version: number) => api<Deck>(`/api/decks/${id}/versions/${version}/restore`, { body: {} })

/** A deck's theme as the browser draws it: its template's, else its built-in design's. */
export function themeFor(config: DeckConfig | undefined, templateId: string | null, look: DeckLook | undefined) {
  return templateId ? config?.templates.find((t) => t.id === templateId)?.theme : config?.designs.find((d) => d.name === (look?.design ?? 'arena'))?.theme
}

/** The built-in look's template id, when choosing one. */
export const BuiltIn = '00000000-0000-0000-0000-000000000000'

export const layoutLabels: Record<Layout, string> = {
  title: 'Title',
  section: 'Section',
  agenda: 'Agenda',
  bullets: 'Points',
  two: 'Two columns',
  comparison: 'Comparison',
  chart: 'Chart',
  table: 'Table',
  stats: 'Big numbers',
  cards: 'Cards',
  process: 'Process',
  timeline: 'Timeline',
  picture: 'Picture',
  quote: 'Quote',
  closing: 'Closing',
}

export const chartLabels: Record<ChartType, string> = {
  bar: 'Bars',
  hbar: 'Bars across',
  stacked: 'Stacked bars',
  line: 'A line',
  area: 'Areas',
  pie: 'A pie',
  doughnut: 'A doughnut',
  scatter: 'Points (x, y)',
}

export const designLabels: Record<string, string> = { arena: 'Arena', midnight: 'Midnight (dark)', paper: 'Paper', bold: 'Bold', minimal: 'Minimal' }

/** How many items each layout of items shows at most, as the API keeps them. */
export const mostItems: Partial<Record<Layout, number>> = { stats: 4, cards: 4, process: 5, timeline: 6, agenda: 8 }

export const defaultLook: DeckLook = { design: 'arena', footer: null, numbers: true, transition: 'none' }

export const transitionLabels: Record<Transition, string> = {
  none: 'At once', fade: 'Fade', push: 'Push', wipe: 'Wipe', split: 'Split', cover: 'Cover', uncover: 'Uncover', zoom: 'Zoom', dissolve: 'Dissolve', blinds: 'Blinds',
  checker: 'Checkerboard', circle: 'Circle', diamond: 'Diamond', wheel: 'Wheel', comb: 'Comb', bars: 'Random bars',
}

export const animationLabels: Record<Animation, string> = {
  none: 'None', fade: 'Fade in', fly: 'Fly in', zoom: 'Zoom in', wipe: 'Wipe', dissolve: 'Dissolve', blinds: 'Blinds', wheel: 'Wheel', circle: 'Circle',
}

export const shapeLabels: Record<ShapeKind, string> = {
  rect: 'Rectangle', round: 'Rounded rectangle', ellipse: 'Ellipse', triangle: 'Triangle', diamond: 'Diamond', pentagon: 'Pentagon', hexagon: 'Hexagon', star: 'Star', heart: 'Heart',
  cloud: 'Cloud', 'arrow-right': 'Arrow right', 'arrow-left': 'Arrow left', 'arrow-up': 'Arrow up', 'arrow-down': 'Arrow down', chevron: 'Chevron', callout: 'Callout', plus: 'Plus',
  donut: 'Donut', line: 'Line',
}

/** The colours a shape may take from the look: its theme's. */
export const themeColors = ['accent1', 'accent2', 'accent3', 'accent4', 'accent5', 'accent6', 'tx1', 'tx2', 'bg1', 'bg2'] as const

export const speedLabels = { slow: 'Slow', med: 'Medium', fast: 'Fast' } as const

export const mostShapes = 12

/** The steps a slide's animation takes: clicks before everything is in (none without an animation). */
export function animationSteps(slide: Slide): number {
  if (!slide.animation || slide.animation === 'none') return 0
  const shapes = slide.shapes?.length ?? 0
  if (slide.build !== 'items') return 1
  const listed = (slide.bullets?.length ?? 0) + (slide.left?.length ?? 0) + (slide.right?.length ?? 0) + (slide.items?.length ?? 0)
  return Math.max(listed, 1) + shapes
}

/** A deck chart as a query result, for the data chart: a column of names, a column for each series. */
export function chartResult(chart: DeckChart): DataResult {
  return {
    columns: [{ name: 'Category', type: 'text' }, ...chart.series.map((s) => ({ name: s.name, type: 'number' as const }))],
    rows: chart.categories.map((c, i) => [c, ...chart.series.map((s) => s.values[i] ?? null)]),
    truncated: false,
    milliseconds: 0,
  }
}

/** WCAG's relative luminance of a #RRGGBB colour. */
function luminance(hex: string) {
  const c = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((v) => (v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4))
  return 0.2126 * c[0]! + 0.7152 * c[1]! + 0.0722 * c[2]!
}

/** The theme's dark words or its paper, whichever reads on a colour (as the PowerPoint file chooses). */
export function readableOn(fill: string, ink: string, paper: string) {
  const ratio = (a: number, b: number) => (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05)
  const l = luminance(fill)
  return ratio(l, luminance(ink)) > ratio(l, luminance(paper)) ? ink : paper
}

/** The keyframes that draw each transition in the browser (a few share one: checkerboard dissolves, bars and blinds wipe, a wheel opens as a circle). */
export const transitionKeyframes: Record<Exclude<Transition, 'none'>, string> = {
  fade: 'deck-t-fade', push: 'deck-t-push', cover: 'deck-t-push', uncover: 'deck-t-uncover', wipe: 'deck-t-wipe', split: 'deck-t-split', comb: 'deck-t-comb', blinds: 'deck-t-blinds',
  zoom: 'deck-t-zoom', dissolve: 'deck-t-dissolve', checker: 'deck-t-dissolve', circle: 'deck-t-circle', wheel: 'deck-t-circle', diamond: 'deck-t-diamond', bars: 'deck-t-wipe',
}

export const speedMilliseconds = { slow: 1000, med: 600, fast: 300 } as const

/** A starter: the outline of a deck to begin new ones from (built in, the person's own, or shared by another). */
export interface Starter {
  id: string
  name: string
  /** A built-in's group, "Mine", or whose a shared one is. */
  category: string
  description: string
  outline: string
  shared: boolean
  mine: boolean
  builtIn: boolean
  slides: number
  /** The slides' titles, the first twelve. */
  titles: string[]
}

export interface Starters {
  builtIn: Starter[]
  mine: Starter[]
  shared: Starter[]
}

export const startersQuery = {
  queryKey: ['decks', 'starters'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<Starters>('/api/decks/starters', { signal }),
}

/** A deck from a starter: as it is (no words), or written for the topic on its structure. */
export const makeFromStarter = (id: string, body: { about?: string; templateId?: string; look?: DeckLook }) => api<Deck>(`/api/decks/starters/${encodeURIComponent(id)}/use`, { body })

export const saveStarter = (body: { name: string; description?: string; deckId?: string; outline?: string; shared?: boolean }) => api<Starter>('/api/decks/starters', { body })

export const changeStarter = (id: string, body: { name?: string; description?: string; outline?: string; shared?: boolean }) => api<Starter>(`/api/decks/starters/${id}`, { method: 'PUT', body })

export const removeStarter = (id: string) => api(`/api/decks/starters/${id}`, { method: 'DELETE' })
