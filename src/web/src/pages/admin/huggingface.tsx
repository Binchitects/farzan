// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Download, ExternalLink, Heart, Lock, Pause, Play, Plus, Search, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectGroup, SelectItem, SelectLabel, SelectTrigger, SelectValue } from '@/components/ui/select'
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { formatValue } from '@/lib/format'
import { cn } from '@/lib/utils'
import { type ModelSource } from './model-dialog'
import { bytes, type ModelUse } from './model-profile'

interface HfModel {
  id: string
  downloads: number
  likes: number
  lastModified: string | null
  gated: boolean
  pipelineTag: string | null
  tags: string[]
  /** What its models can be used for here, before a download. */
  uses?: ModelUse[]
}

interface HfRepo {
  id: string
  sha: string
  gated: boolean
  license: string | null
  architecture: string | null
  parameters: number | null
  context: number | null
  downloads: number
  likes: number
  gpuForModels: number | null
  ramForModels: number | null
  models: { name: string; quant: string | null; size: number; projector: boolean; parts: number; inLibrary: boolean; path: string }[]
  /** Every file a picture or video model may be made of, with the role its name suggests. */
  files?: { path: string; size: number; role: string; library: string; inLibrary: boolean }[]
  /** Its snapshot for vLLM and SGLang (safetensors, config, tokenizer), what it leaves out, and its folder in the library; null: none either loads. */
  snapshot?: { size: number; skipped: number; files: number; path: string; inLibrary: boolean } | null
  uses?: ModelUse[]
  /** What can be done with it here, when its files do not say it. */
  here?: { state: 'runs' | 'part' | 'none'; text: string } | null
  /** As a 3D model: the studio's engine for it, all its files (from other repositories too) and its folder. */
  model3d?: { engine: string; title: string; folder: string; size: number; files: number; gpuMb: number; seconds: number; from: string[]; inLibrary: boolean } | null
  /** Taken whole: its weights and settings, for what nothing here runs yet. */
  whole?: { size: number; files: number; path: string; inLibrary: boolean } | null
}

/** A type of model to look for, as the server lists them. */
interface HfKind {
  id: string
  group: string
  label: string
  about: string
  examples: string
}

/** The speech server's own list: not a search of Hugging Face, but found in the same place. */
const speechServer: HfKind = { id: 'speech', group: 'Sound', label: 'Speech server', about: 'The models the speech server can run: it downloads them itself, into its own store.', examples: '' }

const orders = { downloads: 'Most downloaded', trendingScore: 'Trending', likes: 'Most liked', lastModified: 'Newest' } as const

/** owner/name when that is what was typed: as it is, or in a huggingface.co address. */
const repoIn = (words: string) => /^(?:https?:\/\/huggingface\.co\/)?([A-Za-z0-9][\w.-]*\/[\w.-]+?)(?:\/(?:tree|blob|resolve)\/.*|\/)?$/.exec(words)?.[1] ?? null

/** A file of a download that is a model of the studio's 3D library. */
export interface Source3d {
  engine: string
  folder: string
  name: string
}

interface SpeechEntry {
  id: string
  task: string
  language?: string[] | null
  downloaded: boolean
}

export interface HfDownload {
  id: string
  /** files: into the library; speech: a model the speech server fetched. */
  kind?: 'files' | 'speech'
  repo: string
  state: 'queued' | 'running' | 'paused' | 'done' | 'failed'
  bytes: number
  total: number
  speed: number | null
  error: string | null
  createdAt: string
  /** A snapshot's folder in the library (hf/OWNER/REPO@REVISION), added as a model by it; null: files. */
  snapshot?: string | null
  /** A 3D model for the studio, added by its engine and folder. */
  model3d?: Source3d | null
  /** A file another part reads as it is (an upscaler, a 3D model's settings from another repository): nothing to add. */
  part?: boolean
  files: { path: string; size: number; library: string }[]
}

/** Whether weights of this size fit: on the GPUs (with room for the cache), on GPUs and RAM, or not at all. */
function fit(size: number, gpu: number | null, ram: number | null): { label: string; tone: 'success' | 'warning' | 'destructive' } | null {
  if (gpu === null) return null
  // The context cache and compute buffers need room besides the weights.
  if (size * 1.15 <= gpu) return { label: 'Fits the GPUs', tone: 'success' }
  if (size * 1.1 <= gpu + (ram ?? 0)) return { label: 'GPUs and RAM', tone: 'warning' }
  return { label: 'Too big', tone: 'destructive' }
}

/**
 * Hugging Face, in a dialog: every type of model (chat, pictures, video, 3D, sound and their parts) searched for by words, or
 * the first ones looked through without; open one to see what can be done with it here, its files with their sizes, and
 * download into the library.
 */
export function HuggingFaceBrowser({ onClose, type }: { onClose: () => void; /** The type of model it opens at; every type when none is given. */ type?: string }) {
  const [kind, setKind] = useState(type ?? 'any')
  const [q, setQ] = useState('')
  const [asked, setAsked] = useState('')
  const [order, setOrder] = useState<keyof typeof orders>('downloads')
  const [limit, setLimit] = useState(30)
  const [repo, setRepo] = useState<string | null>(null)
  const kinds = useQuery({ queryKey: ['admin', 'hf', 'kinds'], queryFn: ({ signal }) => api<HfKind[]>('/api/admin/models/hf/kinds', { signal }), staleTime: Infinity })
  const all = [...(kinds.data ?? []), speechServer]
  const groups = [...new Set(all.map((k) => k.group))]
  const chosen = all.find((k) => k.id === kind)
  const search = useQuery({
    queryKey: ['admin', 'hf', 'search', kind, asked, order, limit],
    queryFn: ({ signal }) => api<HfModel[]>(`/api/admin/models/hf/search?q=${encodeURIComponent(asked)}&kind=${kind}&order=${order}&limit=${limit}`, { signal }),
    enabled: kind !== 'speech',
    // The list stays while more of it is asked for.
    placeholderData: (was, query) => (query?.queryKey[3] === kind && query?.queryKey[4] === asked ? was : undefined),
  })
  const choose = (id: string) => {
    setKind(id)
    setLimit(30)
  }
  if (repo) return <RepoView id={repo} kind={kind} onBack={() => setRepo(null)} onClose={onClose} />
  return (
    <>
      <DialogHeader>
        <DialogTitle>Find a model on Hugging Face</DialogTitle>
        <DialogDescription>{chosen?.about ?? 'Every type of model.'}</DialogDescription>
      </DialogHeader>
      <div className="grid gap-4 sm:grid-cols-[11rem_minmax(0,1fr)]">
        <div className="sm:hidden">
          <Select value={kind} onValueChange={(v) => v && choose(v)}>
            <SelectTrigger aria-label="Type of model">
              <SelectValue>{chosen?.label}</SelectValue>
            </SelectTrigger>
            <SelectContent>
              {groups.map((g) => (
                <SelectGroup key={g}>
                  <SelectLabel>{g}</SelectLabel>
                  {all.filter((k) => k.group === g).map((k) => (
                    <SelectItem key={k.id} value={k.id}>
                      {k.label}
                    </SelectItem>
                  ))}
                </SelectGroup>
              ))}
            </SelectContent>
          </Select>
        </div>
        <nav aria-label="Types of model" className="hidden max-h-[62dvh] content-start gap-0.5 overflow-y-auto pr-1 sm:grid">
          {groups.map((g) => (
            <div key={g} className="grid gap-0.5">
              {g !== 'Everything' && <p className="mt-2 px-2 text-xs font-medium text-muted-foreground">{g}</p>}
              {all.filter((k) => k.group === g).map((k) => (
                <button
                  key={k.id}
                  type="button"
                  aria-pressed={kind === k.id}
                  onClick={() => choose(k.id)}
                  className={cn('rounded-md px-2 py-1.5 text-left text-sm outline-none hover:bg-accent focus-visible:ring-[3px] focus-visible:ring-ring', kind === k.id && 'bg-primary/10 font-medium text-primary-ink')}
                >
                  {k.label}
                </button>
              ))}
            </div>
          ))}
        </nav>
        <div className="grid min-w-0 content-start gap-3">
      {kind === 'speech' ? (
        <SpeechRegistry onClose={onClose} />
      ) : (
        <>
          <form
            className="flex flex-wrap gap-2"
            onSubmit={(e) => {
              e.preventDefault()
              const words = q.trim()
              const named = repoIn(words)
              if (named) setRepo(named)
              else {
                setAsked(words)
                setLimit(30)
              }
            }}
          >
            <Input className="min-w-40 flex-1" type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder={chosen ? `${chosen.examples}…` : ''} aria-label="Search Hugging Face" autoFocus />
            <Button type="submit" disabled={q.trim().length === 1} loading={search.isFetching}>
              <Search /> Search
            </Button>
            <Select value={order} onValueChange={(v) => v && setOrder(v as keyof typeof orders)}>
              <SelectTrigger aria-label="Order" className="w-48">
                <SelectValue>{orders[order]}</SelectValue>
              </SelectTrigger>
              <SelectContent>
                {Object.entries(orders).map(([id, label]) => (
                  <SelectItem key={id} value={id}>
                    {label}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </form>
          {search.error && <Alert variant="destructive">{errorMessage(search.error)}</Alert>}
          {search.data && search.data.length === 0 && <p className="text-sm text-muted-foreground">Nothing matches{kind === 'any' ? '' : ': try fewer words, or Any type'}.</p>}
          {search.data && search.data.length > 0 && (
            <ul className="grid max-h-[52dvh] gap-1 overflow-y-auto" aria-label="Models found">
              {search.data.map((m) => (
                <li key={m.id}>
                  <button
                    type="button"
                    onClick={() => setRepo(m.id)}
                    className="grid w-full gap-0.5 rounded-md border px-3 py-2 text-left text-sm outline-none hover:bg-accent focus-visible:ring-[3px] focus-visible:ring-ring"
                  >
                    <span className="flex flex-wrap items-center gap-2 font-medium [overflow-wrap:anywhere]">
                      {m.id}
                      {m.gated && (
                        <Badge variant="outline">
                          <Lock /> Gated
                        </Badge>
                      )}
                    </span>
                    <span className="flex flex-wrap gap-x-3 text-xs text-muted-foreground">
                      <span>
                        <Download className="inline size-3" aria-hidden="true" /> {formatValue(m.downloads)} downloads
                      </span>
                      <span>
                        <Heart className="inline size-3" aria-hidden="true" /> {formatValue(m.likes)}
                      </span>
                      {m.lastModified && <span>updated {new Date(m.lastModified).toLocaleDateString()}</span>}
                    </span>
                    {m.uses && m.uses.length > 0 && <UseBadges uses={m.uses} />}
                  </button>
                </li>
              ))}
              {search.data.length >= limit && limit < 100 && (
                <li>
                  <Button type="button" variant="outline" className="w-full" loading={search.isFetching} onClick={() => setLimit(Math.min(100, limit + 30))}>
                    Show more
                  </Button>
                </li>
              )}
            </ul>
          )}
        </>
      )}
        </div>
      </div>
    </>
  )
}

/** The speech server's registry: its models of a task, each downloaded or not; Download asks the speech server to fetch it. */
function SpeechRegistry({ onClose }: { onClose: () => void }) {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const [task, setTask] = useState<'text-to-speech' | 'automatic-speech-recognition'>('text-to-speech')
  const [filter, setFilter] = useState('')
  const list = useQuery({
    queryKey: ['admin', 'hf', 'speech', task],
    queryFn: ({ signal }) => api<SpeechEntry[]>(`/api/admin/models/hf/speech?task=${task}`, { signal }),
    retry: false,
  })
  const start = useMutation({
    mutationFn: (id: string) => api('/api/admin/models/hf/speech', { body: { id } }),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['admin', 'hf', 'downloads'] })
      toast.success('Download started', { description: 'The speech server fetches it; follow it under Downloads, then add it as a model.' })
      onClose()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const words = filter.trim().toLowerCase()
  const rows = (list.data ?? []).filter((m) => !words || m.id.toLowerCase().includes(words) || (m.language ?? []).some((l) => l.toLowerCase().includes(words)))
  return (
    <>
      <div className="flex flex-wrap gap-2">
        <Tabs value={task} onValueChange={(v) => setTask(v as typeof task)}>
          <TabsList aria-label="Speech models of">
            <TabsTrigger value="text-to-speech">Text to speech</TabsTrigger>
            <TabsTrigger value="automatic-speech-recognition">Speech to text</TabsTrigger>
          </TabsList>
        </Tabs>
        <Input className="min-w-40 flex-1" type="search" value={filter} onChange={(e) => setFilter(e.target.value)} placeholder="kokoro, piper fa, whisper…" aria-label="Filter the speech models" />
      </div>
      {list.error && <Alert variant="destructive">{errorMessage(list.error)}</Alert>}
      {list.data && (
        <ul className="grid max-h-[50dvh] gap-1 overflow-y-auto" aria-label="Speech models">
          {rows.slice(0, 200).map((m) => (
            <li key={m.id} className="flex flex-wrap items-center gap-2 rounded-md border px-3 py-2 text-sm">
              <span className="min-w-0 flex-1 font-mono text-xs [overflow-wrap:anywhere]">{m.id}</span>
              {m.language?.length ? <span className="text-xs text-muted-foreground">{m.language.slice(0, 4).join(', ')}</span> : null}
              {m.downloaded ? (
                <Badge variant="success">Downloaded</Badge>
              ) : (
                <Button
                  size="sm"
                  variant="outline"
                  loading={start.isPending && start.variables === m.id}
                  onClick={async () => {
                    if (await confirm({ title: `Download ${m.id}?`, description: 'The speech server fetches it from Hugging Face into its own store.', confirm: 'Download' })) start.mutate(m.id)
                  }}
                >
                  <Download /> Download
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
    </>
  )
}

/** The uses of a model that chats or reads words: its files are shown as GGUF models and a snapshot. */
const wordUses = ['chat', 'vision', 'hearing', 'embedding', 'rerank', 'draft', 'projector']

/** How a repository is downloaded when not file by file: its snapshot, as a 3D model, or whole. */
type Way = 'snapshot' | '3d' | 'whole'

/**
 * A repository: what can be done with it here, then what it offers to download. A 3D model of an engine the studio has comes
 * with every file that needs; a chat model as its GGUF files or its snapshot for vLLM and SGLang; a picture or video model, a
 * LoRA or an upscaler by its files; and anything whole, to keep it in the library.
 */
function RepoView({ id, kind, onBack, onClose }: { id: string; kind: string; onBack: () => void; onClose: () => void }) {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const repo = useQuery({ queryKey: ['admin', 'hf', 'repo', id], queryFn: ({ signal }) => api<HfRepo>(`/api/admin/models/hf/repo?id=${encodeURIComponent(id)}`, { signal }) })
  const [picked, setPicked] = useState<string[]>([])
  // Downloaded one way or the other: file by file, or as a snapshot, a 3D model or whole (the API refuses them together).
  const [way, setWay] = useState<Way | null>(null)
  const r = repo.data
  const uses = (r?.uses ?? []).map((u) => u.id)
  const words = ['chat', 'snapshot', 'embedding', 'rerank'].includes(kind) || (kind === 'any' && (uses.length === 0 ? !!r?.snapshot || (r?.models.length ?? 0) > 0 : uses.some((u) => wordUses.includes(u))))
  const media = !words
  const snapshots = kind === 'snapshot'
  // Files another model is given: each kind has its own folder of the library.
  const part = kind === 'upscaler' || uses.includes('upscaler') ? 'upscaler' : kind === 'lora' || uses.includes('lora') ? 'lora' : null
  const shot = !media ? r?.snapshot : null
  const wholes: Record<Way, { name: string; size: number } | null> = {
    snapshot: shot ? { name: `the snapshot of ${id}`, size: shot.size } : null,
    '3d': r?.model3d ? { name: `${id} as a 3D model`, size: r.model3d.size } : null,
    whole: r?.whole ? { name: `all of ${id}`, size: r.whole.size } : null,
  }
  const one = way ? wholes[way] : null
  const chosen = one
    ? [one]
    : media
      ? (r?.files ?? []).filter((f) => picked.includes(f.path)).map((f) => ({ name: f.path, size: f.size }))
      : (r?.models.filter((m) => picked.includes(m.name)) ?? [])
  const total = chosen.reduce((s, m) => s + m.size, 0)
  const pick = (name: string, on: boolean) => {
    setWay(null)
    setPicked(on ? [...picked, name] : picked.filter((x) => x !== name))
  }
  const take = (w: Way, on: boolean) => {
    setWay(on ? w : null)
    setPicked([])
  }
  // vLLM and SGLang hold the whole model on the GPUs, with room for the cache besides.
  const gpu = r?.gpuForModels ?? null
  const shotFit = shot && gpu !== null ? (shot.size * 1.15 <= gpu ? { label: 'Fits the GPUs', tone: 'success' as const } : { label: 'Too big for the GPUs', tone: 'destructive' as const }) : null
  const into = way === 'snapshot' ? shot?.path : way === '3d' ? r?.model3d?.folder : part && media && !way ? (part === 'lora' ? 'image/loras' : 'image/upscale') : id
  const start = useMutation({
    mutationFn: () =>
      api('/api/admin/models/hf/downloads', {
        body: way === 'snapshot' ? { repo: id, snapshot: true } : way ? { repo: id, as: way } : media ? { repo: id, files: picked, ...(part && { as: part }) } : { repo: id, models: picked },
      }),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['admin', 'hf', 'downloads'] })
      toast.success('Download started', { description: way === 'whole' || (part && !way) ? 'Follow it under Downloads.' : 'Follow it under Downloads; once it is in, add it as a model.' })
      onClose()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <>
      <DialogHeader>
        <DialogTitle className="flex items-center gap-2 [overflow-wrap:anywhere]">
          <Button type="button" variant="ghost" size="icon-sm" onClick={onBack} aria-label="Back to the search">
            <ArrowLeft />
          </Button>
          {id}
        </DialogTitle>
        <DialogDescription>
          {r ? (
            <>
              {[
                r.architecture,
                r.parameters ? `${formatValue(r.parameters)} parameters` : null,
                r.context ? `${formatValue(r.context)} tokens of context` : null,
                r.license ? `licence ${r.license}` : null,
                r.gated ? 'gated (HF_TOKEN of an account that accepted its terms)' : null,
              ]
                .filter(Boolean)
                .join(' · ')}{' '}
              <a href={`https://huggingface.co/${id}`} target="_blank" rel="noreferrer" className="text-primary-ink underline underline-offset-2">
                On Hugging Face <ExternalLink className="inline size-3" aria-hidden="true" />
              </a>
            </>
          ) : (
            'Reading the repository…'
          )}
        </DialogDescription>
      </DialogHeader>
      {repo.error && <Alert variant="destructive">{errorMessage(repo.error)}</Alert>}
      {r?.uses && r.uses.length > 0 && <UseBadges uses={r.uses} />}
      {r?.here && <Alert variant={r.here.state === 'runs' ? 'success' : r.here.state === 'none' ? 'warning' : undefined}>{r.here.text}</Alert>}
      {r?.model3d && (
        <WayOption
          label="As a 3D model"
          detail={`${r.model3d.files} files · ${bytes(r.model3d.size)} · about ${r.model3d.gpuMb.toLocaleString()} MB of GPU memory as it works${r.model3d.from.length > 1 ? ` · with settings from ${r.model3d.from.slice(1).join(', ')}` : ''}`}
          path={r.model3d.folder}
          there={r.model3d.inLibrary}
          checked={way === '3d'}
          onChange={(on) => take('3d', on)}
        />
      )}
      {media && r && !r.here && (r.files ?? []).length === 0 && <Alert>This repository has no files stable-diffusion.cpp reads (GGUF, safetensors, ckpt).</Alert>}
      {media && r && !r.model3d && (r.files ?? []).length > 0 && (
        <fieldset className="grid gap-1.5">
          <legend className="mb-1 text-sm font-medium">Files</legend>
          {!r.here && (
            <p className="mb-1 text-xs text-muted-foreground">
              A picture or video model is its diffusion model, its text encoders and its decoder (VAE): pick the ones it needs (one quantisation of each). Encoders and
              decoders often come from other repositories.
            </p>
          )}
          <ul className="grid max-h-[45dvh] gap-1.5 overflow-y-auto" aria-label="Files of the repository">
            {(r.files ?? []).map((f) => (
              <li key={f.path}>
                <label
                  aria-label={f.path}
                  className="flex cursor-pointer items-start gap-2.5 rounded-md border px-3 py-2 text-sm has-[:checked]:border-primary has-[:checked]:bg-primary/5 has-[:focus-visible]:ring-[3px] has-[:focus-visible]:ring-ring"
                >
                  <input
                    type="checkbox"
                    className="mt-0.5 size-3.5 shrink-0 accent-primary outline-none"
                    checked={picked.includes(f.path)}
                    disabled={f.inLibrary}
                    onChange={(e) => pick(f.path, e.target.checked)}
                  />
                  <span className="grid min-w-0 flex-1 gap-0.5">
                    <span className="flex flex-wrap items-center gap-1.5">
                      <span className="font-mono text-xs [overflow-wrap:anywhere]">{f.path}</span>
                      {!r.here && <Badge variant="outline">{f.role}</Badge>}
                      {f.inLibrary && <Badge variant="success">In the library</Badge>}
                    </span>
                    <span className="text-xs text-muted-foreground">{bytes(f.size)}</span>
                  </span>
                </label>
              </li>
            ))}
          </ul>
        </fieldset>
      )}
      {!media && r && !r.snapshot && snapshots && (
        <Alert>This repository has no snapshot vLLM or SGLang can load: no safetensors weights with a config.json at its root.{r.models.length > 0 ? ' Its GGUF files run on llama.cpp, and on vLLM or SGLang more slowly.' : ''}</Alert>
      )}
      {shot && (
        <WayOption
          label="Snapshot for vLLM and SGLang"
          detail={`${shot.files} files · ${bytes(shot.size)}${shot.skipped > 0 ? ` · leaves out ${bytes(shot.skipped)} neither engine reads (original/ and metal/ copies, GGUF files, other formats)` : ''}`}
          path={`${shot.path}/`}
          there={shot.inLibrary}
          checked={way === 'snapshot'}
          onChange={(on) => take('snapshot', on)}
          badge={shotFit && <Badge variant={shotFit.tone}>{shotFit.label}</Badge>}
        />
      )}
      {!media && !snapshots && r && r.models.length === 0 && !r.snapshot && <Alert>This repository has no GGUF files.</Alert>}
      {!media && r && r.models.length > 0 && (
        <fieldset className="grid gap-1.5">
          <legend className="mb-1 text-sm font-medium">Files</legend>
          {r.gpuForModels !== null && (
            <p className="mb-1 text-xs text-muted-foreground">
              This machine has {bytes(r.gpuForModels)} of GPU and {bytes(r.ramForModels ?? 0)} of RAM for models.
            </p>
          )}
          <ul className="grid max-h-[45dvh] gap-1.5 overflow-y-auto" aria-label="Files of the repository">
            {r.models.map((m) => {
              const f = m.projector ? null : fit(m.size, r.gpuForModels, r.ramForModels)
              return (
                <li key={m.name}>
                  <label
                    aria-label={m.name}
                    className={cn(
                      'flex cursor-pointer items-start gap-2.5 rounded-md border px-3 py-2 text-sm has-[:checked]:border-primary has-[:checked]:bg-primary/5 has-[:focus-visible]:ring-[3px] has-[:focus-visible]:ring-ring',
                      m.inLibrary && 'cursor-default',
                    )}
                  >
                    <input
                      type="checkbox"
                      className="mt-0.5 size-3.5 shrink-0 accent-primary outline-none"
                      checked={picked.includes(m.name)}
                      disabled={m.inLibrary}
                      onChange={(e) => pick(m.name, e.target.checked)}
                    />
                    <span className="grid min-w-0 flex-1 gap-0.5">
                      <span className="flex flex-wrap items-center gap-1.5">
                        <span className="font-mono text-xs [overflow-wrap:anywhere]">{m.name}</span>
                        {m.quant && <Badge variant="secondary">{m.quant}</Badge>}
                        {m.projector && <Badge variant="outline">Vision projector</Badge>}
                        {m.inLibrary && <Badge variant="success">In the library</Badge>}
                      </span>
                      <span className="text-xs text-muted-foreground">
                        {bytes(m.size)}
                        {m.parts > 1 ? ` in ${m.parts} parts` : ''}
                      </span>
                    </span>
                    {f && <Badge variant={f.tone}>{f.label}</Badge>}
                  </label>
                </li>
              )
            })}
          </ul>
        </fieldset>
      )}
      {r?.whole && !r.model3d && (
        <WayOption
          label={`Keep all of it in the library`}
          detail={`${r.whole.files} files · ${bytes(r.whole.size)}: its weights and settings, without its code`}
          path={`${r.whole.path}/`}
          there={r.whole.inLibrary}
          checked={way === 'whole'}
          onChange={(on) => take('whole', on)}
        />
      )}
      <DialogFooter className="items-center">
        {chosen.length > 0 && <span className="text-sm text-muted-foreground sm:mr-auto">{bytes(total)} to download</span>}
        <Button type="button" variant="outline" onClick={onClose}>
          Cancel
        </Button>
        <Button
          type="button"
          disabled={chosen.length === 0}
          loading={start.isPending}
          onClick={async () => {
            const where = `into the model library (${into}/)${r?.license ? `, under its licence (${r.license})` : ''}`
            const gated = r?.gated ? ' It is gated: the account of HF_TOKEN must have accepted its terms on huggingface.co.' : ''
            if (await confirm({ title: `Download ${chosen.length === 1 ? chosen[0]!.name : `${chosen.length} files`}?`, description: `${bytes(total)} from huggingface.co/${id} ${where}.${gated}`, confirm: 'Download' }))
              start.mutate()
          }}
        >
          <Download /> Download
        </Button>
      </DialogFooter>
    </>
  )
}

/** One way to take a repository as a whole, ticked: what comes with it and where it goes. */
function WayOption({ label, detail, path, there, checked, onChange, badge }: { label: string; detail: string; path: string; there: boolean; checked: boolean; onChange: (on: boolean) => void; badge?: React.ReactNode }) {
  return (
    <label
      aria-label={label}
      className={cn(
        'flex cursor-pointer items-start gap-2.5 rounded-md border px-3 py-2 text-sm has-[:checked]:border-primary has-[:checked]:bg-primary/5 has-[:focus-visible]:ring-[3px] has-[:focus-visible]:ring-ring',
        there && 'cursor-default',
      )}
    >
      <input type="checkbox" className="mt-0.5 size-3.5 shrink-0 accent-primary outline-none" checked={checked} disabled={there} onChange={(e) => onChange(e.target.checked)} />
      <span className="grid min-w-0 flex-1 gap-0.5">
        <span className="flex flex-wrap items-center gap-1.5">
          <span className="font-medium">{label}</span>
          {there && <Badge variant="success">In the library</Badge>}
        </span>
        <span className="text-xs text-muted-foreground">{detail}</span>
        <span className="font-mono text-xs text-muted-foreground [overflow-wrap:anywhere]">{path}</span>
      </span>
      {badge}
    </label>
  )
}

/** Downloads from Hugging Face: how far each is, how fast, and when done, adding it as a model. */
export function DownloadsCard({ onAdd, onAdd3d }: { onAdd: (source: ModelSource) => void; onAdd3d: (source: Source3d) => void }) {
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const list = useQuery({
    queryKey: ['admin', 'hf', 'downloads'],
    queryFn: ({ signal }) => api<HfDownload[]>('/api/admin/models/hf/downloads', { signal }),
    refetchInterval: (q) => (q.state.data?.some((d) => d.state === 'running' || d.state === 'queued') ? 2000 : 30_000),
  })
  const act = useMutation({
    mutationFn: ({ d, action }: { d: HfDownload; action: 'pause' | 'resume' | 'remove' }) =>
      action === 'remove' ? api(`/api/admin/models/hf/downloads/${d.id}`, { method: 'DELETE' }) : api(`/api/admin/models/hf/downloads/${d.id}/${action}`, { method: 'POST' }),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['admin', 'hf', 'downloads'] })
      await queryClient.invalidateQueries({ queryKey: ['admin', 'models', 'library'] })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  if (!list.data?.length) return null
  return (
    <Card className="mb-4" aria-label="Downloads">
      <CardHeader>
        <CardTitle className="text-base">Downloads</CardTitle>
        <CardDescription>From Hugging Face into the model library, one at a time. A paused or cut off one goes on from where it got to; each file is checked against its SHA-256.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        {list.data.map((d) => {
          const pct = d.total ? Math.round((100 * d.bytes) / d.total) : 0
          const eta = d.state === 'running' && d.speed ? (d.total - d.bytes) / d.speed : null
          // A snapshot is added by its folder; a GGUF download by its model (not its vision projector).
          const model = d.kind === 'speech' ? undefined : d.snapshot ? { library: d.snapshot } : (d.files.find((f) => !/mmproj/i.test(f.path)) ?? d.files[0])
          return (
            <div key={d.id} className="grid gap-1.5 rounded-lg border p-3">
              <div className="flex flex-wrap items-center gap-2 text-sm">
                <span className="min-w-0 font-medium [overflow-wrap:anywhere]">{d.repo}</span>
                <Badge variant={d.state === 'done' ? 'success' : d.state === 'failed' ? 'destructive' : d.state === 'paused' ? 'outline' : 'secondary'}>
                  {{ queued: 'Waiting', running: 'Downloading', paused: 'Paused', done: 'Done', failed: 'Failed' }[d.state]}
                </Badge>
                <span className="ml-auto flex gap-1">
                  {d.state === 'done' && d.model3d && (
                    <Button size="sm" variant="outline" onClick={() => onAdd3d(d.model3d!)}>
                      <Plus /> Add as a 3D model
                    </Button>
                  )}
                  {d.state === 'done' && !d.model3d && !d.part && (model || d.kind === 'speech') && (
                    <Button size="sm" variant="outline" onClick={() => onAdd(model ? { file: model.library } : { speech: d.repo })}>
                      <Plus /> Add as a model
                    </Button>
                  )}
                  {(d.state === 'running' || d.state === 'queued') && (
                    <Button size="sm" variant="ghost" onClick={() => act.mutate({ d, action: 'pause' })} aria-label={`Pause the download of ${d.repo}`}>
                      <Pause /> Pause
                    </Button>
                  )}
                  {(d.state === 'paused' || d.state === 'failed') && (
                    <Button size="sm" variant="ghost" onClick={() => act.mutate({ d, action: 'resume' })} aria-label={`Resume the download of ${d.repo}`}>
                      <Play /> Resume
                    </Button>
                  )}
                  <Button
                    size="icon-sm"
                    variant="ghost"
                    aria-label={`Remove the download of ${d.repo}`}
                    onClick={async () => {
                      if (d.state === 'done' || (await confirm({ title: `Stop downloading ${d.repo}?`, description: 'What is half downloaded is removed; finished files stay in the library.', confirm: 'Stop', destructive: true })))
                        act.mutate({ d, action: 'remove' })
                    }}
                  >
                    <Trash2 />
                  </Button>
                </span>
              </div>
              <p className="font-mono text-xs text-muted-foreground [overflow-wrap:anywhere]">
                {d.kind === 'speech'
                  ? 'Fetched by the speech server: Add as a model adds it as a text to speech or speech to text model.'
                  : d.snapshot
                    ? `The snapshot ${d.snapshot}/, for vLLM and SGLang (${d.files.length} files)`
                    : d.files.map((f) => f.path).join(', ')}
              </p>
              {d.state !== 'done' && d.kind !== 'speech' && (
                <>
                  <progress
                    value={pct}
                    max={100}
                    aria-label={`Download of ${d.repo}`}
                    className="h-2 w-full appearance-none overflow-hidden rounded-full bg-muted [&::-moz-progress-bar]:bg-primary [&::-webkit-progress-bar]:bg-muted [&::-webkit-progress-value]:bg-primary"
                  />
                  <p className="flex flex-wrap justify-between gap-2 text-xs text-muted-foreground tabular-nums">
                    <span>
                      {bytes(d.bytes)} of {bytes(d.total)} ({pct}%)
                    </span>
                    {d.state === 'running' && d.speed ? (
                      <span>
                        {bytes(d.speed)}/s{eta !== null ? ` · ${formatEta(eta)} left` : ''}
                      </span>
                    ) : null}
                  </p>
                </>
              )}
              {d.error && <p className="text-xs text-destructive-ink">{d.error}</p>}
            </div>
          )
        })}
      </CardContent>
    </Card>
  )
}

function formatEta(s: number): string {
  if (s < 60) return `${Math.ceil(s)} s`
  if (s < 3600) return `${Math.round(s / 60)} min`
  return `${Math.floor(s / 3600)} h ${Math.round((s % 3600) / 60)} min`
}

/** What a model can be used for here, each with where it is taken as that (on hover). */
export function UseBadges({ uses }: { uses: ModelUse[] }) {
  return (
    <span className="flex flex-wrap gap-1" aria-label="Uses">
      {uses.map((u) => (
        <Badge key={u.id} variant="secondary" title={u.how} className="font-normal">
          {u.label}
        </Badge>
      ))}
    </span>
  )
}
