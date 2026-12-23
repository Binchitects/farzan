// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { Box, Film, Images, LayoutGrid, Mic, Music, PenTool, Sparkles, Workflow, type LucideIcon } from 'lucide-react'
import { NavLink } from 'react-router'
import { useQuery } from '@tanstack/react-query'
import { cn } from '@/lib/utils'
import { mediaConfigQuery, vectorConfigQuery, type MediaConfig, type Shown } from './media-api'

export type ModuleKey = 'picture' | 'vector' | 'video' | 'speech' | 'music' | '3d' | 'graphs'

export interface MediaModule {
  key: ModuleKey
  label: string
  icon: LucideIcon
  about: string
  /** The gradient behind its icon. */
  tint: string
  /** What its results are in the gallery. */
  kind?: Shown
  has: (config: MediaConfig, vector: boolean) => boolean
}

export const mediaModules: MediaModule[] = [
  { key: 'picture', label: 'Picture', icon: Images, about: 'From words, in the style, light and shape you choose.', tint: 'from-sky-500 to-blue-600', kind: 'picture', has: () => true },
  { key: 'vector', label: 'Vector', icon: PenTool, about: 'Illustrations, diagrams and icons as moving SVG.', tint: 'from-emerald-500 to-teal-600', kind: 'vector', has: (_, vector) => vector },
  { key: 'video', label: 'Video', icon: Film, about: 'Narrated stories, or a clip that sets a picture moving.', tint: 'from-rose-500 to-pink-600', kind: 'video', has: (c) => !!c.video && !!c.picture },
  { key: 'speech', label: 'Speech', icon: Mic, about: 'Words spoken, in its own voice or one you may use.', tint: 'from-amber-500 to-orange-600', kind: 'sound', has: (c) => c.voice },
  { key: 'music', label: 'Music', icon: Music, about: 'Songs and backing tracks, with lyrics if you like.', tint: 'from-violet-500 to-purple-600', kind: 'sound', has: (c) => c.music },
  { key: '3d', label: '3D', icon: Box, about: 'A model you can turn, download and print.', tint: 'from-cyan-500 to-sky-600', kind: 'model', has: (c) => !!c.model3d },
  { key: 'graphs', label: 'Media Builder Graph', icon: Workflow, about: 'Chain the modules together, by hand or from a sentence.', tint: 'from-fuchsia-500 to-indigo-600', has: () => true },
]

/** The modules this install has for this person (all of them until that is known). */
export function useModules() {
  const config = useQuery(mediaConfigQuery)
  const vector = useQuery(vectorConfigQuery)
  return { config, modules: config.data ? mediaModules.filter((m) => m.has(config.data, !!vector.data)) : [] }
}

const tab =
  'flex min-h-10 shrink-0 items-center gap-2 rounded-lg px-3 text-sm font-semibold whitespace-nowrap text-muted-foreground transition outline-none hover:bg-muted hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring aria-[current=page]:bg-primary aria-[current=page]:text-primary-foreground'

/** The studio's own bar, on each of its pages: its modules, bold, and the gallery apart. */
export function MediaNav() {
  const { modules } = useModules()
  return (
    <nav aria-label="Media studio" className="mb-6 flex flex-wrap items-center gap-1 rounded-xl border bg-card p-1.5">
      <NavLink to="/media" end className={tab}>
        <Sparkles className="size-4" aria-hidden="true" /> Studio
      </NavLink>
      {modules.map((m) => (
        <NavLink key={m.key} to={`/media/${m.key}`} className={tab}>
          <m.icon className="size-4" aria-hidden="true" /> {m.label}
        </NavLink>
      ))}
      <span className="mx-1 h-6 w-px shrink-0 bg-border sm:ml-auto" aria-hidden="true" />
      <NavLink to="/media/gallery" className={cn(tab, 'border')}>
        <LayoutGrid className="size-4" aria-hidden="true" /> Gallery
      </NavLink>
    </nav>
  )
}
