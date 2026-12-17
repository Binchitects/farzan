// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { Activity, Cpu, FileSearch, Gauge, HardDrive, LayoutDashboard, LineChart, ScrollText, SearchCode, Server, Users } from 'lucide-react'
import { Link, useParams } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { DashboardView } from '@/components/dashboards/dashboard-view'
import type { DashboardDef } from '@/components/dashboards/types'
import { api } from '@/lib/api'
import { coreIntelName } from '@/lib/brand'

interface Listed {
  uid: string
  title: string
  /** llm (the model and its users), system or hardware: each is seen with its own permission. */
  area: 'llm' | 'system' | 'hardware'
  /** The area's own dashboard, listed first. */
  main: boolean
  panels: number
  supported: number
}

const areas: { key: Listed['area']; title: string; who: string }[] = [
  { key: 'llm', title: 'LLM and users', who: 'with usage.read' },
  { key: 'system', title: 'System', who: 'with monitoring.read' },
  { key: 'hardware', title: 'Hardware', who: 'with hardware.read' },
]

/** What each dashboard is for, and its icon: the files hold only their titles. */
const about: Record<string, { icon: typeof LineChart; text: string }> = {
  'llm-users': { icon: Users, text: 'The model at work and the people using it: requests, tokens, speed and cost, the line, and who uses what.' },
  system: { icon: Activity, text: "The stack's services: their health and alerts, their traffic and errors, the line, and the host they run on." },
  hardware: { icon: Cpu, text: 'The machine, with one GPU, many or none: what it has, how busy it is, where the models run and what holds them back.' },
  'llm-overview': { icon: LineChart, text: 'Requests, tokens, cost and latency at the gateway, and the engine behind it.' },
  'stack-performance': { icon: Gauge, text: 'Throughput, time to first token, queues and the cache: how fast the model answers.' },
  'stack-health': { icon: Activity, text: 'Which services answer, the alerts firing now, and Prometheus itself.' },
  resources: { icon: Cpu, text: 'CPU, memory and GPU of the machine and of each service.' },
  'gpu-hardware': { icon: Server, text: 'The GPU: utilisation, memory, temperature, power and clocks.' },
  'host-containers': { icon: HardDrive, text: 'The host and each container: CPU, memory, disk and network.' },
  'stack-logs': { icon: ScrollText, text: 'Every service’s logs, by container, searchable, and their volume.' },
  'core-intel': { icon: SearchCode, text: `Who asked ${coreIntelName} what: tool calls, people, refusals and timings.` },
  'stack-indexing': { icon: FileSearch, text: `${coreIntelName}’s index runs: repositories, files, symbols and failures.` },
}

export function DashboardsPage() {
  const list = useQuery({ queryKey: ['dashboards'], queryFn: ({ signal }) => api<Listed[]>('/api/dashboards/', { signal }) })
  if (list.isPending) return <PageSkeleton />
  if (list.error) return <QueryError error={list.error} retry={() => list.refetch()} />
  // Usage by person is on the Usage page; each area's own dashboard first, then its detail.
  const shown = list.data.filter((d) => d.uid !== 'usage-by-user')
  return (
    <>
      <PageHeader title="Dashboards" description="The stack at work, in three areas with their own permissions. Every panel queries Prometheus, Loki or the gateway's database." />
      <div className="grid gap-8">
        {areas.map((area) => {
          const here = shown.filter((d) => d.area === area.key).sort((a, b) => Number(b.main) - Number(a.main))
          if (here.length === 0) return null
          return (
            <section key={area.key} aria-labelledby={`area-${area.key}`} className="grid gap-3">
              <h2 id={`area-${area.key}`} className="text-sm font-semibold">
                {area.title} <span className="font-normal text-muted-foreground">· {area.who}</span>
              </h2>
              <ul className="grid divide-y-2 divide-background rounded-lg bg-muted/60" aria-label={area.title}>
                {here.map((d) => {
                  const a = about[d.uid] ?? { icon: LayoutDashboard, text: '' }
                  return (
                    <li key={d.uid}>
                      <Link
                        to={`/admin/dashboards/${d.uid}`}
                        className="group flex items-start gap-3 px-4 py-3 outline-none transition-colors hover:bg-accent focus-visible:ring-[3px] focus-visible:ring-ring focus-visible:ring-inset"
                      >
                        <a.icon className="mt-0.5 size-4 shrink-0 text-muted-foreground group-hover:text-primary-ink" aria-hidden="true" />
                        <span className="grid min-w-0 flex-1 gap-0.5">
                          <span className="font-medium">{d.title}</span>
                          <span className="text-[0.8125rem] text-muted-foreground">{a.text}</span>
                        </span>
                        <span className="shrink-0 text-xs text-muted-foreground tabular-nums">
                          {d.main ? 'The area’s dashboard · ' : ''}
                          {d.panels} panels
                        </span>
                      </Link>
                    </li>
                  )
                })}
              </ul>
            </section>
          )
        })}
      </div>
    </>
  )
}

export function DashboardPage() {
  const { uid = '' } = useParams()
  const def = useQuery({ queryKey: ['dashboard', uid], queryFn: ({ signal }) => api<DashboardDef>(`/api/dashboards/${uid}`, { signal }) })
  return (
    <>
      <PageHeader
        title={def.data?.title ?? 'Dashboard'}
        description={about[uid]?.text}
        actions={
          <Link to="/admin/dashboards" className="text-sm font-medium text-primary-ink underline-offset-2 hover:underline">
            All dashboards
          </Link>
        }
      />
      <DashboardView key={uid} uid={uid} />
    </>
  )
}
