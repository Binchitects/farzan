// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { describe, expect, it } from 'vitest'
import { kindsText, kneeOf, ms, rampOf, type LoadStep } from './load-math'

const step = (users: number, p95: number, ok = 100, errors = 0): LoadStep => ({
  users, seconds: 30, requests: ok + errors, ok, errors, errorKinds: {}, firstTokenP50Ms: null, firstTokenP95Ms: null, firstTokenP99Ms: null,
  latencyP50Ms: p95 / 2, latencyP95Ms: p95, latencyP99Ms: p95 * 1.5, outputTokens: 0, tokensPerSecond: 0, tokensPerSecondPerUser: null, peakInFlight: users,
  gpuBusyPercent: null, vramMiB: null, powerWatts: null, queueDepth: null, stoppedEarly: false,
})

describe('the knee', () => {
  const steps = [step(4, 800), step(8, 1500), step(16, 4000), step(32, 12000), step(64, 900)]
  it('is the most users whose steps all stay within the limits, as the service counts it', () => {
    expect(kneeOf(steps, 5000, 1, 95)).toBe(16)
    expect(kneeOf(steps, 10000, 1, 95)).toBe(16)
    expect(kneeOf(steps, 15000, 1, 95)).toBe(64)
    expect(kneeOf(steps, 2000, 1, 95)).toBe(8)
    expect(kneeOf(steps, 100, 1, 95)).toBeNull()
    expect(kneeOf(steps, 1000, 1, 50)).toBe(8)
    expect(kneeOf(steps, 5000, 1, 99)).toBe(8)
  })
  it('counts errors and a step with no good answer as past the limits', () => {
    expect(kneeOf([step(4, 100), step(8, 100), step(16, 100, 90, 10)], 5000, 5, 95)).toBe(8)
    expect(kneeOf([step(4, 100, 0, 5)], 5000, 100, 95)).toBeNull()
  })
})

describe('the ramp and the words', () => {
  it('goes from the start by the step up to the most', () => {
    expect(rampOf({ startUsers: 1, stepUsers: 4, maxUsers: 10 })).toEqual([1, 5, 9, 10])
    expect(rampOf({ startUsers: 16, stepUsers: 16, maxUsers: 1024 }).at(-1)).toBe(1024)
    expect(rampOf({ startUsers: 1, stepUsers: 4, maxUsers: 9 })).toEqual([1, 5, 9])
  })
  it('says times and error kinds plainly', () => {
    expect(ms(null)).toBe('—')
    expect(ms(850)).toBe('850 ms')
    expect(ms(1500)).toBe('1.50 s')
    expect(ms(25000)).toBe('25.0 s')
    expect(kindsText({ timeout: 1, http_429: 3 })).toBe('3 http_429, 1 timeout')
  })
})
