// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery, useQuery } from '@tanstack/react-query'
import { ChevronRight, History, Play, Square } from 'lucide-react'
import { Fragment, Suspense, lazy } from 'react'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { cn } from '@/lib/utils'
import { graphRunsQuery, type GraphNode, type GraphRun, type NodeKind, type NodeRun, type NodeSetting, type PastRun } from './graph-api'
import { Compare } from './graph-compare'
import { GROUP, estimate } from './graph-model'
import { StrokePaint } from './graph-paint'
import { mediaConfigQuery, mediaItemsQuery, thumbUrl, type Shown } from './media-api'

const ModelViewer = lazy(() => import('../chat/model-viewer'))

const fileUrl = (attachmentId: string) => `/api/chat/attachments/${attachmentId}/content`

/** What a node made, as it can be seen or heard: the pictures, clips and sounds of the run's files. */
export function Made({ run, node, large, compare }: { run: GraphRun; node: NodeRun; large?: boolean; /** Two pictures one over the other. */ compare?: boolean }) {
  const files = (node.items ?? []).flatMap((id) => run.files[id] ?? [])
  return (
    <div className="grid gap-2">
      {node.text && <p className="rounded-md bg-muted p-2 text-sm whitespace-pre-wrap">{node.text}</p>}
      {compare && files.length === 2 && <Compare first={fileUrl(files[0].attachmentId)} second={fileUrl(files[1].attachmentId)} className={large ? 'h-[70vh]' : 'h-56'} />}
      {(node.items ?? []).map((id) => {
        if (compare && files.length === 2) return null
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

/** The install's own choices for a setting: its models, upscalers and LoRAs. */
const own = { model3d: 'models3d', picturemodel: 'pictures', videomodel: 'videos', upscaler: 'upscalers', lora: 'loras' } as const

function Setting({ kind, node, setting, picture, onChange }: { kind: NodeKind; node: GraphNode; setting: NodeSetting; /** What is painted over. */ picture: string | null; onChange: (value: string) => void }) {
  const config = useQuery(mediaConfigQuery)
  const value = node.params[setting.key] ?? ''
  const { label } = setting
  const hint = setting.hint ?? undefined
  if (setting.field === 'item') return <Field label={label}>{kind.item && <GalleryPick type={kind.item} value={value} onChange={onChange} />}</Field>
  if (setting.field === 'strokes') {
    return (
      <Field label={label} hint={picture ? undefined : hint}>
        {picture ? <StrokePaint picture={picture} value={value} onChange={onChange} /> : <p className="rounded-md border border-dashed p-3 text-sm text-muted-foreground">No picture to paint over yet.</p>}
      </Field>
    )
  }
  if (setting.field === 'choice' || setting.field in own) {
    const offered = setting.field === 'choice' ? [] : (config.data?.[own[setting.field as keyof typeof own]] ?? []).map((m) => (typeof m === 'string' ? m : m.name))
    const choices = setting.field === 'choice' ? (setting.choices ?? []).filter((c) => c) : value && !offered.includes(value) ? [...offered, value] : offered
    // A setting that may be left to the model, or to the install.
    const none = setting.field === 'choice' ? setting.choices?.includes('') : true
    if (setting.field === 'lora' && choices.length === 0) {
      return (
        <Field label={label}>
          <p className="rounded-md border border-dashed p-3 text-sm text-muted-foreground">There is no LoRA in the library yet. An admin finds and downloads them under Admin → Models → Find on Hugging Face (LoRAs), for the picture model in use.</p>
        </Field>
      )
    }
    return (
      <Field label={label} hint={hint}>
        <Select value={value || (none ? '_default' : (setting.default ?? ''))} onValueChange={(v) => onChange(v === '_default' ? '' : v)}>
          <SelectTrigger>
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {none && <SelectItem value="_default">{setting.field === 'lora' ? 'None chosen' : setting.field === 'choice' ? 'The model’s own' : 'The default'}</SelectItem>}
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
export function NodePanel({ kind, node, run, working, picture, onParam, onRunTo }: {
  kind: NodeKind
  node: GraphNode
  run: GraphRun | null
  working: boolean
  /** The picture that comes into it, to paint over; null: none known yet. */
  picture: string | null
  onParam: (key: string, value: string) => void
  onRunTo: () => void
}) {
  const state = run?.nodes[node.id]
  const more = kind.settings.filter((s) => s.more)
  const changed = more.filter((s) => node.params[s.key]).length
  const setting = (s: NodeSetting) => <Setting key={s.key} kind={kind} node={node} setting={s} picture={picture} onChange={(v) => onParam(s.key, v)} />
  return (
    <div className="grid gap-3">
      <div>
        <h3 className="font-medium">{kind.label}</h3>
        <p className="text-sm text-muted-foreground">{kind.about}</p>
        <p className="text-xs text-muted-foreground">
          {node.id}
          {kind.seconds > 0 && ` · about ${kind.seconds < 60 ? `${kind.seconds} s` : `${Math.round(kind.seconds / 60)} min`}${kind.gpuMb > 0 ? `, ${(kind.gpuMb / 1000).toFixed(0)} GB of GPU memory` : ''}`}
        </p>
      </div>
      {kind.settings.filter((s) => !s.more).map(setting)}
      {more.length > 0 && (
        <details className="group rounded-lg border">
          <summary className="flex min-h-9 cursor-pointer items-center gap-1.5 px-3 text-sm font-medium select-none">
            <ChevronRight className="size-4 transition-transform group-open:rotate-90" aria-hidden />
            More settings
            {changed > 0 && <Badge variant="secondary">{changed} set</Badge>}
          </summary>
          <div className="grid gap-3 border-t p-3">{more.map(setting)}</div>
        </details>
      )}
      {node.type !== GROUP && node.type !== 'note' && (
        <Button variant="outline" size="sm" disabled={working} onClick={onRunTo}>
          <Play /> Run up to here
        </Button>
      )}
      {state && run && (
        <div className="grid gap-2 border-t pt-3">
          <div className="flex items-center gap-2">
            <Badge variant={state.state === 'failed' ? 'destructive' : 'secondary'}>{stateNames[state.state]}</Badge>
            {state.phase && <span className="text-xs text-muted-foreground">{state.phase}{state.progress ? ` ${state.progress}%` : ''}</span>}
            {state.seconds !== null && <span className="text-xs text-muted-foreground">{state.seconds} s</span>}
          </div>
          {state.error && <p className="text-sm text-destructive-ink">{state.error}</p>}
          <Made run={run} node={state} compare={node.type === 'compare'} />
        </div>
      )}
    </div>
  )
}

/** The graph as a whole: what a run costs, and running or stopping it. */
export function GraphPanel({ id, doc, kinds, run, working, times, onTimes, onRun, onStop, onShow, onBring }: {
  id: string
  doc: Parameters<typeof estimate>[0]
  kinds: NodeKind[]
  run: GraphRun | null
  working: boolean
  /** How many times a run is made, one after another. */
  times: number
  onTimes: (times: number) => void
  onRun: (fresh: boolean) => void
  onStop: () => void
  onShow: (run: string) => void
  onBring: (run: string) => void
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
      <label className="flex flex-wrap items-center gap-x-2 gap-y-1 text-sm">
        <span className="whitespace-nowrap">How many times</span>
        <Input type="number" min={1} max={20} className="h-8 w-20" value={times} disabled={working} onChange={(e) => onTimes(Math.min(20, Math.max(1, Math.round(Number(e.target.value)) || 1)))} />
        <span className="basis-full text-xs text-muted-foreground">Each with new seeds, but for those you set.</span>
      </label>
      <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 border-t pt-3 text-xs text-muted-foreground">
        {([['Add a node', 'double-click or Space'], ['Choose several', 'Shift + drag'], ['Copy, paste', 'Ctrl+C, Ctrl+V'], ['Duplicate', 'Ctrl+D'], ['Switch off', 'Ctrl+B'], ['Group', 'Ctrl+G'], ['Run', 'Ctrl+Enter'], ['Put into a link', 'drop a node on it'], ['Move a link', 'drag its left end'], ['Undo, redo', 'Ctrl+Z, Ctrl+Y'], ['Show all', 'F'], ['More', 'right-click']] as const).map(([what, how]) => (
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
      <Past id={id} shown={run?.id ?? null} working={working} onShow={onShow} onBring={onBring} />
    </div>
  )
}

const when = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' })
const pastState: Record<PastRun['status'], string> = { working: 'Running', done: 'Done', failed: 'Failed', stopped: 'Stopped' }

/** The graph's runs of before: what each made, seen on the nodes again, or its graph brought back. */
function Past({ id, shown, working, onShow, onBring }: { id: string; shown: string | null; working: boolean; onShow: (run: string) => void; onBring: (run: string) => void }) {
  const runs = useQuery(graphRunsQuery(id))
  if (!runs.data?.length) return null
  return (
    <section aria-label="Earlier runs" className="grid gap-2 border-t pt-3">
      <h3 className="flex items-center gap-1.5 text-sm font-medium">
        <History className="size-4" aria-hidden /> Earlier runs
      </h3>
      <ul className="grid gap-2">
        {runs.data.map((r) => (
          <li key={r.id} className={cn('grid gap-1.5 rounded-lg border p-2', r.id === shown && 'border-primary')}>
            <div className="flex flex-wrap items-center gap-x-2 text-xs text-muted-foreground">
              <span>{when.format(new Date(r.createdAt))}</span>
              <span className={cn(r.status === 'failed' && 'text-destructive-ink')} title={r.error ?? undefined}>{pastState[r.status]}</span>
              {r.target && <span>up to {r.target}</span>}
            </div>
            {r.made.length > 0 && (
              <div className="flex flex-wrap gap-1">
                {r.made.map((m) =>
                  m.thumb || m.kind === 'picture' ? (
                    <img key={m.id} src={`/api/media/items/${m.id}/thumb`} alt="" loading="lazy" className="size-12 rounded border object-cover" />
                  ) : (
                    <span key={m.id} className="grid size-12 place-items-center rounded border bg-muted text-[10px]">{m.kind}</span>
                  ),
                )}
              </div>
            )}
            <div className="flex gap-1">
              <Button size="sm" variant="ghost" disabled={working || r.id === shown} onClick={() => onShow(r.id)}>
                See it
              </Button>
              {r.graph && (
                <Button size="sm" variant="ghost" disabled={working} onClick={() => onBring(r.id)}>
                  Bring its graph back
                </Button>
              )}
            </div>
          </li>
        ))}
      </ul>
    </section>
  )
}
