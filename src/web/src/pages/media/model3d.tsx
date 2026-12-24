// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Box } from 'lucide-react'
import { useState } from 'react'
import { Segmented } from '@/components/app/segmented'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Textarea } from '@/components/ui/input'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { mediaJobsQuery, startJob, type MediaConfig, type MediaItem } from './media-api'
import { GalleryPick } from './gallery-pick'
import { Chips, FineTune, SeedField, withWords } from './controls'

/** Which of the library's 3D models makes it (the default first): each says if it comes in colour and about how long it takes. */
function useModel(config: MediaConfig) {
  const models = config.models3d ?? []
  const [chosen, setChosen] = useState('')
  const name = models.some((m) => m.name === chosen) ? chosen : (models[0]?.name ?? '')
  const options = models.map((m) => ({ value: m.name, label: `${m.name}${m.colour ? ' · colour' : ''}${m.seconds ? ` · ~${m.seconds < 90 ? `${m.seconds} s` : `${Math.round(m.seconds / 60)} min`}` : ''}` }))
  return {
    model: name,
    pick: options.length > 1 ? <Segmented label="Which model" value={name} onChange={setChosen} options={options} /> : null,
  }
}

function useMake(onStarted?: () => void) {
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

/** Words to a 3D model: the thing is drawn first, then shaped. */
export function Model3dForm({ config }: { config: MediaConfig }) {
  const [prompt, setPrompt] = useState('')
  const [look, setLook] = useState('any')
  const [faces, setFaces] = useState('normal')
  const [seed, setSeed] = useState('')
  const { model, pick } = useModel(config)
  const start = useMake(() => setPrompt(''))
  return (
    <form
      className="grid gap-4"
      onSubmit={(e) => {
        e.preventDefault()
        start.mutate({
          action: 'model3d', prompt: withWords(prompt, look), model,
          ...(faces !== 'normal' ? { faces: Number(faces) } : {}), ...(seed ? { seed: Number(seed) } : {}),
        })
      }}
    >
      <Field label="Describe one thing" hint="It is drawn on its own first, then made into a model: a few minutes. To start from a picture you have, open it in the gallery and choose 3D.">
        <Textarea rows={3} maxLength={1000} value={prompt} onChange={(e) => setPrompt(e.target.value)} placeholder="A chunky red coffee mug with a round handle" />
      </Field>
      <Chips label="Look" value={look} onChange={setLook} options={[{ value: 'any', label: 'As described' }, { value: 'realistic', label: 'Realistic' }, { value: 'a smooth toy figure', label: 'Toy' }, { value: 'low-poly, flat faces', label: 'Low-poly' }, { value: 'a clay sculpture', label: 'Clay' }]} />
      {pick}
      <FineTune>
        <Chips label="Faces" value={faces} onChange={setFaces} options={[{ value: '50000', label: 'Light, 50k' }, { value: 'normal', label: 'Normal, 200k' }, { value: '500000', label: 'Dense, 500k' }]} />
        <SeedField value={seed} onChange={setSeed} />
      </FineTune>
      <Button type="submit" size="lg" loading={start.isPending} disabled={!prompt.trim() || !config.picture}>
        <Box /> Make the model
      </Button>
      {!config.picture && <p className="text-sm text-muted-foreground">No picture model here to draw it: open an uploaded picture and choose 3D instead.</p>}
    </form>
  )
}

/** A picture's object as a 3D model. */
export function Model3dFromPicture({ config, sourceId }: { config: MediaConfig; sourceId: string }) {
  const { model, pick } = useModel(config)
  const start = useMake()
  return (
    <>
      <p className="text-sm text-muted-foreground">The thing in the picture, cut from its background and made into a 3D model (a GLB, and an STL to print). It works best with one object, seen whole.</p>
      {pick}
      <Button loading={start.isPending} onClick={() => start.mutate({ action: 'model3d', sourceId, model })}>
        <Box /> Make it 3D
      </Button>
    </>
  )
}

/** A 3D model's shape made finer, from the picture it was made of or another of it. */
export function RefineModel3d({ config, item }: { config: MediaConfig; item: MediaItem }) {
  const refiners = config.refiners3d ?? []
  const [chosen, setChosen] = useState('')
  const [other, setOther] = useState(false)
  const [picture, setPicture] = useState('')
  const [faces, setFaces] = useState('500000')
  const start = useMake()
  const model = refiners.find((r) => r.name === chosen) ?? refiners[0]
  if (!model) return null
  const minutes = Math.max(1, Math.round(model.seconds / 60))
  return (
    <section aria-label="Refine its shape" className="grid gap-3 rounded-lg border p-3">
      <div>
        <h3 className="text-sm font-medium">Refine its shape</h3>
        <p className="text-sm text-muted-foreground">
          Finer edges and surfaces, as the picture it was made of shows them; its size and colours stay. It does most for a coarse model; one already detailed may change in places. A new model is made beside this one, in about {minutes} min.
        </p>
      </div>
      {refiners.length > 1 && <Segmented label="With" value={model.name} onChange={setChosen} options={refiners.map((r) => ({ value: r.name, label: r.name }))} />}
      <Segmented label="From" value={other ? 'other' : 'own'} onChange={(v) => setOther(v === 'other')} options={[{ value: 'own', label: 'Its own picture' }, { value: 'other', label: 'Another picture' }]} />
      {other && (
        <Field label="Picture of it" hint="The same thing, seen whole from its front.">
          <GalleryPick type="picture" value={picture} onChange={setPicture} />
        </Field>
      )}
      <Chips label="Faces" value={faces} onChange={setFaces} options={[{ value: '200000', label: 'Normal, 200k' }, { value: '500000', label: 'Dense, 500k' }, { value: '1000000', label: 'Most, 1M' }]} />
      <Button loading={start.isPending} disabled={other && !picture} onClick={() => start.mutate({ action: 'refine3d', sourceId: item.id, model: model.name, faces: Number(faces), ...(other ? { more: [picture] } : {}) })}>
        <Box /> Refine it
      </Button>
    </section>
  )
}
