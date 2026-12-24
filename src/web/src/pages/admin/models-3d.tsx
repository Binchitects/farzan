// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Box, FlaskConical, Pencil, Plus, Star, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { useOutletContext } from 'react-router'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage, holds, type Me } from '@/lib/api'
import type { Source3d } from './huggingface'

interface Row3d {
  name: string
  engine: string
  engineTitle: string
  folder: string
  isDefault: boolean
  note: string | null
  colour: boolean
  /** It makes a finer model of one already made. */
  refines?: boolean
  gpuMb: { amount: number; own: boolean }
  seconds: { amount: number; own: boolean }
  unitPrice: { unit: string; amount: number; own: boolean }
  missing: string[]
  test: { at: string; seconds: number | null; faces: number | null; error: string | null } | null
}

interface View3d {
  studio: 'running' | 'not answering' | 'off'
  freeMb: number | null
  engines: { id: string; title: string; files: string[]; gpuMb: number; seconds: number; colour: boolean; refines?: boolean; available: boolean }[]
  folders: string[]
  models: Row3d[]
}

const key = ['admin', 'models', '3d']

/** Seconds as people say them: "12 s", "3 min". */
const howLong = (s: number) => (s < 90 ? `${s} s` : `${Math.round(s / 60)} min`)

/** Admin → Models → 3D models: the library the studio, the chat tool and /v1/3d/generations make models from, and which one is the default. */
export function Models3dCard({ adding, onAdded }: { adding?: Source3d | null; onAdded?: () => void } = {}) {
  const me = useOutletContext<Me>()
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const [dialog, setDialog] = useState<Row3d | 'add' | null>(null)
  const view = useQuery({ queryKey: key, queryFn: ({ signal }) => api<View3d>('/api/admin/models/3d', { signal }) })
  const changed = () => queryClient.invalidateQueries({ queryKey: key })
  const act = useMutation({
    mutationFn: ({ path, method }: { path: string; method: 'POST' | 'DELETE' }) => api<{ ok?: boolean; error?: string | null; seconds?: number; faces?: number | null }>(`/api/admin/models/3d/${path}`, { method }),
    onSuccess: (r, v) => {
      if (v.path.endsWith('/test')) {
        if (r.ok) toast.success('The test made a model', { description: `${r.faces?.toLocaleString() ?? '?'} faces in ${r.seconds} s.` })
        else toast.error('The test failed', { description: r.error ?? undefined })
      }
      void changed()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const close = () => {
    setDialog(null)
    onAdded?.()
  }
  if (!view.data) return null
  const { studio, engines, folders, models, freeMb } = view.data
  const mayAdd = holds(me, 'models.add')
  const mayEdit = holds(me, 'models.edit')
  const mayDelete = holds(me, 'models.delete')
  return (
    <Card className="mb-6">
      <CardHeader>
        <CardTitle className="flex items-center gap-2 text-base">
          <Box className="size-4" aria-hidden="true" /> 3D models
        </CardTitle>
        <CardDescription>
          The models the studio, the chat’s 3D tool and <code>/v1/3d/generations</code> make 3D models with. The default one is used when none is named. The studio server loads the one asked for and gives the GPU back after
          {freeMb !== null && ` (${freeMb.toLocaleString()} MB free on it now)`}.
        </CardDescription>
        {mayAdd && (
          <div className="mt-2">
            <Button size="sm" onClick={() => setDialog('add')}>
              <Plus /> Add a 3D model
            </Button>
          </div>
        )}
      </CardHeader>
      <CardContent>
        {studio !== 'running' && (
          <Alert variant="warning" className="mb-3">
            {studio === 'off' ? 'The studio module is off: 3D models cannot be made here.' : 'The studio server does not answer now.'}
          </Alert>
        )}
        {models.length === 0 && <p className="text-sm text-muted-foreground">No 3D model: nothing can make one until you add one.</p>}
        <ul className="grid gap-2" aria-label="3D models">
          {models.map((m) => (
            <li key={m.name} className="grid gap-1 rounded-md border p-3 text-sm">
              <div className="flex flex-wrap items-center gap-2">
                <strong className="[overflow-wrap:anywhere]">{m.name}</strong>
                {m.isDefault && <Badge>Default</Badge>}
                <Badge variant="outline">{m.engineTitle}</Badge>
                {m.refines && <Badge variant="outline">Refines models</Badge>}
                {m.colour && <Badge variant="outline">Colour</Badge>}
                {m.missing.length > 0 && <Badge variant="warning">Files missing</Badge>}
                <span className="ml-auto flex flex-wrap gap-1">
                  {mayEdit && (
                    <Button size="sm" variant="outline" loading={act.isPending && act.variables?.path === `${m.name}/test`} disabled={studio !== 'running' || m.missing.length > 0} onClick={() => act.mutate({ path: `${m.name}/test`, method: 'POST' })} title="Makes a small model from a test picture: the chat model leaves the GPU for it">
                      <FlaskConical /> Test
                    </Button>
                  )}
                  {mayEdit && !m.isDefault && !m.refines && (
                    <Button size="sm" variant="outline" onClick={() => act.mutate({ path: `${m.name}/default`, method: 'POST' })} aria-label={`Make ${m.name} the default`}>
                      <Star /> Make default
                    </Button>
                  )}
                  {mayEdit && (
                    <Button size="sm" variant="ghost" onClick={() => setDialog(m)} aria-label={`Edit ${m.name}`}>
                      <Pencil />
                    </Button>
                  )}
                  {mayDelete && (
                    <Button
                      size="sm"
                      variant="ghost"
                      className="text-destructive-ink"
                      aria-label={`Remove ${m.name}`}
                      onClick={async () => {
                        if (await confirm({ title: `Remove ${m.name}?`, description: 'Its files stay in the model library. Models already made keep their name.', confirm: 'Remove', destructive: true })) act.mutate({ path: m.name, method: 'DELETE' })
                      }}
                    >
                      <Trash2 />
                    </Button>
                  )}
                </span>
              </div>
              <p className="text-muted-foreground [overflow-wrap:anywhere]">
                <code>{m.folder}</code> · about {m.gpuMb.amount.toLocaleString()} MB of GPU memory · about {howLong(m.seconds.amount)} · ${m.unitPrice.amount} a model{m.unitPrice.own ? '' : ' (Settings → Prices)'}
              </p>
              {m.note && <p className="[overflow-wrap:anywhere]">{m.note}</p>}
              {m.missing.length > 0 && <p className="text-muted-foreground [overflow-wrap:anywhere]">Not in the library yet: {m.missing.join(', ')}. It cannot run until they are.</p>}
              {m.test && (
                <p className={m.test.error ? 'text-destructive-ink' : 'text-muted-foreground'}>
                  Tested {new Date(m.test.at).toLocaleString()}: {m.test.error ?? `${m.test.faces?.toLocaleString() ?? '?'} faces in ${m.test.seconds} s`}
                </p>
              )}
            </li>
          ))}
        </ul>
      </CardContent>
      <Dialog open={dialog !== null || !!adding} onOpenChange={(o) => !o && close()}>
        <DialogContent className="grid-cols-[minmax(0,1fr)] sm:max-w-xl">
          {(dialog !== null || adding) && (
            <Form3d
              key={adding ? adding.folder : dialog === 'add' || dialog === null ? 'add' : dialog.name}
              saved={adding || dialog === 'add' ? null : dialog}
              from={adding ?? null}
              engines={engines}
              folders={folders}
              onClose={close}
              onSaved={changed}
            />
          )}
        </DialogContent>
      </Dialog>
    </Card>
  )
}

/** The same form inside Add a model, which has its own title. */
export function Add3dModel({ onClose, refines = false }: { onClose: () => void; /** A refiner, not a model that makes one from a picture. */ refines?: boolean }) {
  const queryClient = useQueryClient()
  const view = useQuery({ queryKey: key, queryFn: ({ signal }) => api<View3d>('/api/admin/models/3d', { signal }) })
  if (view.error) return <Alert variant="destructive">{errorMessage(view.error)}</Alert>
  if (!view.data) return <p className="text-sm text-muted-foreground">Reading the library…</p>
  return <Form3d saved={null} from={null} engines={view.data.engines.filter((e) => !!e.refines === refines)} folders={view.data.folders} bare onClose={onClose} onSaved={() => queryClient.invalidateQueries({ queryKey: key })} />
}

function Form3d({ saved, from, engines, folders, bare, onClose, onSaved }: { saved: Row3d | null; from: Source3d | null; engines: View3d['engines']; folders: string[]; bare?: boolean; onClose: () => void; onSaved: () => void }) {
  const [name, setName] = useState(saved?.name ?? from?.name ?? '')
  const [engine, setEngine] = useState(saved?.engine ?? from?.engine ?? engines.find((e) => e.available)?.id ?? '')
  const [folder, setFolder] = useState(saved?.folder ?? from?.folder ?? '')
  const [gpuMb, setGpuMb] = useState(saved?.gpuMb.own ? String(saved.gpuMb.amount) : '')
  const [seconds, setSeconds] = useState(saved?.seconds.own ? String(saved.seconds.amount) : '')
  const [price, setPrice] = useState(saved?.unitPrice.own ? String(saved.unitPrice.amount) : '')
  const [note, setNote] = useState(saved?.note ?? '')
  const chosen = engines.find((e) => e.id === engine)
  const save = useMutation({
    mutationFn: () => {
      const body: Record<string, unknown> = { engine, folder: folder.trim(), note: note.trim() }
      const clear: string[] = []
      for (const [field, v] of [['gpuMb', gpuMb], ['seconds', seconds], ['unitPrice', price]] as const) {
        if (v.trim() === '') clear.push(field)
        else body[field] = Number(v)
      }
      if (!note.trim()) clear.push('note')
      return saved ? api<{ warning?: string | null }>(`/api/admin/models/3d/${saved.name}`, { method: 'PATCH', body: { ...body, clear } }) : api<{ warning?: string | null }>('/api/admin/models/3d', { body: { ...body, name: name.trim() } })
    },
    onSuccess: (r) => {
      if (r.warning) toast.warning(r.warning)
      onSaved()
      onClose()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  return (
    <form
      className="grid gap-4"
      onSubmit={(e) => {
        e.preventDefault()
        save.mutate()
      }}
    >
      {!bare && (
        <DialogHeader>
          <DialogTitle>{saved ? `Edit ${saved.name}` : 'Add a 3D model'}</DialogTitle>
          <DialogDescription>A 3D model is an engine of the studio server and a folder of its files in the model library.</DialogDescription>
        </DialogHeader>
      )}
      {!saved && (
        <Field label="Name" hint={chosen?.refines ? 'What the gallery and the Media Builder Graph call it.' : 'What the chat, the studio and /v1/models call it.'}>
          <Input value={name} onChange={(e) => setName(e.target.value)} maxLength={100} required />
        </Field>
      )}
      <Field label="Engine" hint={chosen ? `Needs ${chosen.files.join(', ')} in its folder. About ${chosen.gpuMb.toLocaleString()} MB of GPU memory and ${howLong(chosen.seconds)}${chosen.colour ? ', with the picture’s colours' : chosen.refines ? '; it works on a 3D model already made' : ''}.` : undefined}>
        <Select value={engine} onValueChange={(v) => v && setEngine(v)}>
          <SelectTrigger aria-label="Engine">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {engines.map((e) => (
              <SelectItem key={e.id} value={e.id} disabled={!e.available}>
                {e.title}
                {e.available ? '' : ' (the studio’s image has no code for it yet)'}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </Field>
      <Field label="Folder in the library" hint="Under studio/ in the model library. Find on Hugging Face (above) puts a 3D model there with all its files.">
        <Input value={folder} onChange={(e) => setFolder(e.target.value)} list="folders-3d" placeholder="studio/my-model" required />
        <datalist id="folders-3d">
          {folders.map((f) => (
            <option key={f} value={f}>{f}</option>
          ))}
        </datalist>
      </Field>
      <div className="grid gap-3 sm:grid-cols-3">
        <Field label="GPU memory (MB)" hint="Empty: its engine’s usual.">
          <Input type="number" min={256} value={gpuMb} onChange={(e) => setGpuMb(e.target.value)} />
        </Field>
        <Field label="Seconds" hint="Empty: its engine’s usual.">
          <Input type="number" min={1} value={seconds} onChange={(e) => setSeconds(e.target.value)} />
        </Field>
        <Field label="Price a model ($)" hint="Empty: Settings → Prices.">
          <Input type="number" min={0} step="any" value={price} onChange={(e) => setPrice(e.target.value)} />
        </Field>
      </div>
      <Field label="Note">
        <Input value={note} onChange={(e) => setNote(e.target.value)} maxLength={500} />
      </Field>
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onClose}>
          Cancel
        </Button>
        <Button type="submit" loading={save.isPending} disabled={!engine || !folder.trim() || (!saved && !name.trim())}>
          {saved ? 'Save' : bare ? 'Add model' : 'Add'}
        </Button>
      </DialogFooter>
    </form>
  )
}
