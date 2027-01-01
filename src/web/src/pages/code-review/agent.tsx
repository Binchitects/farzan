// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { QueryError } from '@/components/app/query-state'
import { ScrollRegion } from '@/components/app/scroll-region'
import { Segmented } from '@/components/app/segmented'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Skeleton } from '@/components/ui/skeleton'
import { agentQuery, engineTitle, reviewTranscriptQuery, type AgentLimits, type AgentMessage, type ChecklistStep, type Engine } from './tasks-api'

/** The limits as they are typed: a field may be empty meanwhile. */
export type LimitFields = Record<keyof AgentLimits, string>

const fields: { key: keyof AgentLimits; label: string; hint?: string }[] = [
  { key: 'maxTurns', label: 'Turns' },
  { key: 'maxSeconds', label: 'Time (seconds)' },
  { key: 'maxTokens', label: 'Tokens', hint: 'All of the run, its checks too.' },
  { key: 'maxCost', label: 'Cost', hint: 'Empty: no limit of its own.' },
]
const machine: { key: keyof AgentLimits; label: string; hint?: string }[] = [
  { key: 'cpus', label: 'Processors' },
  { key: 'memoryMb', label: 'Memory (MB)' },
  { key: 'diskMb', label: 'Disk (MB)' },
  { key: 'wallSeconds', label: 'Its clock (seconds)', hint: 'Past it, whatever runs is ended.' },
]

export const limitFieldsOf = (l: AgentLimits) => Object.fromEntries([...fields, ...machine].map(({ key }) => [key, l[key] === null ? '' : String(l[key])])) as LimitFields

/** The limits to send, or null while one of them is no number; the server says which are too far. */
export function limitsOf(f: LimitFields): AgentLimits | null {
  const read = Object.fromEntries(Object.entries(f).map(([k, v]) => [k, v.trim() === '' ? null : Number(v)])) as unknown as AgentLimits
  return Object.entries(read).every(([k, v]) => (v === null ? k === 'maxCost' : Number.isFinite(v) && (k === 'maxCost' || Number.isInteger(v)))) ? read : null
}

/** How a task is worked on: the quick engine's fixed steps, or an agent in a sandbox, within its budget. */
export function EngineFields({ engine, onEngine, limits, onLimits }: { engine: Engine; onEngine: (e: Engine) => void; limits: LimitFields | null; onLimits: (l: LimitFields) => void }) {
  const agent = useQuery(agentQuery)
  const shown = limits ?? (agent.data ? limitFieldsOf(agent.data.limits) : null)
  const group = (title: string, hint: string, of: typeof fields) => (
    <fieldset className="grid gap-2">
      <legend className="text-sm font-medium">{title}</legend>
      <p className="text-xs text-muted-foreground">{hint}</p>
      <div className="flex flex-wrap items-start gap-3">
        {of.map(({ key, label, hint: say }) => (
          <Field key={key} label={label} hint={say} className="w-44">
            <Input type="number" min={key === 'maxCost' ? 0 : 1} step={key === 'maxCost' ? 'any' : 1} value={shown![key]} onChange={(e) => onLimits({ ...shown!, [key]: e.target.value })} />
          </Field>
        ))}
      </div>
    </fieldset>
  )
  return (
    <>
      <div className="grid gap-1.5">
        <Segmented label="Engine" value={engine} onChange={onEngine} options={(['quick', 'agentic'] as const).map((value) => ({ value, label: engineTitle[value] }))} />
        <p className="text-xs text-muted-foreground">
          {engine === 'quick'
            ? 'Fixed steps, in minutes: the places that matter are found, and each is read and checked.'
            : 'Code Arena works on a copy of the code by itself: it plans, reads across files and keeps a checklist. Slower, and it uses more tokens. It has no network, and no key but one for this run, which ends with it.'}
        </p>
      </div>
      {engine === 'agentic' && (
        <>
          {agent.error && <QueryError error={agent.error} retry={() => agent.refetch()} />}
          {agent.data?.problem && (
            <Alert variant="warning" title="It cannot run now">
              {agent.data.problem} The task can be saved; its runs fail until then.
            </Alert>
          )}
          {shown && (
            <>
              {group('Its budget', 'At the first of these it ends, and keeps what it found.', fields)}
              {group('Its sandbox', 'What the machine gives it at most.', machine)}
            </>
          )}
        </>
      )}
    </>
  )
}

const stepState = { done: { label: 'Done', variant: 'success' }, doing: { label: 'Begun', variant: 'secondary' }, blocked: { label: 'Blocked', variant: 'warning' }, todo: { label: 'Not begun', variant: 'outline' } } as const

/** The agent's own plan, each step as the run left it. */
export function ChecklistCard({ steps }: { steps: ChecklistStep[] }) {
  return (
    <Card>
      <CardHeader>
        <CardTitle>The agent&apos;s checklist</CardTitle>
        <CardDescription>
          {steps.filter((s) => s.status === 'done').length} of {steps.length} steps done as it ended.
        </CardDescription>
      </CardHeader>
      <CardContent>
        <ul className="grid gap-2" aria-label="The agent's checklist">
          {steps.map((s) => {
            const state = stepState[s.status as keyof typeof stepState] ?? { label: s.status, variant: 'outline' as const }
            return (
              <li key={`${s.repo ?? ''}#${s.id}`} className="flex items-start gap-3 text-sm">
                <Badge variant={state.variant} className="w-20 shrink-0 justify-center">
                  {state.label}
                </Badge>
                <span className="min-w-0 break-words">
                  {s.repo && <span className="text-muted-foreground">{s.repo}: </span>}
                  {s.text}
                </span>
              </li>
            )
          })}
        </ul>
      </CardContent>
    </Card>
  )
}

const who: Record<string, string> = { system: 'Its instructions', user: 'Asked', assistant: 'Agent', tool: 'Tool result' }

/** Shown as plain text: what a repository's files say is in it. */
function Message({ m }: { m: AgentMessage }) {
  return (
    <li className="grid gap-1 border-t pt-3 first:border-t-0 first:pt-0">
      <span className="text-xs font-medium text-muted-foreground">{who[m.role] ?? m.role}</span>
      {m.content && <pre className="font-sans text-sm break-words whitespace-pre-wrap">{m.content}</pre>}
      {m.tool_calls?.map((c) => (
        <code key={c.id} className="text-xs break-all whitespace-pre-wrap text-muted-foreground">
          {c.name} {c.arguments}
        </code>
      ))}
    </li>
  )
}

/** What the agent read and wrote, fetched when it is opened: it may be long. */
export function TranscriptCard({ run }: { run: string }) {
  const [open, setOpen] = useState(false)
  const transcript = useQuery({ ...reviewTranscriptQuery(run), enabled: open })
  return (
    <Card>
      <CardHeader>
        <CardTitle>The transcript</CardTitle>
        <CardDescription>What the agent read, asked and answered, as it worked.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        <div>
          <Button variant="outline" aria-expanded={open} onClick={() => setOpen(!open)}>
            {open ? 'Hide it' : 'Show it'}
          </Button>
        </div>
        {open && transcript.error && <QueryError error={transcript.error} retry={() => transcript.refetch()} />}
        {open && !transcript.error && !transcript.data && <Skeleton className="h-40" />}
        {open && transcript.data && (
          <ScrollRegion label="The transcript" className="max-h-[32rem] rounded-md border p-3">
            {transcript.data.cut && <p className="mb-3 text-xs text-muted-foreground">Only its newest messages were kept: it was too long.</p>}
            {transcript.data.sessions.map((s, i) => (
              <section key={s.repo ?? i} className="mb-4 grid gap-3 last:mb-0">
                {s.repo && <h3 className="text-sm font-semibold">{s.repo}</h3>}
                <ol className="grid gap-3">
                  {s.messages.map((m, n) => (
                    // A message has no id of its own, and the list never changes.
                    <Message key={n} m={m} />
                  ))}
                </ol>
              </section>
            ))}
          </ScrollRegion>
        )}
      </CardContent>
    </Card>
  )
}
