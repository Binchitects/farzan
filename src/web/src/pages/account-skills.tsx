// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { Segmented } from '@/components/app/segmented'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { weekText } from './admin/scorecard-api'

interface MySkills {
  scored: boolean
  windowDays: number
  best: number
  dayCap: number
  levels: { name: string; from: number }[]
  skills: { key: string; name: string; description: string; next: string }[]
  mine: {
    now: { score: number; level: string; skills: { key: string; score: number; days: number }[] }
    since: string | null
    moved: { key: string; change: number; days: number }[]
    history: { week: string; score: number; level: string }[]
  } | null
}

const signed = (v: number) => (v > 0 ? `+${Math.round(v * 10) / 10}` : `${Math.round(v * 10) / 10}`)

/** A person's own skills: what is counted first, then the score, each skill, what moved, and what would move it. */
export function YourSkills() {
  const q = useQuery({ queryKey: ['account', 'skills'], queryFn: ({ signal }) => api<MySkills>('/api/account/skills', { signal }), retry: false })
  const d = q.data
  if (!d) return null
  const mine = d.mine
  const names = new Map(d.skills.map((s) => [s.key, s]))
  const next = mine?.now.level ? d.levels.filter((l) => l.from > mine.now.score).sort((a, b) => a.from - b.from)[0] : undefined
  return (
    <Card id="skills">
      <CardHeader>
        <CardTitle>Your skills</CardTitle>
        <CardDescription>
          Worked out from what you did in Arena in the last {d.windowDays} days: which kinds of work, on how many days. Not from what you wrote. Your score is the average of your{' '}
          {d.best} best skills. Others see your name, score and level on the <Link to="/leaderboard" className="font-medium underline-offset-2 hover:underline">Leaderboard</Link>.
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        {!mine ? (
          <p className="text-sm text-muted-foreground">You are not scored: processing of your data is restricted.</p>
        ) : (
          <>
            <p className="flex flex-wrap items-baseline gap-2">
              <span className="text-3xl font-semibold tabular-nums" aria-label="Your score">{Math.round(mine.now.score)}</span>
              <span className="text-sm text-muted-foreground">of 100</span>
              <Badge>{mine.now.level}</Badge>
              {next && <span className="text-sm text-muted-foreground">{next.name} from {next.from}</span>}
            </p>
            <ul className="grid gap-3" aria-label="Skills">
              {mine.now.skills.map((s) => {
                const skill = names.get(s.key)
                const change = mine.moved.find((m) => m.key === s.key)?.change
                return (
                  <li key={s.key} className="grid gap-1 text-sm">
                    <div className="flex items-baseline justify-between gap-2">
                      <span className="font-medium">{skill?.name ?? s.key}</span>
                      <span className="tabular-nums">
                        {Math.round(s.score)}
                        {change !== undefined && <span className={change > 0 ? 'ms-1 text-success-ink' : 'ms-1 text-muted-foreground'}>{signed(change)}</span>}
                      </span>
                    </div>
                    <div className="h-1.5 overflow-hidden rounded-full bg-muted" aria-hidden="true">
                      <div className="h-full rounded-full bg-primary" style={{ width: `${s.score}%` }} />
                    </div>
                    <p className="text-xs text-muted-foreground">
                      {s.days === 0 ? skill?.description : `On ${s.days} ${s.days === 1 ? 'day' : 'days'}.`}
                      {s.score < 100 && skill && ` Next: ${skill.next}`}
                    </p>
                  </li>
                )
              })}
            </ul>
            <p className="text-xs text-muted-foreground">
              {mine.since ? `Changes are since the week kept, ${weekText(mine.since)}.` : 'Your first week is not kept yet.'} A day counts once; more the same day adds a little, up to {d.dayCap} things.
            </p>
            {mine.history.length > 1 && (
              <details className="text-sm">
                <summary className="cursor-pointer font-medium">History</summary>
                <ul className="mt-2 grid gap-1" aria-label="History">
                  {[...mine.history].reverse().map((w) => (
                    <li key={w.week} className="flex justify-between gap-2">
                      <span className="text-muted-foreground">{weekText(w.week)}</span>
                      <span className="tabular-nums">{Math.round(w.score)} · {w.level}</span>
                    </li>
                  ))}
                </ul>
              </details>
            )}
          </>
        )}
      </CardContent>
    </Card>
  )
}

interface Pulse {
  week: string
  answer: { satisfaction: number; helped: number } | null
}

const scale = ['1', '2', '3', '4', '5'].map((v) => ({ value: v, label: v }))

/** The week's two questions. Answering is never required; only totals are shown. */
export function WeeklyPulse() {
  const queryClient = useQueryClient()
  const q = useQuery({ queryKey: ['pulse'], queryFn: ({ signal }) => api<Pulse>('/api/pulse', { signal }), retry: false })
  const [chosen, setChosen] = useState<{ satisfaction?: string; helped?: string }>({})
  const satisfaction = chosen.satisfaction ?? q.data?.answer?.satisfaction.toString() ?? ''
  const helped = chosen.helped ?? q.data?.answer?.helped.toString() ?? ''
  const send = useMutation({
    mutationFn: () => api('/api/pulse', { method: 'PUT', body: { satisfaction: Number(satisfaction), helped: Number(helped) } }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['pulse'] })
      toast.success('Thank you. You can change it until the week ends.')
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  if (!q.data) return null
  const questions = [
    { key: 'satisfaction' as const, text: 'Are you satisfied with Arena?', value: satisfaction },
    { key: 'helped' as const, text: 'Did it help you get work done?', value: helped },
  ]
  return (
    <Card>
      <CardHeader>
        <CardTitle>This week's pulse</CardTitle>
        <CardDescription>
          Two questions, 1 (not at all) to 5 (very much). Only totals are shown, and only when at least 3 people answered. You need not answer.
          {q.data.answer && ' You answered this week.'}
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        {questions.map((x) => (
          <div key={x.key} className="flex flex-wrap items-center justify-between gap-2">
            <span className="text-sm">{x.text}</span>
            <Segmented label={x.text} value={x.value} onChange={(v) => setChosen((c) => ({ ...c, [x.key]: v }))} options={scale} />
          </div>
        ))}
        <div>
          <Button variant="outline" disabled={!satisfaction || !helped || send.isPending} onClick={() => send.mutate()}>
            {q.data.answer ? 'Change my answer' : 'Send'}
          </Button>
        </div>
      </CardContent>
    </Card>
  )
}
