// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import 'katex/dist/katex.min.css'
import { memo, use, useLayoutEffect, useMemo, useRef, useState } from 'react'
import { useMediaModal, type Media } from '@/components/ui/media-modal'
import { AnswerTable } from './answer-table'
import { CodeBlock } from './code-block'
import { FileRefs, openRef, tagRefs } from './file-refs'
import { LiveBlocks, toBlocks } from './markdown-blocks'

/** The pictures of an answer that open large: one inside a link stays the link's. */
const picturesOf = (box: HTMLElement) => [...box.querySelectorAll<HTMLImageElement>('img[src]')].filter((i) => !i.closest('a, button'))

/**
 * A model's answer (or the person's question) as formatted text. While it is being
 * written (live), its last block may be half a diagram: that one is drawn once it is done.
 */
export const Markdown = memo(function Markdown({ text, onOpenFile, onPreview, live }: { text: string; onOpenFile?: (name: string) => void; onPreview?: (code: string) => void; live?: boolean }) {
  // While it is written, only what the new words change is read again; once done, it is read whole.
  const [growing] = useState(() => new LiveBlocks())
  const blocks = useMemo(() => (live ? growing.update(text) : toBlocks(text)), [text, live, growing])
  // In Code Arena's IDE, the folder's files cited are links that open in its editor.
  const refs = use(FileRefs)
  const box = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const el = box.current
    if (!refs || !el) return
    tagRefs(el, refs)
    // A part drawn again by itself (a table sorted or filtered) gets its links again.
    let soon = 0
    const watch = new MutationObserver(() => {
      cancelAnimationFrame(soon)
      soon = requestAnimationFrame(() => tagRefs(el, refs))
    })
    watch.observe(el, { childList: true, subtree: true })
    return () => {
      cancelAnimationFrame(soon)
      watch.disconnect()
    }
  }, [blocks, refs])
  // One listener for every citation in it (they are tagged in its HTML, not drawn by React).
  useLayoutEffect(() => {
    const el = box.current
    if (!refs || !el) return
    const click = (e: MouseEvent) => openRef(e, refs)
    const key = (e: KeyboardEvent) => e.key === 'Enter' && openRef(e, refs)
    el.addEventListener('click', click)
    el.addEventListener('keydown', key)
    return () => {
      el.removeEventListener('click', click)
      el.removeEventListener('keydown', key)
    }
  }, [refs])
  // Its pictures are buttons that open them large, a step from one another (in its HTML, as the citations are).
  const openMedia = useMediaModal()
  useLayoutEffect(() => {
    if (!box.current) return
    for (const i of picturesOf(box.current)) {
      i.tabIndex = 0
      i.setAttribute('role', 'button')
      i.setAttribute('aria-label', `View ${i.alt || 'the picture'}`)
    }
  }, [blocks])
  useLayoutEffect(() => {
    const el = box.current
    if (!el) return
    const open = (e: Event) => {
      const pictures = picturesOf(el)
      const at = pictures.findIndex((i) => i === e.target)
      if (at < 0) return
      e.preventDefault()
      openMedia(pictures.map((i, n): Media => ({ key: `${n}`, kind: /\.svg([?#]|$)|^data:image\/svg/i.test(i.src) ? 'svg' : 'image', src: i.src, name: i.alt || 'Picture' })), at)
    }
    const key = (e: KeyboardEvent) => (e.key === 'Enter' || e.key === ' ') && open(e)
    el.addEventListener('click', open)
    el.addEventListener('keydown', key)
    return () => {
      el.removeEventListener('click', open)
      el.removeEventListener('keydown', key)
    }
  }, [openMedia])
  return (
    <div ref={box} className="md">
      {blocks.map((b, i) =>
        b.kind === 'code' ? (
          <CodeBlock key={i} code={b.code} lang={b.lang} name={b.name} onOpen={onOpenFile} preview={b.preview} onPreview={onPreview && b.preview ? () => onPreview(b.code) : undefined} draw={!live || i < blocks.length - 1} />
        ) : b.kind === 'table' ? (
          <AnswerTable key={i} head={b.head} align={b.align} rows={b.rows} />
        ) : (
          // Sanitised above; the answer is data, never markup we trust.
          <div key={i} dangerouslySetInnerHTML={{ __html: b.html }} />
        ),
      )}
    </div>
  )
})
