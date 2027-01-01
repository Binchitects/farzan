// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, ArrowRight, Pencil, Play } from 'lucide-react'
import { useId, useState, type ReactNode } from 'react'
import { Navigate, useNavigate, useParams } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { lines, scopeName, scopesQuery, sourcesQuery } from '@/lib/scopes'
import { configQuery } from '@/pages/chat/api'
import { EngineFields, limitFieldsOf, limitsOf, type LimitFields } from './agent'
import { draftOf, mostRepositories, RepositoriesField, repositoriesProblem, repoOf, type RepoDraft } from './repositories-field'
import { SkillsField } from './skills-field'
import { engineTitle, periodLabel, presetTitle, refLabel, refProblem, repoName, reviewSkillsQuery, reviewTaskQuery, reviewTasksKey, runTask, saveTask, sinceLabel, type Engine, type Mode, type Preset, type ReviewPeriod, type ReviewTask, type SkillMode, type TaskBody } from './tasks-api'

const none = '__none__'
const mostPacks = 10

/** What a change report covers, as the form has it: every way's own value is kept while another is shown. */
interface PeriodForm {
  by: 'days' | 'dates' | 'ref'
  days: string
  from: string
  to: string
  sinceRef: string
}

const periodOf = (p: PeriodForm): ReviewPeriod => (p.by === 'days' ? { days: Number(p.days) } : p.by === 'dates' ? { from: p.from, to: p.to } : { sinceRef: p.sinceRef.trim() })

/** Why the period will not do, or null; the server decides it again. */
function periodProblem(p: PeriodForm): string | null {
  if (p.by === 'days') return /^\d+$/.test(p.days) && Number(p.days) >= 1 && Number(p.days) <= 366 ? null : 'The days are 1 to 366.'
  if (p.by === 'ref') return p.sinceRef.trim() ? refProblem(null, p.sinceRef.trim()) : 'Name the branch, tag or commit it starts after.'
  if (!p.from || !p.to) return 'Give the first and the last day.'
  return p.to < p.from ? 'The last day is before the first.' : null
}

/** Everything a task is, as its pages have it. */
interface Draft {
  name: string
  preset: Preset
  prompt: string
  skillMode: SkillMode
  skillIds: string[]
  model: string | null
  engine: Engine
  /** Null until one is changed: the server's own, then. */
  limits: LimitFields | null
  packs: string
  scopeId: string | null
  shared: boolean
  repos: RepoDraft[]
  defaultRef: string
  mode: Mode
  period: PeriodForm
}

const draftFrom = (t: ReviewTask | null): Draft => ({
  name: t?.name ?? '',
  preset: t?.preset ?? 'security',
  prompt: t?.prompt ?? '',
  skillMode: t?.skillMode ?? 'auto',
  skillIds: t?.skillIds ?? [],
  model: t?.model ?? null,
  engine: t?.engine ?? 'quick',
  limits: t?.engine === 'agentic' ? limitFieldsOf(t.limits) : null,
  packs: (t?.packIds ?? []).join(', '),
  scopeId: t?.scopeId ?? null,
  shared: t?.shared ?? false,
  repos: (t?.repos ?? []).map(draftOf),
  defaultRef: t?.defaultRef ?? '',
  mode: t?.mode ?? 'together',
  period: { by: t?.period?.sinceRef ? 'ref' : t?.period?.from ? 'dates' : 'days', days: String(t?.period?.days ?? 14), from: t?.period?.from ?? '', to: t?.period?.to ?? '', sinceRef: t?.period?.sinceRef ?? '' },
})

/** A change report is made in fixed steps. */
const engineOf = (d: Draft): Engine => (d.preset === 'change-report' ? 'quick' : d.engine)

function whatProblem(d: Draft): string | null {
  if (!d.name.trim()) return 'Give it a name.'
  if (d.preset === 'custom' && !d.prompt.trim()) return 'Say what to look for.'
  if (d.preset === 'custom' && lines(d.packs).length > mostPacks) return `${mostPacks} knowledge packs at most.`
  return engineOf(d) === 'agentic' && d.limits && !limitsOf(d.limits) ? 'Each limit is a number; only the cost may be left out.' : null
}

function whereProblem(d: Draft): string | null {
  if (d.preset === 'change-report' && periodProblem(d.period)) return periodProblem(d.period)
  if (d.defaultRef.trim() && refProblem(null, d.defaultRef.trim())) return 'The ref for those that name none is not a branch, tag or commit.'
  return repositoriesProblem(d.repos, d.preset === 'change-report')
}

function bodyOf(d: Draft): TaskBody {
  const engine = engineOf(d)
  const limits = engine === 'agentic' && d.limits ? limitsOf(d.limits) : null
  return {
    name: d.name.trim(),
    preset: d.preset,
    mode: d.mode,
    engine,
    ...(limits && { limits }),
    prompt: d.prompt.trim(),
    skillMode: d.skillMode,
    skillIds: d.skillIds,
    // The others bring their own: the server refuses packs with them rather than drop them.
    ...(d.preset === 'custom' && { packIds: lines(d.packs) }),
    ...(d.preset === 'change-report' && { period: periodOf(d.period) }),
    scopeId: d.scopeId,
    model: d.model,
    repos: d.repos.map((r) => repoOf(r, d.preset === 'change-report')),
    defaultRef: d.defaultRef.trim() || null,
    shared: d.shared,
  }
}

type Set = (by: Partial<Draft>) => void

const means: Record<Preset, string> = {
  security: "Where data from outside reaches something dangerous, with the scanners, the packages' known vulnerabilities and the secrets.",
  'change-report':
    "Who changed what, from the history: commits, files and lines, an estimate of the time, what shows of Code Arena, and a model's judgement of the changes against a rubric, each with the commits it rests on. It is about people: for reviews admins, unless an admin opened it, and every run and reading is in the audit log.",
  custom: "Your own question, asked of each repository's code.",
}

const asks: Record<Preset, { label: string; hint: string; example: string }> = {
  security: { label: 'What matters to you', hint: 'Optional: where to look harder, and how to word it. It never makes or hides a weakness.', example: 'Tenants share the database: mind every query without a tenant.' },
  'change-report': { label: 'What to say of the changes', hint: 'Optional: for the part on what changed. It is never read with the judgement of a person.', example: 'For support: say what customers will notice.' },
  custom: { label: 'What to look for', hint: '', example: 'Find retries without a limit, and say what each one could overload.' },
}

/** The first page: what kind of review, what it is asked, with which skills, and what works on it. */
function What({ d, set }: { d: Draft; set: Set }) {
  const uid = useId()
  const config = useQuery(configQuery)
  const scopes = useQuery({ ...scopesQuery, retry: false })
  // Listed for those who keep scopes only; anyone else types a pack's name, and the server says when there is none.
  const sources = useQuery({ ...sourcesQuery, retry: false })
  const packNames = (sources.data?.sources ?? []).filter((s) => s.kind === 'pack' && s.present).map((s) => s.name)
  const packs = lines(d.packs)
  const models = config.data?.models ?? []
  const ask = asks[d.preset]
  return (
    <>
      <Card>
        <CardHeader>
          <CardTitle>What to look for</CardTitle>
          <CardDescription>{means[d.preset]}</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-4">
          <Segmented label="Type" value={d.preset} onChange={(preset) => set({ preset })} options={(['security', 'change-report', 'custom'] as const).map((value) => ({ value, label: presetTitle[value] }))} />
          <Field label="Name">
            <Input value={d.name} maxLength={200} onChange={(e) => set({ name: e.target.value })} placeholder="Payments, before a release" autoFocus={!d.name} />
          </Field>
          <Field label={ask.label} hint={d.preset === 'custom' ? (d.engine === 'quick' ? 'Up to 30 files of each repository are read whole.' : 'The agent reads the files it needs.') : ask.hint}>
            <Textarea rows={d.preset === 'custom' ? 5 : 3} maxLength={8000} value={d.prompt} onChange={(e) => set({ prompt: e.target.value })} placeholder={ask.example} />
          </Field>
          <SkillsField mode={d.skillMode} onMode={(skillMode) => set({ skillMode })} chosen={d.skillIds} onChosen={(skillIds) => set({ skillIds })} />
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>What works on it</CardTitle>
        </CardHeader>
        <CardContent className="grid gap-4">
          <div className="flex flex-wrap gap-3">
            <Field label="Model" className="w-64">
              <Select value={d.model ?? none} onValueChange={(v) => set({ model: v === none ? null : v })}>
                <SelectTrigger>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={none}>My default model</SelectItem>
                  {d.model && !models.some((m) => m.name === d.model) && <SelectItem value={d.model}>{d.model} (not there now)</SelectItem>}
                  {models.map((m) => (
                    <SelectItem key={m.name} value={m.name}>
                      {m.name}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
            {(!!d.scopeId || (scopes.data?.scopes.length ?? 0) > 0) && (
              <Field label="Scope" className="w-64" hint="Only what it holds is read.">
                <Select value={d.scopeId ?? none} onValueChange={(v) => set({ scopeId: v === none ? null : v })}>
                  <SelectTrigger>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value={none}>None: all I may read</SelectItem>
                    {d.scopeId && !scopes.data?.scopes.some((s) => s.id === d.scopeId) && <SelectItem value={d.scopeId}>{scopeName(scopes.data?.scopes, d.scopeId)}</SelectItem>}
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
          {d.preset !== 'change-report' && <EngineFields engine={d.engine} onEngine={(engine) => set({ engine })} limits={d.limits} onLimits={(limits) => set({ limits })} />}
          {d.preset === 'custom' && (
            <div className="grid gap-2">
              <Field label="Knowledge packs" hint={`By name, a comma between: their pages that fit the question are read with it. ${mostPacks} at most.`}>
                <Input value={d.packs} onChange={(e) => set({ packs: e.target.value })} placeholder="security, qa" />
              </Field>
              {packNames.length > 0 && (
                <div className="flex flex-wrap gap-1" role="group" aria-label="Installed packs">
                  {packNames.map((p) => (
                    <Button
                      key={p}
                      type="button"
                      size="sm"
                      variant={packs.includes(p) ? 'secondary' : 'outline'}
                      aria-pressed={packs.includes(p)}
                      onClick={() => set({ packs: (packs.includes(p) ? packs.filter((x) => x !== p) : [...packs, p]).join(', ') })}
                    >
                      {p}
                    </Button>
                  ))}
                </div>
              )}
            </div>
          )}
          <div className="flex items-start gap-2 text-sm">
            <Checkbox id={`${uid}-shared`} checked={d.shared} onCheckedChange={(v) => set({ shared: v === true })} />
            <label htmlFor={`${uid}-shared`}>
              Share it with everyone who may run reviews
              <span className="block text-xs text-muted-foreground">They run it as themselves; what your runs found stays yours.</span>
            </label>
          </div>
        </CardContent>
      </Card>
    </>
  )
}

function PeriodField({ value, onChange }: { value: PeriodForm; onChange: (p: PeriodForm) => void }) {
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
        <Field label="Days before the run" className="w-44">
          <Input type="number" min={1} max={366} value={value.days} onChange={(e) => onChange({ ...value, days: e.target.value })} />
        </Field>
      )}
      {value.by === 'dates' && (
        <div className="flex flex-wrap gap-3">
          <Field label="From (UTC)" className="w-44">
            <Input type="date" value={value.from} onChange={(e) => onChange({ ...value, from: e.target.value })} />
          </Field>
          <Field label="To, that day too" className="w-44">
            <Input type="date" value={value.to} onChange={(e) => onChange({ ...value, to: e.target.value })} />
          </Field>
        </div>
      )}
      {value.by === 'ref' && (
        <Field label="Commits this ref has not" className="max-w-sm" hint="One name for every repository: the last release's tag, say.">
          <Input value={value.sinceRef} onChange={(e) => onChange({ ...value, sinceRef: e.target.value })} placeholder="v1.2" />
        </Field>
      )}
    </div>
  )
}

const modeMeans = (d: Draft) =>
  d.preset === 'change-report'
    ? d.mode === 'together'
      ? 'Each person once, over all the repositories.'
      : 'Each person by repository: nothing is added up across them.'
    : d.mode === 'separate'
      ? 'Each is reviewed by itself, with one report of them all. Nothing is said of how one reaches another.'
      : engineOf(d) === 'agentic'
        ? 'One agent has them all, a folder each, and looks at how they bear on each other.'
        : 'Each is reviewed, then they are looked at across: what they share, and the paths from one into another.'

/** The second page: the repositories, each with its own ref, and for a change report where each one's changes start. */
function Where({ d, set }: { d: Draft; set: Set }) {
  const report = d.preset === 'change-report'
  return (
    <>
      {report && (
        <Card>
          <CardHeader>
            <CardTitle>What the report covers</CardTitle>
            <CardDescription>For every repository that has no tag or commit of its own to start after.</CardDescription>
          </CardHeader>
          <CardContent>
            <PeriodField value={d.period} onChange={(period) => set({ period })} />
          </CardContent>
        </Card>
      )}
      <Card>
        <CardHeader>
          <CardTitle>The repositories</CardTitle>
          <CardDescription>
            1 to {mostRepositories}, each at its own branch, tag or commit{report ? ', and its changes counted from its own tag or commit' : ''}.
          </CardDescription>
        </CardHeader>
        <CardContent className="grid gap-4">
          <RepositoriesField repos={d.repos} onChange={(repos) => set({ repos })} defaultRef={d.defaultRef} bounded={report} />
          <Field label="Ref for those that name none" className="max-w-sm" hint="Empty: each one's default branch." error={d.defaultRef.trim() ? (refProblem(null, d.defaultRef.trim()) ?? undefined) : undefined}>
            <Input value={d.defaultRef} onChange={(e) => set({ defaultRef: e.target.value })} placeholder="develop" />
          </Field>
          <div className="grid gap-1.5">
            <Segmented
              label="How they are read"
              value={d.mode}
              onChange={(mode) => set({ mode })}
              options={[
                { value: 'together', label: 'Together' },
                { value: 'separate', label: 'Separate' },
              ]}
            />
            <p className="text-xs text-muted-foreground">{modeMeans(d)}</p>
          </div>
        </CardContent>
      </Card>
    </>
  )
}

/** What a task does, in a list: the last page of making one, and what a task's own page says. */
export function Overview({ task: t, part }: { task: Omit<TaskBody, 'limits'>; part?: 'what' | 'where' }) {
  const scopes = useQuery({ ...scopesQuery, retry: false, enabled: !!t.scopeId })
  const skills = useQuery({ ...reviewSkillsQuery, enabled: t.skillIds.length > 0 })
  const named = t.skillIds.map((id) => skills.data?.find((s) => s.id === id)?.title ?? 'one you may not use')
  const row = (label: string, value: ReactNode) => (
    <div className="grid gap-x-4 gap-y-1 sm:grid-cols-[10rem_1fr]">
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="min-w-0 break-words">{value}</dd>
    </div>
  )
  return (
    <dl className="grid gap-2 text-sm">
      {part !== 'where' && (
        <>
          {row('Type', presetTitle[t.preset])}
          {t.prompt && row('Asked', <span className="whitespace-pre-wrap">{t.prompt}</span>)}
          {row('Skills', t.skillMode === 'auto' ? `The model chooses for each repository${named.length > 0 ? `; always: ${named.join(', ')}` : ''}` : named.length > 0 ? named.join(', ') : 'None')}
          {row('Model', t.model ?? 'The default of who runs it')}
          {t.preset !== 'change-report' && row('Engine', engineTitle[t.engine])}
          {!!t.packIds?.length && row('Knowledge packs', t.packIds.join(', '))}
          {t.scopeId && row('Scope', scopeName(scopes.data?.scopes, t.scopeId))}
          {t.shared && row('Shared', 'With everyone who may run reviews')}
        </>
      )}
      {part !== 'what' && (
        <>
          {row(
            'Repositories',
            <ul className="grid gap-1" aria-label="The repositories">
              {t.repos.map((r, i) => (
                <li key={`${i} ${r.project}`}>
                  {repoName(r)} <span className="text-muted-foreground">({[refLabel(r, t.defaultRef), sinceLabel(r)].filter(Boolean).join(', ')})</span>
                </li>
              ))}
            </ul>,
          )}
          {t.preset === 'change-report' && row('It covers', periodLabel(t.period))}
          {row('Read', t.mode === 'together' ? 'Together' : 'Separate')}
        </>
      )}
    </dl>
  )
}

const pages = ['Type, prompt and skills', 'Repositories', 'Overview'] as const

/**
 * A task in three pages: its type, prompt and skills; its repositories; and a look at all of it, to save, or save and run. One that is
 * changed opens at the look, each part a press away.
 */
function TaskWizard({ task }: { task: ReviewTask | null }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [d, setDraft] = useState(() => draftFrom(task))
  const [page, setPage] = useState(task ? 2 : 0)
  const [busy, setBusy] = useState<'save' | 'run' | null>(null)
  const [refused, setRefused] = useState<string | null>(null)
  const set: Set = (by) => setDraft((was) => ({ ...was, ...by }))
  const problems = [whatProblem(d), whereProblem(d)]
  const problem = page === 2 ? (problems[0] ?? problems[1]!) : problems[page]!
  const go = (to: number) => {
    setRefused(null)
    setPage(to)
    document.getElementById('task-pages')?.scrollIntoView?.({ block: 'nearest' })
  }
  const save = async (run: boolean) => {
    setBusy(run ? 'run' : 'save')
    setRefused(null)
    try {
      const saved = await saveTask(task?.id ?? null, bodyOf(d))
      queryClient.setQueryData(reviewTaskQuery(saved.id).queryKey, saved)
      await queryClient.invalidateQueries({ queryKey: reviewTasksKey })
      if (!run) return navigate(`/code-review/tasks/${saved.id}`)
      try {
        navigate(`/code-review/runs/${(await runTask(saved.id)).id}`)
      } catch (e) {
        // It is saved: its page is where it can be run again.
        toast.error(`It is saved, and did not start: ${errorMessage(e)}`)
        navigate(`/code-review/tasks/${saved.id}`)
      }
    } catch (e) {
      setRefused(errorMessage(e))
    } finally {
      setBusy(null)
    }
  }
  return (
    <form
      className="grid gap-6"
      aria-label="Code review task"
      onSubmit={(e) => {
        e.preventDefault()
        if (problem) return
        if (page < 2) go(page + 1)
        else void save(false)
      }}
    >
      <ol id="task-pages" className="flex flex-wrap gap-2" aria-label="Pages">
        {pages.map((title, i) => (
          <li key={title}>
            <Button type="button" variant={i === page ? 'secondary' : 'ghost'} size="sm" aria-current={i === page ? 'step' : undefined} disabled={problems.slice(0, i).some(Boolean)} onClick={() => go(i)}>
              {i + 1}. {title}
            </Button>
          </li>
        ))}
      </ol>
      {page === 0 && <What d={d} set={set} />}
      {page === 1 && <Where d={d} set={set} />}
      {page === 2 &&
        (['what', 'where'] as const).map((part, i) => (
          <Card key={part}>
            <CardHeader className="flex flex-row items-center justify-between gap-2">
              <CardTitle>{i === 0 ? d.name.trim() || 'The review' : 'The repositories'}</CardTitle>
              <Button type="button" variant="outline" size="sm" aria-label={`Change ${pages[i]!.toLowerCase()}`} onClick={() => go(i)}>
                <Pencil /> Change
              </Button>
            </CardHeader>
            <CardContent>
              <Overview task={bodyOf(d)} part={part} />
            </CardContent>
          </Card>
        ))}
      {refused && <Alert variant="destructive">{refused}</Alert>}
      <div className="flex flex-wrap items-center gap-2">
        {page > 0 && (
          <Button type="button" variant="outline" onClick={() => go(page - 1)}>
            <ArrowLeft /> Back
          </Button>
        )}
        {page < 2 ? (
          <Button type="submit" disabled={!!problem}>
            Next <ArrowRight />
          </Button>
        ) : (
          <>
            <Button type="submit" variant="outline" loading={busy === 'save'} disabled={!!problem || !!busy}>
              Save
            </Button>
            <Button type="button" loading={busy === 'run'} disabled={!!problem || !!busy} onClick={() => void save(true)}>
              <Play /> Save and run
            </Button>
          </>
        )}
        {problem && <span className="text-sm text-muted-foreground">{problem}</span>}
      </div>
    </form>
  )
}

export function NewReviewTaskPage() {
  return (
    <>
      <PageHeader title="New code review task" description="A review kept to run whenever you want it: what to look for, then where." />
      <TaskWizard task={null} />
    </>
  )
}

export function EditReviewTaskPage() {
  const { id = '' } = useParams()
  const task = useQuery(reviewTaskQuery(id))
  if (task.error) return <QueryError error={task.error} retry={() => task.refetch()} />
  if (!task.data) return <Skeleton className="h-64" />
  if (!task.data.mine) return <Navigate to={`/code-review/tasks/${id}`} replace />
  return (
    <>
      <PageHeader title={`Change ${task.data.name}`} description="Its next runs are as it is saved here; those it had stay as they were." />
      {/* Its key: a task opened after another starts from its own values. */}
      <TaskWizard key={id} task={task.data} />
    </>
  )
}
