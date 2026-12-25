// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects

/** One step of a load test, as the service kept it. */
export interface LoadStep {
  users: number
  seconds: number
  requests: number
  ok: number
  errors: number
  errorKinds: Record<string, number>
  firstTokenP50Ms: number | null
  firstTokenP95Ms: number | null
  firstTokenP99Ms: number | null
  latencyP50Ms: number | null
  latencyP95Ms: number | null
  latencyP99Ms: number | null
  outputTokens: number
  tokensPerSecond: number
  tokensPerSecondPerUser: number | null
  peakInFlight: number
  gpuBusyPercent: number | null
  vramMiB: number | null
  powerWatts: number | null
  queueDepth: number | null
  stoppedEarly: boolean
}

export interface LoadParameters {
  startUsers: number
  stepUsers: number
  maxUsers: number
  stepSeconds: number
  thinkSeconds: number
  promptSet: string
  promptTokens: number
  maxTokens: number
  stream: boolean
  requestTimeoutSeconds: number
  stopErrorPercent: number
  kneeLatencyMs: number
  kneeErrorPercent: number
  kneePercentile: 50 | 95 | 99
}

export const defaults: LoadParameters = {
  startUsers: 1,
  stepUsers: 4,
  maxUsers: 32,
  stepSeconds: 30,
  thinkSeconds: 1,
  promptSet: 'questions',
  promptTokens: 64,
  maxTokens: 128,
  stream: true,
  requestTimeoutSeconds: 120,
  stopErrorPercent: 50,
  kneeLatencyMs: 10000,
  kneeErrorPercent: 1,
  kneePercentile: 95,
}

export const errorPercent = (s: LoadStep) => (s.requests === 0 ? 0 : (100 * s.errors) / s.requests)

export const latencyAt = (s: LoadStep, percentile: 50 | 95 | 99) => (percentile === 99 ? s.latencyP99Ms : percentile === 50 ? s.latencyP50Ms : s.latencyP95Ms)

/** The most users of the steps from the first that all stay within the limits (the service's own rule, so the knee can be asked again with other limits); null when the first is past them. */
export function kneeOf(steps: LoadStep[], latencyMs: number, errorLimit: number, percentile: 50 | 95 | 99): number | null {
  let users: number | null = null
  for (const s of steps) {
    const latency = latencyAt(s, percentile)
    if (s.ok === 0 || errorPercent(s) > errorLimit || latency === null || latency > latencyMs) break
    users = s.users
  }
  return users
}

/** The users of each step: start, then step more each time, and the most as the last. */
export function rampOf(p: Pick<LoadParameters, 'startUsers' | 'stepUsers' | 'maxUsers'>): number[] {
  const steps: number[] = []
  for (let u = p.startUsers; u <= p.maxUsers && steps.length <= 64; u += Math.max(1, p.stepUsers)) steps.push(u)
  if (steps.length > 0 && steps[steps.length - 1]! < p.maxUsers && steps.length <= 64) steps.push(p.maxUsers)
  return steps
}

export const ms = (v: number | null) => (v === null ? '—' : v >= 10000 ? `${(v / 1000).toFixed(1)} s` : v >= 1000 ? `${(v / 1000).toFixed(2)} s` : `${Math.round(v)} ms`)
export const num = (v: number | null, digits = 1) => (v === null ? '—' : v.toLocaleString(undefined, { maximumFractionDigits: digits }))

/** The error kinds of a step as words: "2 timeout, 1 http_429". */
export const kindsText = (k: Record<string, number>) =>
  Object.entries(k)
    .sort((a, b) => b[1] - a[1])
    .map(([kind, n]) => `${n} ${kind}`)
    .join(', ')
