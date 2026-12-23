// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { Brush, Eraser, Trash2, Undo2 } from 'lucide-react'
import { useId, useState } from 'react'
import { Button } from '@/components/ui/button'

/** The longest painting the server keeps, in characters. */
const MOST = 40_000

interface Stroke {
  /** How wide, in thousandths of the picture's longer side; under 0: rubbed out. */
  width: number
  points: string
}

/** A painting as its setting holds it: "width:x,y x,y;…", all in thousandths of the picture's longer side. */
export function readStrokes(text: string): Stroke[] {
  return text.split(';').flatMap((s) => {
    const [width, points] = s.split(':')
    return points && Number.isFinite(Number(width)) ? [{ width: Number(width), points }] : []
  })
}

const write = (strokes: Stroke[]) => strokes.map((s) => `${s.width}:${s.points}`).join(';')

/** Where a picture is to be changed, painted over it; kept as strokes, so it can be undone and painted on later. */
export function StrokePaint({ picture, value, onChange }: { picture: string; value: string; onChange: (value: string) => void }) {
  const [size, setSize] = useState({ w: 1000, h: 1000 })
  const [width, setWidth] = useState(80)
  const [erase, setErase] = useState(false)
  const [going, setGoing] = useState<string[] | null>(null)
  const id = useId()
  const strokes = readStrokes(value)
  const all = going ? [...strokes, { width: erase ? -width : width, points: going.join(' ') }] : strokes
  const at = (e: React.PointerEvent) => {
    const box = e.currentTarget.getBoundingClientRect()
    return [Math.round(((e.clientX - box.left) / box.width) * size.w), Math.round(((e.clientY - box.top) / box.height) * size.h)] as const
  }
  const end = () => {
    if (!going) return
    setGoing(null)
    const next = write(all)
    if (next.length <= MOST) onChange(next)
  }
  return (
    <div className="grid gap-2">
      <div className="relative overflow-hidden rounded-md border bg-muted">
        <img
          src={picture}
          alt="What is painted over"
          draggable={false}
          className="w-full"
          onLoad={(e) => {
            const { naturalWidth: w, naturalHeight: h } = e.currentTarget
            const k = 1000 / Math.max(w, h, 1)
            setSize({ w: Math.round(w * k), h: Math.round(h * k) })
          }}
        />
        <svg
          viewBox={`0 0 ${size.w} ${size.h}`}
          role="img"
          aria-label="Paint over the part to change"
          className="absolute inset-0 size-full cursor-crosshair touch-none"
          onPointerDown={(e) => {
            e.currentTarget.setPointerCapture?.(e.pointerId)
            const [x, y] = at(e)
            setGoing([`${x},${y}`])
          }}
          onPointerMove={(e) => {
            if (!going) return
            const [x, y] = at(e)
            const [lx, ly] = going[going.length - 1].split(',').map(Number)
            // A point only where the pointer has gone some way: a long stroke stays short to keep.
            if (Math.hypot(x - lx, y - ly) >= 6) setGoing([...going, `${x},${y}`])
          }}
          onPointerUp={end}
          onPointerCancel={end}
        >
          <mask id={id} maskUnits="userSpaceOnUse" x="0" y="0" width={size.w} height={size.h}>
            {all.map((s, i) => {
              const colour = s.width > 0 ? '#fff' : '#000'
              const [first] = s.points.split(' ')
              return s.points === first ? (
                <circle key={i} cx={first.split(',')[0]} cy={first.split(',')[1]} r={Math.abs(s.width) / 2} fill={colour} />
              ) : (
                <polyline key={i} points={s.points} fill="none" stroke={colour} strokeWidth={Math.abs(s.width)} strokeLinecap="round" strokeLinejoin="round" />
              )
            })}
          </mask>
          <rect width={size.w} height={size.h} fill="#ec4899" fillOpacity={0.55} mask={`url(#${id})`} />
        </svg>
      </div>
      <div className="flex flex-wrap items-center gap-1">
        <Button type="button" size="icon-sm" variant={erase ? 'ghost' : 'secondary'} aria-label="Paint" aria-pressed={!erase} onClick={() => setErase(false)}>
          <Brush />
        </Button>
        <Button type="button" size="icon-sm" variant={erase ? 'secondary' : 'ghost'} aria-label="Rub out" aria-pressed={erase} onClick={() => setErase(true)}>
          <Eraser />
        </Button>
        <input type="range" min={10} max={300} step={5} value={width} aria-label="How wide the brush is" className="min-w-20 flex-1 accent-primary" onChange={(e) => setWidth(Number(e.target.value))} />
        <Button type="button" size="icon-sm" variant="ghost" aria-label="Take back the last stroke" disabled={strokes.length === 0} onClick={() => onChange(write(strokes.slice(0, -1)))}>
          <Undo2 />
        </Button>
        <Button type="button" size="icon-sm" variant="ghost" aria-label="Clear the painting" disabled={strokes.length === 0} onClick={() => onChange('')}>
          <Trash2 />
        </Button>
      </div>
      {value.length > MOST * 0.9 && <p className="text-xs text-muted-foreground">Almost full: use a wider brush, or clear it.</p>}
    </div>
  )
}
