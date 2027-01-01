// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
/** How working hours read: their days and times, in words. */

export const dayNames = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun']
export const fullDays = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']

/** "Mon–Fri", "Sat, Sun", "Every day". */
export function daysLabel(days: number[]): string {
  const d = [...days].sort((a, b) => a - b)
  if (d.length === 7) return 'Every day'
  const runs: string[] = []
  for (let i = 0; i < d.length; ) {
    let j = i
    while (j + 1 < d.length && d[j + 1] === d[j]! + 1) j++
    runs.push(j - i >= 2 ? `${dayNames[d[i]! - 1]}–${dayNames[d[j]! - 1]}` : d.slice(i, j + 1).map((x) => dayNames[x - 1]).join(', '))
    i = j + 1
  }
  return runs.join(', ')
}

/** "08:00–18:00", "22:00–06:00 (next day)", "all day". */
export function timesLabel(start: string, end: string): string {
  if (start === end) return 'all day'
  return `${start}–${end}${end < start ? ' (next day)' : ''}`
}

/** A model's working hours now, as every API gives them (none: it is always open). */
export interface ModelHours {
  state: 'open' | 'warming' | 'closed'
  schedule: string
  time_zone: string
  /** In words: "Mon-Fri 08:00-18:00". */
  windows: string
  opens_at: string | null
  closes_at: string | null
  /** On another server only: its requests are refused here, and it stays loaded there. */
  blocked_only: boolean
}

/** A moment in the schedule's own clock: "18:00" within a day, else "Mon 08:00", and with its date past a week. */
export function whenLabel(at: string, timeZone: string, now = Date.now()): string {
  const d = new Date(at)
  const ahead = d.getTime() - now
  const time = d.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit', timeZone })
  const day = (t: number | Date) => new Intl.DateTimeFormat('en-CA', { timeZone }).format(t)
  if (day(d) === day(now)) return time
  const weekday = d.toLocaleDateString('en-GB', { weekday: 'short', timeZone })
  return ahead < 6 * 86_400_000 ? `${weekday} ${time}` : `${weekday} ${day(d)} ${time}`
}
