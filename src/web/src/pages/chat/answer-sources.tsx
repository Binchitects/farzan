// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery } from '@tanstack/react-query'
import { BookOpen, Check, ExternalLink, X } from 'lucide-react'
import { useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Textarea } from '@/components/ui/input'
import { toast } from '@/components/ui/toaster'
import { Tooltip } from '@/components/ui/tooltip'
import { api, errorMessage } from '@/lib/api'
import { ago } from '@/lib/format'
import type { Message } from './types'

export interface AnswerSource {
  number: number
  documentId: string | null
  title: string
  link: string | null
  source: string | null
  section: string | null
  version: string | null
  syncedAt: string | null
  status: string | null
  owner: string | null
}

interface Claim {
  claim: string
  supported: boolean
  source: number | null
  quote: string | null
}

interface Check {
  sources: AnswerSource[]
  claims?: Claim[]
  unsupported?: number
  rate?: number
  note?: string
}

/** Whether an answer used company knowledge: one of its messages called search_knowledge. */
export const usedKnowledge = (answer: Message[]) => answer.some((m) => m.toolCalls?.some((c) => c.function.name === 'search_knowledge'))

/** The button under an answer from company documents, and the panel: its sources with their versions, a claim check, a question for an owner. */
export function AnswerSources({ chatId, message }: { chatId: string; message: Message }) {
  const [open, setOpen] = useState(false)
  return (
    <>
      <Tooltip content="Sources of this answer">
        <Button variant="ghost" size="icon-sm" className="size-7" onClick={() => setOpen(true)} aria-label="Sources of this answer">
          <BookOpen />
        </Button>
      </Tooltip>
      {open && <SourcesDialog chatId={chatId} message={message} onClose={() => setOpen(false)} />}
    </>
  )
}

const statusTone = (s: string | null) => (s === 'verified' ? 'success' : s ? 'warning' : 'secondary')

function SourcesDialog({ chatId, message, onClose }: { chatId: string; message: Message; onClose: () => void }) {
  const base = `/api/chat/conversations/${chatId}/messages/${message.id}`
  const sources = useQuery({ queryKey: ['chat', chatId, 'sources', message.id], queryFn: ({ signal }) => api<{ sources: AnswerSource[] }>(`${base}/sources`, { signal }) })
  const check = useMutation({ mutationFn: () => api<Check>(`${base}/check`, { method: 'POST', body: {} }) })
  const [asking, setAsking] = useState<AnswerSource | null>(null)
  const [question, setQuestion] = useState('')
  const ask = useMutation({
    mutationFn: () => api<{ owner: string | null }>('/api/knowledge/ask-owner', { method: 'POST', body: { question, document: asking?.documentId } }),
    onSuccess: (r) => {
      toast.success(r.owner ? `Sent to ${r.owner}` : 'Sent to the admins')
      setAsking(null)
      setQuestion('')
    },
  })
  const list = check.data?.sources ?? sources.data?.sources ?? []
  const claims = check.data?.claims
  return (
    <Dialog open onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="sm:max-w-2xl">
        <DialogHeader>
          <DialogTitle>Sources of this answer</DialogTitle>
          <DialogDescription>The passages of the company's documents the answer was given from, each as the document was when it was read.</DialogDescription>
        </DialogHeader>
        {sources.error && <Alert variant="destructive">{errorMessage(sources.error)}</Alert>}
        {sources.data && list.length === 0 && <p className="text-sm text-muted-foreground">No company documents were found for this answer.</p>}
        <ol className="grid max-h-[40vh] gap-2 overflow-y-auto text-sm" aria-label="Sources">
          {list.map((s) => (
            <li key={s.number} className="grid gap-1 rounded-md border p-2">
              <div className="flex min-w-0 items-center gap-2">
                <span className="text-muted-foreground">[{s.number}]</span>
                {s.link ? (
                  <a href={s.link} target="_blank" rel="noreferrer" className="min-w-0 flex-1 truncate underline-offset-2 hover:underline">
                    {s.title} <ExternalLink className="inline size-3" aria-hidden="true" />
                  </a>
                ) : (
                  <span className="min-w-0 flex-1 truncate">{s.title}</span>
                )}
                {s.status && <Badge variant={statusTone(s.status)}>{s.status}</Badge>}
              </div>
              <div className="flex flex-wrap items-center gap-x-3 text-xs text-muted-foreground">
                {s.section && <span>{s.section}</span>}
                {s.version && <span>version {s.version.length > 12 ? s.version.slice(0, 12) : s.version}</span>}
                {s.syncedAt && <span>read {ago(s.syncedAt)}</span>}
                {s.owner && <span>owner {s.owner}</span>}
                {s.documentId && (
                  <Button variant="link" size="sm" className="h-auto p-0 text-xs" onClick={() => setAsking(s)}>
                    Ask {s.owner ? 'the owner' : 'the admins'}
                  </Button>
                )}
              </div>
            </li>
          ))}
        </ol>
        {asking && (
          <div className="grid gap-2 rounded-md border p-2">
            <label className="text-sm" htmlFor="ask-owner">
              Your question about “{asking.title}”
            </label>
            <Textarea id="ask-owner" value={question} onChange={(e) => setQuestion(e.target.value)} rows={3} maxLength={2000} />
            {ask.error && <Alert variant="destructive">{errorMessage(ask.error)}</Alert>}
            <div className="flex justify-end gap-2">
              <Button variant="outline" size="sm" onClick={() => setAsking(null)}>
                Cancel
              </Button>
              <Button size="sm" disabled={!question.trim() || ask.isPending} onClick={() => ask.mutate()}>
                Send
              </Button>
            </div>
          </div>
        )}
        {list.length > 0 && (
          <div className="grid gap-2">
            <div className="flex items-center gap-2">
              <Button variant="outline" size="sm" disabled={check.isPending} onClick={() => check.mutate()}>
                {check.isPending ? 'Checking…' : 'Check the claims'}
              </Button>
              <span className="text-xs text-muted-foreground">The model quotes the line of a source for each claim; a claim counts only when that line is really there.</span>
            </div>
            {check.error && <Alert variant="destructive">{errorMessage(check.error)}</Alert>}
            {claims && (
              <div className="grid gap-1">
                <p className="text-sm" role="status">
                  {claims.length === 0 ? 'No claims were found to check.' : `${claims.length - (check.data?.unsupported ?? 0)} of ${claims.length} claims are in a source.`}
                </p>
                <ul className="grid max-h-[30vh] gap-1 overflow-y-auto text-sm" aria-label="Claims">
                  {claims.map((c, i) => (
                    <li key={i} className="flex gap-2">
                      {c.supported ? <Check className="mt-0.5 size-4 shrink-0 text-success-ink" aria-label="In a source" /> : <X className="mt-0.5 size-4 shrink-0 text-destructive-ink" aria-label="Not in a source" />}
                      <span>
                        {c.claim}
                        {c.supported && c.source && <span className="text-muted-foreground"> [{c.source}]</span>}
                      </span>
                    </li>
                  ))}
                </ul>
              </div>
            )}
          </div>
        )}
      </DialogContent>
    </Dialog>
  )
}
