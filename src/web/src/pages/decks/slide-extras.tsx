// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { Plus, Trash2 } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import {
  animationLabels, mostShapes, shapeLabels, themeColors, transitionLabels, type Animation, type ShapeKind, type SlideShape, type Transition,
} from './decks-api'

/** The deck's own transition, in the select's value ('' cannot be one). */
export const deckOwn = 'deck'

const number = (v: string, fallback: number) => (v.trim() === '' || Number.isNaN(Number(v)) ? fallback : Number(v))

/** A slide's shapes, animation and transition, by hand: each shape's kind, place (percent of the slide), colours, words and turn. */
export function SlideExtras({
  shapes, onShapes, animation, onAnimation, build, onBuild, transition, onTransition,
}: {
  shapes: SlideShape[]
  onShapes: (s: SlideShape[]) => void
  animation: Animation
  onAnimation: (a: Animation) => void
  build: 'together' | 'items'
  onBuild: (b: 'together' | 'items') => void
  transition: Transition | typeof deckOwn
  onTransition: (t: Transition | typeof deckOwn) => void
}) {
  const change = (i: number, patch: Partial<SlideShape>) => onShapes(shapes.map((s, j) => (j === i ? { ...s, ...patch } : s)))
  return (
    <>
      <fieldset className="grid gap-3 rounded-xl border bg-card p-3">
        <legend className="px-1 text-sm font-medium">Shapes</legend>
        <p className="text-xs text-muted-foreground">
          Shapes of your own over the slide. Place and size are in percent of the slide; a colour is one of the look’s (accent1 to accent6, tx1, tx2, bg1, bg2) or #RRGGBB.
        </p>
        <datalist id="deck-colours">
          {themeColors.map((c) => (
            <option key={c} value={c} />
          ))}
          <option value="none" />
        </datalist>
        {shapes.map((s, i) => (
          <div key={i} className="grid gap-2 rounded-md border p-2" role="group" aria-label={`Shape ${i + 1}`}>
            <div className="grid gap-2 sm:grid-cols-[1fr_auto]">
              <Select value={s.kind} onValueChange={(v) => change(i, { kind: v as ShapeKind })}>
                <SelectTrigger aria-label={`Shape ${i + 1} kind`}>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  {(Object.keys(shapeLabels) as ShapeKind[]).map((k) => (
                    <SelectItem key={k} value={k}>
                      {shapeLabels[k]}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
              <Button type="button" variant="ghost" size="icon" aria-label={`Remove shape ${i + 1}`} onClick={() => onShapes(shapes.filter((_, j) => j !== i))}>
                <Trash2 />
              </Button>
            </div>
            <div className="grid grid-cols-5 gap-2">
              {(['x', 'y', 'w', 'h'] as const).map((k) => (
                <Field key={k} label={{ x: 'Left', y: 'Top', w: 'Width', h: 'Height' }[k]}>
                  <Input inputMode="decimal" value={s[k]} onChange={(e) => change(i, { [k]: number(e.target.value, 0) })} />
                </Field>
              ))}
              <Field label="Turn">
                <Input inputMode="numeric" value={s.rotation ?? 0} onChange={(e) => change(i, { rotation: number(e.target.value, 0) })} />
              </Field>
            </div>
            <div className="grid gap-2 sm:grid-cols-2">
              <Field label="Fill">
                <Input list="deck-colours" value={s.fill ?? ''} onChange={(e) => change(i, { fill: e.target.value || null })} placeholder="accent1" />
              </Field>
              <Field label="Outline">
                <Input list="deck-colours" value={s.line ?? ''} onChange={(e) => change(i, { line: e.target.value || null })} placeholder="none" />
              </Field>
            </div>
            {s.kind !== 'line' && (
              <Field label="Words in it">
                <Input value={s.text ?? ''} maxLength={300} onChange={(e) => change(i, { text: e.target.value || null })} />
              </Field>
            )}
          </div>
        ))}
        <Button
          type="button"
          variant="outline"
          size="sm"
          className="justify-self-start"
          disabled={shapes.length >= mostShapes}
          onClick={() => onShapes([...shapes, { kind: 'rect', x: 10 + 4 * shapes.length, y: 30 + 4 * shapes.length, w: 20, h: 15, fill: 'accent1', text: null, rotation: 0 }])}
        >
          <Plus /> Add a shape
        </Button>
      </fieldset>
      <div className="grid gap-4 sm:grid-cols-3">
        <Field label="Comes in with">
          <Select value={animation} onValueChange={(v) => onAnimation(v as Animation)}>
            <SelectTrigger>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {(Object.keys(animationLabels) as Animation[]).map((a) => (
                <SelectItem key={a} value={a}>
                  {animationLabels[a]}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>
        <Field label="On a click">
          <Select value={build} onValueChange={(v) => onBuild(v as 'together' | 'items')} disabled={animation === 'none'}>
            <SelectTrigger>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value="together">All at once</SelectItem>
              <SelectItem value="items">One point or shape at a time</SelectItem>
            </SelectContent>
          </Select>
        </Field>
        <Field label="This slide comes in">
          <Select value={transition} onValueChange={(v) => onTransition(v as Transition | typeof deckOwn)}>
            <SelectTrigger>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value={deckOwn}>As the deck’s</SelectItem>
              {(Object.keys(transitionLabels) as Transition[]).map((t) => (
                <SelectItem key={t} value={t}>
                  {transitionLabels[t]}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </Field>
      </div>
    </>
  )
}
