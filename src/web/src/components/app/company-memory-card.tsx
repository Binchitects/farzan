// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Check, Pencil, Search, Trash2, Undo2, X } from 'lucide-react'
import { useId, useState } from 'react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Switch } from '@/components/ui/switch'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import {
  changeShared,
  companyItemsQuery,
  companyMemoryQuery,
  companyScopeLabel,
  deleteShared,
  shareWithCompany,
  stateLabel,
  switchCompanyMemory,
  withdrawShared,
  type CompanyMemoryView,
  type CompanyScope,
  type OwnShared,
} from '@/lib/company-memory'
import { ago } from '@/lib/format'

/** A switch with what it does. */
function Choice({ label, help, checked, disabled, onChange }: { label: string; help: string; checked: boolean; disabled?: boolean; onChange: (on: boolean) => void }) {
  const id = useId()
  return (
    <div className="flex items-start gap-2">
      <Switch id={id} checked={checked} disabled={disabled} onCheckedChange={onChange} />
      <div className="grid gap-0.5">
        <Label htmlFor={id}>{label}</Label>
        <p className="text-xs text-muted-foreground">{help}</p>
      </div>
    </div>
  )
}

/** Proposing one: its words, for whom, its tags. */
function ShareForm({ v, own, onShared }: { v: CompanyMemoryView; own: { id: string; text: string }[]; onShared: () => void }) {
  const [from, setFrom] = useState('')
  const [text, setText] = useState('')
  const [tags, setTags] = useState('')
  const [scope, setScope] = useState<CompanyScope>(v.scopes[0] ?? 'person')
  const [of, setOf] = useState('')
  const places = scope === 'team' ? v.groups : scope === 'project' ? v.projects : []
  const share = useMutation({
    mutationFn: () =>
      shareWithCompany({
        text: text.trim(),
        tags: tags
          .split(',')
          .map((t) => t.trim())
          .filter(Boolean),
        scope,
        // Shared again, the same memory is the same item.
        ...(from ? { sourceId: from } : {}),
        ...(scope === 'team' ? { team: of } : scope === 'project' ? { project: of } : {}),
      }),
    onSuccess: () => {
      setText('')
      setFrom('')
      toast.success('Shared: an admin reads it before anyone else does.')
      onShared()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <form
      className="grid gap-2"
      aria-label="Share with the company"
      onSubmit={(e) => {
        e.preventDefault()
        if (text.trim()) share.mutate()
      }}
    >
      {own.length > 0 && (
        <select
          aria-label="One of your memories"
          value={from}
          onChange={(e) => {
            setFrom(e.target.value)
            setText(own.find((m) => m.id === e.target.value)?.text ?? '')
          }}
          className="h-9 min-w-0 rounded-md border bg-background px-2 text-sm"
        >
          <option value="">Something new, or one of your memories…</option>
          {own.map((m) => (
            <option key={m.id} value={m.id}>
              {m.text.length > 100 ? `${m.text.slice(0, 99)}…` : m.text}
            </option>
          ))}
        </select>
      )}
      <Input dir="auto" value={text} maxLength={v.maxChars} onChange={(e) => setText(e.target.value)} placeholder="Releases go out on Tuesdays, after the nightly run is green." aria-label="Something to share" />
      <div className="flex flex-wrap items-center gap-2 text-sm">
        <select
          aria-label="For whom"
          value={scope}
          onChange={(e) => {
            setScope(e.target.value as CompanyScope)
            setOf('')
          }}
          className="h-9 rounded-md border bg-background px-2 text-sm"
        >
          {v.scopes.map((s) => (
            <option key={s} value={s}>
              {companyScopeLabel[s]}
            </option>
          ))}
        </select>
        {scope !== 'person' && (
          <select aria-label={scope === 'team' ? 'Which group' : 'Which project'} value={of} onChange={(e) => setOf(e.target.value)} className="h-9 max-w-56 rounded-md border bg-background px-2 text-sm">
            <option value="">Choose…</option>
            {places.map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
          </select>
        )}
        <Input className="h-9 w-56" value={tags} onChange={(e) => setTags(e.target.value)} placeholder={v.tags.length > 0 ? `Tags: ${v.tags.join(', ')}` : 'Tags, with commas'} aria-label="Tags" />
        <Button type="submit" variant="outline" className="ms-auto" loading={share.isPending} disabled={!text.trim() || (scope !== 'person' && !of)}>
          Share
        </Button>
      </div>
    </form>
  )
}

function OwnRow({ m, maxChars, mayShare, onChanged }: { m: OwnShared; maxChars: number; mayShare: boolean; onChanged: () => void }) {
  const [editing, setEditing] = useState<string | null>(null)
  const act = useMutation({ mutationFn: (f: () => Promise<unknown>) => f(), onSuccess: onChanged, onError: (e) => toast.error(errorMessage(e)) })
  return (
    <li className="grid gap-1.5 rounded-lg border p-3 text-sm" aria-label={m.text}>
      {editing !== null ? (
        <form
          className="flex min-w-0 items-center gap-1"
          onSubmit={(e) => {
            e.preventDefault()
            const text = editing.trim()
            if (text) act.mutate(() => changeShared(m.id, text))
            setEditing(null)
          }}
        >
          <Input dir="auto" className="h-8" value={editing} maxLength={maxChars} onChange={(e) => setEditing(e.target.value)} aria-label="Shared memory" />
          <Button type="submit" size="icon-sm" variant="ghost" aria-label="Save and propose again">
            <Check />
          </Button>
          <Button type="button" size="icon-sm" variant="ghost" aria-label="Cancel" onClick={() => setEditing(null)}>
            <X />
          </Button>
        </form>
      ) : (
        <p dir="auto" className="whitespace-pre-wrap [overflow-wrap:anywhere]">
          {m.text}
        </p>
      )}
      <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-muted-foreground">
        <Badge variant={m.state === 'approved' ? 'success' : m.state === 'rejected' ? 'destructive' : 'secondary'}>{stateLabel[m.state]}</Badge>
        {m.reason && <span dir="auto">{m.reason}</span>}
        {m.tags.map((t) => (
          <Badge key={t} variant="outline">
            {t}
          </Badge>
        ))}
        <span>
          {companyScopeLabel[m.scope]}
          {m.agent && ` · by ${m.agent}`} · {ago(m.proposedAt)}
        </span>
        <span className="ms-auto flex items-center">
          {mayShare && (
            <Button size="icon-sm" variant="ghost" className="size-7" aria-label={`Change: ${m.text}`} title="Change it: an admin approves it again" onClick={() => setEditing(m.text)}>
              <Pencil />
            </Button>
          )}
          {m.state !== 'private' && (
            <Button size="icon-sm" variant="ghost" className="size-7" aria-label={`Take back: ${m.text}`} title="Take it back: only you see it from now on" onClick={() => act.mutate(() => withdrawShared(m.id))}>
              <Undo2 />
            </Button>
          )}
          <Button size="icon-sm" variant="ghost" className="size-7" aria-label={`Delete: ${m.text}`} onClick={() => act.mutate(() => deleteShared(m.id))}>
            <Trash2 />
          </Button>
        </span>
      </div>
    </li>
  )
}

/** What the others shared and an admin approved, of those this person may read. */
function CompanyFind() {
  const [find, setFind] = useState('')
  const [asked, setAsked] = useState<string | null>(null)
  const found = useQuery({ ...companyItemsQuery(asked ?? ''), enabled: asked !== null })
  return (
    <div className="grid gap-2">
      <form
        className="flex max-w-md items-center gap-2"
        onSubmit={(e) => {
          e.preventDefault()
          setAsked(find.trim())
        }}
      >
        <Input value={find} onChange={(e) => setFind(e.target.value)} placeholder="Find in the company's memory" aria-label="Find in the company's memory" />
        <Button type="submit" variant="outline" loading={found.isFetching}>
          <Search /> Find
        </Button>
      </form>
      {found.data && found.data.items.length === 0 && <p className="text-sm text-muted-foreground">Nothing there that you may read.</p>}
      {found.data && found.data.items.length > 0 && (
        <ul className="grid gap-2" aria-label="The company's memory">
          {found.data.items.map((i) => (
            <li key={i.id} className="grid gap-1 rounded-lg border p-3 text-sm">
              <p dir="auto" className="whitespace-pre-wrap [overflow-wrap:anywhere]">
                {i.text}
              </p>
              <p className="text-xs text-muted-foreground">
                {i.author || 'A former colleague'}
                {i.approvedBy && `, approved by ${i.approvedBy}`} · {ago(i.approvedAt)}
                {i.tags.length > 0 && ` · ${i.tags.join(', ')}`}
              </p>
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

/** Memory → The company's memory: the person's switches, what they shared and where it stands, and what others did. */
export function CompanyMemoryCard({ own }: { own: { id: string; text: string }[] }) {
  const queryClient = useQueryClient()
  const view = useQuery(companyMemoryQuery)
  const changed = () => void queryClient.invalidateQueries({ queryKey: ['company-memory'] })
  const turn = useMutation({ mutationFn: switchCompanyMemory, onSuccess: changed, onError: (e) => toast.error(errorMessage(e)) })
  const v = view.data
  const off = v?.mode === 'off'
  // Off, or not for them: nothing to say, but what they shared before stays theirs to delete.
  if (!v || ((off || (!v.mayRead && !v.mayShare)) && v.mine.length === 0)) return null
  const shares = !off && v.mayShare && v.share && !v.restricted
  return (
    <Card className="mt-6" aria-label="The company's memory">
      <CardHeader>
        <CardTitle className="text-base">The company&apos;s memory</CardTitle>
        <CardDescription>
          What colleagues and their agents share, read by others once an admin approved it. Your own memories are never in it: only what you, or your agents when you let them, share.
        </CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        {off ? (
          <p className="text-sm text-muted-foreground">It is off now: nobody reads or shares. What you shared before is below.</p>
        ) : (
          <div className="grid gap-3 sm:grid-cols-3">
            {v.mayRead && <Choice label="Read it" help="Your answers and agents may look in it." checked={v.read} disabled={turn.isPending} onChange={(read) => turn.mutate({ read })} />}
            {v.mayShare && (
              <Choice
                label="Share mine"
                help={v.restricted ? 'The processing of your data is restricted.' : 'You can share memories, one by one.'}
                checked={v.share}
                disabled={turn.isPending || v.restricted}
                onChange={(share) => turn.mutate({ share })}
              />
            )}
            {v.mayShare && (
              <Choice label="Let my agents share" help="They propose what colleagues would need." checked={v.agentShare} disabled={turn.isPending || !v.share || v.restricted} onChange={(agentShare) => turn.mutate({ agentShare })} />
            )}
          </div>
        )}
        {shares && v.scopes.length > 0 && <ShareForm v={v} own={own} onShared={changed} />}
        {v.mine.length > 0 && (
          <ul className="grid gap-2" aria-label="What you shared">
            {v.mine.map((m) => (
              <OwnRow key={`${m.id}:${m.state}:${m.text}`} m={m} maxChars={v.maxChars} mayShare={shares} onChanged={changed} />
            ))}
          </ul>
        )}
        {!off && v.mayRead && v.read && <CompanyFind />}
      </CardContent>
    </Card>
  )
}
