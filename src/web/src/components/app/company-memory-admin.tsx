// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Check, Trash2, X } from 'lucide-react'
import { useId, useState } from 'react'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import {
  companyPolicyQuery,
  companyQueueQuery,
  companyScopeLabel,
  decideShared,
  removeShared,
  setCompanyPolicy,
  type CompanyMode,
  type CompanyPolicy,
  type CompanyScope,
  type QueueItem,
} from '@/lib/company-memory'
import { ago } from '@/lib/format'

const PAGE = 50
type Shown = 'proposed' | 'approved' | 'rejected'

function Item({ m, manages, onChanged }: { m: QueueItem; manages: boolean; onChanged: () => void }) {
  const confirm = useConfirm()
  const [reason, setReason] = useState<string | null>(null)
  // Shown again as it is now, also when it was refused: its words may have changed since.
  const act = useMutation({ mutationFn: (f: () => Promise<unknown>) => f(), onSettled: onChanged, onError: (e) => toast.error(errorMessage(e)) })
  return (
    <li className="grid gap-2 rounded-lg border p-3 text-sm" aria-label={m.text}>
      <p dir="auto" className="whitespace-pre-wrap [overflow-wrap:anywhere]">
        {m.text}
      </p>
      <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-muted-foreground">
        <span>
          {m.author || 'A former colleague'}
          {m.agent && `, by the agent ${m.agent}`} · {ago(m.proposedAt)}
        </span>
        <Badge variant="outline">{m.scope === 'person' ? 'For everyone' : `For ${m.of || companyScopeLabel[m.scope].toLowerCase()}`}</Badge>
        {m.tags.map((t) => (
          <Badge key={t} variant="secondary">
            {t}
          </Badge>
        ))}
        {m.outside && <Badge variant="warning">Outside today&apos;s limits: not read</Badge>}
        {m.decidedBy && (
          <span>
            {m.state} by {m.decidedBy}
          </span>
        )}
        {m.reason && <span dir="auto">“{m.reason}”</span>}
        <span className="ms-auto flex flex-wrap items-center gap-1">
          {m.state !== 'approved' && (
            <Button size="sm" variant="outline" className="h-7" aria-label={`Approve: ${m.text}`} loading={act.isPending} onClick={() => act.mutate(() => decideShared(m.id, m.version, true))}>
              <Check /> Approve
            </Button>
          )}
          {m.state !== 'rejected' && (
            <Button size="sm" variant="ghost" className="h-7" aria-label={`${m.state === 'approved' ? 'Stop sharing' : 'Reject'}: ${m.text}`} onClick={() => setReason('')}>
              <X /> {m.state === 'approved' ? 'Stop sharing' : 'Reject'}
            </Button>
          )}
          {manages && (
            <Button
              size="icon-sm"
              variant="ghost"
              className="size-7"
              aria-label={`Remove: ${m.text}`}
              onClick={async () => {
                if (await confirm({ title: 'Remove this memory?', description: 'It is deleted for good, for its author too.', confirm: 'Remove', destructive: true })) act.mutate(() => removeShared(m.id))
              }}
            >
              <Trash2 />
            </Button>
          )}
        </span>
      </div>
      {reason !== null && (
        <form
          className="flex items-center gap-2"
          onSubmit={(e) => {
            e.preventDefault()
            act.mutate(() => decideShared(m.id, m.version, false, reason.trim()))
            setReason(null)
          }}
        >
          <Input autoFocus dir="auto" className="h-8" maxLength={300} value={reason} onChange={(e) => setReason(e.target.value)} placeholder="Why, for its author (optional)" aria-label="Why it is not approved" />
          <Button type="submit" size="sm" variant="outline">
            {m.state === 'approved' ? 'Stop sharing' : 'Reject'}
          </Button>
          <Button type="button" size="sm" variant="ghost" onClick={() => setReason(null)}>
            Cancel
          </Button>
        </form>
      )}
    </li>
  )
}

/** What people and agents shared: waiting, approved and rejected. What someone took back is not here. */
export function CompanyMemoryQueue({ manages }: { manages: boolean }) {
  const queryClient = useQueryClient()
  const [state, setState] = useState<Shown>('proposed')
  const [skip, setSkip] = useState(0)
  const queue = useQuery(companyQueueQuery(state, skip))
  const q = queue.data
  return (
    <section aria-label="Shared by people and agents">
      <h2 className="text-lg font-semibold">Shared by people and agents</h2>
      <p className="mb-3 text-sm text-muted-foreground">Nobody reads one before you approve it as it is. Approved, it is given to others&apos; answers as a note, not as an order; look for words that try to be one.</p>
      {q?.mode === 'off' && <Alert className="mb-3">The company&apos;s memory is off: nobody shares, and what is approved is not read.</Alert>}
      <Segmented
        label="Which"
        value={state}
        onChange={(s) => {
          setState(s)
          setSkip(0)
        }}
        options={(['proposed', 'approved', 'rejected'] as const).map((s) => ({ value: s, label: `${{ proposed: 'Waiting', approved: 'Approved', rejected: 'Rejected' }[s]}${q ? ` (${q.counts[s]})` : ''}` }))}
      />
      <div className="mt-3">
        {queue.isPending ? (
          <PageSkeleton />
        ) : queue.error ? (
          <QueryError error={queue.error} retry={() => queue.refetch()} />
        ) : q!.items.length === 0 ? (
          <p className="text-sm text-muted-foreground">{state === 'proposed' ? 'Nothing waits for you.' : 'None.'}</p>
        ) : (
          <ul className="grid gap-2" aria-label="Shared memories">
            {q!.items.map((m) => (
              <Item key={`${m.id}:${m.version}:${m.state}`} m={m} manages={manages} onChanged={() => void queryClient.invalidateQueries({ queryKey: ['company-memory'] })} />
            ))}
          </ul>
        )}
      </div>
      {q && (skip > 0 || q.counts[state] > skip + PAGE) && (
        <div className="mt-3 flex gap-2">
          <Button size="sm" variant="outline" disabled={skip === 0} onClick={() => setSkip(Math.max(0, skip - PAGE))}>
            Previous
          </Button>
          <Button size="sm" variant="outline" disabled={q.counts[state] <= skip + PAGE} onClick={() => setSkip(skip + PAGE)}>
            Next
          </Button>
        </div>
      )}
    </section>
  )
}

const modes: { value: CompanyMode; label: string; help: string }[] = [
  { value: 'off', label: 'Off', help: 'Nobody shares, and nothing is read: at once, what is approved too.' },
  { value: 'limited', label: 'Limited', help: 'Only the scopes, groups, projects and tags below are taken and read. You still approve each memory.' },
  { value: 'approval', label: 'On', help: 'Every scope and tag. You approve each memory.' },
]
const scopes: CompanyScope[] = ['person', 'team', 'project']
const lines = (s: string) =>
  s
    .split(/[\n,]/)
    .map((x) => x.trim())
    .filter(Boolean)

/** Some of a list, by ticking; none ticked is any. */
function Pick({ legend, all, chosen, onChange }: { legend: string; all: { id: string; name: string }[]; chosen: string[]; onChange: (ids: string[]) => void }) {
  return (
    <fieldset className="grid gap-1">
      <legend className="mb-1 text-sm font-medium">{legend}</legend>
      <div className="grid max-h-40 gap-1 overflow-y-auto rounded-md border p-2 text-sm">
        {all.length === 0 && <span className="text-muted-foreground">There are none.</span>}
        {all.map((x) => (
          <label key={x.id} className="flex items-center gap-1.5">
            <input type="checkbox" className="size-4 accent-primary" checked={chosen.includes(x.id)} onChange={(e) => onChange(e.target.checked ? [...chosen, x.id] : chosen.filter((c) => c !== x.id))} />
            {x.name}
          </label>
        ))}
      </div>
    </fieldset>
  )
}

function Words({ label, help, value, onChange }: { label: string; help: string; value: string; onChange: (v: string) => void }) {
  const id = useId()
  return (
    <div className="grid gap-1">
      <Label htmlFor={id}>{label}</Label>
      <Input id={id} value={value} onChange={(e) => onChange(e.target.value)} aria-describedby={`${id}-help`} />
      <p id={`${id}-help`} className="text-xs text-muted-foreground">
        {help}
      </p>
    </div>
  )
}

function PolicyForm({ policy }: { policy: CompanyPolicy }) {
  const queryClient = useQueryClient()
  const [p, setP] = useState(policy)
  const [tags, setTags] = useState(policy.tags.join(', '))
  const [repositories, setRepositories] = useState(policy.repositories.join(', '))
  const [agents, setAgents] = useState(policy.agentsOff.join(', '))
  const save = useMutation({
    mutationFn: () =>
      setCompanyPolicy({
        mode: p.mode, scopes: p.scopes, groups: p.groups, projects: p.projects, repositories: lines(repositories), tags: lines(tags), agentsOff: lines(agents),
        maxChars: p.maxChars, keepDays: p.keepDays, undecidedDays: p.undecidedDays,
      }),
    onSuccess: async () => {
      toast.success('Saved: it holds from now on.')
      await queryClient.invalidateQueries({ queryKey: ['company-memory'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const number = (key: 'maxChars' | 'keepDays' | 'undecidedDays', label: string, min: number, max: number) => (
    <label className="grid gap-1 text-sm font-medium">
      {label}
      <Input type="number" min={min} max={max} className="w-32" value={p[key]} onChange={(e) => setP({ ...p, [key]: Number(e.target.value) })} />
    </label>
  )
  return (
    <form
      className="grid gap-4"
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      <div className="grid gap-1">
        <Segmented label="Mode" value={p.mode} onChange={(mode) => setP({ ...p, mode })} options={modes} />
        <p className="text-xs text-muted-foreground">{modes.find((m) => m.value === p.mode)!.help}</p>
      </div>
      {p.mode === 'limited' && (
        <div className="grid gap-4 rounded-lg border p-3">
          <fieldset className="flex flex-wrap items-center gap-4 text-sm">
            <legend className="mb-1 text-sm font-medium">May be shared with</legend>
            {scopes.map((s) => (
              <label key={s} className="flex items-center gap-1.5">
                <input type="checkbox" className="size-4 accent-primary" checked={p.scopes.includes(s)} onChange={(e) => setP({ ...p, scopes: e.target.checked ? [...p.scopes, s] : p.scopes.filter((x) => x !== s) })} />
                {companyScopeLabel[s]}
              </label>
            ))}
          </fieldset>
          {p.scopes.length === 0 && <Alert>No one is ticked, so nothing is shared or read.</Alert>}
          <div className="grid gap-4 sm:grid-cols-2">
            {p.scopes.includes('team') && <Pick legend="Only these groups (none ticked: any)" all={p.allGroups} chosen={p.groups} onChange={(groups) => setP({ ...p, groups })} />}
            {p.scopes.includes('project') && <Pick legend="Only these projects (none ticked, and no repository below: any)" all={p.allProjects} chosen={p.projects} onChange={(projects) => setP({ ...p, projects })} />}
          </div>
          {p.scopes.includes('project') && <Words label="Only these repositories" help="host/group/name, with commas." value={repositories} onChange={setRepositories} />}
          <Words label="Only these tags" help="With commas. Empty: any. Else a memory needs at least one, and no other." value={tags} onChange={setTags} />
        </div>
      )}
      <Words label="Agents that may neither read nor share" help="By name, with commas. An agent of Arena's is held to it; Code Arena and API keys say their agents' names themselves." value={agents} onChange={setAgents} />
      <div className="flex flex-wrap gap-4">
        {number('maxChars', 'Longest memory (characters)', 50, p.mostChars)}
        {number('keepDays', 'Keep approved (days, 0: for good)', 0, 3650)}
        {number('undecidedDays', 'Keep the others (days, 0: for good)', 0, 3650)}
      </div>
      <Button type="submit" className="w-fit" loading={save.isPending}>
        Save
      </Button>
    </form>
  )
}

/** On, limited or off, what may be shared, and how long it is kept. */
export function CompanyMemoryPolicyCard() {
  const policy = useQuery(companyPolicyQuery)
  return (
    <Card className="mt-6" aria-label="Policy">
      <CardHeader>
        <CardTitle className="text-base">What may be shared</CardTitle>
        <CardDescription>Each person also turns sharing on for themselves, and for their agents, on their Memory page. A secret is refused wherever it is found.</CardDescription>
      </CardHeader>
      <CardContent>{policy.data ? <PolicyForm key={JSON.stringify(policy.data)} policy={policy.data} /> : policy.error ? <QueryError error={policy.error} retry={() => policy.refetch()} /> : <PageSkeleton />}</CardContent>
    </Card>
  )
}
