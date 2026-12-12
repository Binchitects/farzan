// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { Undo2 } from 'lucide-react'
import { TimeChart } from '@/components/charts/time-chart'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { money, when } from '@/lib/format'

export interface Account {
  id: string
  kind: 'person' | 'group'
  subjectId: string
  name: string
  prepaid: boolean
  createdAt: string
  paid: number
  charged: number
  balance: number
}

export interface LedgerLine {
  at: string
  kind: string
  what: string
  amount: number
  balance: number
  requests?: number | null
  entry?: string | null
  method?: string | null
  reference?: string | null
  note?: string | null
  by?: string | null
  reversed: boolean
}

export interface Ledger {
  account: Account
  from: string
  to: string
  opening: number
  closing: number
  lines: LedgerLine[]
  days: { day: string; charged: number; paid: number; balance: number }[]
}

const kinds: Record<string, string> = { payment: 'Payment', refund: 'Refund', adjustment: 'Adjustment', reversal: 'Reversal', charges: 'Charges', recalculation: 'Recalculation' }

/** An account over its window: what was charged and paid each day, the balance, and every line, newest first. */
export function LedgerView({ ledger, onReverse }: { ledger: Ledger; onReverse?: (line: LedgerLine) => void }) {
  const points = (of: (d: Ledger['days'][number]) => number) => ledger.days.map((d) => [Date.parse(d.day), of(d)] as [number, number])
  const span = { from: Date.parse(ledger.from), to: Date.parse(ledger.to) }
  return (
    <div className="grid gap-4">
      <div className="grid gap-4 xl:grid-cols-2">
        <TimeChart series={[{ name: 'Balance', points: points((d) => d.balance) }]} unit="currencyUSD" label="Balance over time" height={220} {...span} />
        <TimeChart
          series={[
            { name: 'Charged', points: points((d) => d.charged) },
            { name: 'Paid in', points: points((d) => d.paid) },
          ]}
          unit="currencyUSD"
          bars
          label="Charged and paid each day"
          height={220}
          {...span}
        />
      </div>
      <p className="text-sm text-muted-foreground">
        {money(ledger.opening)} at the start of the window, {money(ledger.closing)} at its end. Charges are a day and a model each.
      </p>
      <div className="max-h-96 overflow-auto rounded-lg border" tabIndex={0} role="region" aria-label="Ledger lines">
        <table className="w-full text-sm">
          <thead className="sticky top-0 bg-card text-left">
            <tr className="border-b">
              <th className="p-2 font-medium">When</th>
              <th className="p-2 font-medium">What</th>
              <th className="p-2 text-right font-medium">Amount</th>
              <th className="p-2 text-right font-medium">Balance</th>
              {onReverse && <th className="p-2"><span className="sr-only">Reverse</span></th>}
            </tr>
          </thead>
          <tbody>
            {[...ledger.lines].reverse().map((l, i) => (
              <tr key={l.entry ?? `${l.at} ${l.kind} ${l.what} ${i}`} className="border-b last:border-0">
                <td className="p-2 align-top whitespace-nowrap">{when(l.at)}</td>
                <td className="p-2 align-top">
                  <span className="mr-2 inline-flex gap-1">
                    <Badge variant="outline">{kinds[l.kind] ?? l.kind}</Badge>
                    {l.reversed && <Badge variant="secondary">Reversed</Badge>}
                  </span>
                  {l.requests != null ? `${l.what}, ${l.requests} ${l.requests === 1 ? 'request' : 'requests'}` : l.kind === 'charges' ? l.what : [l.method, l.reference, l.note, l.by].filter(Boolean).join(' · ')}
                </td>
                <td className="p-2 text-right align-top tabular-nums">{money(l.amount)}</td>
                <td className="p-2 text-right align-top tabular-nums">{money(l.balance)}</td>
                {onReverse && (
                  <td className="p-1 text-right align-top">
                    {l.entry && !l.reversed && l.kind !== 'reversal' && (
                      <Button variant="ghost" size="sm" onClick={() => onReverse(l)}>
                        <Undo2 /> Reverse
                      </Button>
                    )}
                  </td>
                )}
              </tr>
            ))}
            {ledger.lines.length === 0 && (
              <tr>
                <td colSpan={5} className="p-4 text-center text-muted-foreground">Nothing in this window.</td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
    </div>
  )
}
