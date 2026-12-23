// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowRight, Check, Download, ImagePlus, Palette, Search, Trash2 } from 'lucide-react'
import { Fragment, useState } from 'react'
import { Link, Navigate, useParams } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Segmented } from '@/components/app/segmented'
import { Button } from '@/components/ui/button'
import { Card, CardContent } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Dialog, DialogContent } from '@/components/ui/dialog'
import { EmptyState } from '@/components/ui/empty-state'
import { Input } from '@/components/ui/input'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { ClipForm } from './clip-form'
import { dayOf, ItemDialog, Tile, useMediaJobs, workingTiles } from './gallery-parts'
import { actionNames, contentUrl, mediaConfigQuery, mediaItemsQuery, removeItem, vectorConfigQuery, type MediaConfig, type MediaItem, type Shown } from './media-api'
import { Model3dForm } from './model3d'
import { MediaNav, mediaModules, useModules, type MediaModule, type ModuleKey } from './modules'
import { PictureForm } from './picture-form'
import { MusicForm, SpeakForm } from './sound'
import { StoryEditor, StoryForm, StoryList } from './story'
import { VectorForm } from './vector'

/** Workspace → Media: the studio's front page: a card for each module, and the latest work. */
export function MediaPage() {
  const { config, modules } = useModules()
  const items = useInfiniteQuery(mediaItemsQuery('all'))
  const work = useMediaJobs()
  const [open, setOpen] = useState<string | null>(null)
  const all = items.data?.pages.flatMap((p) => p.items) ?? []
  const latest = all.slice(0, 8)
  const going = work.going('all')
  if (config.error) return <QueryError error={config.error} retry={() => config.refetch()} />
  return (
    <>
      <PageHeader title="Media studio" description="Choose what to make. Everything you make is kept in your gallery, to change, enlarge, animate or build on." />
      <MediaNav />
      <div className="grid gap-8">
        {work.failures('all')}
        {config.isPending ? (
          <Skeleton className="h-64 rounded-2xl" />
        ) : (
          <ul aria-label="What to make" className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4">
            {modules.map((m) => (
              <li key={m.key} className={m.key === 'graphs' ? 'sm:col-span-2' : ''}>
                <Link
                  to={`/media/${m.key}`}
                  className="group flex h-full flex-col gap-4 rounded-2xl border bg-card p-5 outline-none transition hover:-translate-y-0.5 hover:border-primary/40 hover:shadow-xl focus-visible:ring-[3px] focus-visible:ring-ring"
                >
                  <span className={`grid size-12 place-items-center rounded-xl bg-gradient-to-br text-white ${m.tint}`} aria-hidden="true">
                    <m.icon className="size-6" />
                  </span>
                  <span className="grid gap-1">
                    <span className="flex items-center gap-2 text-lg font-bold tracking-tight">
                      {m.label}
                      <ArrowRight className="size-4 opacity-0 transition group-hover:translate-x-1 group-hover:opacity-100" aria-hidden="true" />
                    </span>
                    <span className="text-sm text-muted-foreground">{m.about}</span>
                  </span>
                </Link>
              </li>
            ))}
          </ul>
        )}
        {(latest.length > 0 || going.length > 0) && (
          <section aria-label="Latest work" className="grid gap-3">
            <div className="flex items-center justify-between">
              <h2 className="text-base font-semibold">Latest work</h2>
              <Link to="/media/gallery" className="text-sm font-medium text-primary hover:underline">
                Open the gallery
              </Link>
            </div>
            <ul className="flex flex-wrap gap-2 after:grow-[999] after:content-['']" aria-label="Latest work">
              {workingTiles(going, 170)}
              {latest.map((item) => (
                <Tile key={item.id} item={item} row={170} selecting={false} selected={false} onOpen={() => setOpen(item.id)} />
              ))}
            </ul>
          </section>
        )}
      </div>
      <ItemDialog open={open} items={all} listed={latest} config={config.data} onOpen={setOpen} />
    </>
  )
}

/** The module's own form. */
function ModuleForm({ module, config, onStory }: { module: ModuleKey; config: MediaConfig; onStory: (id: string) => void }) {
  const vector = useQuery(vectorConfigQuery)
  const [video, setVideo] = useState<'story' | 'clip'>('story')
  switch (module) {
    case 'vector':
      return vector.data ? <VectorForm config={vector.data} /> : null
    case 'video':
      return (
        <>
          <Segmented label="Kind of video" value={video} onChange={setVideo} options={[{ value: 'story', label: 'Narrated story' }, { value: 'clip', label: 'Clip from a picture' }]} />
          {video === 'story' ? <StoryForm onWritten={onStory} /> : <ClipForm config={config} />}
        </>
      )
    case 'speech':
      return <SpeakForm />
    case 'music':
      return <MusicForm />
    case '3d':
      return <Model3dForm config={config} />
    default:
      return <PictureForm config={config} />
  }
}

/** Speech and music are both sounds: a module shows its own. */
const ofModule = (module: ModuleKey, item: MediaItem) => (module === 'speech' ? item.action === 'speak' : module === 'music' ? item.action === 'music' : true)

function Module({ module }: { module: MediaModule }) {
  const config = useQuery(mediaConfigQuery)
  const items = useInfiniteQuery(mediaItemsQuery(module.kind!))
  const work = useMediaJobs()
  const [open, setOpen] = useState<string | null>(null)
  const [story, setStory] = useState<string | null>(null)
  const all = items.data?.pages.flatMap((p) => p.items) ?? []
  const listed = all.filter((i) => ofModule(module.key, i))
  const going = work.going(module.kind!).filter((j) => (module.key === 'speech' ? j.action === 'speak' : module.key === 'music' ? j.action === 'music' : true))
  if (config.error) return <QueryError error={config.error} retry={() => config.refetch()} />
  return (
    <>
      <PageHeader title={module.label} description={module.about} />
      <MediaNav />
      <div className="grid items-start gap-6 lg:grid-cols-[25rem_minmax(0,1fr)]">
        <Card>
          <CardContent className="grid gap-4">
            {!config.data ? <Skeleton className="h-96 rounded-xl" /> : module.has(config.data, true) ? (
              <ModuleForm module={module.key} config={config.data} onStory={setStory} />
            ) : (
              <p className="text-sm text-muted-foreground">{module.label} is not set up here, or not yours to use. An admin adds it under Admin → Modules and Access.</p>
            )}
          </CardContent>
        </Card>
        <section aria-label="Results" className="grid min-w-0 gap-4">
          {work.failures(module.kind!)}
          {module.key === 'video' && <StoryList onOpen={setStory} />}
          <div className="flex items-center justify-between">
            <h2 className="text-base font-semibold">Results</h2>
            <Link to="/media/gallery" className="text-sm font-medium text-primary hover:underline">
              All in the gallery
            </Link>
          </div>
          {items.error ? (
            <QueryError error={items.error} retry={() => items.refetch()} />
          ) : items.isPending ? (
            <Skeleton className="h-64 rounded-xl" />
          ) : listed.length === 0 && going.length === 0 ? (
            <EmptyState icon={module.icon} title="Nothing here yet">
              What you make shows here.
            </EmptyState>
          ) : (
            <ul className="flex flex-wrap gap-2 after:grow-[999] after:content-['']" aria-label="What you made">
              {workingTiles(going, 220)}
              {listed.map((item) => (
                <Tile key={item.id} item={item} row={220} selecting={false} selected={false} onOpen={() => setOpen(item.id)} />
              ))}
            </ul>
          )}
          {items.hasNextPage && (
            <Button variant="outline" className="justify-self-center" loading={items.isFetchingNextPage} onClick={() => void items.fetchNextPage()}>
              <ImagePlus /> Show more
            </Button>
          )}
        </section>
      </div>
      <Dialog open={!!story} onOpenChange={(o) => !o && setStory(null)}>
        <DialogContent className="max-h-[92vh] overflow-y-auto sm:max-w-6xl">{story && config.data && <StoryEditor key={story} id={story} config={config.data} onClose={() => setStory(null)} />}</DialogContent>
      </Dialog>
      <ItemDialog open={open} items={all} listed={listed} config={config.data} onOpen={setOpen} />
    </>
  )
}

/** A module's page: its form beside what it made. */
export function MediaModulePage() {
  const { module } = useParams()
  const found = mediaModules.find((m) => m.key === module && m.kind)
  return found ? <Module key={found.key} module={found} /> : <Navigate to="/media" replace />
}

/** Everything made or uploaded, on its own page: by kind, by day, searched, chosen many at once. */
export function GalleryPage() {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const config = useQuery(mediaConfigQuery)
  const [kind, setKind] = useState<Shown>('all')
  const items = useInfiniteQuery(mediaItemsQuery(kind))
  const work = useMediaJobs()
  const [open, setOpen] = useState<string | null>(null)
  const [find, setFind] = useState('')
  const [row, setRow] = useState(200)
  const [selecting, setSelecting] = useState(false)
  const [chosenIds, setChosenIds] = useState<string[]>([])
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
  const going = words ? [] : work.going(kind)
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
        title="Gallery"
        description="All you have made or uploaded. Open one to change it, enlarge it, animate it or build on it."
      />
      <MediaNav />
        <div className="grid min-w-0 gap-4">
          {work.failures(kind)}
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
              Make something in one of the modules above, or upload a picture under Picture.
            </EmptyState>
          ) : listed.length === 0 && going.length === 0 ? (
            <EmptyState icon={Search} title="Nothing matches">
              No work here says that. {items.hasNextPage && 'Show more to search older work.'}
            </EmptyState>
          ) : (
            <ul className="flex flex-wrap gap-2 after:grow-[999] after:content-['']" aria-label="Your pictures, drawings and clips">
              {workingTiles(going, row)}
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
      <ItemDialog open={open} items={all} listed={listed} config={config.data} onOpen={setOpen} />
    </>
  )
}
