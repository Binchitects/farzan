// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Check, Download, FileSpreadsheet, Sparkles, Trash2, Undo2, Upload } from 'lucide-react'
import { useRef, useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Input, Textarea } from '@/components/ui/input'
import { toast } from '@/components/ui/toaster'
import { api, apiFile, errorMessage } from '@/lib/api'
import { ago } from '@/lib/format'
import { saveBlob } from '@/lib/zip'

export interface Sheet {
  name: string
  header: string[]
  question: number
  ref: number
  answer: number
}
export interface QuestionnaireView {
  id: string
  title: string
  fileName: string
  kind: 'caiq' | 'sig' | 'custom'
  createdBy: string
  createdAt: string
  questions: number
  approved: number
  suggested: number
  uncovered: number
  pending: number
  drafting: boolean
  sheets: Sheet[]
}
export interface Evidence {
  id: string
  title: string
  kind: 'control' | 'policy'
  link: string | null
  docs: string[]
}
export interface QuestionItem {
  id: string
  sheet: string
  row: number
  ref: string
  question: string
  state: 'pending' | 'suggested' | 'uncovered' | 'approved'
  answer: string
  covered: '' | 'yes' | 'partial' | 'no'
  answeredBy: '' | 'model' | 'passage' | 'person'
  evidence: Evidence[]
  approvedBy: string | null
  approvedAt: string | null
}

const base = '/api/admin/compliance/questionnaires'
const listQuery = {
  queryKey: ['questionnaires'],
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ questionnaires: QuestionnaireView[] }>(base, { signal }),
}
const detailQuery = (id: string) => ({
  queryKey: ['questionnaires', id],
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ questionnaire: QuestionnaireView; items: QuestionItem[] }>(`${base}/${id}`, { signal }),
  // While answers are being drafted the page reads them again.
  refetchInterval: (q: { state: { data?: { questionnaire: QuestionnaireView } } }) => (q.state.data?.questionnaire.drafting ? 2000 : false),
})

const stateWords: Record<QuestionItem['state'], string> = { pending: 'Not drafted', suggested: 'Waiting for a person', uncovered: 'Nothing covers it: a person answers', approved: 'Approved' }
const coveredWords = { yes: 'Covered', partial: 'Covered in part', no: '', '': '' } as const
const byWords = { model: 'worded by the model from the passages', passage: "the passage's own words (no model answered)", person: 'written by a person', '': '' } as const

function Item({ q, item, mayAnswer, onChanged }: { q: QuestionnaireView; item: QuestionItem; mayAnswer: boolean; onChanged: () => Promise<unknown> }) {
  const [text, setText] = useState(item.answer)
  const failed = (e: unknown) => toast.error(errorMessage(e))
  const save = useMutation({ mutationFn: () => api(`${base}/${q.id}/items/${item.id}`, { method: 'PUT', body: { answer: text } }), onSuccess: onChanged, onError: failed })
  const approve = useMutation({ mutationFn: () => api(`${base}/${q.id}/approve`, { body: { items: [item.id] } }), onSuccess: onChanged, onError: failed })
  const withdraw = useMutation({ mutationFn: () => api(`${base}/${q.id}/withdraw`, { body: { items: [item.id] } }), onSuccess: onChanged, onError: failed })
  const label = item.ref || `${item.sheet} ${item.row}`
  const approved = item.state === 'approved'
  return (
    <li className="grid gap-2 rounded-lg border bg-card p-3 text-sm" aria-label={`Question ${label}`}>
      <div className="flex flex-wrap items-start gap-2">
        <span className="font-mono text-xs text-muted-foreground">{label}</span>
        <p dir="auto" className="min-w-0 flex-1 [overflow-wrap:anywhere]">{item.question}</p>
        <Badge variant={approved ? 'success' : item.state === 'uncovered' ? 'warning' : 'secondary'}>{stateWords[item.state]}</Badge>
      </div>
      {item.state !== 'pending' && (
        <>
          <Textarea
            dir="auto"
            aria-label={`Answer to ${label}`}
            className="min-h-16 text-sm"
            value={text}
            readOnly={approved || !mayAnswer}
            placeholder={item.state === 'uncovered' ? 'Nothing in the controls or approved policies covers this: write the answer, or leave it for later.' : ''}
            onChange={(e) => setText(e.target.value)}
          />
          <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
            {coveredWords[item.covered] && <span>{coveredWords[item.covered]}</span>}
            {byWords[item.answeredBy] && <span>{byWords[item.answeredBy]}</span>}
            {item.evidence.length > 0 && (
              <span>
                Evidence:{' '}
                {item.evidence.map((e, i) => (
                  <span key={e.id} title={e.docs.join(', ') || undefined}>
                    {i > 0 && '; '}
                    {e.link ? <a className="underline-offset-2 hover:underline" href={e.link}>{e.title}</a> : e.title}
                  </span>
                ))}
              </span>
            )}
            {approved && <span>Approved by {item.approvedBy}</span>}
            <span className="flex-1" />
            {mayAnswer && !approved && text !== item.answer && (
              <Button size="sm" variant="outline" className="h-7" aria-label={`Save the answer to ${label}`} loading={save.isPending} onClick={() => save.mutate()}>Save</Button>
            )}
            {mayAnswer && !approved && text === item.answer && item.answer.trim() !== '' && (
              <Button size="sm" className="h-7" aria-label={`Approve the answer to ${label}`} loading={approve.isPending} onClick={() => approve.mutate()}><Check /> Approve</Button>
            )}
            {mayAnswer && approved && (
              <Button size="sm" variant="ghost" className="h-7" aria-label={`Take back the approval of ${label}`} loading={withdraw.isPending} onClick={() => withdraw.mutate()}><Undo2 /> Take back</Button>
            )}
          </div>
        </>
      )}
    </li>
  )
}

type Filter = 'all' | QuestionItem['state']

function Detail({ id, mayAnswer, onClose }: { id: string; mayAnswer: boolean; onClose: () => void }) {
  const queryClient = useQueryClient()
  const view = useQuery(detailQuery(id))
  const [filter, setFilter] = useState<Filter>('all')
  const changed = () => Promise.all([queryClient.invalidateQueries({ queryKey: ['questionnaires', id] }), queryClient.invalidateQueries({ queryKey: listQuery.queryKey })])
  const failed = (e: unknown) => toast.error(errorMessage(e))
  const draft = useMutation({ mutationFn: (redo: boolean) => api(`${base}/${id}/draft`, { body: { redo } }), onSuccess: changed, onError: failed })
  const approveAll = useMutation({
    mutationFn: (ids: string[]) => api<{ approved: number }>(`${base}/${id}/approve`, { body: { items: ids } }),
    onSuccess: async (r) => {
      toast.success(`${r.approved} answers approved.`)
      await changed()
    },
    onError: failed,
  })
  const remove = useMutation({ mutationFn: () => api(`${base}/${id}`, { method: 'DELETE' }), onSuccess: async () => { await changed(); onClose() }, onError: failed })
  const download = async (format: 'xlsx' | 'csv') => {
    try {
      const { blob, name } = await apiFile(`${base}/${id}/export?format=${format}`)
      saveBlob(blob, name)
    } catch (e) {
      failed(e)
    }
  }
  if (view.isPending) return <p className="text-sm text-muted-foreground">Reading…</p>
  if (view.error) return <Alert variant="destructive">{errorMessage(view.error)}</Alert>
  const q = view.data.questionnaire
  const shown = view.data.items.filter((i) => filter === 'all' || i.state === filter)
  const ready = shown.filter((i) => i.state === 'suggested' && i.answer.trim() !== '')
  return (
    <section aria-label={q.title} className="grid gap-3">
      <div className="flex flex-wrap items-center gap-2">
        <h3 className="text-base font-medium">{q.title}</h3>
        <Badge variant="outline">{q.kind.toUpperCase()}</Badge>
        <span className="text-xs text-muted-foreground">{q.questions} questions · {q.approved} approved · {q.suggested} waiting · {q.uncovered} for a person · {q.pending} not drafted</span>
        <span className="flex-1" />
        <Button size="sm" variant="ghost" onClick={onClose}>Back to the list</Button>
      </div>
      {q.drafting && <Alert>Answers are being drafted: this list updates by itself.</Alert>}
      <div className="flex flex-wrap items-center gap-2">
        {mayAnswer && (
          <>
            <Button size="sm" loading={draft.isPending || q.drafting} disabled={q.pending === 0 && q.suggested + q.uncovered === 0} onClick={() => draft.mutate(false)}><Sparkles /> {q.pending > 0 ? 'Draft the answers' : 'Draft what is left'}</Button>
            {q.pending < q.questions && <Button size="sm" variant="outline" disabled={q.drafting} onClick={() => draft.mutate(true)}>Draft again (not approved)</Button>}
          </>
        )}
        <select aria-label="Show" className="h-8 rounded-md border bg-transparent px-2 text-sm" value={filter} onChange={(e) => setFilter(e.target.value as Filter)}>
          <option value="all">All questions</option>
          <option value="suggested">Waiting for a person</option>
          <option value="uncovered">Nothing covers it</option>
          <option value="approved">Approved</option>
          <option value="pending">Not drafted</option>
        </select>
        {mayAnswer && ready.length > 0 && (
          <Button size="sm" variant="outline" onClick={() => { if (window.confirm(`Approve the ${ready.length} answers shown? Read them first: each goes out under your name.`)) approveAll.mutate(ready.map((i) => i.id)) }}>
            Approve the {ready.length} shown
          </Button>
        )}
        <span className="flex-1" />
        <Button size="sm" variant="outline" onClick={() => void download('xlsx')}><Download /> Excel</Button>
        <Button size="sm" variant="outline" onClick={() => void download('csv')}>CSV</Button>
        {mayAnswer && <Button size="icon-sm" variant="ghost" aria-label={`Delete ${q.title}`} onClick={() => { if (window.confirm(`Delete ${q.title} and its answers?`)) remove.mutate() }}><Trash2 /></Button>}
      </div>
      <p className="text-xs text-muted-foreground">The file holds only the answers a person approved; every other row says it needs a person.</p>
      <ul className="grid gap-2" aria-label="Questions">
        {shown.map((i) => <Item key={i.id + i.state + i.answer} q={q} item={i} mayAnswer={mayAnswer} onChanged={changed} />)}
      </ul>
    </section>
  )
}

/** Admin → Security → GRC → Questionnaires: a customer's CAIQ, SIG or own sheet answered from the controls and approved policies, for a person to approve. */
export function QuestionnairesSection({ mayAnswer }: { mayAnswer: boolean }) {
  const queryClient = useQueryClient()
  const list = useQuery(listQuery)
  const [open, setOpen] = useState<string | null>(null)
  const [title, setTitle] = useState('')
  const file = useRef<HTMLInputElement>(null)
  const upload = useMutation({
    mutationFn: (f: File) => {
      const form = new FormData()
      form.append('file', f)
      if (title.trim()) form.append('title', title.trim())
      return api<QuestionnaireView>(base, { body: form })
    },
    onSuccess: async (made) => {
      setTitle('')
      if (file.current) file.current.value = ''
      await queryClient.invalidateQueries({ queryKey: listQuery.queryKey })
      setOpen(made.id)
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  if (open) return <Detail id={open} mayAnswer={mayAnswer} onClose={() => setOpen(null)} />
  return (
    <div className="grid gap-4">
      {mayAnswer && (
        <Card>
          <CardHeader>
            <CardTitle className="text-base">Answer a customer's questionnaire</CardTitle>
            <CardDescription>
              Upload the sheet (.xlsx or .csv: CAIQ, SIG or the customer's own). Each question is answered from the controls Arena provides and the policies you approved, with the evidence it stands on; what nothing covers is left for a person. Nothing leaves until someone approves it.
            </CardDescription>
          </CardHeader>
          <CardContent className="flex flex-wrap items-center gap-2">
            <Input className="max-w-xs" aria-label="Title" placeholder="Title (optional)" value={title} onChange={(e) => setTitle(e.target.value)} />
            <input ref={file} type="file" aria-label="Questionnaire file" accept=".xlsx,.csv,.tsv" className="text-sm" />
            <Button size="sm" loading={upload.isPending} onClick={() => { const f = file.current?.files?.[0]; if (f) upload.mutate(f) }}><Upload /> Upload</Button>
          </CardContent>
        </Card>
      )}
      {list.isPending ? (
        <p className="text-sm text-muted-foreground">Reading…</p>
      ) : list.error ? (
        <Alert variant="destructive">{errorMessage(list.error)}</Alert>
      ) : list.data.questionnaires.length === 0 ? (
        <p className="text-sm text-muted-foreground">No questionnaire yet.</p>
      ) : (
        <ul className="grid gap-2" aria-label="Questionnaires">
          {list.data.questionnaires.map((q) => (
            <li key={q.id} className="flex flex-wrap items-center gap-2 rounded-lg border bg-card p-3 text-sm" aria-label={q.title}>
              <FileSpreadsheet className="size-4 text-muted-foreground" aria-hidden="true" />
              <span className="font-medium">{q.title}</span>
              <Badge variant="outline">{q.kind.toUpperCase()}</Badge>
              <span className="text-xs text-muted-foreground">{q.approved} of {q.questions} approved · {ago(q.createdAt)} · {q.createdBy}</span>
              <span className="flex-1" />
              <Button size="sm" variant="outline" aria-label={`Open ${q.title}`} onClick={() => setOpen(q.id)}>Open</Button>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}
