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

/** Fine in shape (TripoSG), or quick and in the picture's colours (TripoSR): what the studio server has. */
function useQuality(config: MediaConfig) {
  const options = [...(config.model3d ? [{ value: 'fine', label: 'Fine shape' }] : []), ...(config.quick3d ? [{ value: 'quick', label: 'Quick, in colour' }] : [])]
  const [quality, setQuality] = useState(options[0]?.value ?? 'fine')
  return {
    style: quality,
    pick: options.length > 1 ? <Segmented label="Which way" value={quality} onChange={setQuality} options={options} /> : null,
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
  const { style, pick } = useQuality(config)
  const start = useMake(() => setPrompt(''))
  return (
    <form
      className="grid gap-3"
      onSubmit={(e) => {
        e.preventDefault()
        start.mutate({ action: 'model3d', prompt: prompt.trim(), style })
      }}
    >
      <Field label="Describe one thing" hint="It is drawn on its own first, then made into a model: a few minutes. To start from a picture you have, open it below and choose 3D.">
        <Textarea rows={2} maxLength={1000} value={prompt} onChange={(e) => setPrompt(e.target.value)} placeholder="A chunky red coffee mug with a round handle" />
      </Field>
      <div className="flex flex-wrap items-center gap-2">
        {pick}
        <Button type="submit" className="ml-auto" loading={start.isPending} disabled={!prompt.trim() || !config.picture}>
          <Box /> Make the model
        </Button>
      </div>
      {!config.picture && <p className="text-sm text-muted-foreground">No picture model here to draw it: open an uploaded picture and choose 3D instead.</p>}
    </form>
  )
}

/** A picture's object as a 3D model. */
export function Model3dFromPicture({ config, sourceId }: { config: MediaConfig; sourceId: string }) {
  const { style, pick } = useQuality(config)
  const start = useMake()
  return (
    <>
      <p className="text-sm text-muted-foreground">The thing in the picture, cut from its background and made into a 3D model (a GLB, and an STL to print). It works best with one object, seen whole.</p>
      {pick}
      <Button loading={start.isPending} onClick={() => start.mutate({ action: 'model3d', sourceId, style })}>
        <Box /> Make it 3D
      </Button>
    </>
  )
}
