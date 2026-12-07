// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects

export type Band = 'on_track' | 'at_risk' | 'off_track' | 'no_data'

export interface CardKpi {
  key: string
  domain: string
  name: string
  unit: string
  description: string
  source: 'measured' | 'pulse' | 'entered'
  value: number | null
  sample: number | null
  floor: number
  target: number
  weight: number
  score: number | null
  band: Band
  enteredBy: string | null
  advice: string | null
}

export interface DomainScore {
  domain: string
  score: number | null
  band: Band
  covered: number
  gates: string[]
}

export interface Card {
  week: string
  preview: boolean
  measuredAt: string | null
  onTrack: number
  atRisk: number
  score: { score: number | null; band: Band; covered: number; domains: DomainScore[] }
  kpis: CardKpi[]
}

export interface Named {
  id: string
  name: string
}

export interface Domain {
  key: string
  name: string
  description: string
}

export interface ScorecardView {
  weeks: string[]
  groups: Named[]
  domains: Domain[]
  card: Card | null
  history: { week: string; score: number | null; band: Band; domains: Record<string, number | null> }[]
}

export interface ConfigKpi {
  key: string
  domain: string
  name: string
  unit: string
  description: string
  source: CardKpi['source']
  floor: number
  target: number
  weight: number
  companyOnly: boolean
  custom: boolean
  changed: boolean
  off: boolean
}

export interface ScorecardConfig {
  onTrack: number
  atRisk: number
  groups: string[]
  domains: (Domain & { weight: number })[]
  kpis: ConfigKpi[]
  allGroups: Named[]
}

export interface SkillRules {
  settings: { windowDays: number; dayCap: number; fullPoints: number; best: number; levels: { name: string; from: number }[]; off: string[] }
  skills: { key: string; name: string; description: string }[]
}

export const scorecardKey = ['admin', 'scorecard'] as const

export const bandText: Record<Band, string> = { on_track: 'On track', at_risk: 'At risk', off_track: 'Off track', no_data: 'No data' }
export const bandVariant: Record<Band, 'success' | 'warning' | 'destructive' | 'outline'> = { on_track: 'success', at_risk: 'warning', off_track: 'destructive', no_data: 'outline' }
export const sourceText: Record<CardKpi['source'], string> = { measured: 'Measured by Arena', pulse: 'Weekly pulse', entered: 'Typed or imported' }

export const amount = (v: number | null, unit: string) => (v === null ? '—' : `${Number(v.toFixed(2)).toLocaleString()}${unit === '%' ? '%' : unit ? ` ${unit}` : ''}`)

/** "2026-11-30" as "30 Nov – 6 Dec 2026". */
export function weekText(week: string) {
  const from = new Date(`${week}T00:00:00Z`)
  const to = new Date(from.getTime() + 6 * 86_400_000)
  const day = (d: Date, year: boolean) => d.toLocaleDateString('en-GB', { day: 'numeric', month: 'short', ...(year ? { year: 'numeric' } : {}), timeZone: 'UTC' })
  return `${day(from, false)} – ${day(to, true)}`
}
