// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { Braces, Plus, Trash2, X } from 'lucide-react'
import { useId, useRef, useState } from 'react'
import { SkillPicks } from '@/components/app/skill-picks'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Switch } from '@/components/ui/switch'
import { listQuery } from '../chat/api'
import { api } from '@/lib/api'
import { feedsKey, type FeedRow } from '../admin/feed-api'
import { pipelinesKey, type PipelineRow } from '../admin/pipeline-api'
import { sourcesQuery } from '../data/data-api'
import { blankSchedule, cronOf, describe, scheduleOf, weekdays, type Repeat, type Schedule } from '@/lib/schedule'
import { functionsQuery, gitlabEvents, opLabels, reviewKinds, stepLabels, toolsQuery, triggerLabels, type FlowField, type FlowStep, type FlowTrigger, type ReviewKind, type TriggerKind } from './studio-api'

/** A field whose text may hold values of the run ({{s1.text}}): a menu puts one in where the cursor is. */
function Template({ label, value, onChange, values, rows = 3, hint }: { label: string; value: string; onChange: (v: string) => void; values: { label: string; value: string }[]; rows?: number; hint?: string }) {
  const area = useRef<HTMLTextAreaElement>(null)
  const put = (v: string) => {
    const el = area.current
    const at = el?.selectionStart ?? value.length
    const end = el?.selectionEnd ?? value.length
    onChange(value.slice(0, at) + v + value.slice(end))
    requestAnimationFrame(() => {
      el?.focus()
      el?.setSelectionRange(at + v.length, at + v.length)
    })
  }
  return (
    <Field label={label} hint={hint}>
      <div className="relative">
        <Textarea ref={area} rows={rows} value={value} onChange={(e) => onChange(e.target.value)} className="pr-9 font-mono text-xs" spellCheck={false} />
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <Button type="button" variant="ghost" size="icon-sm" className="absolute top-1 right-1" aria-label={`Put a value in ${label}`}>
              <Braces />
            </Button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end" className="max-h-72 overflow-y-auto">
            {values.map((v) => (
              <DropdownMenuItem key={v.value} onSelect={() => put(v.value)}>
                <span className="flex-1">{v.label}</span>
                <code className="text-[0.7rem] text-muted-foreground">{v.value}</code>
              </DropdownMenuItem>
            ))}
          </DropdownMenuContent>
        </DropdownMenu>
      </div>
    </Field>
  )
}

function Rooms({ value, onChange }: { value: string | null | undefined; onChange: (v: string) => void }) {
  const rooms = useQuery({ ...listQuery(''), select: (all) => all.filter((c) => c.isRoom) })
  return (
    <Field label="Room" hint={rooms.data?.length === 0 ? 'You are in no room yet.' : 'A room you write in.'}>
      <Select value={value ?? ''} onValueChange={onChange}>
        <SelectTrigger>
          <SelectValue placeholder="Choose a room" />
        </SelectTrigger>
        <SelectContent>
          {(rooms.data ?? []).map((r) => (
            <SelectItem key={r.id} value={r.id}>
              {r.title}
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
    </Field>
  )
}

/** A list of names and their values (an http step's headers), each value a template. */
function Pairs({ label, value, onChange, values }: { label: string; value: Record<string, string>; onChange: (v: Record<string, string>) => void; values: { label: string; value: string }[] }) {
  const entries = Object.entries(value)
  const rename = (from: string, to: string) => onChange(Object.fromEntries(entries.map(([k, v]) => [k === from ? to : k, v])))
  return (
    <fieldset className="grid gap-2">
      <legend className="mb-1 text-sm font-medium">{label}</legend>
      {entries.map(([name, v], i) => (
        <div key={i} className="grid gap-1 rounded-lg border p-2">
          <div className="flex gap-2">
            <Input aria-label="Header name" value={name} placeholder="Authorization" className="font-mono text-xs" onChange={(e) => rename(name, e.target.value)} />
            <Button type="button" variant="ghost" size="icon-sm" aria-label={`Take out ${name}`} onClick={() => onChange(Object.fromEntries(entries.filter(([k]) => k !== name)))}>
              <X />
            </Button>
          </div>
          <Template label={`${name || 'Header'}'s value`} value={v} rows={1} values={values} onChange={(nv) => onChange({ ...value, [name]: nv })} />
        </div>
      ))}
      <Button type="button" size="sm" variant="outline" className="w-fit" onClick={() => onChange({ ...value, [`X-Header-${entries.length + 1}`]: '' })}>
        <Plus /> A header
      </Button>
    </fieldset>
  )
}

/** A step's settings, by its kind. */
export function StepEditor({ step, values, onChange, onRemove }: { step: FlowStep; values: { label: string; value: string }[]; onChange: (s: FlowStep) => void; onRemove: () => void }) {
  const uid = useId()
  const tools = useQuery(toolsQuery)
  const functions = useQuery({ ...functionsQuery(step.tool ?? ''), enabled: step.kind === 'tool' && !!step.tool })
  const sources = useQuery({ ...sourcesQuery, enabled: step.kind === 'data' })
  const pipelines = useQuery({ queryKey: pipelinesKey, retry: false, enabled: step.kind === 'pipeline', queryFn: ({ signal }) => api<PipelineRow[]>('/api/admin/pipelines', { signal }) })
  const feeds = useQuery({
    queryKey: feedsKey,
    retry: false,
    enabled: step.kind === 'feed',
    queryFn: ({ signal }) => api<FeedRow[]>('/api/admin/feeds', { signal }).then((all) => all.filter((f) => f.kind === 'push')),
  })
  const set = (change: Partial<FlowStep>) => onChange({ ...step, ...change })
  const chosen = functions.data?.find((f) => f.name === step.function)
  return (
    <div className="grid gap-3">
      <div className="flex items-center gap-2">
        <h3 className="flex-1 text-sm font-semibold">{stepLabels[step.kind]}</h3>
        <code className="text-xs text-muted-foreground">{`{{${step.id}.text}}`}</code>
        <Button variant="ghost" size="icon-sm" aria-label="Take this step out" onClick={onRemove}>
          <Trash2 />
        </Button>
      </div>
      <Field label="Name">
        <Input value={step.name ?? ''} maxLength={100} placeholder={stepLabels[step.kind]} onChange={(e) => set({ name: e.target.value })} />
      </Field>
      {(step.kind === 'ask' || step.kind === 'agent') && (
        <>
          <Template label="Prompt" value={step.prompt ?? ''} onChange={(v) => set({ prompt: v })} values={values} rows={5} />
          <SkillPicks value={step.skills ?? []} onChange={(v) => set({ skills: v.length > 0 ? v : null })} />
          <div className="flex items-center gap-2 text-sm">
            <Switch id={`${uid}-memory`} checked={step.memory !== false} onCheckedChange={(on) => set({ memory: on ? null : false })} />
            <label htmlFor={`${uid}-memory`}>Use your memories and this automation’s</label>
          </div>
          {step.kind === 'ask' && (
            <>
              <Template label="Instructions (optional)" value={step.system ?? ''} onChange={(v) => set({ system: v })} values={values} rows={2} />
              <div className="flex items-center gap-2 text-sm">
                <Switch id={`${uid}-json`} checked={!!step.json} onCheckedChange={(on) => set({ json: on })} />
                <label htmlFor={`${uid}-json`}>Answer as JSON (read its parts as {`{{${step.id}.json.…}}`})</label>
              </div>
              <div className="flex items-center gap-2 text-sm">
                <Switch id={`${uid}-small`} checked={step.model === 'small'} onCheckedChange={(on) => set({ model: on ? 'small' : null })} />
                <label htmlFor={`${uid}-small`}>The model for small steps (quicker, cheaper)</label>
              </div>
            </>
          )}
          {step.kind === 'agent' && (
            <>
              <fieldset className="grid gap-1.5">
                <legend className="mb-1 text-sm font-medium">Its tools</legend>
                <p className="text-xs text-muted-foreground">None chosen: the tools on in a new chat.</p>
                <div className="grid max-h-48 gap-1 overflow-y-auto rounded-lg border p-2">
                  {(tools.data ?? []).map((t) => (
                    <div key={t.id} className="flex items-center gap-2 text-sm">
                      <Checkbox
                        id={`${uid}-${t.id}`}
                        checked={step.tools?.includes(t.id) ?? false}
                        onCheckedChange={(on) => {
                          const next = on ? [...(step.tools ?? []), t.id] : (step.tools ?? []).filter((x) => x !== t.id)
                          set({ tools: next.length > 0 ? next : null })
                        }}
                      />
                      <label htmlFor={`${uid}-${t.id}`}>{t.title}</label>
                    </div>
                  ))}
                </div>
              </fieldset>
              <Field label="Thinking">
                <Select value={step.thinking ?? 'default'} onValueChange={(v) => set({ thinking: v === 'default' ? null : v })}>
                  <SelectTrigger>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="default">As a new chat</SelectItem>
                    <SelectItem value="off">Off</SelectItem>
                    <SelectItem value="low">Low</SelectItem>
                    <SelectItem value="medium">Medium</SelectItem>
                    <SelectItem value="high">High</SelectItem>
                  </SelectContent>
                </Select>
              </Field>
              <div className="flex items-center gap-2 text-sm">
                <Switch id={`${uid}-same`} checked={!!step.sameChat} onCheckedChange={(on) => set({ sameChat: on || null })} />
                <label htmlFor={`${uid}-same`}>Carry on one chat: each run reads the runs before</label>
              </div>
            </>
          )}
        </>
      )}
      {step.kind === 'tool' && (
        <>
          <Field label="Tool">
            <Select value={step.tool ?? ''} onValueChange={(v) => set({ tool: v, function: null, arguments: {} })}>
              <SelectTrigger>
                <SelectValue placeholder="Choose a tool" />
              </SelectTrigger>
              <SelectContent>
                {(tools.data ?? []).map((t) => (
                  <SelectItem key={t.id} value={t.id}>
                    {t.title}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          {step.tool && (
            <Field label="Function" hint={chosen?.description ?? undefined}>
              <Select value={step.function ?? ''} onValueChange={(v) => set({ function: v, arguments: Object.fromEntries((functions.data?.find((f) => f.name === v)?.parameters ?? []).map((p) => [p.name, ''])) })}>
                <SelectTrigger>
                  <SelectValue placeholder={functions.isPending ? 'Reading its functions…' : 'Choose a function'} />
                </SelectTrigger>
                <SelectContent>
                  {(functions.data ?? []).map((f) => (
                    <SelectItem key={f.name} value={f.name}>
                      {f.name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
          )}
          {Object.entries(step.arguments ?? {}).map(([name, value]) => (
            <Template
              key={name}
              label={name}
              hint={chosen?.parameters?.find((p) => p.name === name)?.description ?? undefined}
              value={value}
              rows={1}
              values={values}
              onChange={(v) => set({ arguments: { ...step.arguments, [name]: v } })}
            />
          ))}
        </>
      )}
      {step.kind === 'condition' && (
        <>
          <Template label="If this" value={step.left ?? ''} onChange={(v) => set({ left: v })} values={values} rows={1} />
          <Field label="Test">
            <Select value={step.op ?? 'contains'} onValueChange={(v) => set({ op: v })}>
              <SelectTrigger>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {Object.entries(opLabels).map(([k, label]) => (
                  <SelectItem key={k} value={k}>
                    {label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          {!['empty', 'not_empty'].includes(step.op ?? '') && <Template label="This" value={step.right ?? ''} onChange={(v) => set({ right: v })} values={values} rows={1} />}
          <p className="text-xs text-muted-foreground">Words are compared without case; "is more than" and "is less than" compare numbers. Its Yes and No steps are under it on the canvas.</p>
        </>
      )}
      {step.kind === 'loop' && (
        <>
          <Template label="Go over" value={step.over ?? ''} onChange={(v) => set({ over: v })} values={values} rows={2} hint="A JSON list (a step's JSON), or lines: one item a line." />
          <Field label="At most">
            <Input type="number" min={1} max={50} value={step.most ?? 10} onChange={(e) => set({ most: Number(e.target.value) || 10 })} />
          </Field>
        </>
      )}
      {step.kind === 'approval' && <Template label="Ask" value={step.question ?? ''} onChange={(v) => set({ question: v })} values={values} hint="The run waits for your answer (a notification tells you); No ends it." />}
      {step.kind === 'room' && (
        <>
          <Rooms value={step.roomId} onChange={(v) => set({ roomId: v })} />
          <Template label="Say" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} />
        </>
      )}
      {step.kind === 'email' && (
        <>
          <Template label="Subject" value={step.subject ?? ''} onChange={(v) => set({ subject: v })} values={values} rows={1} />
          <Template label="Text" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} hint="To you, at your account's address." />
        </>
      )}
      {step.kind === 'file' && (
        <>
          <Template label="File name" value={step.fileName ?? ''} onChange={(v) => set({ fileName: v })} values={values} rows={1} />
          <Template label="Text" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} rows={5} />
        </>
      )}
      {(step.kind === 'text' || step.kind === 'comment') && (
        <Template label="Text" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} rows={5} hint={step.kind === 'comment' ? 'On the merge request or issue that started the run (a GitLab trigger).' : undefined} />
      )}
      {step.kind === 'text' && (
        <div className="flex items-center gap-2 text-sm">
          <Switch id={`${uid}-tjson`} checked={!!step.json} onCheckedChange={(on) => set({ json: on })} />
          <label htmlFor={`${uid}-tjson`}>It is JSON (read its parts as {`{{${step.id}.json.…}}`})</label>
        </div>
      )}
      {step.kind === 'knowledge' && (
        <Template label="Look for" value={step.prompt ?? ''} onChange={(v) => set({ prompt: v })} values={values} rows={2} hint="The company's documents you may read, nearest these words first: titles, links and passages." />
      )}
      {step.kind === 'data' && (
        <>
          <Field label="Data source" hint={sources.data?.length === 0 ? 'No data source is open to you.' : 'One you may ask (Workspace → Data).'}>
            <Select value={step.sourceId ?? ''} onValueChange={(v) => set({ sourceId: v })}>
              <SelectTrigger>
                <SelectValue placeholder="Choose a data source" />
              </SelectTrigger>
              <SelectContent>
                {(sources.data ?? []).map((s) => (
                  <SelectItem key={s.id} value={s.id}>
                    {s.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          <Template label="Question" value={step.prompt ?? ''} onChange={(v) => set({ prompt: v })} values={values} rows={2} hint="In words: the model writes the SQL. Or give the SQL below, run as it is." />
          <Template label="SQL (optional)" value={step.sql ?? ''} onChange={(v) => set({ sql: v })} values={values} rows={3} hint={`Rows come back as {{${step.id}.json.rows}}, each by its columns' names.`} />
        </>
      )}
      {step.kind === 'http' && (
        <>
          <div className="grid gap-3 sm:grid-cols-[7rem_minmax(0,1fr)]">
            <Field label="Method">
              <Select value={step.method ?? 'GET'} onValueChange={(v) => set({ method: v as FlowStep['method'] })}>
                <SelectTrigger>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {['GET', 'POST', 'PUT', 'PATCH', 'DELETE'].map((m) => (
                    <SelectItem key={m} value={m}>
                      {m}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
            <Template label="Address" value={step.url ?? ''} onChange={(v) => set({ url: v })} values={values} rows={1} />
          </div>
          <Pairs label="Headers" value={step.arguments ?? {}} onChange={(v) => set({ arguments: v })} values={values} />
          {step.method && step.method !== 'GET' && <Template label="Body" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} rows={4} hint="JSON goes as application/json, other text as text/plain." />}
          <p className="text-xs text-muted-foreground">Public addresses only (never the stack's or the office's), the chat's allowed sites, 30 seconds. Headers are kept in the workflow as written: whoever may change it reads them.</p>
        </>
      )}
      {step.kind === 'code' && (
        <Template label="Python" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} rows={8} hint="In the sandbox, with no network, at most 2 minutes. The run's values are in input.json beside it; what it prints is its answer (JSON too)." />
      )}
      {step.kind === 'wait' && (
        <Field label="Minutes" hint="The run waits, then goes on (at most a week).">
          <Input type="number" min={1} max={10080} value={step.minutes ?? 60} onChange={(e) => set({ minutes: Math.max(1, Math.min(10080, Number(e.target.value) || 1)) })} />
        </Field>
      )}
      {step.kind === 'stop' && (
        <>
          <Field label="It ends">
            <Select value={step.outcome ?? 'done'} onValueChange={(v) => set({ outcome: v as FlowStep['outcome'] })}>
              <SelectTrigger>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="done">Done</SelectItem>
                <SelectItem value="failed">Failed (you are told)</SelectItem>
              </SelectContent>
            </Select>
          </Field>
          <Template label="Why (optional)" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} rows={2} />
        </>
      )}
      {step.kind === 'pipeline' && (
        <>
          <Field label="Pipeline" hint={pipelines.data?.length === 0 ? 'No pipeline yet (Admin → Pipelines).' : 'Rules and the decision model read each event.'}>
            <Select value={step.pipelineId ?? ''} onValueChange={(v) => set({ pipelineId: v })}>
              <SelectTrigger>
                <SelectValue placeholder="Choose a pipeline" />
              </SelectTrigger>
              <SelectContent>
                {(pipelines.data ?? []).map((p) => (
                  <SelectItem key={p.pipeline.id} value={p.pipeline.id}>
                    {p.pipeline.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          <Template label="Events" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} rows={3} hint="A list from an earlier step (rows of a data step, a feed’s lines) or one event a line, at most 5,000. You get back how many there were and the flagged ones: {{id.json.flagged}}." />
          <Field label="Wait for the answers (seconds)" hint="The run goes on with what is read by then.">
            <Input type="number" min={5} max={900} value={step.seconds ?? 120} onChange={(e) => set({ seconds: Math.max(5, Math.min(900, Number(e.target.value) || 120)) })} />
          </Field>
        </>
      )}
      {step.kind === 'feed' && (
        <>
          <Field label="Feed" hint={feeds.data?.length === 0 ? 'No feed that is pushed to yet (Admin → Feeds).' : 'Every pipeline it feeds runs on these events.'}>
            <Select value={step.feedId ?? ''} onValueChange={(v) => set({ feedId: v })}>
              <SelectTrigger>
                <SelectValue placeholder="Choose a feed" />
              </SelectTrigger>
              <SelectContent>
                {(feeds.data ?? []).map((f) => (
                  <SelectItem key={f.id} value={f.id}>
                    {f.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          <Template label="Events" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} rows={3} hint="A list from an earlier step or one event a line." />
        </>
      )}
      {step.kind === 'webhook' && (
        <>
          <Field
            label="Address"
            hint={step.secret && !step.url ? 'Set, and kept encrypted: type a new one to replace it.' : "A Slack, Teams, Mattermost or Discord incoming webhook (https; an admin allows its host under Settings → Automations). Kept encrypted, never shown again."}
          >
            <Input type="url" value={step.url ?? ''} placeholder={step.secret ? '•••••••• (set)' : 'https://hooks.slack.com/services/…'} onChange={(e) => set({ url: e.target.value || null })} autoComplete="off" />
          </Field>
          <Template label="Text" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} rows={4} hint="What the channel gets." />
        </>
      )}
      {step.kind === 'notify' && (
        <>
          <Template label="Title" value={step.subject ?? ''} onChange={(v) => set({ subject: v })} values={values} rows={1} />
          <Template label="Text" value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} hint="To you, in the bell (and on your phone, where you turned that on)." />
        </>
      )}
      {step.kind === 'review' && (
        <>
          <Field label="What it reviews">
            <Select value={step.review ?? 'review-repository'} onValueChange={(v) => set({ review: v as ReviewKind })}>
              <SelectTrigger>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {reviewKinds.map((k) => (
                  <SelectItem key={k.value} value={k.value}>
                    {k.label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          {step.review === 'merge-request' ? (
            <div className="grid gap-3 sm:grid-cols-2">
              <Template label="Project (optional)" value={step.project ?? ''} onChange={(v) => set({ project: v })} values={values} rows={1} hint="Its path; empty: the event's." />
              <Template label="Merge request (optional)" value={step.target ?? ''} onChange={(v) => set({ target: v })} values={values} rows={1} hint="!12; empty: the event's." />
            </div>
          ) : (
            <>
              <Template
                label={reviewKinds.find((k) => k.value === step.review)?.several ? 'Repositories' : 'Repository'}
                value={step.repositories ?? ''}
                onChange={(v) => set({ repositories: v })}
                values={values}
                rows={reviewKinds.find((k) => k.value === step.review)?.several ? 3 : 1}
                hint={reviewKinds.find((k) => k.value === step.review)?.several ? 'One a line, as group/project.' : 'As group/project.'}
              />
              <Template label="Branch, tag or commit (optional)" value={step.ref ?? ''} onChange={(v) => set({ ref: v })} values={values} rows={1} hint="Empty: each one's default branch." />
              {reviewKinds.find((k) => k.value === step.review)?.several && (
                <div className="flex items-center gap-2 text-sm">
                  <Checkbox id={`${step.id}-cross`} checked={step.cross ?? true} onCheckedChange={(on) => set({ cross: on === true })} />
                  <label htmlFor={`${step.id}-cross`}>Look across them</label>
                </div>
              )}
            </>
          )}
          <p className="text-xs text-muted-foreground">As you, with your access; it waits for the review to end, and its summary is the step&apos;s answer, its page the link. Needs Reviews (review.run).</p>
        </>
      )}
      {step.kind === 'gitlab' && (
        <>
          <Field label="Action">
            <Select value={step.action ?? 'comment'} onValueChange={(v) => set({ action: v as FlowStep['action'] })}>
              <SelectTrigger>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="comment">Comment</SelectItem>
                <SelectItem value="label">Add labels</SelectItem>
                <SelectItem value="issue">Open an issue</SelectItem>
              </SelectContent>
            </Select>
          </Field>
          <div className="grid gap-3 sm:grid-cols-2">
            <Template label="Project (optional)" value={step.project ?? ''} onChange={(v) => set({ project: v })} values={values} rows={1} hint="Its path; empty: the event's." />
            {step.action !== 'issue' && <Template label="Merge request or issue (optional)" value={step.target ?? ''} onChange={(v) => set({ target: v })} values={values} rows={1} hint="!12 or #34; empty: the event's." />}
          </div>
          {step.action === 'issue' && <Template label="Title" value={step.subject ?? ''} onChange={(v) => set({ subject: v })} values={values} rows={1} />}
          {(step.action === 'label' || step.action === 'issue') && <Template label="Labels" value={step.labels ?? ''} onChange={(v) => set({ labels: v })} values={values} rows={1} hint="Comma separated." />}
          {step.action !== 'label' && <Template label={step.action === 'issue' ? 'Description' : 'Comment'} value={step.text ?? ''} onChange={(v) => set({ text: v })} values={values} rows={5} />}
          <p className="text-xs text-muted-foreground">With the app's GitLab bot (Settings → Automations); each action is in the audit log.</p>
        </>
      )}
    </div>
  )
}

const zones = typeof Intl.supportedValuesOf === 'function' ? Intl.supportedValuesOf('timeZone') : ['UTC']

/** When a schedule runs it, in words (every weekday at 9, once a week…) or as cron. */
function SchedulePicker({ cron, onChange }: { cron: string; onChange: (cron: string) => void }) {
  const [schedule, setSchedule] = useState<Schedule>(() => (cron ? scheduleOf(cron) : blankSchedule))
  const set = (patch: Partial<Schedule>) => {
    const next = { ...schedule, ...patch }
    setSchedule(next)
    onChange(cronOf(next))
  }
  return (
    <div className="grid gap-3 sm:grid-cols-2">
      <Field label="Repeat">
        <Select value={schedule.repeat} onValueChange={(v) => set({ repeat: v as Repeat, cron: cronOf(schedule) })}>
          <SelectTrigger>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value="minutes">Every few minutes</SelectItem>
            <SelectItem value="daily">Every day</SelectItem>
            <SelectItem value="weekdays">Weekdays</SelectItem>
            <SelectItem value="weekly">Once a week</SelectItem>
            <SelectItem value="monthly">Once a month</SelectItem>
            <SelectItem value="hours">Every few hours</SelectItem>
            <SelectItem value="custom">Custom (cron)</SelectItem>
          </SelectContent>
        </Select>
      </Field>
      {schedule.repeat === 'custom' ? (
        <Field label="Cron" hint="Minute, hour, day of the month, month, day of the week.">
          <Input required className="font-mono" autoComplete="off" value={schedule.cron} onChange={(e) => set({ cron: e.target.value })} />
        </Field>
      ) : schedule.repeat === 'minutes' ? (
        <Field label="Every (minutes)" hint="An admin sets how often a schedule may run (Settings → Automations).">
          <Input type="number" min={5} max={30} required value={schedule.minutes} onChange={(e) => set({ minutes: Number(e.target.value) })} />
        </Field>
      ) : schedule.repeat === 'hours' ? (
        <Field label="Every (hours)">
          <Input type="number" min={1} max={23} required value={schedule.hours} onChange={(e) => set({ hours: Number(e.target.value) })} />
        </Field>
      ) : (
        <Field label="At">
          <Input type="time" required value={schedule.time} onChange={(e) => set({ time: e.target.value })} />
        </Field>
      )}
      {schedule.repeat === 'weekly' && (
        <Field label="On">
          <Select value={String(schedule.day)} onValueChange={(v) => set({ day: Number(v) })}>
            <SelectTrigger>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {weekdays.map((d, i) => (
                <SelectItem key={d} value={String(i + 1)}>
                  {d}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>
      )}
      {schedule.repeat === 'monthly' && (
        <Field label="On day">
          <Input type="number" min={1} max={28} required value={schedule.date} onChange={(e) => set({ date: Number(e.target.value) })} />
        </Field>
      )}
      <p className="text-xs text-muted-foreground sm:col-span-2">{describe(cronOf(schedule))}.</p>
    </div>
  )
}

/** The trigger's settings. */
export function TriggerEditor({ trigger, onChange, hook, onSecret }: { trigger: FlowTrigger; onChange: (t: FlowTrigger) => void; hook?: string; onSecret?: () => void }) {
  const uid = useId()
  const set = (change: Partial<FlowTrigger>) => onChange({ ...trigger, ...change })
  const fields = trigger.fields ?? []
  const feeds = useQuery({ queryKey: feedsKey, retry: false, enabled: trigger.kind === 'feed', queryFn: ({ signal }) => api<FeedRow[]>('/api/admin/feeds', { signal }) })
  const setField = (i: number, change: Partial<FlowField>) => set({ fields: fields.map((f, j) => (j === i ? { ...f, ...change } : f)) })
  return (
    <div className="grid gap-3">
      <h3 className="text-sm font-semibold">What starts it</h3>
      <Field label="Trigger">
        <Select value={trigger.kind} onValueChange={(v) => set({ kind: v as TriggerKind })}>
          <SelectTrigger>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {Object.entries(triggerLabels).map(([k, label]) => (
              <SelectItem key={k} value={k}>
                {label}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </Field>
      {trigger.kind === 'schedule' && (
        <>
          <SchedulePicker cron={trigger.cron ?? ''} onChange={(cron) => set({ cron })} />
          <Field label="Time zone">
            <Select value={trigger.timeZone ?? 'UTC'} onValueChange={(v) => set({ timeZone: v })}>
              <SelectTrigger>
                <SelectValue />
              </SelectTrigger>
              <SelectContent className="max-h-72">
                {['UTC', ...zones.filter((z) => z !== 'UTC')].map((z) => (
                  <SelectItem key={z} value={z}>
                    {z}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
        </>
      )}
      {trigger.kind === 'gitlab' && (
        <>
          <fieldset className="grid gap-1.5">
            <legend className="mb-1 text-sm font-medium">Events</legend>
            <div className="grid gap-1.5 sm:grid-cols-2">
              {gitlabEvents.map(([k, label]) => (
                <div key={k} className="flex items-center gap-2 text-sm">
                  <Checkbox id={`${uid}-${k}`} checked={trigger.events?.includes(k) ?? false} onCheckedChange={(on) => set({ events: on ? [...(trigger.events ?? []), k] : (trigger.events ?? []).filter((x) => x !== k) })} />
                  <label htmlFor={`${uid}-${k}`}>{label}</label>
                </div>
              ))}
            </div>
          </fieldset>
          <Field label="Branches (optional)" hint="Globs, comma separated: main, release/*. A merge request's target, a push's, a pipeline's, a job's or a deployment's branch. Empty: all.">
            <Input value={trigger.branches ?? ''} maxLength={500} onChange={(e) => set({ branches: e.target.value })} className="font-mono text-xs" placeholder="main, release/*" />
          </Field>
          <Field label="Labels (optional)" hint="A merge request or issue with one of these, comma separated. Empty: any.">
            <Input value={trigger.labels ?? ''} maxLength={500} onChange={(e) => set({ labels: e.target.value })} placeholder="needs-review, bug" />
          </Field>
          {trigger.events?.includes('comment') && (
            <Field label="A comment holds (optional)" hint="Words, comma separated, one of which a comment must hold: a mention such as @arena. The app's own comments never start it.">
              <Input value={trigger.keyword ?? ''} maxLength={200} onChange={(e) => set({ keyword: e.target.value })} placeholder="@arena" />
            </Field>
          )}
        </>
      )}
      {(trigger.kind === 'webhook' || trigger.kind === 'gitlab') && hook && (
        <div className="grid gap-1.5 rounded-lg border bg-muted/40 p-3 text-xs">
          <span className="font-medium">Its address</span>
          <code className="break-all">{hook}</code>
          <span className="text-muted-foreground">{trigger.kind === 'gitlab' ? "GitLab's webhook, its secret token the secret." : 'Posted with the secret in the X-Hook-Secret header.'}</span>
          {onSecret && (
            <Button type="button" size="sm" variant="outline" className="w-fit" onClick={onSecret}>
              A new secret
            </Button>
          )}
        </div>
      )}
      {trigger.kind === 'feed' && (
        <>
          <Field label="Data feed" hint={feeds.data?.length === 0 ? 'No feed yet (Admin → Feeds).' : 'The workflow runs for as long as it is on: each batch of new events from the feed starts a run, {{input.text}} the events one a line, {{input.events}} a list.'}>
            <Select value={trigger.feedId ?? ''} onValueChange={(v) => set({ feedId: v })}>
              <SelectTrigger aria-label="Data feed">
                <SelectValue placeholder="Choose a feed" />
              </SelectTrigger>
              <SelectContent>
                {(feeds.data ?? []).map((f) => (
                  <SelectItem key={f.id} value={f.id}>
                    {f.name}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
          <div className="grid gap-2 sm:grid-cols-2">
            <Field label="Events a run" hint="1 to 500">
              <Input type="number" min={1} max={500} value={trigger.perRun ?? 100} onChange={(e) => set({ perRun: Math.max(1, Math.min(500, Number(e.target.value) || 100)) })} />
            </Field>
            <Field label="Runs an hour at most" hint="1 to 600; events beyond it are not run">
              <Input type="number" min={1} max={600} value={trigger.mostRunsPerHour ?? 60} onChange={(e) => set({ mostRunsPerHour: Math.max(1, Math.min(600, Number(e.target.value) || 60)) })} />
            </Field>
          </div>
        </>
      )}
      {trigger.kind === 'room' && (
        <>
          <Rooms value={trigger.roomId} onChange={(v) => set({ roomId: v })} />
          <Field label="The word a message starts with" hint="A message in the room that starts with it runs the workflow, the rest of it the input.">
            <Input value={trigger.keyword ?? ''} maxLength={40} onChange={(e) => set({ keyword: e.target.value })} placeholder="#triage" />
          </Field>
        </>
      )}
      {(trigger.kind === 'form' || trigger.kind === 'manual') && (
        <fieldset className="grid gap-2">
          <legend className="mb-1 text-sm font-medium">{trigger.kind === 'form' ? "The form's fields" : 'Fields to fill when run'}</legend>
          {fields.map((f, i) => (
            <div key={i} className="grid gap-2 rounded-lg border p-2">
              <div className="flex gap-2">
                <Input aria-label="Its label" value={f.label} placeholder="Label" onChange={(e) => setField(i, { label: e.target.value })} />
                <Input aria-label="Its name" value={f.name} placeholder="name" className="w-28 font-mono text-xs" onChange={(e) => setField(i, { name: e.target.value.replace(/[^A-Za-z0-9_]/g, '') })} />
                <Button type="button" variant="ghost" size="icon-sm" aria-label={`Take out ${f.label || f.name}`} onClick={() => set({ fields: fields.filter((_, j) => j !== i) })}>
                  <X />
                </Button>
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <Select value={f.kind} onValueChange={(v) => setField(i, { kind: v as FlowField['kind'] })}>
                  <SelectTrigger className="w-32" aria-label="Its kind">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="text">A line</SelectItem>
                    <SelectItem value="long">Paragraphs</SelectItem>
                    <SelectItem value="choice">A choice</SelectItem>
                  </SelectContent>
                </Select>
                <span className="flex items-center gap-1.5 text-xs">
                  <Checkbox id={`${uid}-needed-${i}`} checked={!!f.required} onCheckedChange={(on) => setField(i, { required: !!on })} />
                  <label htmlFor={`${uid}-needed-${i}`}>Needed</label>
                </span>
              </div>
              {f.kind === 'choice' && (
                <Input aria-label="Its choices" value={(f.choices ?? []).join(', ')} placeholder="Choices, with commas" onChange={(e) => setField(i, { choices: e.target.value.split(',').map((c) => c.trim()).filter(Boolean) })} />
              )}
            </div>
          ))}
          <Button type="button" size="sm" variant="outline" className="w-fit" onClick={() => set({ fields: [...fields, { name: `field${fields.length + 1}`, label: '', kind: 'text' }] })}>
            <Plus /> A field
          </Button>
        </fieldset>
      )}
    </div>
  )
}
