// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery, useQuery } from '@tanstack/react-query'
import { Play, Square } from 'lucide-react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { cn } from '@/lib/utils'
import type { GraphNode, GraphRun, NodeKind, NodeRun } from './graph-api'
import { estimate } from './graph-model'
import { mediaConfigQuery, mediaItemsQuery, thumbUrl, type Shown } from './media-api'

const fileUrl = (attachmentId: string) => `/api/chat/attachments/${attachmentId}/content`

const settingNames: Record<string, { label: string; hint?: string }> = {
  text: { label: 'Words' },
  prompt: { label: 'Words', hint: 'Used when nothing is linked to the words input.' },
  lyrics: { label: 'Lyrics' },
  width: { label: 'Width', hint: 'Pixels; empty: the model’s own size.' },
  height: { label: 'Height' },
  count: { label: 'How many', hint: '1 to 4; the nodes after take the first.' },
  strength: { label: 'How much to change', hint: '0.2 (a little) to 0.9 (a lot).' },
  seconds: { label: 'Seconds' },
  model: { label: '3D model', hint: 'Empty: the default (Admin → Models → 3D models).' },
  item: { label: 'From the gallery' },
}

/** What a node made, as it can be seen or heard: the pictures, clips and sounds of the run's files. */
export function Made({ run, node }: { run: GraphRun; node: NodeRun }) {
  return (
    <div className="grid gap-2">
      {node.text && <p className="rounded-md bg-muted p-2 text-sm whitespace-pre-wrap">{node.text}</p>}
      {(node.items ?? []).map((id) => {
        const file = run.files[id]
        if (!file) return <p key={id} className="text-xs text-muted-foreground">Taken out of the gallery.</p>
        if (file.kind === 'picture') return <img key={id} src={fileUrl(file.attachmentId)} alt="" className="max-h-64 w-full rounded-md border object-contain" />
        if (file.kind === 'video') return <video key={id} src={fileUrl(file.attachmentId)} controls className="max-h-64 w-full rounded-md border" />
        if (file.kind === 'sound') return <audio key={id} src={fileUrl(file.attachmentId)} controls className="w-full" />
        return (
          <a key={id} href={fileUrl(file.attachmentId)} download className="text-sm underline">
            Download the {file.kind === 'model' ? '3D model' : 'file'}
          </a>
        )
      })}
    </div>
  )
}

function GalleryPick({ type, value, onChange }: { type: string; value: string; onChange: (id: string) => void }) {
  const kind: Shown = type === 'mesh' ? 'model' : (type as Shown)
  const items = useInfiniteQuery(mediaItemsQuery(kind))
  const all = items.data?.pages.flatMap((p) => p.items) ?? []
  if (all.length === 0) return <p className="text-sm text-muted-foreground">{items.isPending ? 'Loading…' : 'Nothing of this kind in your gallery yet.'}</p>
  return (
    <div className="grid grid-cols-3 gap-1.5">
      {all.map((i) => (
        <button
          key={i.id}
          type="button"
          aria-pressed={value === i.id}
          aria-label={i.prompt ?? i.action}
          onClick={() => onChange(i.id)}
          className={cn('aspect-square overflow-hidden rounded-md border bg-muted text-xs focus-visible:ring-2', value === i.id && 'ring-2 ring-primary')}
        >
          {i.kind === 'picture' ? <img src={thumbUrl(i)} alt="" className="size-full object-cover" /> : <span className="grid size-full place-items-center p-1">{i.kind}</span>}
        </button>
      ))}
      {items.hasNextPage && (
        <Button variant="outline" size="sm" className="col-span-3" loading={items.isFetchingNextPage} onClick={() => void items.fetchNextPage()}>
          More
        </Button>
      )}
    </div>
  )
}

function Setting({ kind, node, name, onChange }: { kind: NodeKind; node: GraphNode; name: string; onChange: (value: string) => void }) {
  const config = useQuery(mediaConfigQuery)
  const value = node.params[name] ?? ''
  const meta = settingNames[name] ?? { label: name }
  if (name === 'item') return <Field label={meta.label}>{kind.item && <GalleryPick type={kind.item} value={value} onChange={onChange} />}</Field>
  if (name === 'model') {
    const models = config.data?.models3d ?? []
    return (
      <Field label={meta.label} hint={meta.hint}>
        <Select value={value || '_default'} onValueChange={(v) => onChange(v === '_default' ? '' : v)}>
          <SelectTrigger>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value="_default">The default</SelectItem>
            {models.map((m) => (
              <SelectItem key={m.name} value={m.name}>
                {m.name}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </Field>
    )
  }
  if (name === 'text' || name === 'prompt' || name === 'lyrics') {
    return (
      <Field label={meta.label} hint={meta.hint}>
        <Textarea rows={name === 'lyrics' ? 4 : 3} maxLength={4000} value={value} onChange={(e) => onChange(e.target.value)} />
      </Field>
    )
  }
  return (
    <Field label={meta.label} hint={meta.hint}>
      <Input type="number" inputMode="decimal" step={name === 'strength' ? 0.05 : 1} min={0} value={value} onChange={(e) => onChange(e.target.value)} />
    </Field>
  )
}

const stateNames: Record<NodeRun['state'], string> = { waiting: 'Waiting', running: 'Making', done: 'Made', cached: 'Kept from before', failed: 'Failed', skipped: 'Not run' }

/** A node's settings, what it made, and running up to it. */
export function NodePanel({ kind, node, run, working, onParam, onRunTo }: {
  kind: NodeKind
  node: GraphNode
  run: GraphRun | null
  working: boolean
  onParam: (key: string, value: string) => void
  onRunTo: () => void
}) {
  const state = run?.nodes[node.id]
  return (
    <div className="grid gap-3">
      <div>
        <h3 className="font-medium">{kind.label}</h3>
        <p className="text-xs text-muted-foreground">
          {node.id}
          {kind.seconds > 0 && ` · about ${kind.seconds < 60 ? `${kind.seconds} s` : `${Math.round(kind.seconds / 60)} min`}, ${(kind.gpuMb / 1000).toFixed(0)} GB of GPU memory`}
        </p>
      </div>
      {kind.settings.map((s) => (
        <Setting key={s} kind={kind} node={node} name={s} onChange={(v) => onParam(s, v)} />
      ))}
      <Button variant="outline" size="sm" disabled={working} onClick={onRunTo}>
        <Play /> Run up to here
      </Button>
      {state && run && (
        <div className="grid gap-2 border-t pt-3">
          <div className="flex items-center gap-2">
            <Badge variant={state.state === 'failed' ? 'destructive' : 'secondary'}>{stateNames[state.state]}</Badge>
            {state.phase && <span className="text-xs text-muted-foreground">{state.phase}{state.progress ? ` ${state.progress}%` : ''}</span>}
            {state.seconds !== null && <span className="text-xs text-muted-foreground">{state.seconds} s</span>}
          </div>
          {state.error && <p className="text-sm text-destructive-ink">{state.error}</p>}
          <Made run={run} node={state} />
        </div>
      )}
    </div>
  )
}

/** The graph as a whole: what a run costs, and running or stopping it. */
export function GraphPanel({ doc, kinds, run, working, onRun, onStop }: {
  doc: Parameters<typeof estimate>[0]
  kinds: NodeKind[]
  run: GraphRun | null
  working: boolean
  onRun: (fresh: boolean) => void
  onStop: () => void
}) {
  const cost = estimate(doc, kinds)
  return (
    <div className="grid gap-3">
      <p className="text-sm text-muted-foreground">
        {doc.nodes.length === 0
          ? 'Add nodes from the list on the left, then drag from a dot on the right of one to a dot on the left of another.'
          : `A run takes about ${cost.seconds < 90 ? `${cost.seconds} seconds` : `${Math.round(cost.seconds / 60)} minutes`}, one node at a time, holding up to ${(cost.gpuMb / 1000).toFixed(0)} GB of GPU memory. Nodes whose settings and inputs are as they were keep what they made.`}
      </p>
      <div className="flex flex-wrap gap-2">
        {working ? (
          <Button variant="outline" onClick={onStop}>
            <Square /> Stop after this node
          </Button>
        ) : (
          <Button disabled={doc.nodes.length === 0} onClick={() => onRun(false)}>
            <Play /> Run
          </Button>
        )}
        <Button variant="outline" disabled={working || doc.nodes.length === 0} onClick={() => onRun(true)}>
          Run all again
        </Button>
      </div>
      {run && (
        <output className="block text-sm">
          {run.status === 'working' && 'Running…'}
          {run.status === 'done' && 'The last run is done.'}
          {run.status === 'stopped' && 'The last run was stopped: run it again to go on from there.'}
          {run.status === 'failed' && <span className="text-destructive-ink">{run.error}</span>}
        </output>
      )}
    </div>
  )
}
