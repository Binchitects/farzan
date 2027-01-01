// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { describe, expect, it } from 'vitest'
import { daysLabel, timesLabel, whenLabel } from './hours'

describe('working hours in words', () => {
  it('names runs of days, and single days', () => {
    expect(daysLabel([1, 2, 3, 4, 5])).toBe('Mon–Fri')
    expect(daysLabel([6, 7])).toBe('Sat, Sun')
    expect(daysLabel([1, 3, 4, 5, 7])).toBe('Mon, Wed–Fri, Sun')
    expect(daysLabel([7, 1, 2, 3, 4, 5, 6])).toBe('Every day')
  })

  it('says when a window runs past midnight or all day', () => {
    expect(timesLabel('08:00', '18:00')).toBe('08:00–18:00')
    expect(timesLabel('22:00', '06:00')).toBe('22:00–06:00 (next day)')
    expect(timesLabel('00:00', '00:00')).toBe('all day')
  })

  it('says a moment by the clock of the schedule, with its day when it is another and its date past a week', () => {
    const now = Date.parse('2027-01-01T20:00:00Z')
    expect(whenLabel('2027-01-01T22:30:00Z', 'Europe/Berlin', now)).toBe('23:30')
    // Past midnight there, though not here.
    expect(whenLabel('2027-01-01T23:30:00Z', 'Europe/Berlin', now)).toBe('Sat 00:30')
    expect(whenLabel('2027-01-04T07:00:00Z', 'Europe/Berlin', now)).toBe('Mon 08:00')
    expect(whenLabel('2027-01-11T07:00:00Z', 'Europe/Berlin', now)).toBe('Mon 2027-01-11 08:00')
  })
})
