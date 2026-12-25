// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { LogOut } from 'lucide-react'
import { useState } from 'react'
import { useOutletContext } from 'react-router'
import { SessionItem, type SessionRow } from '@/components/app/active-sessions'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Avatar } from '@/components/ui/avatar'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Input } from '@/components/ui/input'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage, holds, type Me } from '@/lib/api'
import { ago } from '@/lib/format'

interface LoggedOn {
  userId: string
  userName: string
  displayName: string
  email: string | null
  source: string
  disabled: boolean
  online: boolean
  lastSeenAt: string
  count: number
  sessions: SessionRow[]
}

interface LoggedOnList {
  onlineWithinMinutes: number
  people: LoggedOn[]
}

const key = ['admin', 'sessions']

type Show = 'all' | 'online'

/** Admin → Logged-on users: who is signed in, with their sessions, and ending one or all of a person's. */
export function LoggedOnPage() {
  const me = useOutletContext<Me>()
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const [q, setQ] = useState('')
  const [show, setShow] = useState<Show>('all')
  const list = useQuery({ queryKey: key, queryFn: () => api<LoggedOnList>('/api/admin/sessions'), refetchInterval: 30_000 })
  const mayEnd = holds(me, 'people.passwords')
  const refresh = () => queryClient.invalidateQueries({ queryKey: key })
  const endOne = useMutation({
    mutationFn: ({ person, s }: { person: LoggedOn; s: SessionRow }) => api(`/api/admin/people/${person.userId}/sessions/${s.id}`, { method: 'DELETE' }),
    onSuccess: () => {
      toast.success('Session ended')
      void refresh()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const endAll = useMutation({
    mutationFn: (person: LoggedOn) => api(`/api/admin/people/${person.userId}/sign-out`, { body: {} }),
    onSuccess: () => {
      toast.success('Signed out everywhere')
      void refresh()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const needle = q.trim().toLowerCase()
  const all = list.data?.people ?? []
  const shown = all.filter(
    (p) =>
      (show === 'all' || p.online) &&
      (!needle || [p.userName, p.displayName, p.email ?? '', ...p.sessions.map((s) => s.ip ?? '')].some((t) => t.toLowerCase().includes(needle))),
  )
  const online = all.filter((p) => p.online).length
  return (
    <>
      <PageHeader
        title="Logged-on users"
        description={`Who is signed in in a browser. Online: active within the last ${list.data?.onlineWithinMinutes ?? 5} minutes. API keys and other apps' sign-ins are not listed.`}
      />
      <div className="mb-4 flex flex-wrap items-center gap-3">
        <Input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search by person or address" aria-label="Search logged-on users" className="max-w-xs" />
        <Segmented
          label="Show"
          value={show}
          onChange={setShow}
          options={[
            { value: 'all', label: `Signed in (${all.length})` },
            { value: 'online', label: `Online now (${online})` },
          ]}
        />
      </div>
      {list.isPending ? (
        <Skeleton className="h-32" />
      ) : list.error ? (
        <QueryError error={list.error} />
      ) : shown.length === 0 ? (
        <p className="text-sm text-muted-foreground">Nobody matches.</p>
      ) : (
        <ul className="grid gap-4" aria-label="Logged-on users">
          {shown.map((p) => (
            <li key={p.userId}>
              <Card aria-label={p.userName}>
                <CardHeader className="flex-row flex-wrap items-center justify-between gap-3">
                  <CardTitle className="flex items-center gap-2.5">
                    <Avatar name={p.displayName || p.userName} className="size-8" />
                    <span>
                      {p.displayName || p.userName}
                      <span className="block text-xs font-normal text-muted-foreground">
                        {p.userName} · last seen {ago(p.lastSeenAt)} · {p.count} {p.count === 1 ? 'session' : 'sessions'}
                      </span>
                    </span>
                    <Badge variant={p.online ? 'success' : 'outline'}>{p.online ? 'Online' : 'Idle'}</Badge>
                  </CardTitle>
                  {mayEnd && (
                    <Button
                      variant="outline"
                      size="sm"
                      loading={endAll.isPending}
                      onClick={async () => {
                        if (await confirm({ title: `Sign ${p.userName} out everywhere?`, description: 'All their sessions end, and their other apps’ sign-ins are revoked. It is recorded in the audit log.', confirm: 'Sign out', destructive: true })) endAll.mutate(p)
                      }}
                    >
                      <LogOut /> Sign out everywhere
                    </Button>
                  )}
                </CardHeader>
                <CardContent>
                  <ul className="grid gap-2" aria-label={`Sessions of ${p.userName}`}>
                    {p.sessions.map((s) => (
                      <SessionItem
                        key={s.id}
                        s={s}
                        ending={endOne.isPending}
                        onEnd={
                          mayEnd
                            ? async () => {
                                if (await confirm({ title: `End this session of ${p.userName}?`, description: 'It is recorded in the audit log.', confirm: 'End session', destructive: true })) endOne.mutate({ person: p, s })
                              }
                            : undefined
                        }
                      />
                    ))}
                  </ul>
                </CardContent>
              </Card>
            </li>
          ))}
        </ul>
      )}
    </>
  )
}
