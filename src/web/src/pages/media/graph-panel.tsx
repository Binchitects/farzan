// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery, useQuery } from '@tanstack/react-query'
import { Play, Square } from 'lucide-react'
import { Fragment, Suspense, lazy } from 'react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { cn } from '@/lib/utils'
import type { GraphNode, GraphRun, NodeKind, NodeRun, NodeSetting } from './graph-api'
import { estimate } from './graph-model'
import { mediaConfigQuery, mediaItemsQuery, thumbUrl, type Shown } from './media-api'

const ModelViewer = lazy(() => import('../chat/model-viewer'))

const fileUrl = (attachmentId: string) => `/api/chat/attachments/${attachmentId}/content`

/** What a node made, as it can be seen or heard: the pictures, clips and sounds of the run's files. */
export function Made({ run, node, large }: { run: GraphRun; node: NodeRun; large?: boolean }) {
  return (
    <div className="grid gap-2">
      {node.text && <p className="rounded-md bg-muted p-2 text-sm whitespace-pre-wrap">{node.text}</p>}
      {(node.items ?? []).map((id) => {
        const file = run.files[id]
        if (!file) return <p key={id} className="text-xs text-muted-foreground">Taken out of the gallery.</p>
        if (file.kind === 'picture' || file.kind === 'vector') return <img key={id} src={fileUrl(file.attachmentId)} alt="" className={cn('w-full rounded-md border object-contain', large ? 'max-h-[70vh]' : 'max-h-64')} />
        if (file.kind === 'video') return <video key={id} src={fileUrl(file.attachmentId)} controls className={cn('w-full rounded-md border', large ? 'max-h-[70vh]' : 'max-h-64')} />
        if (file.kind === 'sound') return <audio key={id} src={fileUrl(file.attachmentId)} controls className="w-full" />
        if (file.kind === 'model')
          return (
            <div key={id} className="grid gap-1">
              <Suspense fallback={<p className="text-sm text-muted-foreground">Loading the 3D viewer…</p>}>
                <ModelViewer url={fileUrl(file.attachmentId)} fileName="The 3D model" />
              </Suspense>
              <a href={fileUrl(file.attachmentId)} download className="text-sm underline">
                Download the 3D model
              </a>
            </div>
          )
        return (
          <a key={id} href={fileUrl(file.attachmentId)} download className="text-sm underline">
            Download the file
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

function Setting({ kind, node, setting, onChange }: { kind: NodeKind; node: GraphNode; setting: NodeSetting; onChange: (value: string) => void }) {
  const config = useQuery(mediaConfigQuery)
  const value = node.params[setting.key] ?? ''
  const { label } = setting
  const hint = setting.hint ?? undefined
  if (setting.field === 'item') return <Field label={label}>{kind.item && <GalleryPick type={kind.item} value={value} onChange={onChange} />}</Field>
  if (setting.field === 'model3d' || setting.field === 'choice') {
    const choices = setting.field === 'choice' ? (setting.choices ?? []) : (config.data?.models3d ?? []).map((m) => m.name)
    const none = setting.field === 'model3d'
    return (
      <Field label={label} hint={hint}>
        <Select value={value || (none ? '_default' : (setting.default ?? ''))} onValueChange={(v) => onChange(v === '_default' ? '' : v)}>
          <SelectTrigger>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {none && <SelectItem value="_default">The default</SelectItem>}
            {choices.map((c) => (
              <SelectItem key={c} value={c}>
                {c}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </Field>
    )
  }
  if (setting.field === 'words') {
    return (
      <Field label={label} hint={hint}>
        <Textarea rows={setting.key === 'lyrics' ? 5 : 4} maxLength={4000} value={value} onChange={(e) => onChange(e.target.value)} />
      </Field>
    )
  }
  return (
    <Field label={label} hint={hint}>
      <Input
        type={setting.field === 'number' ? 'number' : setting.field === 'colour' ? 'color' : 'text'}
        min={setting.min ?? undefined}
        max={setting.max ?? undefined}
        step={setting.step ?? undefined}
        placeholder={setting.default ?? undefined}
        value={setting.field === 'colour' ? value || setting.default || '#ffffff' : value}
        onChange={(e) => onChange(e.target.value)}
      />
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
        <p className="text-sm text-muted-foreground">{kind.about}</p>
        <p className="text-xs text-muted-foreground">
          {node.id}
          {kind.seconds > 0 && ` · about ${kind.seconds < 60 ? `${kind.seconds} s` : `${Math.round(kind.seconds / 60)} min`}, ${(kind.gpuMb / 1000).toFixed(0)} GB of GPU memory`}
        </p>
      </div>
      {kind.settings.map((s) => (
        <Setting key={s.key} kind={kind} node={node} setting={s} onChange={(v) => onParam(s.key, v)} />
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
          ? 'Add nodes from the list, then drag from a dot on the right of one to a dot on the left of another. Drop a link on empty space to choose what takes it.'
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
      <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 border-t pt-3 text-xs text-muted-foreground">
        {([['Add a node', 'double-click or Space'], ['Choose several', 'Shift + drag'], ['Copy, paste', 'Ctrl+C, Ctrl+V'], ['Duplicate', 'Ctrl+D'], ['Switch off', 'Ctrl+B'], ['Undo, redo', 'Ctrl+Z, Ctrl+Y'], ['Show all', 'F'], ['More', 'right-click']] as const).map(([what, how]) => (
          <Fragment key={what}>
            <dt>{what}</dt>
            <dd className="text-foreground">{how}</dd>
          </Fragment>
        ))}
      </dl>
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
