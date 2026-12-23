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
import { mediaJobsQuery, startJob, type MediaConfig } from './media-api'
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
