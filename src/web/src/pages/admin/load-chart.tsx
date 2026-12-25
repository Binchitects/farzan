// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { categorical } from '@/components/charts/palette'

export interface Curve {
  name: string
  points: { x: number; y: number | null }[]
  dashed?: boolean
}

const W = 560
const H = 200
const PAD = { l: 52, r: 12, t: 10, b: 28 }

const nice = (max: number) => {
  if (max <= 0) return 1
  const p = 10 ** Math.floor(Math.log10(max))
  const n = max / p
  return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * p
}

/**
 * A curve of the steps' numbers against their users (throughput, latency): a line and its points for each series, the knee
 * as a vertical line. A table of the same numbers is beside it, so the chart is not the only way to read them.
 */
export function LoadChart({ title, curves, knee, format }: { title: string; curves: Curve[]; knee: number | null; format: (v: number) => string }) {
  const dark = typeof document !== 'undefined' && document.documentElement.classList.contains('dark')
  const colors = categorical[dark ? 'dark' : 'light']
  const xs = curves.flatMap((c) => c.points.map((p) => p.x))
  const ys = curves.flatMap((c) => c.points.map((p) => p.y).filter((y): y is number => y !== null))
  if (xs.length === 0 || ys.length === 0) return <p className="text-sm text-muted-foreground">{title}: no numbers yet.</p>
  const [x0, x1] = [Math.min(...xs), Math.max(...xs)]
  const top = nice(Math.max(...ys))
  const sx = (x: number) => PAD.l + (x1 === x0 ? (W - PAD.l - PAD.r) / 2 : ((x - x0) / (x1 - x0)) * (W - PAD.l - PAD.r))
  const sy = (y: number) => PAD.t + (1 - y / top) * (H - PAD.t - PAD.b)
  const ticks = [0, 0.25, 0.5, 0.75, 1].map((f) => f * top)
  const users = [...new Set(xs)].sort((a, b) => a - b)
  return (
    <figure className="grid gap-1">
      <figcaption className="text-sm font-medium">{title}</figcaption>
      <svg viewBox={`0 0 ${W} ${H}`} role="img" aria-label={`${title}, by users`} className="w-full max-w-2xl">
        {ticks.map((t) => (
          <g key={t}>
            <line x1={PAD.l} x2={W - PAD.r} y1={sy(t)} y2={sy(t)} className="stroke-border" strokeWidth={1} />
            <text x={PAD.l - 6} y={sy(t) + 4} textAnchor="end" className="fill-muted-foreground text-[10px]">{format(t)}</text>
          </g>
        ))}
        {users.map((u) => (
          <text key={u} x={sx(u)} y={H - 10} textAnchor="middle" className="fill-muted-foreground text-[10px]">{u}</text>
        ))}
        {knee !== null && (
          <g>
            <line x1={sx(knee)} x2={sx(knee)} y1={PAD.t} y2={H - PAD.b} className="stroke-foreground" strokeDasharray="4 3" strokeWidth={1.5} />
            <text x={sx(knee) + 4} y={PAD.t + 10} className="fill-foreground text-[10px] font-medium">knee: {knee}</text>
          </g>
        )}
        {curves.map((c, i) => {
          const color = colors[i % colors.length]!
          const pts = c.points.filter((p): p is { x: number; y: number } => p.y !== null)
          return (
            <g key={c.name}>
              <polyline fill="none" stroke={color} strokeWidth={2} strokeDasharray={c.dashed ? '5 3' : undefined} points={pts.map((p) => `${sx(p.x)},${sy(p.y)}`).join(' ')} />
              {pts.map((p) => (
                <circle key={p.x} cx={sx(p.x)} cy={sy(p.y)} r={3} fill={color} />
              ))}
            </g>
          )
        })}
      </svg>
      <ul className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-muted-foreground" aria-label={`${title}: lines`}>
        {curves.map((c, i) => (
          <li key={c.name} className="flex items-center gap-1.5">
            <span aria-hidden="true" className="inline-block h-0.5 w-4" style={{ background: colors[i % colors.length] }} />
            {c.name}
          </li>
        ))}
      </ul>
    </figure>
  )
}
