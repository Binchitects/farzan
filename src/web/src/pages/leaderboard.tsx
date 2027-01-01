// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { EyeOff, Scale, Trophy } from 'lucide-react'
import { Link, useOutletContext } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { TimeWindow } from '@/components/app/time-window'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { DataTable, type ColumnDef } from '@/components/ui/data-table'
import { EmptyState } from '@/components/ui/empty-state'
import { api, ApiError, holds, type Me } from '@/lib/api'
import { formatValue } from '@/lib/format'
import { allTime, reportPresets } from '@/lib/time'
import { useTimeWindow } from '@/lib/use-time-window'
import { weekText } from '@/pages/admin/scorecard-api'
import { PeopleByCode } from '@/pages/code-metrics'

/** A model's place: its Elo rating and its votes ("ties" counts tie and both bad; "bad" the second alone). */
export interface Standing {
  model: string
  rating: number
  matches: number
  wins: number
  losses: number
  ties: number
  bad: number
  winRate: number
}

export interface Board {
  votes: number
  people: number
  models: Standing[]
}

const right = { className: 'text-right tabular-nums' }
const count = (id: string, header: string, value: (s: Standing) => number): ColumnDef<Standing & { place: number }> => ({
  id,
  header,
  accessorFn: value,
  meta: right,
})

const boardColumns: ColumnDef<Standing & { place: number }>[] = [
  { id: 'place', header: '#', accessorKey: 'place', meta: { className: 'tabular-nums text-muted-foreground' } },
  {
    id: 'model',
    header: 'Model',
    accessorKey: 'model',
    cell: ({ row: { original: s } }) => (
      <span className="inline-flex items-center gap-1.5 font-medium">
        {s.place === 1 && <Trophy className="size-3.5 text-warning-ink" aria-label="First" />}
        {s.model}
      </span>
    ),
  },
  { id: 'rating', header: 'Rating', accessorKey: 'rating', meta: { className: 'text-right font-semibold tabular-nums' } },
  { ...count('winRate', 'Win rate', (s) => s.winRate), cell: ({ row }) => formatValue(row.original.winRate, 'percentunit', 0) },
  count('wins', 'Won', (s) => s.wins),
  count('losses', 'Lost', (s) => s.losses),
  count('tied', 'Tied', (s) => s.ties - s.bad),
  count('bad', 'Both bad', (s) => s.bad),
  count('matches', 'Votes', (s) => s.matches),
]

/** The models by rating, with their votes. */
export function LeaderboardTable({ board, label }: { board: Board; label: string }) {
  return (
    <DataTable
      columns={boardColumns}
      data={board.models.map((s, i) => ({ ...s, place: i + 1 }))}
      noun="models"
      label={label}
      compact
      getRowId={(s) => s.model}
      initialSorting={[{ id: 'place', desc: false }]}
    />
  )
}

/** The company's models on its own questions: the arena's votes, for everyone unless an admin keeps it to the admins. */
export function LeaderboardPage() {
  const me = useOutletContext<Me>()
  // The votes cast in a window, in the address; every vote until one is chosen.
  const time = useTimeWindow({ from: allTime.from, to: 'now' })
  const q = useQuery({
    queryKey: ['arena', 'leaderboard', time.key],
    queryFn: ({ signal }) => api<{ public: boolean; board: Board }>(`/api/arena/leaderboard?${time.query()}`, { signal }),
  })
  const hidden = q.error instanceof ApiError && q.error.http === 403
  return (
    <>
      <PageHeader
        title="Leaderboard"
        description="The company's models on its own questions (compared blind in the chat, each vote moving an Elo rating), and its people by the skills they have practised."
        actions={!hidden && <TimeWindow value={time.range} onChange={time.set} presets={[allTime, ...reportPresets]} />}
      />
      {q.isPending && <PageSkeleton />}
      {hidden && (
        <EmptyState icon={EyeOff} title="Your admins keep the leaderboard to themselves">
          Compare in the chat still works: you see which model was which after each vote.
        </EmptyState>
      )}
      {q.error && !hidden && <QueryError error={q.error} retry={() => q.refetch()} />}
      {q.data &&
        (q.data.board.models.length === 0 ? (
          <EmptyState icon={Scale} title={time.range.from === allTime.from ? 'No votes yet' : 'No votes in this time'}>
            Turn on <strong>Compare</strong> in the chat's message box: two models answer your next question side by side, and your vote lands here.{' '}
            <Link to="/chat" className="font-medium text-foreground underline-offset-2 hover:underline">
              Open the chat
            </Link>
          </EmptyState>
        ) : (
          <Card>
            <CardHeader>
              <CardTitle>Models by rating</CardTitle>
              <CardDescription>
                {q.data.board.votes.toLocaleString()} {q.data.board.votes === 1 ? 'vote' : 'votes'} from {q.data.board.people.toLocaleString()} {q.data.board.people === 1 ? 'person' : 'people'}. Every model starts at 1000; a win against a stronger model counts more.
                {!q.data.public && ' Only admins see this page (Settings → Chat → Arena leaderboard for everyone).'}
              </CardDescription>
            </CardHeader>
            <CardContent>
              <LeaderboardTable board={q.data.board} label="Leaderboard" />
            </CardContent>
          </Card>
        ))}
      {!hidden && <People />}
      {holds(me, 'reviews.admin') && <PeopleByCode />}
    </>
  )
}

interface Ranked {
  id: string
  name: string
  score: number
  level: string
  topSkill: string | null
}

type Place = Ranked & { place: number; me: boolean }

const peopleColumns: ColumnDef<Place>[] = [
  { id: 'place', header: '#', accessorKey: 'place', meta: { className: 'tabular-nums text-muted-foreground' } },
  {
    id: 'name',
    header: 'Person',
    accessorKey: 'name',
    cell: ({ row: { original: p } }) => (
      <span className="inline-flex items-center gap-1.5 font-medium">
        {p.place === 1 && <Trophy className="size-3.5 text-warning-ink" aria-label="First" />}
        {p.name}
        {p.me && <Badge variant="secondary">You</Badge>}
      </span>
    ),
  },
  { id: 'score', header: 'Score', accessorFn: (p) => Math.round(p.score), meta: { className: 'text-right font-semibold tabular-nums' } },
  { id: 'level', header: 'Level', accessorKey: 'level' },
  { id: 'top', header: 'Strongest skill', accessorFn: (p) => p.topSkill ?? '' },
]

/** The people by what they have practised (Your account says how it is worked out). */
function People() {
  const q = useQuery({
    queryKey: ['arena', 'people'],
    queryFn: ({ signal }) => api<{ week: string | null; people: Ranked[]; me: string }>('/api/arena/people', { signal }),
    retry: false,
  })
  if (!q.data) return q.error ? <QueryError error={q.error} retry={() => q.refetch()} /> : null
  const { people, me, week } = q.data
  if (people.length === 0) return null
  return (
    <Card className="mt-6">
      <CardHeader>
        <CardTitle>People by skills</CardTitle>
        <CardDescription>
          From the kinds of work each person did in Arena and on how many days, not from volume or from what they wrote.{week ? ` As of ${weekText(week)}.` : ''} It says what was
          practised here, not how good anyone's work is. <Link to="/account#skills" className="font-medium text-foreground underline-offset-2 hover:underline">Your skills</Link>
        </CardDescription>
      </CardHeader>
      <CardContent>
        <DataTable
          columns={peopleColumns}
          data={people.map((p, i) => ({ ...p, place: i + 1, me: p.id === me }))}
          noun="people"
          label="People"
          compact
          getRowId={(p) => p.id}
          initialSorting={[{ id: 'place', desc: false }]}
        />
      </CardContent>
    </Card>
  )
}
