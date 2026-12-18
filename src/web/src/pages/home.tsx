// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { PluginPanels } from '@/plugins/plugin-page'
import { useQuery } from '@tanstack/react-query'
import { CheckCircle2, XCircle } from 'lucide-react'
import type { ReactNode } from 'react'
import { Link, useOutletContext } from 'react-router'
import { Badge } from '@/components/ui/badge'
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Skeleton } from '@/components/ui/skeleton'
import { findNavItem, mayOpen } from '@/app/nav'
import { api, type Me } from '@/lib/api'
import { money } from '@/lib/format'
import { coreIntelName } from '@/lib/brand'

interface Keys {
  /** This month, every kind together. */
  spend: number
  /** Kind by kind: spent this month, their own credit, and the tightest of their groups'. */
  standing: { kind: 'chat' | 'api' | 'pictures' | 'video' | 'speech'; spent: number; credit: number | null; group: string | null; groupLeft: number | null }[] | null
}

const kindLabel = { chat: 'Chat', api: 'API keys', pictures: 'Pictures', video: 'Video', speech: 'Speech' } as const

interface Overview {
  people: number
  admins: number
  spend: number
  overCredit: string[]
  services: { name: string; purpose: string; ok: boolean; detail: string }[]
  model: string | null
}

function greeting(now = new Date()) {
  const h = now.getHours()
  return h < 5 ? 'Good evening' : h < 12 ? 'Good morning' : h < 18 ? 'Good afternoon' : 'Good evening'
}

export function HomePage() {
  const me = useOutletContext<Me>()
  const keys = useQuery({ queryKey: ['account', 'keys'], queryFn: () => api<Keys>('/api/account/keys') })
  const first = (me.displayName || me.userName).split(' ')[0]
  return (
    <div className="grid gap-8">
      <div>
        <h1 className="text-2xl font-semibold tracking-tight">
          {greeting()}, {first}
        </h1>
        <p className="mt-1 text-muted-foreground">What would you like to do?</p>
      </div>
      <PluginPanels slot="home.card" />
      <section aria-labelledby="get-started" className="grid gap-3">
        <h2 id="get-started" className="text-base font-semibold">
          Get started
        </h2>
        <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
          {startersFor(me).map(({ to, title, description, Icon }) => (
            <QuickAction key={to} to={to} icon={<Icon />} title={title} description={description} />
          ))}
        </div>
      </section>
      <Card>
        <CardHeader>
          <CardTitle>Your credit this month</CardTitle>
        </CardHeader>
        <CardContent>
          {keys.isPending ? (
            <Skeleton className="h-8 w-48" />
          ) : keys.data?.standing ? (
            <ul className="grid gap-x-6 gap-y-4 sm:grid-cols-2 lg:grid-cols-5">
              {keys.data.standing.map((s) => {
                // What binds first: their own credit or their group's.
                const left = [s.credit === null ? null : Math.max(0, s.credit - s.spent), s.groupLeft].filter((v): v is number => v !== null)
                const least = left.length ? Math.min(...left) : null
                return (
                  <li key={s.kind} className="grid content-start gap-0.5 border-l-2 pl-3">
                    <span className="text-sm text-muted-foreground">{kindLabel[s.kind]}</span>
                    <span className="text-base font-semibold tabular-nums">
                      {money(s.spent)} <span className="text-sm font-normal text-muted-foreground">{s.credit === null ? '' : `of ${money(s.credit)}`}</span>
                    </span>
                    <span className={least === 0 ? 'text-xs font-medium text-destructive-ink' : 'text-xs text-muted-foreground'}>
                      {least === null ? 'no limit' : least === 0 ? 'used up' : `${money(least)} left`}
                      {s.group && s.groupLeft !== null && least === s.groupLeft ? ` (${s.group})` : ''}
                    </span>
                  </li>
                )
              })}
            </ul>
          ) : (
            <p className="text-muted-foreground">Not available right now.</p>
          )}
        </CardContent>
      </Card>
      {(me.isAdmin || me.permissions?.includes('monitoring.read')) && <AdminSummary />}
    </div>
  )
}

/** The first steps on Home: each of the main areas, in the order people usually start. */
const starters: { to: string; title: string; description: string }[] = [
  { to: '/chat', title: 'Start a chat', description: `Ask the model; ${coreIntelName} searches your code, files and the web.` },
  { to: '/projects', title: 'Projects', description: 'A team’s repositories, goals and tasks, with cost and progress.' },
  { to: '/code', title: 'Code', description: 'An IDE in your browser: review a branch, or have the agent fix an issue.' },
  { to: '/media', title: 'Media', description: 'Pictures, video, voice and music.' },
  { to: '/studio', title: 'Automations', description: 'Agents and workflows that run on a schedule, a merge request or a form.' },
  { to: '/setup', title: 'Connect your tools', description: 'Code Arena, your API key, and setups for your editor and scripts.' },
  { to: '/skills', title: 'Skills', description: 'Slash commands for the chat and Code Arena, yours included.' },
  { to: '/meetings', title: 'Meetings', description: 'Transcripts, minutes and actions from a meeting or call.' },
  { to: '/usage', title: 'Your usage', description: 'Tokens, cache hits and cost, by model and over time.' },
]

/** The first steps this person can take: a page whose feature is off here, or that they may not open, is left out. */
function startersFor(me: Me) {
  const off = new Set(me.featuresOff ?? [])
  return starters.flatMap((s) => {
    const item = findNavItem(s.to)
    if (!item || off.has(item.feature ?? '') || !mayOpen(me, item)) return []
    if (item.permission && !me.isAdmin && !me.permissions?.includes(item.permission)) return []
    return [{ ...s, Icon: item.icon }]
  }).slice(0, 6)
}

function QuickAction({ to, icon, title, description }: { to: string; icon: ReactNode; title: string; description: string }) {
  return (
    <Link
      to={to}
      className="group flex items-start gap-3 rounded-2xl border bg-card p-5 shadow-sm outline-none focus-visible:ring-[3px] focus-visible:ring-ring"
    >
      <div className="flex size-10 shrink-0 items-center justify-center rounded-xl bg-gradient-to-br from-primary/20 to-primary/5 text-primary-ink ring-1 ring-primary/15 [&_svg]:size-5">{icon}</div>
      <div className="min-w-0">
        <p className="font-medium">{title}</p>
        <p className="text-[0.8125rem] text-muted-foreground">{description}</p>
      </div>
    </Link>
  )
}

function AdminSummary() {
  const o = useQuery({ queryKey: ['admin', 'overview'], queryFn: () => api<Overview>('/api/admin/overview'), refetchInterval: 30_000 })
  const d = o.data
  const down = d?.services.filter((s) => !s.ok) ?? []
  return (
    <Card>
      <CardHeader>
        <CardTitle>System</CardTitle>
        <CardDescription>{d?.model ? `Serving ${d.model}` : 'The stack at a glance'}</CardDescription>
        <CardAction>
          <Link to="/admin" className="text-sm font-medium text-primary-ink hover:underline">
            Overview
          </Link>
        </CardAction>
      </CardHeader>
      <CardContent>
        {o.isPending && <Skeleton className="h-16" />}
        {d && (
          <dl className="grid grid-cols-2 gap-4 sm:grid-cols-4">
            <Stat label="Services">
              {down.length === 0 ? (
                <Badge variant="success">
                  <CheckCircle2 /> All {d.services.length} up
                </Badge>
              ) : (
                <Badge variant="destructive">
                  <XCircle /> {down.length} down
                </Badge>
              )}
            </Stat>
            <Stat label="People">
              {d.people} <span className="text-sm font-normal text-muted-foreground">({d.admins} admin{d.admins === 1 ? '' : 's'})</span>
            </Stat>
            <Stat label="Spend this month">{money(d.spend)}</Stat>
            <Stat label="Over credit">{d.overCredit.length}</Stat>
          </dl>
        )}
      </CardContent>
    </Card>
  )
}

function Stat({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div>
      <dt className="text-xs font-medium text-muted-foreground">{label}</dt>
      <dd className="mt-1 text-lg font-semibold tabular-nums">{children}</dd>
    </div>
  )
}
