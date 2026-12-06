// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { ChevronLeft, ChevronRight, X } from 'lucide-react'
import { useCallback, useEffect, useState, type CSSProperties } from 'react'
import { createPortal } from 'react-dom'
import { Button } from '@/components/ui/button'
import { animationSteps, speedMilliseconds, transitionKeyframes, type DeckLook, type DeckTheme, type Slide } from './decks-api'
import { SlideView } from './slide-view'

/**
 * Presenting: one slide filling the screen (full screen when the browser allows it), the next on a click, →, Space or
 * Page Down, the one before on ← or Page Up; Escape ends it. Its notes stay off the screen.
 */
export function Present({ slides, theme, look, start, onClose }: { slides: Slide[]; theme?: DeckTheme | null; look?: DeckLook | null; start: number; onClose: (at: number) => void }) {
  const [place, setPlace] = useState({ at: start, step: 0 })
  const { at, step } = place
  const last = slides.length - 1
  // A click brings in the next of the slide's animation, then the next slide; going back undoes them the same way.
  const forward = useCallback(
    () => setPlace((p) => (p.step < animationSteps(slides[p.at]!) ? { at: p.at, step: p.step + 1 } : p.at < last ? { at: p.at + 1, step: 0 } : p)),
    [slides, last],
  )
  const back = useCallback(
    () => setPlace((p) => (p.step > 0 ? { at: p.at, step: p.step - 1 } : p.at > 0 ? { at: p.at - 1, step: animationSteps(slides[p.at - 1]!) } : p)),
    [slides],
  )
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (['ArrowRight', 'ArrowDown', 'PageDown', ' ', 'Enter'].includes(e.key)) forward()
      else if (['ArrowLeft', 'ArrowUp', 'PageUp', 'Backspace'].includes(e.key)) back()
      else if (e.key === 'Home') setPlace({ at: 0, step: 0 })
      else if (e.key === 'End') setPlace({ at: last, step: animationSteps(slides[last]!) })
      else if (e.key === 'Escape') onClose(at)
      else return
      e.preventDefault()
    }
    // Leaving full screen (Escape, the browser's own button) ends it too.
    const onScreen = () => !document.fullscreenElement && onClose(at)
    window.addEventListener('keydown', onKey)
    document.addEventListener('fullscreenchange', onScreen)
    return () => {
      window.removeEventListener('keydown', onKey)
      document.removeEventListener('fullscreenchange', onScreen)
    }
  }, [at, last, slides, onClose, forward, back])
  const slide = slides[at]
  if (!slide) return null
  // How this slide comes in: its own transition, else the deck's; none for the first.
  const transition = slide.transition ?? look?.transition ?? 'none'
  const come = (transition === 'none' ? undefined : { '--deck-come': transitionKeyframes[transition], '--deck-speed': `${speedMilliseconds[look?.speed ?? 'med']}ms` }) as CSSProperties | undefined
  return createPortal(
    <dialog open aria-modal="true" aria-label={`Presenting, slide ${at + 1} of ${slides.length}`} className="fixed inset-0 z-[100] m-0 flex h-full max-h-none w-full max-w-none items-center justify-center border-0 bg-black p-0">
      <button type="button" className="w-[min(100vw,calc(100dvh*16/9))] cursor-default outline-none" aria-label="Next slide" onClick={forward}>
        <div key={at} className={come ? 'deck-come' : undefined} style={come}>
          <SlideView slide={slide} theme={theme} look={look} number={at + 1} total={slides.length} reveal={step} />
        </div>
      </button>
      <div className="group absolute inset-x-0 bottom-0 flex h-16 items-center justify-center gap-2 opacity-0 transition-opacity hover:opacity-100 focus-within:opacity-100">
        <Button variant="secondary" size="icon-sm" aria-label="The slide before" onClick={back} disabled={at === 0 && step === 0}>
          <ChevronLeft />
        </Button>
        <span className="rounded bg-black/60 px-2 py-1 text-xs text-white tabular-nums">
          {at + 1} / {slides.length}
        </span>
        <Button variant="secondary" size="icon-sm" aria-label="The next slide" onClick={forward} disabled={at === last && step >= animationSteps(slide)}>
          <ChevronRight />
        </Button>
        <Button variant="secondary" size="icon-sm" aria-label="Stop presenting" onClick={() => onClose(at)}>
          <X />
        </Button>
      </div>
    </dialog>,
    document.body,
  )
}

/** Every slide a page of its own, printed (Save as PDF), as on the screen; gone after printing. */
export function DeckPrint({ slides, theme, look, onDone }: { slides: Slide[]; theme?: DeckTheme | null; look?: DeckLook | null; onDone: () => void }) {
  useEffect(() => {
    // A moment for the pictures and charts to draw.
    const timer = window.setTimeout(() => window.print(), 600)
    window.addEventListener('afterprint', onDone)
    return () => {
      window.clearTimeout(timer)
      window.removeEventListener('afterprint', onDone)
    }
  }, [onDone])
  return createPortal(
    <div className="deck-print" aria-hidden="true">
      <style>{'@page { size: 13.333in 7.5in; margin: 0; }'}</style>
      {slides.map((s, i) => (
        <div key={i} className="deck-page">
          <SlideView slide={s} theme={theme} look={look} number={i + 1} total={slides.length} />
        </div>
      ))}
    </div>,
    document.body,
  )
}
