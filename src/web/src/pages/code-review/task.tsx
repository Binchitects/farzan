// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { FolderGit2, Pencil, Play, Plus, Trash2 } from 'lucide-react'
import { useId, useState } from 'react'
import { useNavigate, useParams } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { useConfirm } from '@/components/ui/confirm'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Skeleton } from '@/components/ui/skeleton'
import { Switch } from '@/components/ui/switch'
import { toast } from '@/components/ui/toaster'
import { errorMessage, holds, mayUse, meQuery } from '@/lib/api'
import { when } from '@/lib/format'
import { blankSchedule, cronOf, describe, scheduleOf, weekdays, type Repeat, type Schedule } from '@/lib/schedule'
import { lines, scopeName, scopesQuery, sourcesQuery } from '@/lib/scopes'
import { skillsQuery } from '@/lib/skills'
import { configQuery } from '@/pages/chat/api'
import { EngineFields, limitFieldsOf, limitsOf, type LimitFields } from './agent'
import { PickRepository } from './pick-repository'
import { RunsTable } from './runs'
import { deleteTask, engineTitle, going, hostName, periodLabel, presetTitle, refLabel, refProblem, reviewRunsQuery, reviewTaskQuery, reviewTasksKey, runTask, saveTask, type Engine, type Mode, type Preset, type ReviewPeriod, type ReviewRepo, type ReviewTask } from './tasks-api'

const none = '__none__'
const mostRepositories = 20
const mostSkills = 5

const repeats: { value: 'never' | Repeat; label: string }[] = [
  { value: 'never', label: 'Only when I run it' },
  { value: 'daily', label: 'Every day' },
  { value: 'weekdays', label: 'Weekdays' },
  { value: 'weekly', label: 'Every week' },
  { value: 'monthly', label: 'Every month' },
  { value: 'hours', label: 'Every few hours' },
  { value: 'custom', label: 'A cron of my own' },
]

/** When it runs on its own: a choice, and as cron. In UTC, as the server reads it. */
function ScheduleField({ value, onChange }: { value: Schedule | null; onChange: (s: Schedule | null) => void }) {
  const s = value ?? blankSchedule
  // "Every N minutes" has no row here: it is a cron of one's own.
  const repeat = !value ? 'never' : value.repeat === 'minutes' ? 'custom' : value.repeat
  return (
    <div className="flex flex-wrap items-start gap-3">
      <Field label="Runs" className="w-52">
        <Select value={repeat} onValueChange={(v) => onChange(v === 'never' ? null : { ...s, repeat: v as Repeat, cron: v === 'custom' ? cronOf(s) : s.cron })}>
          <SelectTrigger>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {repeats.map((r) => (
              <SelectItem key={r.value} value={r.value}>
                {r.label}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </Field>
      {repeat === 'weekly' && (
        <Field label="On" className="w-40">
          <Select value={String(s.day)} onValueChange={(d) => onChange({ ...s, day: Number(d) })}>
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
      {repeat === 'monthly' && (
        <Field label="Day of the month" className="w-36">
          <Input type="number" min={1} max={28} value={s.date} onChange={(e) => onChange({ ...s, date: Math.min(28, Math.max(1, Number(e.target.value) || 1)) })} />
        </Field>
      )}
      {repeat === 'hours' && (
        <Field label="Hours between" className="w-36">
          <Input type="number" min={1} max={23} value={s.hours} onChange={(e) => onChange({ ...s, hours: Math.min(23, Math.max(1, Number(e.target.value) || 1)) })} />
        </Field>
      )}
      {repeat === 'custom' && (
        <Field label="Cron (UTC)" className="w-52" hint="Minute, hour, day, month, weekday">
          <Input className="font-mono" value={s.repeat === 'custom' ? s.cron : cronOf(s)} onChange={(e) => onChange({ ...s, repeat: 'custom', cron: e.target.value })} placeholder="0 2 * * 1-5" />
        </Field>
      )}
      {['daily', 'weekdays', 'weekly', 'monthly'].includes(repeat) && (
        <Field label="At (UTC)" className="w-32">
          <Input type="time" value={s.time} onChange={(e) => e.target.value && onChange({ ...s, time: e.target.value })} />
        </Field>
      )}
    </div>
  )
}

type Cover = 'days' | 'dates' | 'ref'

/** What a change report covers, as the form has it: every way's own value is kept while another is shown. */
interface PeriodForm {
  by: Cover
  days: string
  from: string
  to: string
  sinceRef: string
}

const periodOf = (p: PeriodForm): ReviewPeriod => (p.by === 'days' ? { days: Number(p.days) } : p.by === 'dates' ? { from: p.from, to: p.to } : { sinceRef: p.sinceRef.trim() })

/** Why the period will not do, or null; the server decides it again. */
function periodProblem(p: PeriodForm, scheduled: boolean): string | null {
  if (p.by === 'days') return /^\d+$/.test(p.days) && Number(p.days) >= 1 && Number(p.days) <= 366 ? null : '1 to 366 days.'
  if (p.by === 'ref') return p.sinceRef.trim() ? refProblem(null, p.sinceRef.trim()) : 'Name the branch, tag or commit it starts after.'
  if (!p.from || !p.to) return 'Give the first and the last day.'
  if (p.to < p.from) return 'The last day is before the first.'
  return scheduled ? 'On a schedule it would report the same days each time: take the last days, or since a ref.' : null
}

function PeriodField({ value, onChange, problem }: { value: PeriodForm; onChange: (p: PeriodForm) => void; problem: string | null }) {
  return (
    <div className="grid gap-3">
      <Segmented
        label="It covers"
        value={value.by}
        onChange={(by) => onChange({ ...value, by })}
        options={[
          { value: 'days', label: 'The last days' },
          { value: 'dates', label: 'Dates' },
          { value: 'ref', label: 'Since a ref' },
        ]}
      />
      {value.by === 'days' && (
        <Field label="Days before the run" className="w-44" error={problem ?? undefined}>
          <Input type="number" min={1} max={366} value={value.days} onChange={(e) => onChange({ ...value, days: e.target.value })} />
        </Field>
      )}
      {value.by === 'dates' && (
        <div className="grid gap-1.5">
          <div className="flex flex-wrap gap-3">
            <Field label="From (UTC)" className="w-44">
              <Input type="date" value={value.from} onChange={(e) => onChange({ ...value, from: e.target.value })} />
            </Field>
            <Field label="To, that day too" className="w-44">
              <Input type="date" value={value.to} onChange={(e) => onChange({ ...value, to: e.target.value })} />
            </Field>
          </div>
          {problem && <p className="text-xs text-destructive-ink">{problem}</p>}
        </div>
      )}
      {value.by === 'ref' && (
        <Field label="Commits this ref has not" className="max-w-sm" hint="In every repository: the last release's tag, say." error={value.sinceRef && problem ? problem : undefined}>
          <Input value={value.sinceRef} onChange={(e) => onChange({ ...value, sinceRef: e.target.value })} placeholder="v1.2" />
        </Field>
      )}
    </div>
  )
}

/** The form of a task: its preset, its repositories and their refs, how they are read, and when. */
function TaskForm({ task, onSaved }: { task: ReviewTask | null; onSaved: (t: ReviewTask) => void }) {
  const uid = useId()
  const config = useQuery(configQuery)
  const scopes = useQuery({ ...scopesQuery, retry: false })
  const skills = useQuery({ ...skillsQuery, retry: false })
  // Listed for those who keep scopes only; anyone else types a pack's name, and the server says when there is none.
  const sources = useQuery({ ...sourcesQuery, retry: false })
  const [name, setName] = useState(task?.name ?? '')
  const [preset, setPreset] = useState<Preset>(task?.preset ?? 'security')
  const [mode, setMode] = useState<Mode>(task?.mode ?? 'together')
  const [chosenEngine, setEngine] = useState<Engine>(task?.engine ?? 'quick')
  // A change report is made in fixed steps.
  const engine = preset === 'change-report' ? 'quick' : chosenEngine
  // Null until one is changed: the server's own, then.
  const [limits, setLimits] = useState<LimitFields | null>(task?.engine === 'agentic' ? limitFieldsOf(task.limits) : null)
  const [prompt, setPrompt] = useState(task?.prompt ?? '')
  const [skillIds, setSkillIds] = useState(task?.skillIds ?? [])
  const [packs, setPacks] = useState((task?.packIds ?? []).join(', '))
  const [repos, setRepos] = useState<ReviewRepo[]>(task?.repos ?? [])
  const [defaultRef, setDefaultRef] = useState(task?.defaultRef ?? '')
  const [model, setModel] = useState(task?.model ?? null)
  const [scopeId, setScopeId] = useState(task?.scopeId ?? null)
  const [schedule, setSchedule] = useState<Schedule | null>(task?.schedule ? scheduleOf(task.schedule) : null)
  const [enabled, setEnabled] = useState(task?.enabled ?? true)
  const [shared, setShared] = useState(task?.shared ?? false)
  const [period, setPeriod] = useState<PeriodForm>({
    by: task?.period?.sinceRef ? 'ref' : task?.period?.from ? 'dates' : 'days',
    days: String(task?.period?.days ?? 14),
    from: task?.period?.from ?? '',
    to: task?.period?.to ?? '',
    sinceRef: task?.period?.sinceRef ?? '',
  })
  const [picking, setPicking] = useState<'new' | number | null>(null)
  const [busy, setBusy] = useState(false)
  const [refused, setRefused] = useState<string | null>(null)

  const usable = (skills.data?.skills ?? []).filter((s) => !s.off && !s.proposed)
  const shownSkills = [...usable.map((s) => ({ id: s.id, title: s.title })), ...skillIds.filter((id) => skills.data && !usable.some((s) => s.id === id)).map((id) => ({ id, title: 'A skill you may not use any more' }))]
  const packNames = (sources.data?.sources ?? []).filter((s) => s.kind === 'pack' && s.present).map((s) => s.name)
  const chosenPacks = lines(packs)
  const badDefault = defaultRef.trim() ? refProblem(null, defaultRef.trim()) : null
  const badPeriod = preset === 'change-report' ? periodProblem(period, schedule !== null) : null
  const agentLimits = engine === 'agentic' && limits ? limitsOf(limits) : undefined
  const ready = name.trim() && agentLimits !== null && repos.length > 0 && !badDefault && !badPeriod && (preset !== 'custom' || prompt.trim())
  const models = config.data?.models ?? []

  const save = async () => {
    setBusy(true)
    setRefused(null)
    try {
      const saved = await saveTask(task?.id ?? null, {
        name: name.trim(),
        preset,
        mode,
        engine,
        ...(agentLimits && { limits: agentLimits }),
        // The security review brings its own: the server refuses a prompt with it rather than drop it.
        ...(preset === 'custom' && { prompt: prompt.trim(), skillIds, packIds: chosenPacks }),
        ...(preset === 'change-report' && { period: periodOf(period) }),
        scopeId,
        model,
        repos: repos.map(({ host, project, refKind, ref }) => ({ host, project, refKind, ref })),
        defaultRef: defaultRef.trim() || null,
        schedule: schedule ? cronOf(schedule) : null,
        enabled,
        shared,
      })
      toast.success('Saved')
      onSaved(saved)
    } catch (e) {
      setRefused(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }

  return (
    <form
      className="grid gap-6"
      aria-label="Code review task"
      onSubmit={(e) => {
        e.preventDefault()
        if (ready) void save()
      }}
    >
      <Card>
        <CardHeader>
          <CardTitle>What to look for</CardTitle>
        </CardHeader>
        <CardContent className="grid gap-4">
          <Field label="Name">
            <Input value={name} maxLength={200} onChange={(e) => setName(e.target.value)} placeholder="Payments, every night" />
          </Field>
          <Segmented label="Preset" value={preset} onChange={setPreset} options={(['security', 'custom', 'change-report'] as const).map((value) => ({ value, label: presetTitle[value] }))} />
          {preset === 'security' && (
            <p className="text-sm text-muted-foreground">Where data from outside reaches something dangerous, with the scanners, the packages&apos; known vulnerabilities and the secrets, as Review security does.</p>
          )}
          {preset === 'change-report' && (
            <>
              <p className="text-sm text-muted-foreground">
                Who changed what, from the history: commits, files and lines, an estimate of the time, what shows of Code Arena, and a model&apos;s judgement of the changes against a rubric, each with the commits it rests on. It is about people: for reviews admins, unless an admin opened it,
                and every run and reading is in the audit log.
              </p>
              <PeriodField value={period} onChange={setPeriod} problem={badPeriod} />
            </>
          )}
          {preset === 'custom' && (
            <>
              <Field label="What to look for" hint={engine === 'quick' ? "Asked of each repository's code: up to 30 files of each are read whole." : 'What the agent is asked; it reads the files it needs.'}>
                <Textarea rows={5} maxLength={8000} value={prompt} onChange={(e) => setPrompt(e.target.value)} placeholder="Find retries without a limit, and say what each one could overload." />
              </Field>
              <fieldset className="grid gap-1.5">
                <legend className="mb-1 text-sm font-medium">Skills it follows ({mostSkills} at most)</legend>
                {shownSkills.length === 0 ? (
                  <p className="text-xs text-muted-foreground">No skills yet (Workspace → Skills).</p>
                ) : (
                  <div className="grid max-h-40 gap-1 overflow-y-auto rounded-lg border p-2">
                    {shownSkills.map((s) => (
                      <div key={s.id} className="flex items-center gap-2 text-sm">
                        <Checkbox
                          id={`${uid}-${s.id}`}
                          checked={skillIds.includes(s.id)}
                          disabled={!skillIds.includes(s.id) && skillIds.length >= mostSkills}
                          onCheckedChange={(on) => setSkillIds(on ? [...skillIds, s.id] : skillIds.filter((x) => x !== s.id))}
                        />
                        <label htmlFor={`${uid}-${s.id}`}>{s.title}</label>
                      </div>
                    ))}
                  </div>
                )}
              </fieldset>
              <Field label="Knowledge packs" hint="By name, a comma between: their pages that fit the question are read with it. 10 at most.">
                <Input value={packs} onChange={(e) => setPacks(e.target.value)} placeholder="security, qa" />
              </Field>
              {packNames.length > 0 && (
                <div className="flex flex-wrap gap-1" role="group" aria-label="Installed packs">
                  {packNames.map((p) => (
                    <Button
                      key={p}
                      type="button"
                      size="sm"
                      variant={chosenPacks.includes(p) ? 'secondary' : 'outline'}
                      aria-pressed={chosenPacks.includes(p)}
                      onClick={() => setPacks((chosenPacks.includes(p) ? chosenPacks.filter((x) => x !== p) : [...chosenPacks, p]).join(', '))}
                    >
                      {p}
                    </Button>
                  ))}
                </div>
              )}
            </>
          )}
        </CardContent>
      </Card>

      <Card>
        <CardHeader>
          <CardTitle>The repositories</CardTitle>
          <CardDescription>1 to {mostRepositories}, each at its own branch, tag or commit, or at the ref below.</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-4">
          {repos.length > 0 && (
            <ul className="grid gap-2" aria-label="The repositories">
              {repos.map((r, i) => (
                <li key={`${r.host}:${r.project}@${r.refKind ?? ''}${r.ref ?? ''}`} className="flex items-center gap-3 rounded-md border px-3 py-2 text-sm">
                  <FolderGit2 className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
                  <span className="min-w-0 flex-1">
                    <span className="block truncate font-medium">{r.project}</span>
                    <span className="block truncate text-xs text-muted-foreground">
                      {hostName(r.host)} · {refLabel(r, defaultRef.trim())}
                    </span>
                  </span>
                  <Button type="button" variant="ghost" size="icon" aria-label={`Change the ref of ${r.project}`} onClick={() => setPicking(i)}>
                    <Pencil />
                  </Button>
                  <Button type="button" variant="ghost" size="icon" aria-label={`Remove ${r.project}`} onClick={() => setRepos(repos.filter((_, n) => n !== i))}>
                    <Trash2 />
                  </Button>
                </li>
              ))}
            </ul>
          )}
          <div>
            <Button type="button" variant="outline" disabled={repos.length >= mostRepositories} onClick={() => setPicking('new')}>
              <Plus /> Add a repository
            </Button>
          </div>
          <Field label="Ref for those that name none" className="max-w-sm" hint="Empty: each one's default branch." error={badDefault ?? undefined}>
            <Input value={defaultRef} onChange={(e) => setDefaultRef(e.target.value)} placeholder="develop" />
          </Field>
          <div className="grid gap-1.5">
            <Segmented
              label="How they are read"
              value={mode}
              onChange={setMode}
              options={[
                { value: 'together', label: 'Together' },
                { value: 'separate', label: 'Separate' },
              ]}
            />
            <p className="text-xs text-muted-foreground">
              {preset === 'change-report' ? (mode === 'together' ? 'Each person once, over all the repositories.' : 'Each person by repository: nothing is added up across them.') : mode === 'together' ? (engine === 'agentic' ? 'One agent has them all, a folder each, and looks at how they bear on each other.' : 'Each is reviewed, then they are looked at across: what they share, and the paths from one into another.') : 'Each is reviewed by itself, with one report of them all. Nothing is said of how one reaches another.'}
            </p>
          </div>
        </CardContent>
      </Card>

      <Card>
        <CardHeader>
          <CardTitle>How and when</CardTitle>
          <CardDescription>A scheduled run reads as you, with your access and at your cost, while you may run reviews.</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-4">
          {preset !== 'change-report' && <EngineFields engine={engine} onEngine={setEngine} limits={limits} onLimits={setLimits} />}
          <div className="flex flex-wrap gap-3">
            <Field label="Model" className="w-64">
              <Select value={model ?? none} onValueChange={(v) => setModel(v === none ? null : v)}>
                <SelectTrigger>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={none}>My default model</SelectItem>
                  {model && !models.some((m) => m.name === model) && <SelectItem value={model}>{model} (not there now)</SelectItem>}
                  {models.map((m) => (
                    <SelectItem key={m.name} value={m.name}>
                      {m.name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
            {(!!scopeId || (scopes.data?.scopes.length ?? 0) > 0) && (
              <Field label="Scope" className="w-64" hint="Only what it holds is read.">
                <Select value={scopeId ?? none} onValueChange={(v) => setScopeId(v === none ? null : v)}>
                  <SelectTrigger>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value={none}>None: all I may read</SelectItem>
                    {scopeId && !scopes.data?.scopes.some((s) => s.id === scopeId) && <SelectItem value={scopeId}>{scopeName(scopes.data?.scopes, scopeId)}</SelectItem>}
                    {scopes.data?.scopes.map((s) => (
                      <SelectItem key={s.id} value={s.id}>
                        {s.name}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              </Field>
            )}
          </div>
          <ScheduleField value={schedule} onChange={setSchedule} />
          {schedule && (
            <div className="flex items-center gap-2 text-sm">
              <Switch id={`${uid}-on`} checked={enabled} onCheckedChange={setEnabled} />
              <label htmlFor={`${uid}-on`}>The schedule is on</label>
            </div>
          )}
          <div className="flex items-start gap-2 text-sm">
            <Checkbox id={`${uid}-shared`} checked={shared} onCheckedChange={(v) => setShared(v === true)} />
            <label htmlFor={`${uid}-shared`}>
              Share it with everyone who may run reviews
              <span className="block text-xs text-muted-foreground">They run it as themselves; what your runs found stays yours.</span>
            </label>
          </div>
        </CardContent>
      </Card>
      {refused && <Alert variant="destructive">{refused}</Alert>}
      <div>
        <Button type="submit" loading={busy} disabled={!ready}>
          {task ? 'Save' : 'Make the task'}
        </Button>
      </div>
      {picking !== null && (
        <PickRepository
          start={picking === 'new' ? undefined : repos[picking]}
          defaultRef={defaultRef}
          taken={repos.filter((_, i) => i !== picking)}
          onClose={() => setPicking(null)}
          onAdd={(r) => {
            setRepos(picking === 'new' ? [...repos, r] : repos.map((x, i) => (i === picking ? r : x)))
            setPicking(null)
          }}
        />
      )}
    </form>
  )
}

/** A task another shared: what it does, to read before running it as oneself. */
function TaskSummary({ task }: { task: ReviewTask }) {
  return (
    <Card>
      <CardHeader>
        <CardTitle>What it does</CardTitle>
        <CardDescription>Only its owner changes it: its schedule reads code as them.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3 text-sm">
        <p>
          {presetTitle[task.preset]}, {task.mode}
          {task.preset === 'change-report' ? `, ${periodLabel(task.period)}` : `, ${engineTitle[task.engine].toLowerCase()}`}
          {task.schedule && `; for its owner ${task.enabled ? describe(task.schedule) : 'on a schedule that is off'}${task.enabled ? ' (UTC)' : ''}`}
        </p>
        {task.prompt && <p className="whitespace-pre-wrap">{task.prompt}</p>}
        <ul className="grid gap-1" aria-label="The repositories">
          {task.repos.map((r) => (
            <li key={`${r.host}:${r.project}@${r.ref ?? ''}`}>
              {r.project} <span className="text-muted-foreground">({refLabel(r, task.defaultRef)})</span>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  )
}

/** A new task. */
export function NewReviewTaskPage() {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  return (
    <>
      <PageHeader title="New code review task" description="A review kept to run again: what to look for, which repositories at which refs, and when." />
      <TaskForm
        task={null}
        onSaved={(t) => {
          void queryClient.invalidateQueries({ queryKey: reviewTasksKey })
          navigate(`/code-review/tasks/${t.id}`)
        }}
      />
    </>
  )
}

/** One task: run it, change it (its owner), and its runs. */
export function ReviewTaskPage() {
  const { id = '' } = useParams()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const me = useQuery(meQuery)
  const task = useQuery(reviewTaskQuery(id))
  const runs = useQuery(reviewRunsQuery(id))
  const [busy, setBusy] = useState(false)
  if (task.error) return <QueryError error={task.error} retry={() => task.refetch()} />
  if (!task.data) return <Skeleton className="h-64" />
  const t = task.data
  const mayRun = mayUse(me.data, 'review.run')
  const isGoing = !!runs.data?.some((r) => r.mine && going(r.status))
  const run = async () => {
    setBusy(true)
    try {
      const made = await runTask(id)
      await queryClient.invalidateQueries({ queryKey: reviewTasksKey })
      navigate(`/code-review/runs/${made.id}`)
    } catch (e) {
      toast.error(errorMessage(e))
    } finally {
      setBusy(false)
    }
  }
  const remove = async () => {
    if (!(await confirm({ title: `Delete ${t.name}?`, description: 'Its schedule ends with it. Its runs and what they found are kept.', confirm: 'Delete', destructive: true }))) return
    try {
      await deleteTask(id)
      queryClient.removeQueries({ queryKey: reviewTaskQuery(id).queryKey })
      navigate('/code-review')
      await queryClient.invalidateQueries({ queryKey: reviewTasksKey })
    } catch (e) {
      toast.error(errorMessage(e))
    }
  }
  return (
    <>
      <PageHeader
        title={t.name}
        description={`${t.mine ? 'Your task' : `${t.owner ?? 'Someone'}’s task, shared`}${t.nextRunAt ? `; next on ${when(t.nextRunAt)}` : ''}.`}
        actions={
          <>
            {mayRun && (
              <Button onClick={() => void run()} loading={busy} disabled={isGoing}>
                <Play /> {isGoing ? 'Running' : 'Run it now'}
              </Button>
            )}
            {(t.mine || holds(me.data, 'reviews.admin')) && (
              <Button variant="ghost" onClick={() => void remove()}>
                <Trash2 /> Delete
              </Button>
            )}
          </>
        }
      />
      <div className="grid gap-6">
        <section aria-labelledby="runs-title" className="grid gap-3">
          <h2 id="runs-title" className="flex items-center gap-2 text-lg font-semibold">
            Runs {t.shared && <Badge variant="outline">Shared</Badge>}
          </h2>
          {runs.error ? <QueryError error={runs.error} retry={() => runs.refetch()} /> : <RunsTable runs={runs.data} />}
        </section>
        {t.mine && mayRun ? (
          // Its key: a task opened after another starts from its own values.
          <TaskForm
            key={t.id}
            task={t}
            onSaved={(saved) => {
              queryClient.setQueryData(reviewTaskQuery(id).queryKey, saved)
              void queryClient.invalidateQueries({ queryKey: reviewTasksKey })
            }}
          />
        ) : (
          <TaskSummary task={t} />
        )}
      </div>
    </>
  )
}
