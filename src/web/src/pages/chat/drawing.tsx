// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { MediaThumb, type Media } from '@/components/ui/media-modal'

const svgData = (svg: string) => `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`

/** What the science lab shows beside a result: a circuit's diagram (text, as Qiskit draws it) and its figures. */
export interface LabShow {
  figures?: { svg: string; label: string }[]
  diagram?: string
}

/**
 * The drawings a tool made (the science lab's molecule as RDKit draws it, a chart of counts or energies): SVGs shown as
 * pictures, so nothing in them runs, on white, as their dark lines need in either theme; each opens large.
 */
export function LabFigures({ lab }: { lab: LabShow | null | undefined }) {
  if (!lab) return null
  const figures = (lab.figures ?? []).map((f, i): Media => ({ key: String(i), kind: 'svg', name: f.label, src: svgData(f.svg), download: { href: svgData(f.svg), name: `${f.label}.svg` } }))
  return (
    <>
      {lab.diagram && (
        <pre aria-label="The circuit, drawn" className="my-2 overflow-x-auto rounded-md border bg-muted/40 p-2 font-mono text-xs leading-tight">
          {lab.diagram}
        </pre>
      )}
      {figures.map((f, i) => (
        <figure key={f.key} className="my-2">
          <MediaThumb items={figures} index={i} className="h-auto max-h-80 w-full bg-white p-1" buttonClassName="mx-auto my-2 w-full max-w-lg rounded-md border-0" />
          <figcaption className="text-center text-xs text-muted-foreground">{f.name}</figcaption>
        </figure>
      ))}
    </>
  )
}
