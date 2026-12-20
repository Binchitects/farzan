// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery } from '@tanstack/react-query'
import { Plus, Trash2 } from 'lucide-react'
import { useState, type FormEvent } from 'react'
import { SkillPicks } from '@/components/app/skill-picks'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { api, errorMessage } from '@/lib/api'
import type { Pipeline, Question, Rule, Spec } from './pipeline-api'

interface QuestionRow {
  name: string
  type: 'choice' | 'noul'
  instructions: string
  options: string
  flag: string
  /** A score question made through the API: kept as it is. */
  kept?: Question
}

interface RuleRow {
  name: string
  action: Rule['action']
  field: Rule['field']
  match: 'contains' | 'pattern'
  value: string
}

const list = (text: string) => text.split(',').map((s) => s.trim()).filter(Boolean)

const rowsOf = (spec?: Spec): QuestionRow[] =>
  Object.entries(spec?.questions ?? {}).map(([name, q]) => ({
    name,
    type: q.type === 'noul' ? 'noul' : 'choice',
    instructions: q.instructions,
    options: Array.isArray(q.criteria) ? q.criteria.join(', ') : Object.keys(q.criteria ?? {}).join(', '),
    flag: (spec?.flagWhen[name] ?? []).join(', '),
    kept: q.type === 'score' || (q.criteria && !Array.isArray(q.criteria)) ? q : undefined,
  }))

const examples: QuestionRow[] = [{ name: 'severity', type: 'choice', instructions: 'How serious is this for security?', options: 'routine, suspicious, serious', flag: 'serious' }]

/** A pipeline's name, questions, rules and report, in a dialog: new, or an existing one's settings. */
export function PipelineForm({ pipeline, open, onClose, onSaved }: { pipeline?: Pipeline; open: boolean; onClose: () => void; onSaved: (p: Pipeline) => void }) {
  const spec = pipeline?.spec
  const [name, setName] = useState(pipeline?.name ?? '')
  const [questions, setQuestions] = useState<QuestionRow[]>(spec ? rowsOf(spec) : examples)
  const [rules, setRules] = useState<RuleRow[]>(
    (spec?.rules ?? []).map((r) => ({ name: r.name, action: r.action, field: r.field, match: r.pattern ? 'pattern' : 'contains', value: r.pattern ?? r.contains ?? '' })),
  )
  const [every, setEvery] = useState(String(spec?.reportEveryHours ?? 24))
  const [emails, setEmails] = useState((spec?.reportEmails ?? []).join(', '))
  const [webhook, setWebhook] = useState(spec?.reportWebhook ?? '')
  const [retain, setRetain] = useState(String(spec?.retainDays ?? 30))
  const [workflow, setWorkflow] = useState(spec?.workflowId ?? 'none')
  const [skills, setSkills] = useState(spec?.skills ?? [])

  const workflows = useQuery({
    queryKey: ['studio', 'for-pipelines'],
    enabled: open,
    retry: false,
    queryFn: ({ signal }) => api<{ id: string; name: string; trigger: string; mine: boolean }[]>('/api/studio', { signal }),
  })

  const save = useMutation({
    mutationFn: () => {
      const body = {
        name,
        spec: {
          ...spec,
          questions: Object.fromEntries(
            questions.map((q) => [q.name, q.kept ?? { type: q.type, instructions: q.instructions, ...(q.type === 'choice' ? { criteria: list(q.options) } : {}) }]),
          ),
          flagWhen: Object.fromEntries(questions.filter((q) => list(q.flag).length).map((q) => [q.name, list(q.flag)])),
          rules: rules.map((r) => ({ name: r.name, action: r.action, field: r.field, [r.match]: r.value })),
          reportEveryHours: Number(every),
          reportEmails: list(emails),
          reportWebhook: webhook.trim() || null,
          retainDays: Number(retain),
          workflowId: workflow === 'none' ? null : workflow,
          skills,
        },
      }
      return api<Pipeline>(pipeline ? `/api/admin/pipelines/${pipeline.id}` : '/api/admin/pipelines', { method: pipeline ? 'PUT' : 'POST', body })
    },
    onSuccess: onSaved,
  })

  const question = (i: number, patch: Partial<QuestionRow>) => setQuestions((all) => all.map((q, j) => (j === i ? { ...q, ...patch } : q)))
  const rule = (i: number, patch: Partial<RuleRow>) => setRules((all) => all.map((r, j) => (j === i ? { ...r, ...patch } : r)))
  const pick = (label: string, value: string, set: (v: string) => void, options: [string, string][]) => (
    <Select value={value} onValueChange={set}>
      <SelectTrigger aria-label={label}>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>
        {options.map(([v, t]) => (
          <SelectItem key={v} value={v}>
            {t}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )

  return (
    <Dialog open={open} onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="max-h-[85dvh] overflow-y-auto sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>{pipeline ? 'Pipeline settings' : 'New pipeline'}</DialogTitle>
          <DialogDescription>Rules are read first. The questions are answered by the decision model (Laya), or from what it learnt.</DialogDescription>
        </DialogHeader>
        <form
          className="grid gap-4"
          onSubmit={(e: FormEvent) => {
            e.preventDefault()
            save.mutate()
          }}
        >
          <Field label="Name">
            <Input value={name} maxLength={100} required onChange={(e) => setName(e.target.value)} />
          </Field>

          <fieldset className="grid gap-2">
            <legend className="mb-1 text-sm font-medium">Questions asked of each event</legend>
            {questions.map((q, i) => (
              <div key={i} className="grid gap-2 rounded-lg border p-2">
                <div className="flex gap-2">
                  <Input aria-label={`Question ${i + 1} name`} placeholder="severity" value={q.name} required pattern="[a-z0-9][a-z0-9_\-]{0,31}" title="Lowercase letters, digits, - and _" onChange={(e) => question(i, { name: e.target.value })} />
                  {!q.kept && pick(`Question ${i + 1} kind`, q.type, (v) => question(i, { type: v as QuestionRow['type'] }), [['choice', 'One of'], ['noul', 'Yes or no']])}
                  <Button type="button" size="icon-sm" variant="ghost" aria-label={`Remove question ${i + 1}`} onClick={() => setQuestions((all) => all.filter((_, j) => j !== i))}>
                    <Trash2 />
                  </Button>
                </div>
                {!q.kept && <Input aria-label={`Question ${i + 1} text`} placeholder="What to ask" value={q.instructions} required onChange={(e) => question(i, { instructions: e.target.value })} />}
                <div className="flex gap-2">
                  {q.type === 'choice' && !q.kept && <Input aria-label={`Question ${i + 1} options`} placeholder="Options, comma separated" value={q.options} required onChange={(e) => question(i, { options: e.target.value })} />}
                  <Input aria-label={`Question ${i + 1} flags on`} placeholder={q.type === 'noul' ? 'Flag on: yes or no' : 'Flag on these options'} value={q.flag} onChange={(e) => question(i, { flag: e.target.value })} />
                </div>
              </div>
            ))}
            <Button type="button" size="sm" variant="outline" className="justify-self-start" disabled={questions.length >= 8} onClick={() => setQuestions((all) => [...all, { name: '', type: 'choice', instructions: '', options: '', flag: '' }])}>
              <Plus /> Add a question
            </Button>
          </fieldset>

          <fieldset className="grid gap-2">
            <legend className="mb-1 text-sm font-medium">Rules (no model)</legend>
            {rules.map((r, i) => (
              <div key={i} className="grid gap-2 rounded-lg border p-2">
                <div className="flex gap-2">
                  <Input aria-label={`Rule ${i + 1} name`} placeholder="Name" value={r.name} required maxLength={60} onChange={(e) => rule(i, { name: e.target.value })} />
                  {pick(`Rule ${i + 1} action`, r.action, (v) => rule(i, { action: v as Rule['action'] }), [['flag', 'Flag it'], ['drop', 'Only count it']])}
                  <Button type="button" size="icon-sm" variant="ghost" aria-label={`Remove rule ${i + 1}`} onClick={() => setRules((all) => all.filter((_, j) => j !== i))}>
                    <Trash2 />
                  </Button>
                </div>
                <div className="flex gap-2">
                  {pick(`Rule ${i + 1} field`, r.field, (v) => rule(i, { field: v as Rule['field'] }), [['line', 'Whole line'], ['message', 'Message'], ['host', 'Host'], ['user', 'User']])}
                  {pick(`Rule ${i + 1} match`, r.match, (v) => rule(i, { match: v as RuleRow['match'] }), [['contains', 'contains'], ['pattern', 'matches the pattern']])}
                  <Input aria-label={`Rule ${i + 1} value`} value={r.value} required className="font-mono text-xs" onChange={(e) => rule(i, { value: e.target.value })} />
                </div>
              </div>
            ))}
            <Button type="button" size="sm" variant="outline" className="justify-self-start" onClick={() => setRules((all) => [...all, { name: '', action: 'flag', field: 'line', match: 'contains', value: '' }])}>
              <Plus /> Add a rule
            </Button>
          </fieldset>

          <SkillPicks value={skills} onChange={setSkills} />
          <Field label="Flagged events start" hint="One of your workflows with the trigger “A pipeline flags events”.">
            {pick('Workflow', workflow, setWorkflow, [['none', 'Nothing'], ...(workflows.data ?? []).filter((w) => w.mine && w.trigger === 'pipeline').map((w): [string, string] => [w.id, w.name])])}
          </Field>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label="Report every (hours)" hint="0: only when asked.">
              <Input type="number" min={0} max={744} value={every} onChange={(e) => setEvery(e.target.value)} />
            </Field>
            <Field label="Keep events (days)">
              <Input type="number" min={1} max={3650} value={retain} onChange={(e) => setRetain(e.target.value)} />
            </Field>
          </div>
          <Field label="Mail reports to" hint="Addresses, comma separated.">
            <Input value={emails} onChange={(e) => setEmails(e.target.value)} />
          </Field>
          <Field label="Post reports to (webhook)">
            <Input type="url" value={webhook} onChange={(e) => setWebhook(e.target.value)} />
          </Field>
          {save.isError && (
            <p role="alert" className="text-sm text-destructive">
              {errorMessage(save.error)}
            </p>
          )}
          <DialogFooter>
            <Button type="button" variant="outline" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" disabled={save.isPending}>
              {pipeline ? 'Save' : 'Create'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
