// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { AudioLines, ChevronLeft, ChevronRight, Download, Play, X, ZoomIn, ZoomOut } from 'lucide-react'
import { createContext, lazy, Suspense, use, useCallback, useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react'
import { cn } from '@/lib/utils'
import { Button } from './button'
import { Dialog, DialogClose, DialogContent, DialogDescription, DialogTitle } from './dialog'
import { Spinner } from './spinner'
import { Tooltip } from './tooltip'

// Each loaded when one is first shown.
const ModelViewer = lazy(() => import('@/pages/chat/model-viewer'))
const DocumentPages = lazy(() => import('@/pages/chat/document-pages').then((m) => ({ default: m.DocumentPages })))
const FittedDiagram = lazy(() => import('@/pages/chat/live-preview').then((m) => ({ default: m.FittedDiagram })))

/** Something to look at or listen to, as the modal shows it. */
export type Media = {
  key: string
  name: string
  /** Under the name: its size, or which page. */
  detail?: string
  download?: { href: string; name: string }
} & (
  | { kind: 'image' | 'svg'; src: string }
  | { kind: 'video' | 'audio' | 'model'; src: string }
  /** A PDF or an office file the chat keeps: its pages as the server draws them (our own policy lets no page frame a file). */
  | { kind: 'document'; attachmentId: string }
  /** A Mermaid diagram: drawn by the sandboxed runner. */
  | { kind: 'diagram'; code: string }
)

type Open = (items: Media[], index?: number) => void

const MediaModalContext = createContext<Open>(() => {})

/** `const openMedia = useMediaModal(); openMedia(items, 2)`: shows the third, with the others a step away. */
export const useMediaModal = () => use(MediaModalContext)

/** The one place the app shows media large. Every page opens it with useMediaModal, MediaButton or MediaThumb. */
export function MediaModalProvider({ children }: { children: ReactNode }) {
  const [shown, setShown] = useState<{ items: Media[]; index: number; open: boolean; turn: number }>({ items: [], index: 0, open: false, turn: 0 })
  const open = useCallback<Open>((items, index = 0) => {
    if (!items[index]) return
    // What plays on the page stops: it would be heard twice.
    document.querySelectorAll<HTMLMediaElement>('video, audio').forEach((m) => !m.paused && !m.muted && m.pause())
    // Each opening starts afresh, fitted to the screen.
    setShown((s) => ({ items, index, open: true, turn: s.turn + 1 }))
  }, [])
  const close = useCallback(() => setShown((s) => ({ ...s, open: false })), [])
  // It is not part of a page: the browser's Back and Forward close it.
  useEffect(() => {
    window.addEventListener('popstate', close)
    return () => window.removeEventListener('popstate', close)
  }, [close])
  return (
    <MediaModalContext value={open}>
      {children}
      <MediaModal key={shown.turn} items={shown.items} index={shown.index} open={shown.open} onIndex={(index) => setShown((s) => ({ ...s, index }))} onClose={close} />
    </MediaModalContext>
  )
}

const MIN = 0.1
const MAX = 8
const zooms = (m: Media | undefined) => m?.kind === 'image' || m?.kind === 'svg' || m?.kind === 'diagram'
/** Where the arrows, + and - are the element's own: a player seeks, a model turns. */
const takesKeys = 'input, textarea, select, video, audio, canvas'

/**
 * One piece of media, large. Pictures, drawings and diagrams are fitted to the screen, or zoomed in and out (the buttons,
 * + and - and 0, Ctrl and the wheel, a click) and moved by dragging; sound and video play; a 3D model turns; a document
 * shows its pages. Arrows (and the arrow keys) move between what was opened together.
 */
function MediaModal({ items, index, open, onIndex, onClose }: { items: Media[]; index: number; open: boolean; onIndex: (i: number) => void; onClose: () => void }) {
  // null: fitted to the screen.
  const [zoom, setZoom] = useState<number | null>(null)
  // The scale that fits it to the screen (from when it loads).
  const [fit, setFit] = useState(1)
  const close = useRef<HTMLButtonElement>(null)
  const media = items[index]
  const many = items.length > 1
  const go = (step: number) => {
    if (!many) return
    setZoom(null)
    setFit(1)
    onIndex((index + step + items.length) % items.length)
  }
  /** The scale it is shown at now. */
  const scale = zoom ?? fit
  const zoomBy = useCallback((factor: number) => setZoom((z) => Math.min(MAX, Math.max(MIN, Math.round((z ?? fit) * factor * 100) / 100))), [fit])
  const percent = Math.round(scale * 100)
  const onKeyDown = (e: KeyboardEvent) => {
    if (e.defaultPrevented || (e.target as HTMLElement).closest(takesKeys)) return
    if (e.key === 'ArrowLeft') go(-1)
    if (e.key === 'ArrowRight') go(1)
    if (!zooms(media)) return
    if (e.key === '+' || e.key === '=') zoomBy(1.25)
    if (e.key === '-') zoomBy(1 / 1.25)
    if (e.key === '0') setZoom(null)
  }
  return (
    <Dialog open={open && !!media} onOpenChange={(o) => !o && onClose()}>
      <DialogContent
        hideClose
        aria-modal="true"
        className="flex h-[calc(100dvh-2rem)] w-[calc(100vw-2rem)] max-w-6xl flex-col gap-0 overflow-hidden p-0"
        // Focus on Close, not on a button with a tooltip (Escape would close the tooltip first).
        onOpenAutoFocus={(e) => {
          e.preventDefault()
          close.current?.focus()
        }}
        onKeyDown={onKeyDown}
      >
        {media && (
          <>
            <header className="flex h-12 shrink-0 items-center gap-2 border-b pr-2 pl-4">
              <div className="grid min-w-0">
                <DialogTitle className="truncate text-sm leading-tight">{media.name}</DialogTitle>
                <DialogDescription className="text-xs">{[media.detail, many && `${index + 1} of ${items.length}`].filter(Boolean).join(' · ')}</DialogDescription>
              </div>
              <span className="ml-auto flex shrink-0 items-center">
                {zooms(media) && (
                  <>
                    <Tooltip content="Zoom out (-)">
                      <Button variant="ghost" size="icon-sm" onClick={() => zoomBy(1 / 1.25)} disabled={scale <= MIN} aria-label="Zoom out">
                        <ZoomOut />
                      </Button>
                    </Tooltip>
                    <Tooltip content={zoom === null ? 'Fitted to the screen' : 'Fit to the screen (0)'}>
                      <Button variant="ghost" size="sm" className="h-8 w-14 px-1 text-xs tabular-nums" onClick={() => setZoom(null)} aria-label={`Zoom ${percent}%: fit to the screen`}>
                        {percent}%
                      </Button>
                    </Tooltip>
                    <Tooltip content="Zoom in (+)">
                      <Button variant="ghost" size="icon-sm" onClick={() => zoomBy(1.25)} disabled={scale >= MAX} aria-label="Zoom in">
                        <ZoomIn />
                      </Button>
                    </Tooltip>
                  </>
                )}
                {media.download && (
                  <Tooltip content={`Download ${media.download.name}`}>
                    <Button variant="ghost" size="icon-sm" asChild>
                      <a href={media.download.href} download={media.download.name} aria-label={`Download ${media.download.name}`}>
                        <Download />
                      </a>
                    </Button>
                  </Tooltip>
                )}
                <DialogClose asChild>
                  <Button ref={close} variant="ghost" size="icon-sm" aria-label="Close">
                    <X />
                  </Button>
                </DialogClose>
              </span>
            </header>
            <div className="relative min-h-0 flex-1 bg-muted/40">
              <Suspense fallback={<div className="absolute inset-0 grid place-items-center"><Spinner label="Opening it" /></div>}>
                <Body key={`${index}:${media.key}`} media={media} zoom={zoom} onZoom={setZoom} onZoomBy={zoomBy} onFit={setFit} />
              </Suspense>
              {many && (
                <>
                  <Button variant="secondary" size="icon" className="absolute top-1/2 left-3 -translate-y-1/2 rounded-full shadow" onClick={() => go(-1)} aria-label="Previous">
                    <ChevronLeft />
                  </Button>
                  <Button variant="secondary" size="icon" className="absolute top-1/2 right-3 -translate-y-1/2 rounded-full shadow" onClick={() => go(1)} aria-label="Next">
                    <ChevronRight />
                  </Button>
                </>
              )}
            </div>
          </>
        )}
      </DialogContent>
    </Dialog>
  )
}

interface Zoomed {
  zoom: number | null
  onZoom: (zoom: number | null) => void
  onZoomBy: (factor: number) => void
  onFit: (scale: number) => void
}

function Body({ media, ...zoomed }: { media: Media } & Zoomed) {
  switch (media.kind) {
    case 'video':
      return (
        <div className="absolute inset-0 flex items-center justify-center p-4">
          {/* oxlint-disable-next-line jsx-a11y/media-has-caption -- people's own clips and generated ones have no captions to give */}
          <video src={media.src} controls autoPlay playsInline aria-label={media.name} className="max-h-full max-w-full rounded-lg bg-black" />
        </div>
      )
    case 'audio':
      return (
        <div className="absolute inset-0 grid content-center justify-items-center gap-6 p-16">
          <AudioLines className="size-16 text-muted-foreground" aria-hidden="true" />
          {/* oxlint-disable-next-line jsx-a11y/media-has-caption -- people's own sounds and generated ones have no captions to give */}
          <audio src={media.src} controls autoPlay aria-label={media.name} className="w-full max-w-xl" />
        </div>
      )
    case 'model':
      return (
        <div className="absolute inset-0">
          <ModelViewer url={media.src} fileName={media.name} fill />
        </div>
      )
    case 'document':
      return (
        <div className="absolute inset-0 overflow-auto p-4 sm:px-16">
          <DocumentPages id={media.attachmentId} fileName={media.name} />
        </div>
      )
    default:
      return <Zoomable media={media} {...zoomed} />
  }
}

/** A picture, a drawing or a diagram: fitted, or at a scale of its own in a box that scrolls and is dragged. */
function Zoomable({ media, zoom, onZoom, onZoomBy, onFit }: { media: Extract<Media, { kind: 'image' | 'svg' | 'diagram' }> } & Zoomed) {
  const area = useRef<HTMLDivElement>(null)
  // Its own size (from when it loads); a diagram's is the room it is fitted to.
  const [natural, setNatural] = useState<{ w: number; h: number } | null>(null)
  useLayoutEffect(() => {
    if (media.kind === 'diagram' && area.current) setNatural({ w: area.current.clientWidth, h: area.current.clientHeight })
  }, [media.kind])
  const drag = useRef<{ x: number; y: number; left: number; top: number; moved: boolean } | null>(null)

  // Ctrl and the wheel (a trackpad's pinch): not React's own listener, which may not keep the browser from zooming the page.
  useEffect(() => {
    const el = area.current
    if (!el) return
    const onWheel = (e: WheelEvent) => {
      if (!e.ctrlKey && !e.metaKey) return
      e.preventDefault()
      onZoomBy(e.deltaY < 0 ? 1.15 : 1 / 1.15)
    }
    el.addEventListener('wheel', onWheel, { passive: false })
    return () => el.removeEventListener('wheel', onWheel)
  }, [onZoomBy])

  // A mouse drags it about; a finger scrolls the box by itself.
  const onPointerDown = (e: PointerEvent<HTMLDivElement>) => {
    drag.current = zoom !== null && e.pointerType === 'mouse' && e.button === 0
      ? { x: e.clientX, y: e.clientY, left: e.currentTarget.scrollLeft, top: e.currentTarget.scrollTop, moved: false }
      : null
  }
  const onPointerMove = (e: PointerEvent<HTMLDivElement>) => {
    const d = drag.current
    if (!d || (e.buttons & 1) === 0) return
    const [dx, dy] = [e.clientX - d.x, e.clientY - d.y]
    if (!d.moved && Math.hypot(dx, dy) < 4) return
    if (!d.moved) e.currentTarget.setPointerCapture(e.pointerId)
    d.moved = true
    e.currentTarget.scrollLeft = d.left - dx
    e.currentTarget.scrollTop = d.top - dy
  }
  const toggle = () => {
    // The end of a drag is not a click.
    if (drag.current?.moved) return
    if (zoom !== null) return onZoom(null)
    onZoom(media.kind === 'diagram' ? 2 : 1)
  }
  return (
    <div
      ref={area}
      onPointerDown={onPointerDown}
      onPointerMove={onPointerMove}
      className={cn('absolute inset-0', zoom !== null ? 'overflow-auto' : 'flex items-center justify-center overflow-hidden p-4')}
    >
      <div className={cn(zoom !== null ? 'flex min-h-full w-max min-w-full items-center justify-center p-4' : 'h-full w-full')}>
        {media.kind === 'diagram' ? (
          <div className="relative" style={zoom !== null && natural ? { width: natural.w * zoom, height: natural.h * zoom } : { width: '100%', height: '100%' }}>
            <FittedDiagram code={media.code} title={media.name} />
            {/* Over the frame, which would keep the clicks, the wheel and the drags to itself. */}
            <button type="button" onClick={toggle} className={cn('absolute inset-0 outline-none focus-visible:ring-[3px] focus-visible:ring-ring', zoom !== null ? 'cursor-zoom-out' : 'cursor-zoom-in')} aria-label={zoom !== null ? 'Fit to the screen' : 'Show it larger'} />
          </div>
        ) : (
          <button
            type="button"
            onClick={toggle}
            className={cn('outline-none focus-visible:ring-[3px] focus-visible:ring-ring', zoom !== null ? 'block cursor-zoom-out' : 'flex h-full w-full cursor-zoom-in items-center justify-center')}
            aria-label={zoom !== null ? 'Fit to the screen' : 'Show at actual size'}
          >
            <img
              src={media.src}
              alt={media.name}
              draggable={false}
              onLoad={(e) => {
                // A drawing may have no size of its own.
                const own = { w: e.currentTarget.naturalWidth || 1024, h: e.currentTarget.naturalHeight || 768 }
                setNatural(own)
                // Fitted: smaller to fit the screen; a picture never larger than it is, a drawing as large as there is room.
                if (!area.current) return
                const most = Math.min((area.current.clientWidth - 32) / own.w, (area.current.clientHeight - 32) / own.h)
                onFit(media.kind === 'svg' ? most : Math.min(1, most))
              }}
              style={zoom !== null && natural ? { width: Math.round(natural.w * zoom) } : undefined}
              className={cn(
                zoom !== null ? 'h-auto max-w-none' : media.kind === 'svg' ? 'size-full object-contain' : 'mx-auto max-h-full max-w-full object-contain',
                // Light squares behind a drawing, in either theme: its dark lines and what it leaves clear both show.
                media.kind === 'svg' && 'rounded-md bg-[repeating-conic-gradient(#fff_0%_25%,#ececec_0%_50%)] bg-[length:16px_16px]',
              )}
            />
          </button>
        )}
      </div>
    </div>
  )
}

/** A button around a small picture of some media (or its name): it opens the modal on `index` of `items`. */
export function MediaButton({ items, index = 0, label, className, children }: { items: Media[]; index?: number; label?: string; className?: string; children: ReactNode }) {
  const openMedia = useMediaModal()
  return (
    <button
      type="button"
      onClick={() => openMedia(items, index)}
      className={cn('block cursor-zoom-in outline-none focus-visible:ring-[3px] focus-visible:ring-ring', className)}
      aria-label={label ?? `View ${items[index]?.name}`}
    >
      {children}
    </button>
  )
}

/** The sign over a clip that it plays when it is opened. */
export function PlaySign() {
  return (
    <span className="pointer-events-none absolute inset-0 m-auto flex size-10 items-center justify-center rounded-full bg-black/55 text-white" aria-hidden="true">
      <Play className="ml-0.5 size-5 fill-current" />
    </span>
  )
}

/**
 * Media in the middle of a page, opening in the modal when it is clicked: a picture, a drawing and a clip are themselves
 * the button; a sound keeps a player here, its name the button; a model is turned here, and opens by a click or its button.
 * `className` is the picture's or the clip's.
 */
export function MediaThumb({ items, index = 0, className, buttonClassName }: { items: Media[]; index?: number; className?: string; buttonClassName?: string }) {
  const openMedia = useMediaModal()
  const media = items[index]
  switch (media?.kind) {
    case 'image':
    case 'svg':
      return (
        <MediaButton items={items} index={index} className={cn('overflow-hidden rounded-lg border', buttonClassName)}>
          <img src={media.src} alt={media.name} loading="lazy" className={className} />
        </MediaButton>
      )
    case 'video':
      return (
        <MediaButton items={items} index={index} className={cn('relative overflow-hidden rounded-lg border bg-black', buttonClassName)}>
          <video src={media.src} muted playsInline preload="metadata" aria-label={media.name} className={className} />
          <PlaySign />
        </MediaButton>
      )
    case 'audio':
      return (
        <figure className="grid gap-1 rounded-lg border bg-card px-3 py-2">
          <figcaption className="min-w-0">
            <MediaButton items={items} index={index} className="max-w-full truncate rounded-sm text-xs text-muted-foreground hover:text-foreground hover:underline">
              {media.name}
            </MediaButton>
          </figcaption>
          {/* oxlint-disable-next-line jsx-a11y/media-has-caption -- a voice message's transcript is what the model reads */}
          <audio controls preload="metadata" src={media.src} aria-label={media.name} className="h-9 w-64 max-w-full" />
        </figure>
      )
    case 'model':
      return (
        <Suspense fallback={<p className="mt-2 text-sm text-muted-foreground">Loading the 3D viewer…</p>}>
          <ModelViewer url={media.src} fileName={media.name} onOpen={() => openMedia(items, index)} />
        </Suspense>
      )
    default:
      return null
  }
}
