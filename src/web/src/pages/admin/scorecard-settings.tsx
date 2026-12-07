// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Pencil, Plus, RotateCcw, Upload } from 'lucide-react'
import { useId, useState, type FormEvent } from 'react'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { amount, scorecardKey, sourceText, type ConfigKpi, type ScorecardConfig, type SkillRules } from './scorecard-api'

/** A change sent, then everything of the scorecard read again. */
function useSave<T>(send: (value: T) => Promise<unknown>, done: string, after?: () => void) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: send,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: scorecardKey })
      toast.success(done)
      after?.()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
}

export function ScorecardSettings() {
  const config = useQuery({ queryKey: [...scorecardKey, 'config'], queryFn: ({ signal }) => api<ScorecardConfig>('/api/admin/scorecard/config', { signal }) })
  const skills = useQuery({ queryKey: [...scorecardKey, 'skills'], queryFn: ({ signal }) => api<SkillRules>('/api/admin/scorecard/skills', { signal }) })
  if (config.isPending || skills.isPending) return <PageSkeleton />
  if (config.error) return <QueryError error={config.error} retry={() => config.refetch()} />
  if (skills.error) return <QueryError error={skills.error} retry={() => skills.refetch()} />
  return (
    <div className="grid gap-4">
      <Kpis config={config.data} />
      <Numbers config={config.data} />
      <div className="grid gap-4 lg:grid-cols-2">
        <Bands config={config.data} />
        <Skills rules={skills.data} />
      </div>
    </div>
  )
}

function Kpis({ config }: { config: ScorecardConfig }) {
  const [editing, setEditing] = useState<ConfigKpi | 'new' | null>(null)
  const reset = useSave((key: string) => api(`/api/admin/scorecard/kpis/${key}`, { method: 'DELETE' }), 'Saved')
  const names = new Map(config.domains.map((d) => [d.key, d.name]))
  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">KPIs</CardTitle>
        <CardDescription>Each scores 0 at its floor and 100 at its target. A change counts from the next week measured; weeks kept stay as they were.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        <div className="overflow-x-auto rounded-lg border">
          <table className="w-full text-sm" aria-label="How KPIs are scored">
            <thead>
              <tr className="text-left text-xs text-muted-foreground">
                {['KPI', 'Domain', 'Floor', 'Target', 'Weight', 'From', ''].map((h, i) => (
                  <th key={i} className="px-2.5 py-2 font-medium">{h || <span className="sr-only">Actions</span>}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {config.kpis.map((k) => (
                <tr key={k.key} className="border-t">
                  <th scope="row" className="px-2.5 py-1.5 text-left font-medium">
                    {k.name}
                    {k.off && <Badge variant="outline" className="ms-2 font-normal">Off</Badge>}
                    {k.changed && <Badge variant="outline" className="ms-2 font-normal">Changed</Badge>}
                    {k.custom && <Badge variant="outline" className="ms-2 font-normal">Yours</Badge>}
                  </th>
                  <td className="px-2.5 py-1.5">{names.get(k.domain)}</td>
                  <td className="px-2.5 py-1.5 tabular-nums">{amount(k.floor, k.unit)}</td>
                  <td className="px-2.5 py-1.5 tabular-nums">{amount(k.target, k.unit)}</td>
                  <td className="px-2.5 py-1.5 tabular-nums">{k.weight}</td>
                  <td className="px-2.5 py-1.5 text-xs text-muted-foreground">{sourceText[k.source]}</td>
                  <td className="px-2.5 py-1.5">
                    <div className="flex justify-end gap-1">
                      <Button size="icon-sm" variant="ghost" aria-label={`Change ${k.name}`} onClick={() => setEditing(k)}>
                        <Pencil />
                      </Button>
                      {(k.changed || k.off || k.custom) && (
                        <Button size="icon-sm" variant="ghost" aria-label={k.custom ? `Remove ${k.name}` : `Reset ${k.name}`} onClick={() => reset.mutate(k.key)}>
                          <RotateCcw />
                        </Button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <Button variant="outline" className="w-fit" onClick={() => setEditing('new')}>
          <Plus /> Add a KPI of your own
        </Button>
        {editing && <KpiDialog kpi={editing} config={config} onClose={() => setEditing(null)} />}
      </CardContent>
    </Card>
  )
}

const keyOf = (name: string) => name.toLowerCase().replace(/[^a-z0-9]+/g, '_').replace(/^[^a-z]+|_+$/g, '').slice(0, 60)

function KpiDialog({ kpi, config, onClose }: { kpi: ConfigKpi | 'new'; config: ScorecardConfig; onClose: () => void }) {
  const old = kpi === 'new' ? null : kpi
  const own = !old || old.custom
  const domainId = useId()
  const offId = useId()
  const [name, setName] = useState(old?.name ?? '')
  const [domain, setDomain] = useState(old?.domain ?? config.domains[0].key)
  const [unit, setUnit] = useState(old?.unit ?? '')
  const [description, setDescription] = useState(old?.description ?? '')
  const [floor, setFloor] = useState(String(old?.floor ?? 0))
  const [target, setTarget] = useState(String(old?.target ?? 100))
  const [weight, setWeight] = useState(String(old?.weight ?? 1))
  const [off, setOff] = useState(old?.off ?? false)
  const save = useSave(
    () =>
      api(`/api/admin/scorecard/kpis/${old?.key ?? keyOf(name)}`, {
        method: 'PUT',
        body: { floor: Number(floor), target: Number(target), weight: Number(weight), off, ...(own ? { name, domain, unit, description } : {}) },
      }),
    'Saved',
    onClose,
  )
  const submit = (e: FormEvent) => {
    e.preventDefault()
    save.mutate(undefined)
  }
  return (
    <Dialog open onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="grid-cols-[minmax(0,1fr)] sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{old ? old.name : 'A KPI of your own'}</DialogTitle>
          <DialogDescription>{own ? 'Its number is typed or imported each week.' : old?.description}</DialogDescription>
        </DialogHeader>
        <form className="grid gap-3" onSubmit={submit}>
          {own && (
            <>
              <Field label="Name">
                <Input required maxLength={120} value={name} onChange={(e) => setName(e.target.value)} />
              </Field>
              <div className="grid gap-3 sm:grid-cols-2">
                <div className="grid gap-1.5">
                  <span id={domainId} className="text-sm font-medium">Domain</span>
                  <Select value={domain} onValueChange={setDomain}>
                    <SelectTrigger aria-labelledby={domainId}>
                      <SelectValue />
                    </SelectTrigger>
                    <SelectContent>
                      {config.domains.map((d) => (
                        <SelectItem key={d.key} value={d.key}>{d.name}</SelectItem>
                      ))}
                    </SelectContent>
                  </Select>
                </div>
                <Field label="Unit">
                  <Input maxLength={20} value={unit} onChange={(e) => setUnit(e.target.value)} />
                </Field>
              </div>
              <Field label="What it means">
                <Input maxLength={500} value={description} onChange={(e) => setDescription(e.target.value)} />
              </Field>
            </>
          )}
          <div className="grid gap-3 sm:grid-cols-3">
            <Field label="Floor" hint="Scores 0">
              <Input type="number" step="any" required value={floor} onChange={(e) => setFloor(e.target.value)} />
            </Field>
            <Field label="Target" hint="Scores 100">
              <Input type="number" step="any" required value={target} onChange={(e) => setTarget(e.target.value)} />
            </Field>
            <Field label="Weight">
              <Input type="number" step="any" min={0} max={1000} required value={weight} onChange={(e) => setWeight(e.target.value)} />
            </Field>
          </div>
          <div className="flex items-center gap-2 text-sm">
            <Checkbox id={offId} checked={off} onCheckedChange={(v) => setOff(v === true)} />
            <label htmlFor={offId}>Leave it out of the scorecard</label>
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={onClose}>Cancel</Button>
            <Button type="submit" disabled={save.isPending || (own && !old && !keyOf(name))}>Save</Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

const COMPANY = 'company'

/** Numbers typed one at a time, or imported many at once. */
function Numbers({ config }: { config: ScorecardConfig }) {
  const typed = config.kpis.filter((k) => k.source === 'entered' && !k.off)
  const kpiId = useId()
  const groupId = useId()
  const [week, setWeek] = useState('')
  const [group, setGroup] = useState(COMPANY)
  const [kpi, setKpi] = useState(typed[0]?.key ?? '')
  const [value, setValue] = useState('')
  const [csv, setCsv] = useState('')
  const enter = useSave(
    () => api('/api/admin/scorecard/values', { method: 'PUT', body: { week, group: group === COMPANY ? null : group, kpi, value: value === '' ? null : Number(value) } }),
    value === '' ? 'The number was taken away' : 'The number is kept',
    () => setValue(''),
  )
  const load = useSave(() => api('/api/admin/scorecard/values/import', { body: { csv } }), 'Imported', () => setCsv(''))
  const monday = week === '' || new Date(`${week}T00:00:00Z`).getUTCDay() === 1
  const scored = config.allGroups.filter((g) => config.groups.includes(g.id))
  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">Numbers Arena cannot measure</CardTitle>
        <CardDescription>Type one, or import many. A measured number cannot be typed over. Each change is in the audit log.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4 lg:grid-cols-2">
        <form
          className="grid content-start gap-3"
          aria-label="Type a number"
          onSubmit={(e) => {
            e.preventDefault()
            enter.mutate(undefined)
          }}
        >
          <div className="grid gap-1.5">
            <span id={kpiId} className="text-sm font-medium">KPI</span>
            <Select value={kpi} onValueChange={setKpi}>
              <SelectTrigger aria-labelledby={kpiId}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {typed.map((k) => (
                  <SelectItem key={k.key} value={k.key}>{k.name}</SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          {scored.length > 0 && (
            <div className="grid gap-1.5">
              <span id={groupId} className="text-sm font-medium">For</span>
              <Select value={group} onValueChange={setGroup}>
                <SelectTrigger aria-labelledby={groupId}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={COMPANY}>Whole company</SelectItem>
                  {scored.map((g) => (
                    <SelectItem key={g.id} value={g.id}>{g.name}</SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </div>
          )}
          <div className="grid gap-3 sm:grid-cols-2">
            <Field label="Week (its Monday)" error={monday ? undefined : 'Choose a Monday.'}>
              <Input type="date" required value={week} onChange={(e) => setWeek(e.target.value)} />
            </Field>
            <Field label="Value" hint="Empty takes it away">
              <Input type="number" step="any" value={value} onChange={(e) => setValue(e.target.value)} />
            </Field>
          </div>
          <Button type="submit" className="w-fit" disabled={!kpi || !week || !monday || enter.isPending}>Keep the number</Button>
        </form>
        <div className="grid content-start gap-3">
          <Field label="Import" hint="Lines of week,group,kpi,value. The group is its name; empty is the whole company.">
            <Textarea rows={6} className="font-mono text-xs" placeholder={`week,group,kpi,value\n2026-11-30,,training_done,45`} value={csv} onChange={(e) => setCsv(e.target.value)} />
          </Field>
          <Button variant="outline" className="w-fit" disabled={!csv.trim() || load.isPending} onClick={() => load.mutate(undefined)}>
            <Upload /> Import
          </Button>
          <p className="text-xs text-muted-foreground">Keys: {typed.map((k) => k.key).join(', ') || 'none'}.</p>
        </div>
      </CardContent>
    </Card>
  )
}

function Bands({ config }: { config: ScorecardConfig }) {
  const [onTrack, setOnTrack] = useState(String(config.onTrack))
  const [atRisk, setAtRisk] = useState(String(config.atRisk))
  const [weights, setWeights] = useState(() => Object.fromEntries(config.domains.map((d) => [d.key, String(d.weight)])))
  const [groups, setGroups] = useState(config.groups)
  const save = useSave(
    () =>
      api('/api/admin/scorecard/settings', {
        method: 'PUT',
        body: { onTrack: Number(onTrack), atRisk: Number(atRisk), domainWeights: Object.fromEntries(Object.entries(weights).map(([k, v]) => [k, Number(v)])), groups },
      }),
    'Saved',
  )
  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">Bands, weights and groups</CardTitle>
        <CardDescription>A critical incident or a failed critical guardrail test marks quality and safety off track whatever the score.</CardDescription>
      </CardHeader>
      <CardContent>
        <form
          className="grid gap-3"
          onSubmit={(e) => {
            e.preventDefault()
            save.mutate(undefined)
          }}
        >
          <div className="grid gap-3 sm:grid-cols-2">
            <Field label="On track from">
              <Input type="number" min={1} max={100} value={onTrack} onChange={(e) => setOnTrack(e.target.value)} />
            </Field>
            <Field label="At risk from">
              <Input type="number" min={1} max={99} value={atRisk} onChange={(e) => setAtRisk(e.target.value)} />
            </Field>
          </div>
          <fieldset className="grid gap-2 sm:grid-cols-2">
            <legend className="mb-1.5 text-sm font-medium">Each domain's weight</legend>
            {config.domains.map((d) => (
              <Field key={d.key} label={d.name}>
                <Input type="number" min={0} max={1000} value={weights[d.key]} onChange={(e) => setWeights((w) => ({ ...w, [d.key]: e.target.value }))} />
              </Field>
            ))}
          </fieldset>
          <fieldset className="grid max-h-40 gap-1.5 overflow-y-auto">
            <legend className="mb-1.5 text-sm font-medium">Groups scored on their own</legend>
            {config.allGroups.map((g) => (
              <label key={g.id} className="flex items-center gap-2 text-sm">
                <Checkbox checked={groups.includes(g.id)} onCheckedChange={(on) => setGroups((x) => (on === true ? [...x, g.id] : x.filter((i) => i !== g.id)))} />
                {g.name}
              </label>
            ))}
          </fieldset>
          <Button type="submit" className="w-fit" disabled={save.isPending}>Save</Button>
        </form>
      </CardContent>
    </Card>
  )
}

function Skills({ rules }: { rules: SkillRules }) {
  const [form, setForm] = useState(rules.settings)
  const save = useSave(() => api('/api/admin/scorecard/skills', { method: 'PUT', body: form }), 'Saved')
  const number = (key: 'windowDays' | 'dayCap' | 'fullPoints' | 'best', label: string, hint: string) => (
    <Field label={label} hint={hint}>
      <Input type="number" min={1} value={form[key]} onChange={(e) => setForm((f) => ({ ...f, [key]: Number(e.target.value) }))} />
    </Field>
  )
  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">People's skills</CardTitle>
        <CardDescription>From each person's own work. Days count, not volume; what someone only says of themselves counts half.</CardDescription>
      </CardHeader>
      <CardContent>
        <form
          className="grid gap-3"
          onSubmit={(e) => {
            e.preventDefault()
            save.mutate(undefined)
          }}
        >
          <div className="grid gap-3 sm:grid-cols-2">
            {number('windowDays', 'Days that count', 'How far back')}
            {number('dayCap', "A day's cap", 'Different things a day')}
            {number('fullPoints', 'Points of a full score', 'A day is 1 to 1.75')}
            {number('best', 'Best skills counted', "A person's score")}
          </div>
          <fieldset className="grid gap-2">
            <legend className="mb-1.5 text-sm font-medium">Levels</legend>
            {form.levels.map((l, i) => (
              <div key={i} className="flex gap-2">
                <Input aria-label={`Level ${i + 1}'s name`} value={l.name} maxLength={40} onChange={(e) => setForm((f) => ({ ...f, levels: f.levels.map((x, j) => (j === i ? { ...x, name: e.target.value } : x)) }))} />
                <Input aria-label={`Level ${i + 1} starts at`} className="w-24" type="number" min={0} max={100} value={l.from} onChange={(e) => setForm((f) => ({ ...f, levels: f.levels.map((x, j) => (j === i ? { ...x, from: Number(e.target.value) } : x)) }))} />
              </div>
            ))}
          </fieldset>
          <fieldset className="grid gap-1.5">
            <legend className="mb-1.5 text-sm font-medium">Skills scored</legend>
            {rules.skills.map((s) => (
              <label key={s.key} className="flex items-center gap-2 text-sm">
                <Checkbox
                  checked={!form.off.includes(s.key)}
                  onCheckedChange={(on) => setForm((f) => ({ ...f, off: on === true ? f.off.filter((k) => k !== s.key) : [...f.off, s.key] }))}
                />
                {s.name}
              </label>
            ))}
          </fieldset>
          <Button type="submit" className="w-fit" disabled={save.isPending}>Save</Button>
        </form>
      </CardContent>
    </Card>
  )
}
