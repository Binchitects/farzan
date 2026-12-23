// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery } from '@tanstack/react-query'
import { Film } from 'lucide-react'
import { useState } from 'react'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Textarea } from '@/components/ui/input'
import { cn } from '@/lib/utils'
import { Chips, FineTune, SeedField, useStart, withWords } from './controls'
import { contentUrl, fit, mediaItemsQuery, thumbUrl, type MediaConfig } from './media-api'

/** A short clip that starts from a picture of the person's: what happens, what the camera does, how long. */
export function ClipForm({ config }: { config: MediaConfig }) {
  const pictures = useInfiniteQuery(mediaItemsQuery('picture'))
  const [source, setSource] = useState('')
  const [motion, setMotion] = useState('')
  const [camera, setCamera] = useState('any')
  const [seconds, setSeconds] = useState('3')
  const [detail, setDetail] = useState('normal')
  const [seed, setSeed] = useState('')
  const [negative, setNegative] = useState('')
  const start = useStart(() => setMotion(''))
  const list = pictures.data?.pages.flatMap((p) => p.items).slice(0, 18) ?? []
  const chosen = list.find((i) => i.id === source)
  const said = withWords(motion, camera)
  const longest = config.videoSeconds || 5
  const lengths = [...new Set([2, 3, 5, 8, 10, longest].filter((s) => s <= longest))].sort((a, b) => a - b)
  return (
    <form
      className="grid gap-4"
      onSubmit={(e) => {
        e.preventDefault()
        if (!chosen) return
        const size = fit(chosen.width ?? 1024, chosen.height ?? 1024)
        start.mutate({
          action: 'move', sourceId: chosen.id, width: size.width, height: size.height, prompt: said.replace(/^, /, '') || undefined, seconds: Number(seconds),
          ...(detail !== 'normal' ? { detail: detail as 'draft' | 'fine' } : {}),
          ...(seed ? { seed: Number(seed) } : {}),
          ...(negative.trim() ? { negative: negative.trim() } : {}),
        })
      }}
    >
      <div className="grid gap-1.5">
        <span className="text-sm font-medium">Start from a picture</span>
        {list.length === 0 ? (
          <p className="text-sm text-muted-foreground">No pictures yet: make or upload one under Picture first.</p>
        ) : (
          <div role="radiogroup" aria-label="Start from a picture" className="grid max-h-44 grid-cols-4 gap-1.5 overflow-y-auto p-0.5">
            {list.map((i) => (
              <button
                key={i.id}
                type="button"
                role="radio"
                aria-checked={source === i.id}
                aria-label={i.prompt ?? i.fileName}
                onClick={() => setSource(i.id)}
                className={cn('aspect-square overflow-hidden rounded-lg bg-muted outline-none focus-visible:ring-[3px] focus-visible:ring-ring', source === i.id && 'ring-[3px] ring-primary')}
              >
                <img src={i.thumb ? thumbUrl(i) : contentUrl(i)} alt="" className="size-full object-cover" />
              </button>
            ))}
          </div>
        )}
      </div>
      <Field label="What happens" hint={`A short clip from ${config.video}; it takes a few minutes.`}>
        <Textarea rows={3} maxLength={1800} value={motion} onChange={(e) => setMotion(e.target.value)} placeholder="The fox turns its head and the snow starts to fall" />
      </Field>
      <Chips label="Camera" value={camera} onChange={setCamera} options={[{ value: 'any', label: 'As described' }, { value: 'the camera still', label: 'Still' }, { value: 'slow push in', label: 'Push in' }, { value: 'slow pan to the right', label: 'Pan' }, { value: 'the camera orbits around it', label: 'Orbit' }, { value: 'handheld camera', label: 'Handheld' }]} />
      <Chips label="How long" value={seconds} onChange={setSeconds} options={lengths.map((s) => ({ value: String(s), label: `${s} s` }))} />
      <FineTune>
        <Chips label="Detail" value={detail} onChange={setDetail} options={[{ value: 'draft', label: 'Draft, quicker' }, { value: 'normal', label: 'Normal' }, { value: 'fine', label: 'Fine, slower' }]} />
        <SeedField value={seed} onChange={setSeed} />
        <Field label="Leave out" hint="What should not show.">
          <Textarea rows={2} maxLength={1000} value={negative} onChange={(e) => setNegative(e.target.value)} placeholder="shaking, flicker, extra limbs" />
        </Field>
      </FineTune>
      <Button type="submit" size="lg" loading={start.isPending} disabled={!chosen}>
        <Film /> Make the clip
      </Button>
    </form>
  )
}
