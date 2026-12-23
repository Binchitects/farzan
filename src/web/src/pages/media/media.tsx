// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { AudioLines, Box, Brush, Check, ChevronLeft, ChevronRight, Download, Eraser, Expand, Film, ImagePlus, Images, Mic, Music, Palette, PenTool, Play, Scissors, Search, Sparkles, Trash2, Undo2, Upload, Wand2, Workflow, X } from 'lucide-react'
import { ToggleGroup } from 'radix-ui'
import { Fragment, lazy, Suspense, useEffect, useRef, useState, type CSSProperties } from 'react'
import { Link, useNavigate } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Alert } from '@/components/ui/alert'
import { Button, buttonVariants } from '@/components/ui/button'
import { Card, CardContent } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { EmptyState } from '@/components/ui/empty-state'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Skeleton } from '@/components/ui/skeleton'
import { Spinner } from '@/components/ui/spinner'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { cn } from '@/lib/utils'
import { uploadFile } from '../chat/api'
import { addGraph } from './graph-api'
import {
  actionNames, addUpload, contentUrl, fit, mediaConfigQuery, mediaItemsQuery, mediaJobsQuery, removeItem, startJob, svgUrl, thumbUrl, vectorConfigQuery, working,
  type MediaConfig, type MediaItem, type MediaJob, type MediaJobRequest, type Shown,
} from './media-api'
import { PaintLayer, type PaintHandle } from './paint'
import { Model3dForm, Model3dFromPicture } from './model3d'
import { MusicForm, SpeakForm } from './sound'
import { StoryEditor, StoryForm, StoryList } from './story'
import { VectorEditor, VectorForm } from './vector'

/** The 3D viewer, loaded when a model is shown. */
const ModelViewer = lazy(() => import('../chat/model-viewer'))

/** What a job makes, as the gallery shows it. */
const kindOf = (action: MediaJob['action']): Shown =>
  action === 'move' ? 'video' : action === 'model3d' ? 'model' : action === 'speak' || action === 'music' ? 'sound' : ['draw', 'trace', 'reshape', 'animate', 'export'].includes(action) ? 'vector' : 'picture'

const shapes = [
  { value: 'square', label: 'Square', width: 1024, height: 1024 },
  { value: 'wide', label: 'Wide', width: 1024, height: 576 },
  { value: 'photo', label: 'Photo', width: 1024, height: 768 },
  { value: 'tall', label: 'Tall', width: 576, height: 1024 },
] as const

type Shape = (typeof shapes)[number]['value']

const day = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' })

/** Starts a job, and says why when it cannot; the page follows it in the gallery. */
function useStart(onStarted?: () => void) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: startJob,
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: mediaJobsQuery.queryKey })
      onStarted?.()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
}

/** What to make: a picture, a vector drawing, speech or music (those the studio server has). */
function CreateCard({ config, onStory }: { config: MediaConfig; onStory: (id: string) => void }) {
  const [mode, setMode] = useState('picture')
  const vector = useQuery(vectorConfigQuery)
  const modes = [
    { value: 'picture', label: 'Picture', icon: Images },
    ...(vector.data ? [{ value: 'vector', label: 'Vector', icon: PenTool }] : []),
    ...(config.video && config.picture ? [{ value: 'video', label: 'Video', icon: Film }] : []),
    ...(config.voice ? [{ value: 'speech', label: 'Speech', icon: Mic }] : []),
    ...(config.music ? [{ value: 'music', label: 'Music', icon: Music }] : []),
    ...(config.model3d ? [{ value: 'model', label: '3D', icon: Box }] : []),
  ]
  return (
    <Card className="overflow-hidden">
      {modes.length > 1 && (
        <ToggleGroup.Root type="single" value={mode} onValueChange={(v) => v && setMode(v)} aria-label="Make" className="grid grid-cols-3 gap-1 border-b bg-muted/40 p-2">
          {modes.map((m) => (
            <ToggleGroup.Item
              key={m.value}
              value={m.value}
              className="flex flex-col items-center gap-1 rounded-lg py-2 text-xs font-medium text-muted-foreground transition outline-none hover:bg-card/60 focus-visible:ring-[3px] focus-visible:ring-ring data-[state=on]:bg-card data-[state=on]:text-foreground data-[state=on]:shadow-sm"
            >
              <m.icon className="size-5" aria-hidden="true" />
              {m.label}
            </ToggleGroup.Item>
          ))}
        </ToggleGroup.Root>
      )}
      <CardContent className="grid gap-3">
        {mode === 'video' ? (
          <StoryForm onWritten={onStory} />
        ) : mode === 'vector' && vector.data ? (
          <VectorForm config={vector.data} />
        ) : mode === 'speech' ? (
          <SpeakForm />
        ) : mode === 'music' ? (
          <MusicForm />
        ) : mode === 'model' ? (
          <Model3dForm config={config} />
        ) : (
          <MakeForm config={config} />
        )}
      </CardContent>
    </Card>
  )
}

/** Words to a picture: its shape and how many. */
function MakeForm({ config }: { config: MediaConfig }) {
  const [prompt, setPrompt] = useState('')
  const [shape, setShape] = useState<Shape>('square')
  const [count, setCount] = useState('1')
  const start = useStart(() => setPrompt(''))
  const queryClient = useQueryClient()
  const file = useRef<HTMLInputElement | null>(null)
  const [uploading, setUploading] = useState(false)
  const size = shapes.find((s) => s.value === shape)!
  return (
    <form
      className="grid gap-3"
      onSubmit={(e) => {
        e.preventDefault()
        start.mutate({ action: 'make', prompt: prompt.trim(), count: Number(count), width: size.width, height: size.height })
      }}
    >
      <Field label="Describe a picture">
        <Textarea
          rows={5}
          maxLength={2000}
          value={prompt}
          onChange={(e) => setPrompt(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter' && !e.shiftKey && prompt.trim()) {
              e.preventDefault()
              e.currentTarget.form?.requestSubmit()
            }
          }}
          placeholder="A lighthouse on a cliff at dusk, warm light in the windows, waves below, a painting in oils"
        />
      </Field>
      <div className="flex flex-wrap items-center gap-2">
        <Segmented label="Shape" value={shape} onChange={setShape} options={shapes.map((s) => ({ value: s.value, label: s.label }))} />
        <Segmented label="How many" value={count} onChange={setCount} options={[{ value: '1', label: 'One' }, { value: '2', label: 'Two' }, { value: '4', label: 'Four' }]} />
        <div className="flex w-full flex-wrap gap-2 [&>button]:flex-1">
          <input
            ref={file}
            type="file"
            accept="image/png,image/jpeg,image/webp"
            className="hidden"
            aria-label="Upload a picture"
            onChange={async (e) => {
              const f = e.target.files?.[0]
              e.target.value = ''
              if (!f) return
              setUploading(true)
              try {
                const a = await uploadFile(f, () => undefined)
                await addUpload(a.id)
                await queryClient.invalidateQueries({ queryKey: ['media', 'items'] })
                toast.success(`${f.name} is in the studio: open it to change it.`)
              } catch (err) {
                toast.error(errorMessage(err))
              } finally {
                setUploading(false)
              }
            }}
          />
          <Button type="button" variant="outline" loading={uploading} onClick={() => file.current?.click()}>
            <Upload /> Upload a picture
          </Button>
          <Button type="submit" loading={start.isPending} disabled={!prompt.trim() || !config.picture}>
            <Sparkles /> Make it
          </Button>
        </div>
      </div>
      {!config.picture && <Alert>There is no picture model here you may use: an admin adds one under Admin → Models (the imagegen module runs it).</Alert>}
    </form>
  )
}

/** How wide a tile is for its height: its own shape, held within reason; sounds and models square. */
const shapeOf = (item: Pick<MediaItem, 'width' | 'height' | 'kind'>) =>
  item.width && item.height ? Math.min(2.4, Math.max(0.6, item.width / item.height)) : item.kind === 'video' ? 16 / 9 : 1

/** A tile's room in a justified row of this height. */
const room = (ratio: number, row: number): CSSProperties => ({ flex: `${ratio} 1 ${Math.round(ratio * row)}px`, maxWidth: `${Math.round(ratio * row * 1.6)}px`, aspectRatio: `${ratio}` })

/** A piece of work going on: where it is, in the gallery's place for what it makes. */
function WorkingTile({ job, row }: { job: MediaJob; row: number }) {
  return (
    <li className="relative overflow-hidden rounded-xl border bg-muted/40" style={room(1, row)} aria-label={`${working[job.action]}: ${job.prompt ?? ''}`}>
      <Skeleton className="absolute inset-0 rounded-none" />
      <div className="absolute inset-0 flex flex-col items-center justify-center gap-2 p-3 text-center">
        <Spinner label={working[job.action]} />
        <p className="text-xs font-medium">{job.phase ?? working[job.action]}…</p>
        {job.prompt && <p className="line-clamp-2 text-xs text-muted-foreground">{job.prompt}</p>}
      </div>
    </li>
  )
}

function Tile({ item, row, selecting, selected, onOpen }: { item: MediaItem; row: number; selecting: boolean; selected: boolean; onOpen: () => void }) {
  const label = item.prompt ?? item.fileName
  return (
    <li style={room(shapeOf(item), row)}>
      <button
        type="button"
        onClick={onOpen}
        aria-pressed={selecting ? selected : undefined}
        className={cn(
          'group relative block size-full overflow-hidden rounded-xl bg-muted outline-none transition duration-200 hover:shadow-xl focus-visible:ring-[3px] focus-visible:ring-ring',
          selected && 'ring-[3px] ring-primary',
        )}
        aria-label={`${actionNames[item.action]}: ${label}`}
      >
        {item.kind === 'video' && !item.thumb ? (
          <video src={contentUrl(item)} muted playsInline preload="metadata" className="size-full object-cover" aria-hidden="true" />
        ) : item.kind === 'vector' ? (
          // The drawing itself, playing its motions (an image runs nothing; the file is served sandboxed besides).
          <img src={`${svgUrl(item.id)}?v=${item.size}`} alt="" loading="lazy" decoding="async" className="size-full bg-[repeating-conic-gradient(var(--color-background)_0%_25%,transparent_0%_50%)] bg-[length:16px_16px] object-contain" />
        ) : item.kind === 'sound' ? (
          <span className={cn('flex size-full flex-col items-center justify-center gap-2 p-4 text-center', item.action === 'music' ? 'bg-gradient-to-br from-violet-500/25 to-sky-500/20' : 'bg-gradient-to-br from-emerald-500/20 to-teal-500/15')}>
            {item.action === 'music' ? <Music className="size-8 text-violet-700 dark:text-violet-300" aria-hidden="true" /> : <AudioLines className="size-8 text-emerald-700 dark:text-emerald-300" aria-hidden="true" />}
            <span className="line-clamp-3 text-xs text-foreground/80">{label}</span>
          </span>
        ) : item.kind === 'model' && !item.thumb ? (
          <Box className="m-auto size-10 text-muted-foreground" aria-hidden="true" />
        ) : (
          <img src={item.kind === 'picture' ? contentUrl(item) : thumbUrl(item)} alt="" loading="lazy" decoding="async" className="size-full object-cover transition-transform duration-500 ease-out group-hover:scale-[1.04]" />
        )}
        <span className="absolute inset-x-0 bottom-0 flex items-end gap-1.5 bg-gradient-to-t from-black/75 to-transparent p-2.5 pt-10 text-left text-xs text-white opacity-90 transition-opacity md:opacity-0 md:group-hover:opacity-100 md:group-focus-visible:opacity-100">
          {item.kind === 'video' && <Film className="size-3.5 shrink-0" aria-hidden="true" />}
          {item.kind === 'model' && <Box className="size-3.5 shrink-0" aria-hidden="true" />}
          {item.kind === 'vector' && <PenTool className="size-3.5 shrink-0" aria-hidden="true" />}
          <span className="line-clamp-2">{label}</span>
        </span>
        {item.kind === 'video' && item.thumb && (
          <span className="absolute inset-0 m-auto flex size-10 items-center justify-center rounded-full bg-black/55 text-white" aria-hidden="true">
            <Play className="ml-0.5 size-5 fill-current" />
          </span>
        )}
        {item.kind !== 'picture' && item.seconds != null && (
          <span className="absolute top-2 right-2 rounded-full bg-black/60 px-2 py-0.5 text-[11px] font-medium text-white">{Math.round(item.seconds)} s</span>
        )}
        {selecting && (
          <span className={cn('absolute top-2 left-2 grid size-6 place-items-center rounded-full border-2 border-white shadow', selected ? 'bg-primary text-primary-foreground' : 'bg-black/30')} aria-hidden="true">
            {selected && <Check className="size-3.5" />}
          </span>
        )}
      </button>
    </li>
  )
}

/** The heading a day's work goes under. */
function dayOf(at: string): string {
  const d = new Date(at)
  const days = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(d).setHours(0, 0, 0, 0)) / 86_400_000)
  return days <= 0 ? 'Today' : days === 1 ? 'Yesterday' : d.toLocaleDateString(undefined, { weekday: days < 7 ? 'long' : undefined, day: 'numeric', month: 'long', year: d.getFullYear() === new Date().getFullYear() ? undefined : 'numeric' })
}

/** A graph in the node studio that starts from this item. */
function ToStudio({ item }: { item: MediaItem }) {
  const navigate = useNavigate()
  const type = item.kind === 'model' ? 'mesh' : item.kind
  const open = useMutation({
    mutationFn: () =>
      addGraph((item.prompt ?? item.fileName).slice(0, 60), { version: 1, links: [], nodes: [{ id: `${type}1`, type, x: 0, y: 0, params: { item: item.id } }] }),
    onSuccess: (g) => void navigate(`/media/graphs/${g.id}`),
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <Button variant="outline" size="sm" loading={open.isPending} onClick={() => open.mutate()}>
      <Workflow /> Open in node studio
    </Button>
  )
}

/** One picture or clip, large, and what can be done with it. */
function Editor({ item, items, config, onOpen, onClose }: { item: MediaItem; items: MediaItem[]; config: MediaConfig; onOpen: (id: string) => void; onClose: () => void }) {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const start = useStart(() => {
    toast.success('Started: it shows in the gallery when done.')
    onClose()
  })
  const vector = useQuery(vectorConfigQuery)
  const picture = useRef<HTMLImageElement | null>(null)
  const [loaded, setLoaded] = useState<HTMLImageElement | null>(null)
  const paint = useRef<PaintHandle | null>(null)
  const [tab, setTab] = useState('edit')
  const [change, setChange] = useState('')
  const [painting, setPainting] = useState(false)
  const [painted, setPainted] = useState(false)
  const [brush, setBrush] = useState(48)
  const [erase, setErase] = useState(false)
  const [count, setCount] = useState('2')
  const [strength, setStrength] = useState('0.55')
  const [motion, setMotion] = useState('')
  const [seconds, setSeconds] = useState('3')
  const [traceAs, setTraceAs] = useState('illustration')
  const [traceMotion, setTraceMotion] = useState('')
  const parent = item.parentId ? items.find((i) => i.id === item.parentId) : undefined
  const natural = { width: loaded?.naturalWidth ?? item.width ?? 1024, height: loaded?.naturalHeight ?? item.height ?? 1024 }
  const work = fit(natural.width, natural.height)
  const tooLarge = Math.max(natural.width, natural.height) * 4 > 8192
  const remove = useMutation({
    mutationFn: () => removeItem(item.id),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['media', 'items'] })
      onClose()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const send = (body: MediaJobRequest) => start.mutate({ sourceId: item.id, width: natural.width, height: natural.height, ...body })
  const title = item.prompt ?? item.fileName
  return (
    <div className="grid gap-4 md:h-full md:min-h-0 md:grid-cols-[minmax(0,1fr)_22rem]">
      <figure className="flex min-h-64 items-center justify-center overflow-hidden rounded-xl bg-neutral-950 md:min-h-0">
        {item.kind === 'video' ? (
          <video src={contentUrl(item)} controls autoPlay loop muted playsInline className="max-h-[78vh] w-full object-contain" aria-label={title} />
        ) : item.kind === 'model' ? (
          <div className="w-full p-3">
            <Suspense fallback={<p className="text-sm text-muted-foreground">Loading the 3D viewer…</p>}>
              <ModelViewer url={contentUrl(item)} fileName={item.fileName} />
            </Suspense>
          </div>
        ) : item.kind === 'sound' ? (
          <div className="grid w-full gap-4 p-6 text-center">
            {item.action === 'music' ? <Music className="mx-auto size-12 text-violet-600" aria-hidden="true" /> : <AudioLines className="mx-auto size-12 text-emerald-600" aria-hidden="true" />}
            {/* oxlint-disable-next-line jsx-a11y/media-has-caption -- made from the words shown beside it */}
            <audio src={contentUrl(item)} controls autoPlay className="w-full" aria-label={title} />
          </div>
        ) : (
          <div className="relative inline-block max-h-[78vh]">
            <img
              ref={picture}
              src={contentUrl(item)}
              alt={title}
              onLoad={(e) => setLoaded(e.currentTarget)}
              className="block max-h-[78vh] w-auto max-w-full object-contain select-none"
              draggable={false}
            />
            {painting && loaded && <PaintLayer ref={paint} image={loaded} width={work.width} height={work.height} brush={(brush * Math.max(work.width, work.height)) / 1024} erase={erase} onChange={setPainted} />}
          </div>
        )}
      </figure>
      <div className="grid content-start gap-4 md:min-h-0 md:overflow-y-auto md:pr-1">
        <DialogHeader className="pr-6">
          <DialogTitle className="line-clamp-3 text-base leading-snug">{title}</DialogTitle>
          <DialogDescription>
            {actionNames[item.action]}
            {item.width && item.height ? ` · ${item.width} × ${item.height}` : ''}
            {item.seconds ? ` · ${item.seconds} s` : ''}
            {item.model ? ` · ${item.model}` : ''} · {day.format(new Date(item.createdAt))}
          </DialogDescription>
        </DialogHeader>
        {parent && (
          <button
            type="button"
            className="flex items-center gap-2 rounded-lg border p-1.5 text-left text-xs hover:bg-muted"
            aria-label={`Made from: ${parent.prompt ?? parent.fileName}`}
            onClick={() => onOpen(parent.id)}
          >
            <img src={thumbUrl(parent)} alt="" className="size-10 shrink-0 rounded object-cover" />
            <span className="min-w-0">
              <span className="block text-muted-foreground">Made from</span>
              <span className="line-clamp-1">{parent.prompt ?? parent.fileName}</span>
            </span>
          </button>
        )}
        {item.kind === 'picture' && config.picture && (
          <Tabs value={tab} onValueChange={setTab}>
            <TabsList className="w-full">
              <TabsTrigger value="edit">Change</TabsTrigger>
              <TabsTrigger value="vary">Variations</TabsTrigger>
              {config.enlarge && <TabsTrigger value="enlarge">Enlarge</TabsTrigger>}
              {config.cutout && <TabsTrigger value="cutout">Cut out</TabsTrigger>}
              {config.video && <TabsTrigger value="move">Move</TabsTrigger>}
              {(config.model3d) && <TabsTrigger value="model3d">3D</TabsTrigger>}
              {vector.data?.tracesPictures && <TabsTrigger value="trace">Vector</TabsTrigger>}
            </TabsList>
            <TabsContent value="edit" className="grid gap-3 pt-2">
              <Field label="What to change" hint={painting ? 'Paint over the part to change: the rest stays as it is.' : 'All of it changes as you say; or paint over the part to change.'}>
                <Textarea rows={3} maxLength={2000} value={change} onChange={(e) => setChange(e.target.value)} placeholder="Give the fox a blue knitted hat" />
              </Field>
              <div className="flex flex-wrap items-center gap-1.5">
                <Button type="button" size="sm" variant={painting ? 'secondary' : 'outline'} aria-pressed={painting} onClick={() => setPainting(!painting)}>
                  <Brush /> {painting ? 'Painting' : 'Paint the part'}
                </Button>
                {painting && (
                  <>
                    <Button type="button" size="icon-sm" variant={erase ? 'secondary' : 'ghost'} aria-pressed={erase} aria-label="Erase" onClick={() => setErase(!erase)}>
                      <Eraser />
                    </Button>
                    <Button type="button" size="icon-sm" variant="ghost" aria-label="Undo" onClick={() => paint.current?.undo()}>
                      <Undo2 />
                    </Button>
                    <Button type="button" size="icon-sm" variant="ghost" aria-label="Clear the painting" onClick={() => paint.current?.clear()}>
                      <X />
                    </Button>
                  </>
                )}
              </div>
              {painting && (
                <label className="grid gap-1 text-xs text-muted-foreground">
                  Brush
                  <input type="range" min={12} max={160} value={brush} onChange={(e) => setBrush(Number(e.target.value))} className="accent-primary" />
                </label>
              )}
              <Button
                loading={start.isPending}
                disabled={!change.trim() || (painting && !painted)}
                onClick={() => {
                  const p = painting ? paint.current?.export() : null
                  if (painting && !p) return
                  send({ action: 'edit', prompt: change.trim(), ...(p ?? {}) })
                }}
              >
                <Wand2 /> {painting ? 'Change the painted part' : 'Change it'}
              </Button>
            </TabsContent>
            <TabsContent value="vary" className="grid gap-3 pt-2">
              <Segmented label="How many" value={count} onChange={setCount} options={[{ value: '1', label: 'One' }, { value: '2', label: 'Two' }, { value: '4', label: 'Four' }]} />
              <Segmented label="How different" value={strength} onChange={setStrength} options={[{ value: '0.35', label: 'A little' }, { value: '0.55', label: 'Some' }, { value: '0.75', label: 'A lot' }]} />
              <Button loading={start.isPending} onClick={() => send({ action: 'vary', count: Number(count), strength: Number(strength) })}>
                <Images /> Make variations
              </Button>
            </TabsContent>
            {config.cutout && (
              <TabsContent value="cutout" className="grid gap-3 pt-2">
                <p className="text-sm text-muted-foreground">The background taken away: what is in front stays, the rest becomes see-through (a PNG to put on slides, pages or other pictures).</p>
                <Button loading={start.isPending} onClick={() => send({ action: 'cutout' })}>
                  <Scissors /> Take the background away
                </Button>
              </TabsContent>
            )}
            {config.enlarge && (
              <TabsContent value="enlarge" className="grid gap-3 pt-2">
                <p className="text-sm text-muted-foreground">
                  {tooLarge
                    ? 'This picture is large already: enlarging makes it four times as large, at most 8,192 pixels a side.'
                    : `Four times as large, its details drawn in: ${natural.width} × ${natural.height} becomes ${natural.width * 4} × ${natural.height * 4}.`}
                </p>
                <Button loading={start.isPending} disabled={tooLarge} onClick={() => send({ action: 'enlarge' })}>
                  <Expand /> Enlarge it
                </Button>
              </TabsContent>
            )}
            {vector.data?.tracesPictures && (
              <TabsContent value="trace" className="grid gap-3 pt-2">
                <p className="text-sm text-muted-foreground">Traced into clean vector shapes: an SVG as sharp at any size, small, and its parts ready to animate. Flat pictures with few colours trace best.</p>
                <Segmented label="Traced as" value={traceAs} onChange={setTraceAs} options={vector.data.traces.map((t) => ({ value: t.name, label: t.name[0].toUpperCase() + t.name.slice(1) }))} />
                <Field label="How it moves" hint="Optional: say it, and the drawing is animated as it is traced.">
                  <Textarea rows={2} maxLength={2000} value={traceMotion} onChange={(e) => setTraceMotion(e.target.value)} placeholder="The fox's tail sways, the stars twinkle" />
                </Field>
                <Button
                  loading={start.isPending}
                  onClick={() => send({ action: 'trace', trace: traceAs, ...(traceMotion.trim() ? { prompt: traceMotion.trim(), animate: 'auto' as const } : { animate: 'never' as const }) })}
                >
                  <PenTool /> Trace it
                </Button>
              </TabsContent>
            )}
            {(config.model3d) && (
              <TabsContent value="model3d" className="grid gap-3 pt-2">
                <Model3dFromPicture config={config} sourceId={item.id} />
              </TabsContent>
            )}
            {config.video && (
              <TabsContent value="move" className="grid gap-3 pt-2">
                <Field label="What happens" hint={`A short clip from ${config.video} that starts from this picture; it takes a few minutes.`}>
                  <Textarea rows={2} maxLength={2000} value={motion} onChange={(e) => setMotion(e.target.value)} placeholder="The fox turns its head and the snow starts to fall" />
                </Field>
                <Segmented label="How long" value={seconds} onChange={setSeconds} options={[{ value: '2', label: '2 s' }, { value: '3', label: '3 s' }, { value: '5', label: '5 s' }]} />
                <Button loading={start.isPending} onClick={() => send({ action: 'move', prompt: motion.trim() || undefined, seconds: Number(seconds) })}>
                  <Film /> Make the clip
                </Button>
              </TabsContent>
            )}
          </Tabs>
        )}
        <div className="flex flex-wrap gap-2 border-t pt-3">
          <Button variant="outline" size="sm" asChild>
            <a href={`${contentUrl(item)}?download`} download={item.fileName}>
              <Download /> {item.kind === 'model' ? 'GLB' : 'Download'}
            </a>
          </Button>
          <ToStudio item={item} />
          {item.kind === 'model' &&
            [50, 100, 200].map((mm) => (
              <Button key={mm} variant="outline" size="sm" asChild>
                <a href={`/api/media/items/${item.id}/print?millimetres=${mm}`} download>
                  <Download /> STL {mm} mm
                </a>
              </Button>
            ))}
          <Button
            variant="ghost"
            size="sm"
            className="ml-auto text-destructive-ink"
            loading={remove.isPending}
            onClick={async () => {
              if (await confirm({ title: 'Delete it?', description: item.action === 'upload' ? 'It leaves the studio; your upload stays in your files.' : 'It goes, with its file.', confirm: 'Delete', destructive: true })) remove.mutate()
            }}
          >
            <Trash2 /> Delete
          </Button>
        </div>
      </div>
    </div>
  )
}

/** Workspace → Media: a studio to make pictures, drawings, clips, sound and 3D models in, beside the gallery of what was made. */
export function MediaPage() {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const config = useQuery(mediaConfigQuery)
  const [kind, setKind] = useState<Shown>('all')
  const items = useInfiniteQuery(mediaItemsQuery(kind))
  const jobs = useQuery(mediaJobsQuery)
  const [open, setOpen] = useState<string | null>(null)
  const [story, setStory] = useState<string | null>(null)
  const [hidden, setHidden] = useState<string[]>([])
  const [find, setFind] = useState('')
  const [row, setRow] = useState(200)
  const [selecting, setSelecting] = useState(false)
  const [chosenIds, setChosenIds] = useState<string[]>([])
  const seen = useRef(new Map<string, MediaJob['status']>())

  // Work that finishes: what it made comes into the gallery.
  useEffect(() => {
    let done = false
    for (const j of jobs.data ?? []) {
      const was = seen.current.get(j.id)
      if (was === 'working' && j.status !== 'working') done = true
      seen.current.set(j.id, j.status)
    }
    if (done) {
      void queryClient.invalidateQueries({ queryKey: ['media', 'items'] })
      void queryClient.invalidateQueries({ queryKey: ['media', 'vector'] })
      void queryClient.invalidateQueries({ queryKey: mediaConfigQuery.queryKey })
    }
  }, [jobs.data, queryClient])

  const removeChosen = useMutation({
    mutationFn: async (ids: string[]) => {
      for (const id of ids) await removeItem(id)
    },
    onSettled: () => {
      setChosenIds([])
      void queryClient.invalidateQueries({ queryKey: ['media', 'items'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })

  if (config.error) return <QueryError error={config.error} retry={() => config.refetch()} />
  const all = items.data?.pages.flatMap((p) => p.items) ?? []
  const words = find.trim().toLowerCase()
  const listed = words ? all.filter((i) => `${i.prompt ?? ''} ${i.fileName} ${actionNames[i.action]}`.toLowerCase().includes(words)) : all
  const going = (jobs.data ?? []).filter((j) => j.status === 'working' && !words && (kind === 'all' || kind === kindOf(j.action)))
  const failed = (jobs.data ?? []).filter((j) => j.status === 'failed' && !hidden.includes(j.id))
  const chosen = all.find((i) => i.id === open)
  const at = listed.findIndex((i) => i.id === open)
  const step = (by: number) => {
    const next = listed[at + by]
    if (next) setOpen(next.id)
  }
  const days: { day: string; items: MediaItem[] }[] = []
  for (const item of listed) {
    const day = dayOf(item.createdAt)
    if (days.at(-1)?.day === day) days.at(-1)!.items.push(item)
    else days.push({ day, items: [item] })
  }
  const download = () => {
    for (const item of all.filter((i) => chosenIds.includes(i.id))) {
      const a = document.createElement('a')
      a.href = `${contentUrl(item)}?download`
      a.download = item.fileName
      a.click()
    }
  }
  return (
    <>
      <PageHeader
        title="Media"
        description="Make pictures, drawings, clips, sound and 3D models from a few words; open one to change it, enlarge it, animate it or take it into the node studio."
        actions={
          <Link to="/media/graphs" className={buttonVariants({ variant: 'outline' })}>
            <Workflow /> Node studio
          </Link>
        }
      />
      <div className="grid items-start gap-6 xl:grid-cols-[23rem_minmax(0,1fr)]">
        <div className="grid gap-4 xl:sticky xl:top-4 xl:max-h-[calc(100dvh-5rem)] xl:overflow-y-auto">
          {config.data ? <CreateCard config={config.data} onStory={setStory} /> : <Skeleton className="h-96 rounded-xl" />}
        </div>
        <div className="grid min-w-0 gap-4">
          {failed.map((j) => (
            <Alert key={j.id} variant="destructive" className="flex items-start gap-2">
              <span className="min-w-0 flex-1">{j.error}</span>
              <Button variant="ghost" size="icon-sm" aria-label="Dismiss" onClick={() => setHidden([...hidden, j.id])}>
                <X />
              </Button>
            </Alert>
          ))}
          {config.data?.video && <StoryList onOpen={setStory} />}
          <div className="flex flex-wrap items-center gap-2">
            <h2 className="sr-only">Your pictures, drawings and clips</h2>
            <Segmented
              label="Show"
              value={kind}
              onChange={setKind}
              options={[{ value: 'all', label: 'All' }, { value: 'picture', label: 'Pictures' }, { value: 'vector', label: 'Vector' }, { value: 'video', label: 'Clips' }, { value: 'sound', label: 'Sound' }, { value: 'model', label: '3D' }]}
            />
            <div className="relative ml-auto">
              <Search className="pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2 text-muted-foreground" aria-hidden="true" />
              <Input type="search" aria-label="Search your work" placeholder="Search…" className="w-44 pl-8" value={find} onChange={(e) => setFind(e.target.value)} />
            </div>
            <input type="range" aria-label="Size of the pictures" min={120} max={360} step={20} value={row} onChange={(e) => setRow(Number(e.target.value))} className="hidden w-28 accent-primary sm:block" />
            <Button
              variant={selecting ? 'secondary' : 'outline'}
              size="sm"
              aria-pressed={selecting}
              onClick={() => {
                setSelecting(!selecting)
                setChosenIds([])
              }}
            >
              <Check /> Select
            </Button>
          </div>
          {selecting && (
            <div role="toolbar" aria-label="Chosen" className="flex flex-wrap items-center gap-2 rounded-xl border bg-card p-2 pl-3 text-sm">
              <span className="mr-auto">{chosenIds.length} chosen</span>
              <Button variant="ghost" size="sm" onClick={() => setChosenIds(listed.map((i) => i.id))}>
                All shown
              </Button>
              <Button variant="outline" size="sm" disabled={chosenIds.length === 0} onClick={download}>
                <Download /> Download
              </Button>
              <Button
                variant="ghost"
                size="sm"
                className="text-destructive-ink"
                disabled={chosenIds.length === 0}
                loading={removeChosen.isPending}
                onClick={async () => {
                  if (await confirm({ title: `Delete ${chosenIds.length}?`, description: 'They go, with their files.', confirm: 'Delete', destructive: true })) removeChosen.mutate(chosenIds)
                }}
              >
                <Trash2 /> Delete
              </Button>
            </div>
          )}
          {items.error ? (
            <QueryError error={items.error} retry={() => items.refetch()} />
          ) : items.isPending ? (
            <ul className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-4" aria-label="Loading">
              {Array.from({ length: 8 }, (_, i) => (
                <li key={i}>
                  <Skeleton className="aspect-square rounded-xl" />
                </li>
              ))}
            </ul>
          ) : all.length === 0 && going.length === 0 ? (
            <EmptyState icon={Palette} title="Nothing here yet">
              Describe a picture or a drawing, or upload one of yours to change it.
            </EmptyState>
          ) : listed.length === 0 && going.length === 0 ? (
            <EmptyState icon={Search} title="Nothing matches">
              No work here says that. {items.hasNextPage && 'Show more to search older work.'}
            </EmptyState>
          ) : (
            <ul className="flex flex-wrap gap-2 after:grow-[999] after:content-['']" aria-label="Your pictures, drawings and clips">
              {going.flatMap((j) => Array.from({ length: j.action === 'make' || j.action === 'vary' ? j.count : 1 }, (_, i) => <WorkingTile key={`${j.id}-${i}`} job={j} row={row} />))}
              {days.map((d) => (
                <Fragment key={d.day}>
                  <li role="presentation" className="w-full pt-2 text-sm font-semibold text-muted-foreground first:pt-0">
                    {d.day}
                  </li>
                  {d.items.map((item) => (
                    <Tile
                      key={item.id}
                      item={item}
                      row={row}
                      selecting={selecting}
                      selected={chosenIds.includes(item.id)}
                      onOpen={() => (selecting ? setChosenIds((ids) => (ids.includes(item.id) ? ids.filter((x) => x !== item.id) : [...ids, item.id])) : setOpen(item.id))}
                    />
                  ))}
                </Fragment>
              ))}
            </ul>
          )}
          {items.hasNextPage && (
            <Button variant="outline" className="justify-self-center" loading={items.isFetchingNextPage} onClick={() => void items.fetchNextPage()}>
              <ImagePlus /> Show more
            </Button>
          )}
        </div>
      </div>
      <Dialog open={!!story} onOpenChange={(o) => !o && setStory(null)}>
        <DialogContent className="max-h-[92vh] overflow-y-auto sm:max-w-6xl">{story && config.data && <StoryEditor key={story} id={story} config={config.data} onClose={() => setStory(null)} />}</DialogContent>
      </Dialog>
      <Dialog open={!!chosen} onOpenChange={(o) => !o && setOpen(null)}>
        <DialogContent
          className={cn('overflow-y-auto', chosen?.kind === 'vector' ? 'max-h-[94vh] sm:max-w-6xl' : 'max-h-[96vh] sm:max-w-[96vw] md:h-[92vh] md:grid-rows-[minmax(0,1fr)_auto] md:overflow-hidden')}
          onKeyDown={(e) => {
            // The arrows go to the next and the one before, unless something there takes them itself.
            if ((e.target as HTMLElement).closest('input, textarea, select, video, audio, canvas, [role="radio"], [role="tab"], [role="slider"]')) return
            if (e.key === 'ArrowLeft') step(-1)
            else if (e.key === 'ArrowRight') step(1)
          }}
        >
          {chosen?.kind === 'vector' ? (
            <VectorEditor key={chosen.id} item={chosen} items={all} onClose={() => setOpen(null)} />
          ) : (
            chosen && config.data && (
              <>
                <Editor key={chosen.id} item={chosen} items={all} config={config.data} onOpen={setOpen} onClose={() => setOpen(null)} />
                {listed.length > 1 && at >= 0 && (
                  <nav aria-label="Other work" className="flex items-center justify-center gap-2">
                    <Button variant="outline" size="icon-sm" aria-label="The one before" disabled={at === 0} onClick={() => step(-1)}>
                      <ChevronLeft />
                    </Button>
                    <div className="flex max-w-[60vw] gap-1 overflow-x-auto py-1">
                      {listed.slice(Math.max(0, at - 5), at + 6).map((i) => (
                        <button
                          key={i.id}
                          type="button"
                          aria-label={`Show ${i.prompt ?? i.fileName}`}
                          aria-current={i.id === chosen.id}
                          className={cn('size-11 shrink-0 overflow-hidden rounded-md border bg-muted opacity-60 transition hover:opacity-100', i.id === chosen.id && 'opacity-100 ring-2 ring-primary')}
                          onClick={() => setOpen(i.id)}
                        >
                          {i.kind === 'picture' || i.thumb ? <img src={thumbUrl(i)} alt="" className="size-full object-cover" /> : <span className="grid size-full place-items-center text-[10px]">{i.kind}</span>}
                        </button>
                      ))}
                    </div>
                    <Button variant="outline" size="icon-sm" aria-label="The one after" disabled={at === listed.length - 1} onClick={() => step(1)}>
                      <ChevronRight />
                    </Button>
                  </nav>
                )}
              </>
            )
          )}
        </DialogContent>
      </Dialog>
    </>
  )
}
