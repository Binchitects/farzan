// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Ban, Unlock } from 'lucide-react'
import { useState, type FormEvent } from 'react'
import { Link, useOutletContext } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage, type Me } from '@/lib/api'
import { when } from '@/lib/format'

interface NetworkView {
  mine: string | null
  allow: string
  block: string
  admins: string
  owners: string
  keys: string
  bans: { id: string; address: string; login: string | null; reason: string; failures: number; createdAt: string; until: string }[]
}

const key = ['admin', 'security', 'network'] as const
const lines = (list: string) =>
  list
    .split('\n')
    .map((l) => (l.includes('#') ? l.slice(0, l.indexOf('#')) : l).trim())
    .filter(Boolean)

const REASONS: Record<string, string> = {
  guessing: 'Too many wrong passwords from it',
  'account-guessing': 'Too many wrong passwords for one account',
  admin: 'By an admin',
}

/**
 * Admin → Security → Network: who may reach Arena and from where. The addresses kept from signing in by themselves (too many
 * wrong passwords) with Unblock; the block list with Block and Unblock; and the lists of Settings → Network access (all
 * addresses, admins', Owners', API keys'), each said in words. Every change is audited; none may shut out the person making it.
 */
export function SecurityNetworkPage() {
  const me = useOutletContext<Me>()
  const may = me.isAdmin || !!me.permissions?.includes('settings.manage')
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const view = useQuery({ queryKey: key, queryFn: ({ signal }) => api<NetworkView>('/api/admin/security/network', { signal }) })
  const refresh = () => queryClient.invalidateQueries({ queryKey: key })
  const [address, setAddress] = useState('')
  const lift = useMutation({
    mutationFn: (id: string) => api(`/api/admin/security/network/bans/${id}/lift`, { body: {} }),
    onSuccess: () => (toast.success('Unblocked'), refresh()),
    onError: (e) => toast.error(errorMessage(e)),
  })
  const block = useMutation({
    mutationFn: (a: string) => api('/api/admin/security/network/block', { body: { address: a } }),
    onSuccess: () => (toast.success('Blocked'), setAddress(''), refresh()),
    onError: (e) => toast.error(errorMessage(e)),
  })
  const unblock = useMutation({
    mutationFn: (a: string) => api('/api/admin/security/network/unblock', { body: { address: a } }),
    onSuccess: () => (toast.success('Unblocked'), refresh()),
    onError: (e) => toast.error(errorMessage(e)),
  })
  if (view.isPending) return <Skeleton className="h-40" />
  if (view.error) return <QueryError error={view.error} retry={() => view.refetch()} />
  const v = view.data
  const blocked = lines(v.block)
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    if (await confirm({ title: `Block ${address.trim()}?`, description: 'Every request from it is refused at once, sign-in and API keys included. It is audited.', confirm: 'Block', destructive: true }))
      block.mutate(address.trim())
  }
  const said = (list: string, empty: string) => (lines(list).length === 0 ? empty : `${lines(list).length} line${lines(list).length === 1 ? '' : 's'}: ${lines(list).slice(0, 4).join(', ')}${lines(list).length > 4 ? '…' : ''}`)
  return (
    <>
      <PageHeader
        title="Network"
        description={`Who may reach Arena and from where. You are at ${v.mine ?? 'an address the app cannot see'}: no change here or in Settings may shut that out.`}
      />
      <div className="grid gap-4">
        <Card>
          <CardHeader>
            <CardTitle>Kept from signing in</CardTitle>
          </CardHeader>
          <CardContent className="grid gap-2 text-sm">
            <p className="text-muted-foreground">
              Addresses that tried too many wrong passwords, by themselves for a while (Settings → Sign-in and sessions says how many and how long). Every replica refuses them.
            </p>
            {v.bans.length === 0 ? (
              <p>None now.</p>
            ) : (
              <ul className="grid gap-2" aria-label="Kept from signing in">
                {v.bans.map((b) => (
                  <li key={b.id} className="flex flex-wrap items-center gap-2 rounded-md border px-3 py-2">
                    <code>{b.address}</code>
                    {b.login && <Badge variant="outline">only as {b.login}</Badge>}
                    <span className="text-muted-foreground">
                      {REASONS[b.reason] ?? b.reason} ({b.failures} failures), {when(b.createdAt)}; until {new Date(b.until).toLocaleString()}
                    </span>
                    {may && (
                      <Button size="sm" variant="outline" className="ml-auto" loading={lift.isPending && lift.variables === b.id} onClick={() => lift.mutate(b.id)}>
                        <Unlock /> Unblock
                      </Button>
                    )}
                  </li>
                ))}
              </ul>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Blocked addresses</CardTitle>
          </CardHeader>
          <CardContent className="grid gap-3 text-sm">
            <p className="text-muted-foreground">Refused whatever else allows them: the web, the API, the gateway and Core Intel.</p>
            {blocked.length === 0 ? (
              <p>None.</p>
            ) : (
              <ul className="grid gap-1" aria-label="Blocked addresses">
                {blocked.map((l) => (
                  <li key={l} className="flex items-center gap-2">
                    <code>{l}</code>
                    {may && (
                      <Button size="sm" variant="ghost" loading={unblock.isPending && unblock.variables === l} onClick={() => unblock.mutate(l)}>
                        <Unlock /> Unblock
                      </Button>
                    )}
                  </li>
                ))}
              </ul>
            )}
            {may && (
              <form onSubmit={(e) => void submit(e)} className="flex flex-wrap items-end gap-2">
                <Field label="Block an address or range" className="w-64">
                  <Input value={address} onChange={(e) => setAddress(e.target.value)} placeholder="203.0.113.7 or 203.0.113.0/24" />
                </Field>
                <Button type="submit" variant="outline" disabled={!address.trim()} loading={block.isPending}>
                  <Ban /> Block
                </Button>
              </form>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle>Allowed addresses</CardTitle>
          </CardHeader>
          <CardContent className="grid gap-1 text-sm">
            <p>
              <span className="font-medium">Everyone: </span>
              {said(v.allow, 'every address may reach Arena.')}
            </p>
            <p>
              <span className="font-medium">Admins (every Admin page): </span>
              {said(v.admins, 'wherever Arena is reached.')}
            </p>
            <p>
              <span className="font-medium">Owners: </span>
              {said(v.owners, 'as the admins.')}
            </p>
            <p>
              <span className="font-medium">API keys: </span>
              {said(v.keys, 'from every address that may reach Arena.')} Who may make keys at all: <Link to="/admin/access" className="text-primary-ink underline-offset-2 hover:underline">Access</Link>.
            </p>
            <Link to="/admin/settings#network-access" className="mt-2 w-fit text-primary-ink underline-offset-2 hover:underline">
              Change the lists in Settings → Network access
            </Link>
          </CardContent>
        </Card>
      </div>
    </>
  )
}
