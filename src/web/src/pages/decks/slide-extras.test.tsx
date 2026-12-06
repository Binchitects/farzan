// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { animationSteps, type Slide } from './decks-api'
import { Present } from './present'
import { SlideView } from './slide-view'

const slide = (extra: Partial<Slide> = {}): Slide => ({
  layout: 'bullets', title: 'Plan', bullets: ['One', 'Two'],
  shapes: [{ kind: 'star', x: 70, y: 8, w: 20, h: 20, fill: 'accent2', text: 'New', rotation: 15 }, { kind: 'line', x: 10, y: 90, w: 30, h: 0, line: 'tx2' }],
  ...extra,
})

describe('shapes, animation and transitions', () => {
  it('draws a slide’s shapes where they are placed, turned, with their words', () => {
    const { container } = render(<SlideView slide={slide()} />)
    const star = container.querySelector('[data-shape="star"]') as HTMLElement
    expect(star.style.left).toBe('70%')
    expect(star.style.width).toBe('20%')
    expect(star.style.transform).toBe('rotate(15deg)')
    expect(star).toHaveTextContent('New')
    expect(container.querySelector('[data-shape="line"] line')).not.toBeNull()
  })

  it('counts the clicks of an animation: one all at once, else a point or a shape each', () => {
    expect(animationSteps(slide())).toBe(0)
    expect(animationSteps(slide({ animation: 'fly' }))).toBe(1)
    expect(animationSteps(slide({ animation: 'fly', build: 'items' }))).toBe(4)
  })

  it('hides what has not come in, and brings in what the last click did', () => {
    const { container, rerender } = render(<SlideView slide={slide({ animation: 'fade', build: 'items' })} reveal={1} />)
    const points = () => [...container.querySelectorAll('li')]
    expect(points()[0]!.style.visibility).toBe('')
    expect(points()[0]!.className).toContain('deck-in-fade')
    expect(points()[1]!.style.visibility).toBe('hidden')
    expect((container.querySelector('[data-shape="star"]') as HTMLElement).style.visibility).toBe('hidden')
    rerender(<SlideView slide={slide({ animation: 'fade', build: 'items' })} reveal={4} />)
    expect(points().every((li) => li.style.visibility === '')).toBe(true)
    expect((container.querySelector('[data-shape="star"]') as HTMLElement).style.visibility).toBe('')
  })

  it('presents a click at a time: each point comes in, then the next slide, with its transition', async () => {
    const slides = [slide({ animation: 'fly', build: 'items', shapes: null }), { layout: 'section', title: 'Next', transition: 'zoom' } as Slide]
    const { container } = render(<Present slides={slides} look={{ design: 'arena', numbers: true, transition: 'fade', speed: 'fast' }} start={0} onClose={vi.fn()} />)
    const next = screen.getByRole('button', { name: 'Next slide' })
    expect(container.ownerDocument.querySelectorAll('li')[0]!.style.visibility).toBe('hidden')
    await userEvent.click(next)
    expect(container.ownerDocument.querySelectorAll('li')[0]!.style.visibility).toBe('')
    expect(container.ownerDocument.querySelectorAll('li')[1]!.style.visibility).toBe('hidden')
    await userEvent.click(next)
    await userEvent.click(next)
    expect(screen.getByRole('dialog', { name: /slide 2 of 2/ })).toBeInTheDocument()
    // The slide's own transition over the deck's, at the deck's speed.
    const come = document.querySelector('.deck-come') as HTMLElement
    expect(come.style.getPropertyValue('--deck-come')).toBe('deck-t-zoom')
    expect(come.style.getPropertyValue('--deck-speed')).toBe('300ms')
  })
})
