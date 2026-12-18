// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Download, Plus, Wallet } from 'lucide-react'
import { useState, type FormEvent } from 'react'
import { LedgerView, type Account, type Ledger, type LedgerLine } from '@/components/app/ledger'
import { QueryError } from '@/components/app/query-state'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Skeleton } from '@/components/ui/skeleton'
import { Switch } from '@/components/ui/switch'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { money } from '@/lib/format'

type Subjects = { people: { id: string; name: string }[]; groups: { id: string; name: string }[] }

const key = ['admin', 'billing']

/** Admin → Accounting: who has paid what, what they used, and what is left; with billing.write, payments are entered here. */
export function Balances({ mayWrite }: { mayWrite: boolean }) {
  const queryClient = useQueryClient()
  const accounts = useQuery({ queryKey: key, queryFn: ({ signal }) => api<Account[]>('/api/admin/billing', { signal }) })
  const [chosen, setChosen] = useState<string | null>(null)
  const [opening, setOpening] = useState(false)
  const refresh = () => queryClient.invalidateQueries({ queryKey: key })
  const account = accounts.data?.find((a) => a.id === chosen)
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <Wallet className="size-4" aria-hidden="true" /> Accounts and payments
        </CardTitle>
        <CardDescription>
          An account is a person&apos;s or a group&apos;s. What its requests cost since it was opened is taken from what was paid in; a group&apos;s pays for members without their own. A prepaid account
          that is used up refuses new requests.
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        {accounts.isPending && <Skeleton className="h-24" />}
        {accounts.error && <QueryError error={accounts.error} retry={() => accounts.refetch()} />}
        {accounts.data && (
          <div className="overflow-auto rounded-lg border" tabIndex={0} role="region" aria-label="Accounts">
            <table className="w-full text-sm">
              <thead className="text-left">
                <tr className="border-b">
                  <th className="p-2 font-medium">Account</th>
                  <th className="p-2 text-right font-medium">Paid in</th>
                  <th className="p-2 text-right font-medium">Charged</th>
                  <th className="p-2 text-right font-medium">Balance</th>
                </tr>
              </thead>
              <tbody>
                {accounts.data.map((a) => (
                  <tr key={a.id} className={a.id === chosen ? 'border-b bg-muted/50 last:border-0' : 'border-b last:border-0'}>
                    <td className="p-1">
                      <Button variant="link" className="h-auto p-1" aria-expanded={a.id === chosen} onClick={() => setChosen(a.id === chosen ? null : a.id)}>
                        {a.name}
                      </Button>{' '}
                      <Badge variant="outline">{a.kind === 'group' ? 'Group' : 'Person'}</Badge> {a.prepaid && <Badge variant="secondary">Prepaid</Badge>}
                    </td>
                    <td className="p-2 text-right tabular-nums">{money(a.paid)}</td>
                    <td className="p-2 text-right tabular-nums">{money(a.charged)}</td>
                    <td className={a.balance < 0 ? 'p-2 text-right text-destructive tabular-nums' : 'p-2 text-right tabular-nums'}>{money(a.balance)}</td>
                  </tr>
                ))}
                {accounts.data.length === 0 && (
                  <tr>
                    <td colSpan={4} className="p-4 text-center text-muted-foreground">No account is open.</td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        )}
        {mayWrite && !opening && (
          <div>
            <Button variant="outline" size="sm" onClick={() => setOpening(true)}>
              <Plus /> Open an account
            </Button>
          </div>
        )}
        {opening && (
          <Open
            taken={accounts.data ?? []}
            close={() => setOpening(false)}
            opened={(a) => {
              setChosen(a.id)
              setOpening(false)
              void refresh()
            }}
          />
        )}
        {account && <Chosen key={account.id} account={account} mayWrite={mayWrite} refresh={refresh} />}
      </CardContent>
    </Card>
  )
}

function Open({ taken, close, opened }: { taken: Account[]; close: () => void; opened: (a: Account) => void }) {
  const subjects = useQuery({ queryKey: [...key, 'subjects'], queryFn: ({ signal }) => api<Subjects>('/api/admin/billing/subjects', { signal }) })
  const [kind, setKind] = useState<'person' | 'group'>('person')
  const [subjectId, setSubject] = useState('')
  const [prepaid, setPrepaid] = useState(false)
  const open = useMutation({
    mutationFn: () => api<Account>('/api/admin/billing/accounts', { method: 'PUT', body: { kind, subjectId, prepaid } }),
    onSuccess: opened,
    onError: (e) => toast.error(errorMessage(e)),
  })
  const choices = (kind === 'person' ? subjects.data?.people : subjects.data?.groups)?.filter((s) => !taken.some((a) => a.subjectId === s.id)) ?? []
  return (
    <form
      className="flex flex-wrap items-end gap-3 rounded-xl border bg-card p-3"
      onSubmit={(e) => {
        e.preventDefault()
        open.mutate()
      }}
    >
      <Field label="For" className="w-32">
        <Select
          value={kind}
          onValueChange={(v) => {
            setKind(v as 'person' | 'group')
            setSubject('')
          }}
        >
          <SelectTrigger aria-label="For">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value="person">A person</SelectItem>
            <SelectItem value="group">A group</SelectItem>
          </SelectContent>
        </Select>
      </Field>
      <Field label="Whom" className="min-w-56">
        <Select value={subjectId} onValueChange={setSubject}>
          <SelectTrigger aria-label="Whom">
            <SelectValue placeholder="Choose" />
          </SelectTrigger>
          <SelectContent>
            {choices.map((s) => (
              <SelectItem key={s.id} value={s.id}>
                {s.name}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </Field>
      <label className="flex h-9 items-center gap-2 text-sm">
        <Switch checked={prepaid} onCheckedChange={setPrepaid} /> Prepaid
      </label>
      <Button type="submit" disabled={!subjectId || open.isPending}>
        Open
      </Button>
      <Button type="button" variant="ghost" onClick={close}>
        Cancel
      </Button>
    </form>
  )
}

function Chosen({ account, mayWrite, refresh }: { account: Account; mayWrite: boolean; refresh: () => Promise<void> }) {
  const confirm = useConfirm()
  const ledger = useQuery({ queryKey: [...key, account.id], queryFn: ({ signal }) => api<Ledger>(`/api/admin/billing/accounts/${account.id}`, { signal }) })
  const [entry, setEntry] = useState({ kind: 'payment', amount: '', method: '', reference: '', note: '' })
  const change = useMutation({
    mutationFn: ({ path, method, body }: { path: string; method: string; body: unknown }) => api(path, { method, body }),
    onSuccess: refresh,
    onError: (e) => toast.error(errorMessage(e)),
  })
  const enter = (e: FormEvent) => {
    e.preventDefault()
    change.mutate(
      { path: `/api/admin/billing/accounts/${account.id}/entries`, method: 'POST', body: { ...entry, amount: Number(entry.amount) } },
      { onSuccess: () => setEntry({ kind: entry.kind, amount: '', method: '', reference: '', note: '' }) },
    )
  }
  const reverse = async (line: LedgerLine) => {
    const ok = await confirm({ title: 'Reverse this entry?', description: `An entry of ${money(-line.amount)} is added. Both stay in the ledger.`, confirm: 'Reverse' })
    if (ok) change.mutate({ path: `/api/admin/billing/entries/${line.entry}/reverse`, method: 'POST', body: {} })
  }
  const text = (name: 'method' | 'reference' | 'note', label: string, max: number) => (
    <Field label={label}>
      <Input value={entry[name]} maxLength={max} onChange={(e) => setEntry({ ...entry, [name]: e.target.value })} />
    </Field>
  )
  return (
    <section aria-label={account.name} className="grid gap-4 rounded-xl border bg-card p-3">
      <div className="flex flex-wrap items-center gap-3">
        <h3 className="font-medium">{account.name}</h3>
        {mayWrite && (
          <label className="flex items-center gap-2 text-sm">
            <Switch
              checked={account.prepaid}
              disabled={change.isPending}
              onCheckedChange={(prepaid) => change.mutate({ path: '/api/admin/billing/accounts', method: 'PUT', body: { kind: account.kind, subjectId: account.subjectId, prepaid } })}
            />{' '}
            Prepaid
          </label>
        )}
        <Button variant="outline" size="sm" className="ml-auto" asChild>
          <a href={`/api/admin/billing/accounts/${account.id}?format=csv`} download>
            <Download /> CSV
          </a>
        </Button>
      </div>
      {mayWrite && (
        <form className="grid gap-3 sm:grid-cols-[10rem_8rem_1fr_1fr_1fr_auto] sm:items-end" onSubmit={enter}>
          <Field label="Entry">
            <Select value={entry.kind} onValueChange={(kind) => setEntry({ ...entry, kind })}>
              <SelectTrigger aria-label="Entry">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="payment">Payment</SelectItem>
                <SelectItem value="refund">Refund</SelectItem>
                <SelectItem value="adjustment">Adjustment</SelectItem>
              </SelectContent>
            </Select>
          </Field>
          <Field label="Amount">
            <Input type="number" step="any" required value={entry.amount} onChange={(e) => setEntry({ ...entry, amount: e.target.value })} />
          </Field>
          {text('method', 'Method', 100)}
          {text('reference', 'Reference', 200)}
          {text('note', 'Note', 1000)}
          <Button type="submit" disabled={change.isPending || !entry.amount}>
            Record
          </Button>
        </form>
      )}
      {ledger.isPending && <Skeleton className="h-40" />}
      {ledger.error && <QueryError error={ledger.error} retry={() => ledger.refetch()} />}
      {ledger.data && <LedgerView ledger={ledger.data} onReverse={mayWrite ? reverse : undefined} />}
    </section>
  )
}
