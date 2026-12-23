// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Check, Gavel, Share2, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { Link } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Input } from '@/components/ui/input'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { confirmDecision, decisionsQuery, forgetDecision, logDecision, shareDecision, sourceLabel, type Decision } from '@/lib/decisions'
import { ago } from '@/lib/format'

function Origin({ d }: { d: Decision }) {
  const words = d.sourceTitle ? `${sourceLabel(d)}: ${d.sourceTitle}` : sourceLabel(d)
  return d.link ? (
    <Link to={d.link} className="underline-offset-2 hover:underline">
      {words}
    </Link>
  ) : (
    <span>{words}</span>
  )
}

/** The decision log: what was decided and why, found again by the chat (find_decisions); drafts from meetings and rooms wait here for you. */
export function DecisionsPage() {
  const queryClient = useQueryClient()
  const view = useQuery(decisionsQuery)
  const [decision, setDecision] = useState('')
  const [why, setWhy] = useState('')
  const [find, setFind] = useState('')
  const changed = () => queryClient.invalidateQueries({ queryKey: decisionsQuery.queryKey })
  const failed = (e: unknown) => toast.error(errorMessage(e))
  const add = useMutation({
    mutationFn: () => logDecision(decision.trim(), why.trim()),
    onSuccess: async () => {
      setDecision('')
      setWhy('')
      await changed()
    },
    onError: failed,
  })
  const confirm = useMutation({ mutationFn: confirmDecision, onSuccess: changed, onError: failed })
  const share = useMutation({
    mutationFn: shareDecision,
    onSuccess: async () => {
      toast.success('Shared with the company: everyone reads it now.')
      await changed()
    },
    onError: failed,
  })
  const forget = useMutation({ mutationFn: forgetDecision, onSuccess: changed, onError: failed })
  if (view.isPending) return <PageSkeleton />
  if (view.error) return <QueryError error={view.error} retry={() => view.refetch()} />
  const v = view.data
  const words = find.trim().toLowerCase()
  const drafts = v.decisions.filter((d) => d.proposed)
  const kept = v.decisions.filter((d) => !d.proposed && (!words || d.text.toLowerCase().includes(words)))
  return (
    <>
      <PageHeader title="Decisions" description="What was decided, and why. Drafted from your meetings and rooms for you to confirm; the chat finds them when you ask what was decided." />
      {!v.on && <Alert className="mb-4">Memory is off for you or for everyone here: decisions are kept as memories, so the chat does not read them. Turn it on under Memory.</Alert>}
      {drafts.length > 0 && (
        <Card className="mb-6 border-primary/40" aria-label="Drafts">
          <CardHeader>
            <CardTitle className="text-base">Confirm these?</CardTitle>
            <CardDescription>Drafted from a meeting or a room. Nobody reads them until you confirm.</CardDescription>
          </CardHeader>
          <CardContent>
            <ul className="grid gap-2" aria-label="Drafted decisions">
              {drafts.map((d) => (
                <li key={d.id} className="flex flex-wrap items-center gap-2 rounded-lg border p-2.5 text-sm" aria-label={d.text}>
                  <span dir="auto" className="min-w-0 flex-1 [overflow-wrap:anywhere]">
                    {d.text}
                  </span>
                  <span className="text-xs text-muted-foreground">
                    <Origin d={d} />
                  </span>
                  <Button size="sm" variant="outline" className="h-7" loading={confirm.isPending && confirm.variables === d.id} onClick={() => confirm.mutate(d.id)}>
                    <Check /> Confirm
                  </Button>
                  <Button size="sm" variant="ghost" className="h-7" aria-label={`Not a decision: ${d.text}`} onClick={() => forget.mutate(d.id)}>
                    Not a decision
                  </Button>
                </li>
              ))}
            </ul>
          </CardContent>
        </Card>
      )}
      <Card className="mb-6">
        <CardHeader>
          <CardTitle className="text-base">Log a decision</CardTitle>
          <CardDescription>What was decided, and the reason if you know it. It stays yours; sharing with the company is a separate step.</CardDescription>
        </CardHeader>
        <CardContent>
          <form
            className="grid gap-2"
            onSubmit={(e) => {
              e.preventDefault()
              if (decision.trim()) add.mutate()
            }}
          >
            <Input dir="auto" aria-label="Decision" placeholder="We use Postgres for the billing ledger" value={decision} maxLength={v.maxChars} onChange={(e) => setDecision(e.target.value)} />
            <Input dir="auto" aria-label="Why" placeholder="Why (optional)" value={why} maxLength={v.maxChars} onChange={(e) => setWhy(e.target.value)} />
            <div>
              <Button type="submit" size="sm" loading={add.isPending} disabled={!decision.trim()}>
                <Gavel /> Log decision
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>
      <Input className="mb-3 max-w-sm" aria-label="Find a decision" placeholder="Find a decision" value={find} onChange={(e) => setFind(e.target.value)} />
      {kept.length === 0 ? (
        <p className="text-sm text-muted-foreground">{words ? 'No decision holds those words.' : 'No decision is logged yet.'}</p>
      ) : (
        <ul className="grid gap-2" aria-label="Decisions">
          {kept.map((d) => (
            <li key={d.id} className="grid gap-1.5 rounded-lg border bg-card p-3 text-sm" aria-label={d.text}>
              <p dir="auto" className="[overflow-wrap:anywhere]">
                {d.text}
              </p>
              <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-muted-foreground">
                <span>{ago(d.at)}</span>
                <Origin d={d} />
                {d.scope === 'company' && <Badge variant="secondary">The company's</Badge>}
                <span className="flex-1" />
                {d.mine && d.scope !== 'company' && v.keepsCompany && (
                  <Button size="sm" variant="ghost" className="h-7" aria-label={`Share with the company: ${d.text}`} onClick={() => share.mutate(d.id)}>
                    <Share2 /> Share with the company
                  </Button>
                )}
                {(d.mine || v.keepsCompany) && (
                  <Button size="icon-sm" variant="ghost" aria-label={`Forget: ${d.text}`} onClick={() => forget.mutate(d.id)}>
                    <Trash2 />
                  </Button>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
    </>
  )
}
