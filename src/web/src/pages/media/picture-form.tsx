// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQueryClient } from '@tanstack/react-query'
import { Sparkles, Upload } from 'lucide-react'
import { useRef, useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Textarea } from '@/components/ui/input'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { uploadFile } from '../chat/api'
import { Chips, FineTune, SeedField, useStart, withWords } from './controls'
import { addUpload, type MediaConfig } from './media-api'

const shapes = [
  { value: 'square', label: 'Square 1:1', width: 1024, height: 1024 },
  { value: 'wide', label: 'Wide 16:9', width: 1024, height: 576 },
  { value: 'cinema', label: 'Cinema 21:9', width: 1024, height: 448 },
  { value: 'photo', label: 'Photo 4:3', width: 1024, height: 768 },
  { value: 'portrait', label: 'Portrait 3:4', width: 768, height: 1024 },
  { value: 'tall', label: 'Tall 9:16', width: 576, height: 1024 },
]

const choose = (label: string, ...options: [string, string][]) => ({ label, options: options.map(([value, name]) => ({ value, label: name })) })

const style = choose('Style', ['any', 'As described'], ['photograph, natural detail', 'Photo'], ['editorial illustration', 'Illustration'], ['oil painting', 'Oil'], ['watercolour', 'Watercolour'],
  ['anime', 'Anime'], ['3D render', '3D render'], ['clean line art', 'Line art'], ['pixel art', 'Pixel art'])
const light = choose('Light', ['any', 'As described'], ['golden hour', 'Golden hour'], ['soft studio light', 'Studio'], ['dramatic shadows', 'Dramatic'], ['overcast daylight', 'Overcast'], ['neon at night', 'Neon'])
const view = choose('View', ['any', 'As described'], ['close-up', 'Close-up'], ['wide shot', 'Wide shot'], ['seen from above', 'From above'], ['isometric view', 'Isometric'], ['shallow depth of field', 'Soft background'])

/** Words to a picture: its look, its shape and how many. */
export function PictureForm({ config }: { config: MediaConfig }) {
  const [prompt, setPrompt] = useState('')
  const [medium, setMedium] = useState('any')
  const [lit, setLit] = useState('any')
  const [seen, setSeen] = useState('any')
  const [shape, setShape] = useState('square')
  const [count, setCount] = useState('1')
  const [detail, setDetail] = useState('normal')
  const [seed, setSeed] = useState('')
  const [negative, setNegative] = useState('')
  const start = useStart(() => setPrompt(''))
  const queryClient = useQueryClient()
  const file = useRef<HTMLInputElement | null>(null)
  const [uploading, setUploading] = useState(false)
  const size = shapes.find((s) => s.value === shape)!
  return (
    <form
      className="grid gap-4"
      onSubmit={(e) => {
        e.preventDefault()
        start.mutate({
          action: 'make', prompt: withWords(prompt, medium, lit, seen), count: Number(count), width: size.width, height: size.height,
          ...(config.detailPicture && detail !== 'normal' ? { detail: detail as 'draft' | 'fine' } : {}),
          ...(seed ? { seed: Number(seed) } : {}),
          ...(config.avoidPicture && negative.trim() ? { negative: negative.trim() } : {}),
        })
      }}
    >
      <Field label="Describe a picture">
        <Textarea
          rows={5}
          maxLength={1800}
          value={prompt}
          onChange={(e) => setPrompt(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter' && !e.shiftKey && prompt.trim()) {
              e.preventDefault()
              e.currentTarget.form?.requestSubmit()
            }
          }}
          placeholder="A lighthouse on a cliff at dusk, warm light in the windows, waves below"
        />
      </Field>
      <Chips {...style} value={medium} onChange={setMedium} />
      <Chips label="Shape" value={shape} onChange={setShape} options={shapes} />
      <Chips label="How many" value={count} onChange={setCount} options={[{ value: '1', label: 'One' }, { value: '2', label: 'Two' }, { value: '4', label: 'Four' }]} />
      <FineTune>
        <Chips {...light} value={lit} onChange={setLit} />
        <Chips {...view} value={seen} onChange={setSeen} />
        {config.detailPicture && (
          <Chips label="Detail" value={detail} onChange={setDetail} options={[{ value: 'draft', label: 'Draft, quicker' }, { value: 'normal', label: 'Normal' }, { value: 'fine', label: 'Fine, slower' }]} />
        )}
        <SeedField value={seed} onChange={setSeed} />
        {config.avoidPicture && (
          <Field label="Leave out" hint="What should not be in it.">
            <Textarea rows={2} maxLength={1000} value={negative} onChange={(e) => setNegative(e.target.value)} placeholder="text, watermark, people" />
          </Field>
        )}
      </FineTune>
      <Button type="submit" size="lg" loading={start.isPending} disabled={!prompt.trim() || !config.picture}>
        <Sparkles /> Make it
      </Button>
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
        <Upload /> Upload a picture to change
      </Button>
      {!config.picture && <Alert>There is no picture model here you may use: an admin adds one under Admin → Models (the imagegen module runs it).</Alert>}
    </form>
  )
}
