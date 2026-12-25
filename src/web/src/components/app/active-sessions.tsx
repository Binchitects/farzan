// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { LogOut, Monitor } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { ago } from '@/lib/format'

/** One browser sign-in, as the server holds it. */
export interface SessionRow {
  id: string
  current: boolean
  browser: string
  system: string
  ip: string | null
  method: 'local' | 'ldap' | 'sso'
  createdAt: string
  lastSeenAt: string
  expiresAt: string
}

export const methodWords: Record<SessionRow['method'], string> = { local: 'Password', ldap: 'Company directory', sso: 'Company sign-in' }

/** One session: the browser and system, the address, when it began and was last used, how it signed in; and what ends it. */
export function SessionItem({ s, onEnd, ending }: { s: SessionRow; onEnd?: () => void; ending?: boolean }) {
  return (
    <li className="flex items-center gap-3 rounded-lg border p-3" aria-label={`${s.browser} on ${s.system}`}>
      <Monitor className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
      <div className="grid min-w-0 flex-1 gap-0.5">
        <span className="flex flex-wrap items-center gap-2 text-sm font-medium">
          {s.browser} on {s.system}
          {s.current && <Badge variant="secondary">This session</Badge>}
          <Badge variant="outline">{methodWords[s.method]}</Badge>
        </span>
        <span className="text-xs text-muted-foreground">
          {s.ip ?? 'Unknown address'} · signed in {ago(s.createdAt)} · last active {ago(s.lastSeenAt)}
        </span>
      </div>
      {onEnd && (
        <Button variant="ghost" size="sm" onClick={onEnd} disabled={ending} aria-label={`Sign out ${s.browser} on ${s.system}`}>
          <LogOut /> Sign out
        </Button>
      )}
    </li>
  )
}

const key = ['account', 'sessions']

/** Account → Active sessions: where the person is signed in, with a sign-out for each and for all the others. */
export function ActiveSessions() {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const sessions = useQuery({ queryKey: key, queryFn: () => api<{ sessions: SessionRow[] }>('/api/account/sessions') })
  const refresh = () => queryClient.invalidateQueries({ queryKey: key })
  const end = useMutation({
    mutationFn: (s: SessionRow) => api(`/api/account/sessions/${s.id}`, { method: 'DELETE' }),
    onSuccess: () => {
      toast.success('Signed out')
      void refresh()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const endOthers = useMutation({
    mutationFn: () => api<{ ended: number }>('/api/account/sessions/end-others', { body: {} }),
    onSuccess: (r) => {
      toast.success(r.ended === 1 ? 'Signed out of 1 other session' : `Signed out of ${r.ended} other sessions`)
      void refresh()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const list = sessions.data?.sessions ?? []
  const others = list.filter((s) => !s.current)
  return (
    <Card>
      <CardHeader>
        <CardTitle>Active sessions</CardTitle>
        <CardDescription>Where you are signed in. A session you do not recognise: sign it out, then change your password.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        {sessions.isPending ? (
          <Skeleton className="h-16" />
        ) : sessions.error ? (
          <Alert variant="destructive">{errorMessage(sessions.error)}</Alert>
        ) : (
          <>
            <ul className="grid gap-2" aria-label="Active sessions">
              {list.map((s) => (
                <SessionItem
                  key={s.id}
                  s={s}
                  ending={end.isPending}
                  onEnd={async () => {
                    if (!s.current || (await confirm({ title: 'Sign out of this session?', description: 'You will have to sign in again here.', confirm: 'Sign out' }))) end.mutate(s)
                  }}
                />
              ))}
            </ul>
            {others.length > 0 && (
              <div>
                <Button variant="outline" onClick={() => endOthers.mutate()} loading={endOthers.isPending}>
                  <LogOut /> Sign out all other sessions
                </Button>
              </div>
            )}
          </>
        )}
      </CardContent>
    </Card>
  )
}
