// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { useState } from 'react'
import { describe, expect, it, vi } from 'vitest'
import { Providers } from '@/app/providers'
import { Markdown } from '@/pages/chat/markdown'
import { InlineDiagram } from '@/pages/chat/live-preview'
import { fakeApi, member } from '@/test/utils'
import { Dialog, DialogContent, DialogDescription, DialogTitle } from './dialog'
import { MediaButton, MediaThumb, type Media } from './media-modal'

const file = (name: string) => ({ key: name, name, src: `/files/${name}`, download: { href: `/files/${name}?download=1`, name } })
const picture: Media = { ...file('fox.png'), kind: 'image', detail: '2 KB' }
const drawing: Media = { ...file('plan.svg'), kind: 'svg' }
const clip: Media = { ...file('fox.mp4'), kind: 'video' }
const sound: Media = { ...file('song.mp3'), kind: 'audio' }
const model: Media = { ...file('chair.glb'), kind: 'model' }
const pdf: Media = { key: 'd1', name: 'report.pdf', kind: 'document', attachmentId: 'd1', download: { href: '/files/report.pdf', name: 'report.pdf' } }
const diagram: Media = { key: 'g1', name: 'The flow', kind: 'diagram', code: 'graph TD; A-->B' }

async function show(items: Media[], index = 0) {
  fakeApi(member, { 'GET /api/chat/attachments/d1/pages': () => ({ json: { total: 2, drawn: 2, pages: ['/pages/1', '/pages/2'] } }) })
  render(
    <Providers>
      <MediaButton items={items} index={index} label="Open it">
        open
      </MediaButton>
    </Providers>,
  )
  await userEvent.click(screen.getByRole('button', { name: 'Open it' }))
  return screen.findByRole('dialog', { name: items[index]!.name })
}
const gone = () => waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())

describe('the media modal', () => {
  it('shows each kind of media with what it needs, and its download', async () => {
    const all = [picture, drawing, clip, sound, model, pdf, diagram]
    let dialog = await show(all)
    const next = async (name: string) => {
      await userEvent.click(within(dialog).getByRole('button', { name: 'Next' }))
      dialog = await screen.findByRole('dialog', { name })
    }
    expect(dialog).toHaveAttribute('aria-modal', 'true')
    expect(within(dialog).getByRole('img', { name: 'fox.png' })).toHaveAttribute('src', '/files/fox.png')
    expect(within(dialog).getByText('2 KB · 1 of 7')).toBeInTheDocument()
    const download = within(dialog).getByRole('link', { name: 'Download fox.png' })
    expect(download).toHaveAttribute('href', '/files/fox.png?download=1')
    expect(download).toHaveAttribute('download', 'fox.png')

    await next('plan.svg')
    // As a picture, never as markup of the page: nothing in it runs.
    expect(within(dialog).getByRole('img', { name: 'plan.svg' })).toHaveAttribute('src', '/files/plan.svg')
    expect(within(dialog).getByRole('button', { name: 'Zoom in' })).toBeInTheDocument()

    await next('fox.mp4')
    const video = within(dialog).getByLabelText('fox.mp4')
    expect(video.tagName).toBe('VIDEO')
    expect(video).toHaveAttribute('controls')
    expect(within(dialog).queryByRole('button', { name: 'Zoom in' })).toBeNull()

    await next('song.mp3')
    const audio = within(dialog).getByLabelText('song.mp3')
    expect(audio.tagName).toBe('AUDIO')
    expect(audio).toHaveAttribute('controls')

    await next('chair.glb')
    expect((await within(dialog).findByLabelText(/^chair\.glb in 3D/)).tagName).toBe('CANVAS')

    await next('report.pdf')
    const pages = await within(dialog).findByRole('list', { name: 'Pages of report.pdf' })
    expect(within(pages).getAllByRole('img').map((i) => i.getAttribute('src'))).toEqual(['/pages/1', '/pages/2'])
    expect(within(dialog).getByRole('link', { name: 'Download report.pdf' })).toHaveAttribute('href', '/files/report.pdf')

    await next('The flow')
    expect(await within(dialog).findByTitle('The flow')).toHaveAttribute('sandbox', 'allow-scripts allow-forms allow-modals')
    expect(within(dialog).queryByRole('link', { name: /Download/ })).toBeNull()
  })

  it('closes by Escape, its button and the page behind it, and focus goes back to what opened it', async () => {
    await show([picture])
    await userEvent.keyboard('{Escape}')
    await gone()
    const opener = screen.getByRole('button', { name: 'Open it' })
    expect(opener).toHaveFocus()

    await userEvent.click(opener)
    await userEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Close' }))
    await gone()

    await userEvent.click(opener)
    await screen.findByRole('dialog')
    fireEvent.pointerDown(document.querySelector('.fixed.inset-0')!)
    fireEvent.click(document.querySelector('.fixed.inset-0')!)
    await gone()
  })

  it("closes with the browser's Back", async () => {
    await show([picture])
    fireEvent.popState(window)
    await gone()
  })

  it('goes round a gallery by the arrow keys, but leaves them to a player', async () => {
    await show([picture, clip], 1)
    fireEvent.keyDown(screen.getByLabelText('fox.mp4', { selector: 'video' }), { key: 'ArrowRight' })
    expect(screen.getByRole('dialog', { name: 'fox.mp4' })).toBeInTheDocument()
    await userEvent.keyboard('{ArrowRight}')
    expect(await screen.findByRole('dialog', { name: 'fox.png' })).toBeInTheDocument()
    await userEvent.keyboard('{ArrowLeft}')
    expect(await screen.findByRole('dialog', { name: 'fox.mp4' })).toBeInTheDocument()
  })

  it('has no arrows for one piece alone', async () => {
    const dialog = await show([picture])
    expect(within(dialog).queryByRole('button', { name: 'Next' })).toBeNull()
    await userEvent.keyboard('{ArrowRight}')
    expect(screen.getByRole('dialog', { name: 'fox.png' })).toBeInTheDocument()
  })

  it('zooms by its buttons, the keys, the wheel with Ctrl and a click, and a drag moves it', async () => {
    const dialog = await show([picture, drawing])
    const at = (percent: number) => within(dialog).getByRole('button', { name: `Zoom ${percent}%: fit to the screen` })
    at(100)
    await userEvent.click(within(dialog).getByRole('button', { name: 'Zoom in' }))
    at(125)
    await userEvent.keyboard('-')
    at(100)
    const image = within(dialog).getByRole('img', { name: 'fox.png' })
    fireEvent.wheel(image, { ctrlKey: true, deltaY: -1 })
    at(115)
    fireEvent.wheel(image, { deltaY: -1 })
    at(115)
    // jsdom knows no active pointer to capture.
    vi.spyOn(Element.prototype, 'setPointerCapture').mockImplementation(() => {})
    // Dragged: the box scrolls, and letting go is not a click.
    const area = image.closest<HTMLElement>('.overflow-auto')!
    fireEvent.pointerDown(image, { pointerType: 'mouse', button: 0, clientX: 100, clientY: 100 })
    fireEvent.pointerMove(image, { pointerType: 'mouse', buttons: 1, clientX: 60, clientY: 70 })
    expect([area.scrollLeft, area.scrollTop]).toEqual([40, 30])
    fireEvent.click(image)
    at(115)
    // A click fits it again.
    fireEvent.pointerDown(image, { pointerType: 'mouse', button: 0, clientX: 100, clientY: 100 })
    fireEvent.click(image)
    expect(within(dialog).getByRole('button', { name: 'Show at actual size' })).toBeInTheDocument()
    await userEvent.keyboard('+')
    at(125)
    // The next one starts fitted.
    await userEvent.keyboard('{ArrowRight}')
    at(100)
  })

  it('opens over a dialog: Escape closes it alone', async () => {
    fakeApi(member)
    function Page() {
      const [open, setOpen] = useState(true)
      return (
        <Dialog open={open} onOpenChange={setOpen}>
          <DialogContent>
            <DialogTitle>The storyboard</DialogTitle>
            <DialogDescription>Its shots.</DialogDescription>
            <MediaThumb items={[picture]} />
          </DialogContent>
        </Dialog>
      )
    }
    render(<Providers><Page /></Providers>)
    const thumb = screen.getByRole('button', { name: 'View fox.png' })
    await userEvent.click(thumb)
    await screen.findByRole('dialog', { name: 'fox.png' })
    await userEvent.keyboard('{Escape}')
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'fox.png' })).toBeNull())
    expect(screen.getByRole('dialog', { name: 'The storyboard' })).toBeInTheDocument()
    expect(thumb).toHaveFocus()
    await userEvent.keyboard('{Escape}')
    await gone()
  })
})

describe('media in a page', () => {
  const thumbs = (items: Media[]) => {
    fakeApi(member)
    render(<Providers>{items.map((m, i) => <MediaThumb key={m.key} items={items} index={i} />)}</Providers>)
  }

  it('a picture, a drawing and a clip open by a click on them, a sound by its name', async () => {
    thumbs([picture, drawing, clip, sound])
    expect(document.querySelector('audio')).toHaveAttribute('controls')
    for (const name of ['fox.png', 'plan.svg', 'fox.mp4', 'song.mp3']) {
      await userEvent.click(screen.getByRole('button', { name: `View ${name}` }))
      await screen.findByRole('dialog', { name })
      await userEvent.keyboard('{Escape}')
      await gone()
    }
  })

  it('a 3D model opens by its button or a click, not by turning it', async () => {
    thumbs([model])
    const canvas = await screen.findByLabelText(/^chair\.glb in 3D/)
    fireEvent.pointerDown(canvas, { clientX: 10, clientY: 10 })
    fireEvent.click(canvas, { clientX: 80, clientY: 10 })
    expect(screen.queryByRole('dialog')).toBeNull()
    fireEvent.pointerDown(canvas, { clientX: 10, clientY: 10 })
    fireEvent.click(canvas, { clientX: 11, clientY: 10 })
    await screen.findByRole('dialog', { name: 'chair.glb' })
    await userEvent.keyboard('{Escape}')
    await gone()
    await userEvent.click(screen.getByRole('button', { name: 'View chair.glb' }))
    await screen.findByRole('dialog', { name: 'chair.glb' })
  })

  it('a picture in formatted text opens with the others there, by a click or Enter; one in a link stays the link', async () => {
    fakeApi(member)
    render(<Providers><Markdown text={'![a fox](/one.png) and ![a hare](/two.svg) and [![badge](/three.png)](https://example.test)'} /></Providers>)
    await userEvent.click(screen.getByRole('button', { name: 'View a fox' }))
    expect(within(await screen.findByRole('dialog', { name: 'a fox' })).getByText('1 of 2')).toBeInTheDocument()
    await userEvent.keyboard('{Escape}')
    await gone()
    screen.getByRole('button', { name: 'View a hare' }).focus()
    await userEvent.keyboard('{Enter}')
    await screen.findByRole('dialog', { name: 'a hare' })
    await userEvent.keyboard('{Escape}')
    await gone()
    expect(screen.queryByRole('button', { name: 'View badge' })).toBeNull()
  })

  it("a diagram opens by a click in its sandboxed frame, which only its own frame may say", () => {
    fakeApi(member)
    const onOpen = vi.fn()
    render(<Providers><InlineDiagram code="graph TD; A-->B" title="The flow" onError={() => {}} onOpen={onOpen} /></Providers>)
    const frame = screen.getByTitle<HTMLIFrameElement>('The flow')
    fireEvent(window, new MessageEvent('message', { data: { type: 'open' }, source: window }))
    expect(onOpen).not.toHaveBeenCalled()
    fireEvent(window, new MessageEvent('message', { data: { type: 'open' }, source: frame.contentWindow }))
    expect(onOpen).toHaveBeenCalledOnce()
  })
})
