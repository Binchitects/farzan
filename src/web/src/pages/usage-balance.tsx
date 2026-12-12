// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { LedgerView, type Account, type Ledger } from '@/components/app/ledger'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { api } from '@/lib/api'
import { money } from '@/lib/format'

/** The account that pays for one's requests, where one is open: what is left, and, of one's own, its lines. Nothing where none is. */
export function MyBalance() {
  const mine = useQuery({ queryKey: ['usage', 'me', 'balance'], queryFn: ({ signal }) => api<{ account: Account | null; ledger: Ledger | null }>('/api/billing/me', { signal }) })
  const account = mine.data?.account
  if (!account) return null
  return (
    <Card>
      <CardHeader>
        <CardTitle>
          {account.prepaid ? 'Prepaid balance' : 'Balance'}: <span className={account.balance < 0 ? 'text-destructive' : undefined}>{money(account.balance)}</span>
        </CardTitle>
        <CardDescription>
          {account.kind === 'group' ? `The account of ${account.name} pays for your requests. ` : ''}
          {money(account.paid)} paid in, {money(account.charged)} charged.{account.prepaid ? ' When it is used up, new requests are refused until a payment is recorded.' : ''}
        </CardDescription>
      </CardHeader>
      {mine.data?.ledger && (
        <CardContent>
          <LedgerView ledger={mine.data.ledger} />
        </CardContent>
      )}
    </Card>
  )
}
