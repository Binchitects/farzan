// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { Search } from 'lucide-react'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { DialogFooter } from '@/components/ui/dialog'
import { formatValue } from '@/lib/format'
import type { LibraryRow } from './media-model-form'
import type { LibraryFile } from './model-profile'
import { Add3dModel } from './models-3d'

/** A type of model that is not added with a file and a server of its own: what it is for here, and what of it the library has. */
interface ModelType {
  id: string
  name: string
  /** How it is used here once its file is in the library, or that nothing here runs it. */
  use: string
  /** The type Find on Hugging Face opens at (HfKinds.cs). */
  find: string
  /** Nothing here runs it yet: said as a warning, and still downloadable. */
  unused?: boolean
  /** A 3D model's form, for one that makes them or one that refines them; undefined: there is nothing to fill in. */
  form?: 'make' | 'refine'
  /** What of the library is of this type; undefined: it is not told apart there. */
  has?: (file: { path: string; role?: string; kind?: string }) => boolean
}

const encoders = ['t5xxl', 'clip_l', 'clip_g', 'clip_vision', 'llm']

/** Every type beside the chat, picture, video and speech models, in the order the dialog lists them. */
export const otherTypes: ModelType[] = [
  { id: 'model_3d', name: 'A 3D model', use: 'The studio makes 3D models with it.', find: 'make3d', form: 'make' },
  { id: 'refine_3d', name: 'A 3D refiner', use: 'The studio makes a 3D model’s shape finer with it. It runs DetailGen3D; the files of another refiner, or of one that paints, can only be kept in the library.', find: 'refine3d', form: 'refine' },
  {
    id: 'lora', name: 'A LoRA', find: 'lora', has: (f) => f.path.startsWith('image/loras/') || f.kind === 'adapter',
    use: 'It needs no adding: once downloaded as a LoRA it is in image/loras, and the Media Builder Graph offers it to the picture models it was made for.',
  },
  {
    id: 'upscaler', name: 'An upscaler', find: 'upscaler', has: (f) => f.path.startsWith('image/upscale/'),
    use: 'It needs no adding: once downloaded as an upscaler it is in image/upscale, and Enlarge offers it. The picture server reads the ESRGAN family.',
  },
  {
    id: 'encoder', name: 'A text encoder', find: 'encoder', has: (f) => f.kind === 'encoder' || (!!f.role && encoders.includes(f.role)),
    use: 'It is part of a picture or video model: add that model, and choose this file as its text encoder.',
  },
  {
    id: 'vae', name: 'A decoder (VAE)', find: 'vae', has: (f) => f.role === 'vae' || f.role === 'taesd',
    use: 'It is part of a picture or video model: add that model, and choose this file as its decoder.',
  },
  {
    id: 'embedding', name: 'An embedding model', find: 'embedding', has: (f) => f.kind === 'embedding',
    use: 'Memory, knowledge and search read with it. The stack’s own embeddings server runs nomic-embed-text; to use another, name a server that runs it in Settings → Knowledge (Embeddings server and Embedding model). What was read before is then embedded again.',
  },
  {
    id: 'rerank', name: 'A reranker', find: 'rerank', has: (f) => f.kind === 'reranker',
    use: 'It puts the passages a search found in order. The stack’s own rerank server runs bge-reranker-v2-m3; to use another, name a server that runs it in Settings → Knowledge (Reranker and Reranking model).',
  },
  { id: 'controlnet', name: 'A ControlNet', find: 'controlnet', unused: true, use: 'The picture server does not load ControlNets here. Its files can be kept in the library.' },
  { id: 'cutout', name: 'A cut-out or segmentation model', find: 'cutout', unused: true, use: 'The studio cuts out with BiRefNet and finds things with CLIPSeg, its own models. Another one’s files can be kept in the library.' },
  { id: 'music', name: 'A music model', find: 'music', unused: true, use: 'The studio makes music with ACE-Step, its own model. Another one’s files can be kept in the library.' },
]

export const typeOf = (id: string) => otherTypes.find((t) => t.id === id)

/** In place of a form, for a type of {@link otherTypes}: a 3D model's own form, or what the type is for, what of it the library has, and where to find more. */
export function ModelTypeSection({
  type,
  library,
  mediaFiles,
  pending,
  onFind,
  onClose,
}: {
  type: ModelType
  library: LibraryFile[]
  mediaFiles: LibraryRow[]
  pending: boolean
  onFind?: (type: string) => void
  onClose: () => void
}) {
  const find = onFind && (
    <Button type="button" variant={type.form ? 'outline' : 'default'} onClick={() => onFind(type.find)}>
      <Search /> Find one on Hugging Face
    </Button>
  )
  if (type.form) {
    return (
      <div className="grid min-w-0 gap-4">
        <p className="text-sm text-muted-foreground">{type.use} Its files are not in the library yet? Find it first: it is downloaded with everything it needs.</p>
        {find && <div>{find}</div>}
        <Add3dModel key={type.id} refines={type.form === 'refine'} onClose={onClose} />
      </div>
    )
  }
  const roles = new Map(mediaFiles.map((f) => [f.path, f]))
  const all = [
    ...library.map((f) => ({ path: f.path, size: f.size, usedBy: f.usedBy, kind: f.profile.kind as string, role: roles.get(f.path)?.role })),
    ...mediaFiles.filter((f) => !library.some((l) => l.path === f.path)).map((f) => ({ path: f.path, size: f.size, usedBy: f.usedBy, kind: undefined, role: f.role })),
  ]
  // A chat model whose name says an encoder's is a chat model: only what is not one is listed as a part.
  const there = type.has ? all.filter((f) => f.kind !== 'language' && type.has!(f)) : []
  return (
    <div className="grid min-w-0 gap-4">
      <Alert variant={type.unused ? 'warning' : 'info'} title={type.unused ? 'Nothing here runs it yet' : 'How it is used'}>
        {type.use}
      </Alert>
      {type.has && (
        <section aria-label="In the library" className="grid min-w-0 gap-1.5">
          <h3 className="text-sm font-medium">In the library</h3>
          {pending ? (
            <p className="text-sm text-muted-foreground">Reading the library…</p>
          ) : there.length === 0 ? (
            <p className="text-sm text-muted-foreground">None yet.</p>
          ) : (
            <ul className="grid max-h-64 gap-1 overflow-y-auto">
              {there.map((f) => (
                <li key={f.path} className="rounded-md border px-3 py-2 text-sm">
                  <span className="font-mono text-xs [overflow-wrap:anywhere]">{f.path}</span>
                  <span className="block text-xs text-muted-foreground">
                    {formatValue(f.size, 'bytes')}
                    {f.usedBy.length > 0 && ` · used by ${f.usedBy.join(', ')}`}
                  </span>
                </li>
              ))}
            </ul>
          )}
        </section>
      )}
      <DialogFooter>
        <Button type="button" variant="outline" onClick={onClose}>
          Close
        </Button>
        {find}
      </DialogFooter>
    </div>
  )
}
