// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Clock, Pencil, Plus, Trash2 } from 'lucide-react'
import { useId, useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Switch } from '@/components/ui/switch'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { productName } from '@/lib/brand'
import { cn } from '@/lib/utils'
import { dayNames, daysLabel, fullDays, timesLabel, whenLabel, type ModelHours } from './hours'

interface OpenWindow {
  /** ISO: Monday 1 … Sunday 7, the days it starts on. */
  days: number[]
  start: string
  end: string
}

type Scope = 'model' | 'group' | 'all'

interface Schedule {
  id: string
  name: string
  enabled: boolean
  scope: Scope
  models: string[]
  /** An IANA name; null: the setting's. */
  timeZone: string | null
  windows: OpenWindow[]
  holidays: string[]
  prewarmMinutes: number
  finishMinutes: number
  loadAtOpen: boolean
  state: ModelHours['state']
  opensAt: string | null
  closesAt: string | null
}

interface Known {
  name: string
  /** engine, remote, media, studio, or app (the embedder, the reranker, Laya). */
  source: string
  blockedOnly: boolean
  /** The app's own work that waits while it is closed. */
  neededFor: string | null
}

interface View {
  timeZone: string
  problem: string | null
  schedules: Schedule[]
  models: Known[]
}

const windowsLabel = (windows: OpenWindow[]) => (windows.length === 0 ? 'always closed' : windows.map((w) => `${daysLabel(w.days)} ${timesLabel(w.start, w.end)}`).join('; '))

/** What closing these models does besides: work of the app's that waits, and models it cannot unload. */
function Effects({ models }: { models: Known[] }) {
  const needed = models.filter((m) => m.neededFor)
  const blocked = models.filter((m) => m.blockedOnly)
  if (needed.length === 0 && blocked.length === 0) return null
  return (
    <>
      {needed.length > 0 && (
        <Alert variant="warning" title={`${productName} itself needs some of these models`}>
          <ul className="grid gap-1">
            {needed.map((m) => (
              <li key={m.name}>
                While <span className="font-medium">{m.name}</span> is closed, this waits: {m.neededFor}.
              </li>
            ))}
          </ul>
        </Alert>
      )}
      {blocked.length > 0 && (
        <Alert title="Blocked here, not unloaded">
          {productName} cannot unload {blocked.map((m) => m.name).join(', ')}: outside the hours its requests are refused, and it stays in memory where it runs.
        </Alert>
      )}
    </>
  )
}

/**
 * Working hours: when each model may be used. Outside them it is unloaded, and nothing loads it or asks it: the GPU is empty of it.
 */
export function WorkingHours({ mayChange }: { mayChange: boolean }) {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const hours = useQuery({ queryKey: ['admin', 'working-hours'], queryFn: ({ signal }) => api<View>('/api/admin/working-hours', { signal }), refetchInterval: 60_000 })
  const [editing, setEditing] = useState<Schedule | 'new' | null>(null)
  const changed = () => Promise.all([queryClient.invalidateQueries({ queryKey: ['admin', 'working-hours'] }), queryClient.invalidateQueries({ queryKey: ['admin', 'models'] })])
  const toggle = useMutation({
    mutationFn: (s: Schedule) => api(`/api/admin/working-hours/${s.id}`, { method: 'PATCH', body: { enabled: !s.enabled } }),
    onSuccess: changed,
    onError: (e) => toast.error(errorMessage(e)),
  })
  const remove = useMutation({
    mutationFn: (s: Schedule) => api(`/api/admin/working-hours/${s.id}`, { method: 'DELETE' }),
    onSuccess: async (_, s) => {
      await changed()
      toast.success(`${s.name} removed`)
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const data = hours.data
  const covered = (s: Schedule) => (s.scope === 'all' ? (data?.models ?? []) : (data?.models ?? []).filter((m) => s.models.includes(m.name)))
  return (
    <Card className="mb-4" aria-label="Working hours">
      <CardHeader className="flex flex-row flex-wrap items-start gap-3">
        <div className="min-w-0 flex-1">
          <CardTitle className="text-base">Working hours</CardTitle>
          <CardDescription>
            When each model may be used. Outside its hours a model is unloaded from the GPU, nothing loads it, and its requests are refused with the hours and the next opening. A model with none is always open; its own hours win over its group&apos;s, and
            those over everyone&apos;s.
          </CardDescription>
        </div>
        {mayChange && (
          <Button variant="outline" size="sm" onClick={() => setEditing('new')} disabled={!data}>
            <Plus /> Add working hours
          </Button>
        )}
      </CardHeader>
      <CardContent className="grid gap-3">
        {hours.error && <Alert variant="destructive">{errorMessage(hours.error)}</Alert>}
        {data?.problem && <Alert variant="warning">{data.problem}</Alert>}
        {data && data.schedules.length === 0 && <p className="text-sm text-muted-foreground">None yet: every model is open at every hour.</p>}
        {data && data.schedules.length > 0 && (
          <ul className="grid gap-2" aria-label="Working hours">
            {data.schedules.map((s) => {
              const zone = s.timeZone ?? data.timeZone
              const needed = covered(s).filter((m) => m.neededFor)
              return (
                <li key={s.id} className={cn('flex flex-wrap items-center gap-3 rounded-lg border p-3', s.enabled && s.state === 'open' && 'border-success/40')}>
                  <Clock className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
                  <div className="grid min-w-0 flex-1 basis-52 gap-0.5">
                    <p className="flex flex-wrap items-center gap-2 text-sm font-medium">
                      {s.name}
                      {s.enabled ? <HoursBadge hours={{ state: s.state, opens_at: s.opensAt, closes_at: s.closesAt, time_zone: zone }} /> : <Badge variant="outline">Off</Badge>}
                    </p>
                    <p className="text-xs text-muted-foreground [overflow-wrap:anywhere]">
                      {s.scope === 'all' ? 'Every model' : s.models.join(', ')} · {windowsLabel(s.windows)} · {zone}
                      {s.holidays.length > 0 && ` · closed on ${s.holidays.length} ${s.holidays.length === 1 ? 'holiday' : 'holidays'}`}
                      {s.prewarmMinutes > 0 && ` · loads ${s.prewarmMinutes} min before opening`}
                      {s.finishMinutes > 0 && ` · up to ${s.finishMinutes} min after closing to finish answers`}
                      {!s.loadAtOpen && ' · loads when asked for, not at opening'}
                    </p>
                    {needed.length > 0 && <p className="text-xs text-warning-ink">{productName} itself needs {needed.map((m) => m.name).join(', ')}: some of its work waits while closed.</p>}
                  </div>
                  {mayChange && (
                    <>
                      <Switch checked={s.enabled} disabled={toggle.isPending} onCheckedChange={() => toggle.mutate(s)} aria-label={`${s.name} on`} />
                      <Button variant="ghost" size="icon-sm" onClick={() => setEditing(s)} aria-label={`Edit ${s.name}`}>
                        <Pencil />
                      </Button>
                      <Button
                        variant="ghost"
                        size="icon-sm"
                        aria-label={`Remove ${s.name}`}
                        onClick={async () => {
                          if (await confirm({ title: `Remove ${s.name}?`, description: s.enabled && s.state !== 'open' ? 'Its models are closed now: without it they open at once, unless other hours cover them.' : undefined, confirm: 'Remove', destructive: true }))
                            remove.mutate(s)
                        }}
                      >
                        <Trash2 />
                      </Button>
                    </>
                  )}
                </li>
              )
            })}
          </ul>
        )}
      </CardContent>
      <Dialog open={editing !== null} onOpenChange={(o) => !o && setEditing(null)}>
        <DialogContent className="grid-cols-[minmax(0,1fr)] sm:max-w-2xl">
          {editing !== null && data && <ScheduleForm key={editing === 'new' ? 'new' : editing.id} saved={editing === 'new' ? null : editing} view={data} onClose={() => setEditing(null)} onSaved={changed} />}
        </DialogContent>
      </Dialog>
    </Card>
  )
}

/** "Open until 18:00", "Closed until Mon 08:00", "Loading before opening at 08:00". */
export function HoursBadge({ hours }: { hours: Pick<ModelHours, 'state' | 'opens_at' | 'closes_at' | 'time_zone'> }) {
  if (hours.state === 'open') return <Badge>Open{hours.closes_at ? ` until ${whenLabel(hours.closes_at, hours.time_zone)}` : ''}</Badge>
  if (hours.state === 'warming') return <Badge variant="secondary">Loading before it opens{hours.opens_at ? ` ${whenLabel(hours.opens_at, hours.time_zone)}` : ''}</Badge>
  return <Badge variant="warning">{hours.opens_at ? `Closed until ${whenLabel(hours.opens_at, hours.time_zone)}` : 'Closed, no opening set'}</Badge>
}

function ScheduleForm({ saved, view, onClose, onSaved }: { saved: Schedule | null; view: View; onClose: () => void; onSaved: () => Promise<unknown> }) {
  const zones = useId()
  const [form, setForm] = useState({
    name: saved?.name ?? '',
    enabled: saved?.enabled ?? true,
    scope: saved?.scope ?? ('model' as Scope),
    models: saved?.models ?? [],
    timeZone: saved?.timeZone ?? '',
    windows: saved?.windows ?? [{ days: [1, 2, 3, 4, 5], start: '08:00', end: '18:00' }],
    holidays: (saved?.holidays ?? []).join('\n'),
    prewarmMinutes: saved?.prewarmMinutes ?? 0,
    finishMinutes: saved?.finishMinutes ?? 0,
    loadAtOpen: saved?.loadAtOpen ?? true,
  })
  const [error, setError] = useState<string | null>(null)
  const set = (change: Partial<typeof form>) => setForm((f) => ({ ...f, ...change }))
  const setWindow = (i: number, change: Partial<OpenWindow>) => set({ windows: form.windows.map((w, j) => (j === i ? { ...w, ...change } : w)) })
  const save = useMutation({
    mutationFn: () => {
      const body = { ...form, models: form.scope === 'all' ? [] : form.models, holidays: form.holidays.split(/[\s,;]+/).filter(Boolean) }
      return saved ? api(`/api/admin/working-hours/${saved.id}`, { method: 'PATCH', body }) : api('/api/admin/working-hours', { body })
    },
    onSuccess: async () => {
      await onSaved()
      toast.success(saved ? 'Working hours saved.' : 'Working hours added.', { description: 'In force now: a model outside its hours unloads within seconds.' })
      onClose()
    },
    onError: (e) => setError(errorMessage(e)),
  })
  // A model of a schedule that is gone from the lists is still shown, so that it can be taken out.
  const names = [...view.models.map((m) => m.name), ...form.models.filter((n) => view.models.every((m) => m.name !== n))]
  const chosen = form.scope === 'all' ? view.models : view.models.filter((m) => form.models.includes(m.name))
  return (
    <>
      <DialogHeader>
        <DialogTitle>{saved ? `Edit ${saved.name}` : 'Add working hours'}</DialogTitle>
        <DialogDescription>Outside these hours the models are unloaded, nobody can load them, and their requests are refused.</DialogDescription>
      </DialogHeader>
      <form
        className="grid gap-4"
        onSubmit={(e) => {
          e.preventDefault()
          setError(null)
          save.mutate()
        }}
      >
        {error && <Alert variant="destructive">{error}</Alert>}
        <div className="grid gap-4 sm:grid-cols-2">
          <Field label="Name" hint="Shown in the refusals, e.g. Office hours.">
            <Input required maxLength={100} autoComplete="off" value={form.name} onChange={(e) => set({ name: e.target.value })} />
          </Field>
          <Field label="For">
            <Select value={form.scope} onValueChange={(scope) => set({ scope: scope as Scope, models: scope === 'model' ? form.models.slice(0, 1) : form.models })}>
              <SelectTrigger>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="model">One model</SelectItem>
                <SelectItem value="group">A group of models</SelectItem>
                <SelectItem value="all">Every model</SelectItem>
              </SelectContent>
            </Select>
          </Field>
        </div>
        {form.scope === 'model' && (
          <Field label="Model">
            <Select value={form.models[0] ?? ''} onValueChange={(m) => set({ models: [m] })}>
              <SelectTrigger className="min-w-0 [&>span]:truncate">
                <SelectValue placeholder="Choose a model" />
              </SelectTrigger>
              <SelectContent>
                {names.map((m) => (
                  <SelectItem key={m} value={m}>
                    {m}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </Field>
        )}
        {form.scope === 'group' && (
          <fieldset className="grid gap-2">
            <legend className="mb-2 text-sm font-medium">Models</legend>
            <div className="grid max-h-56 gap-1.5 overflow-y-auto sm:grid-cols-2">
              {names.map((m) => (
                <label key={m} className="flex cursor-pointer items-center gap-2 rounded-md border px-2.5 py-1.5 text-sm [overflow-wrap:anywhere] has-[:checked]:border-primary has-[:checked]:bg-primary/5 has-[:focus-visible]:ring-[3px] has-[:focus-visible]:ring-ring">
                  <input
                    type="checkbox"
                    className="size-3.5 shrink-0 accent-primary outline-none"
                    checked={form.models.includes(m)}
                    onChange={(e) => set({ models: e.target.checked ? [...form.models, m] : form.models.filter((x) => x !== m) })}
                  />
                  {m}
                </label>
              ))}
            </div>
          </fieldset>
        )}
        <Effects models={chosen} />
        <fieldset className="grid gap-2">
          <legend className="mb-2 text-sm font-medium">Open</legend>
          {form.windows.length === 0 && <p className="text-sm text-muted-foreground">No window: always closed.</p>}
          {form.windows.map((w, i) => (
            // A window has no identity of its own: its place in the list is it.
            <fieldset key={i} aria-label={`Window ${i + 1}`} className="grid gap-3 rounded-lg border p-3">
              <div className="flex flex-wrap gap-1.5">
                {dayNames.map((d, n) => (
                  <label key={d} className="flex cursor-pointer items-center gap-1.5 rounded-md border px-2.5 py-1.5 text-sm has-[:checked]:border-primary has-[:checked]:bg-primary/10 has-[:focus-visible]:ring-[3px] has-[:focus-visible]:ring-ring">
                    <input
                      type="checkbox"
                      className="size-3.5 accent-primary outline-none"
                      checked={w.days.includes(n + 1)}
                      onChange={(e) => setWindow(i, { days: (e.target.checked ? [...w.days, n + 1] : w.days.filter((x) => x !== n + 1)).sort((a, b) => a - b) })}
                      aria-label={fullDays[n]}
                    />
                    {d}
                  </label>
                ))}
              </div>
              <div className="flex flex-wrap items-end gap-3">
                <Field label="From" className="w-32">
                  <Input type="time" required value={w.start} onChange={(e) => setWindow(i, { start: e.target.value })} />
                </Field>
                <Field label="Until" className="w-32">
                  <Input type="time" required value={w.end} onChange={(e) => setWindow(i, { end: e.target.value })} />
                </Field>
                <p className="order-last min-w-0 basis-full text-xs sm:order-none sm:flex-1 sm:basis-0 sm:pb-2 text-muted-foreground">{timesLabel(w.start, w.end)}</p>
                <Button type="button" variant="ghost" size="icon-sm" aria-label={`Remove window ${i + 1}`} onClick={() => set({ windows: form.windows.filter((_, j) => j !== i) })}>
                  <Trash2 />
                </Button>
              </div>
            </fieldset>
          ))}
          <div>
            <Button type="button" variant="outline" size="sm" onClick={() => set({ windows: [...form.windows, { days: form.windows.at(-1)?.days ?? [1, 2, 3, 4, 5], start: '08:00', end: '18:00' }] })}>
              <Plus /> Add a window
            </Button>
          </div>
        </fieldset>
        <div className="grid gap-4 sm:grid-cols-2">
          <Field label="Time zone" hint={`Empty: ${view.timeZone} (Settings → Model).`}>
            <Input autoComplete="off" list={zones} placeholder={view.timeZone} value={form.timeZone} onChange={(e) => set({ timeZone: e.target.value })} />
          </Field>
          <datalist id={zones}>
            {Intl.supportedValuesOf('timeZone').map((z) => (
              <option key={z} value={z}>
                {z}
              </option>
            ))}
          </datalist>
          <Field label="Holidays" hint="Dates nothing opens on, one a line, e.g. 2027-12-25.">
            <Textarea rows={2} value={form.holidays} onChange={(e) => set({ holidays: e.target.value })} />
          </Field>
        </div>
        <fieldset className="grid gap-3 rounded-lg border p-3">
          <legend className="px-1 text-sm font-medium">Exceptions</legend>
          <p className="text-xs text-muted-foreground">With both at 0 no model is loaded outside its hours.</p>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Load before opening (minutes)" hint="Takes the GPU this long before the hours begin, so the first answer does not wait. Requests are still refused.">
              <Input type="number" min={0} max={240} required value={form.prewarmMinutes} onChange={(e) => set({ prewarmMinutes: Number(e.target.value) })} />
            </Field>
            <Field label="Finish answers after closing (minutes)" hint="Keeps the model loaded at most this long for answers under way. 0: they are cut at closing.">
              <Input type="number" min={0} max={60} required value={form.finishMinutes} onChange={(e) => set({ finishMinutes: Number(e.target.value) })} />
            </Field>
          </div>
        </fieldset>
        <div className="flex flex-wrap gap-x-6 gap-y-3">
          <div className="flex items-center gap-2">
            <Switch id="schedule-load" checked={form.loadAtOpen} onCheckedChange={(loadAtOpen) => set({ loadAtOpen })} />
            <Label htmlFor="schedule-load">Load again at opening</Label>
          </div>
          <div className="flex items-center gap-2">
            <Switch id="schedule-on" checked={form.enabled} onCheckedChange={(enabled) => set({ enabled })} />
            <Label htmlFor="schedule-on">On</Label>
          </div>
        </div>
        <DialogFooter>
          <Button type="button" variant="outline" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={save.isPending} disabled={form.windows.some((w) => w.days.length === 0) || (form.scope !== 'all' && form.models.length === 0)}>
            {saved ? 'Save' : 'Add'}
          </Button>
        </DialogFooter>
      </form>
    </>
  )
}
