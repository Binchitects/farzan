// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery } from '@tanstack/react-query'
import { Download, ZoomIn, ZoomOut } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import { Button } from '@/components/ui/button'
import { MediaButton, type Media } from '@/components/ui/media-modal'
import { Skeleton } from '@/components/ui/skeleton'
import { api, errorMessage } from '@/lib/api'
import { downloadUrl } from './api'

/** Pages the server draws at a time: the first on first look, then the next as the reader reaches the end. */
const pageBatch = 20

interface PagesState {
  total: number
  drawn: number
  pages: string[]
}

/**
 * A document's pages, drawn as pictures on first look (in the sandbox), one under
 * the other: zoomed where they are with the buttons, or (in the Files panel, `opens`) opened one by one in the modal.
 * A long one shows its first twenty; the next twenty are drawn as the reader
 * reaches the end (or asks with the button), to the last page.
 */
export function DocumentPages({ id, fileName, opens }: { id: string; fileName: string; opens?: boolean }) {
  const pages = useInfiniteQuery({
    queryKey: ['chat', 'pages', id],
    initialPageParam: pageBatch,
    queryFn: ({ pageParam, signal }) => api<PagesState>(`/api/chat/attachments/${id}/pages?upTo=${pageParam}`, { signal }),
    getNextPageParam: (last) => (last.drawn < last.total ? last.drawn + pageBatch : undefined),
    staleTime: Infinity,
    retry: false,
  })
  const [width, setWidth] = useState(100)
  const { hasNextPage, isFetchingNextPage, isFetchNextPageError, fetchNextPage } = pages
  // Reaching the end of the pages drawn asks for the next ones (not again after a failure: the button retries).
  const end = useRef<HTMLLIElement>(null)
  useEffect(() => {
    const el = end.current
    if (!el || !hasNextPage || isFetchingNextPage || isFetchNextPageError || typeof IntersectionObserver === 'undefined') return
    const seen = new IntersectionObserver((entries) => entries.some((e) => e.isIntersecting) && void fetchNextPage(), { rootMargin: '600px 0px' })
    seen.observe(el)
    return () => seen.disconnect()
  }, [hasNextPage, isFetchingNextPage, isFetchNextPageError, fetchNextPage])
  if (pages.isPending) {
    return (
      <div className="grid gap-2" aria-busy="true">
        <p className="text-xs text-muted-foreground">Drawing its pages…</p>
        <Skeleton className="aspect-[1/1.414] w-full" />
      </div>
    )
  }
  if (pages.isError && !pages.data) {
    return (
      <div className="grid gap-2">
        <p className="text-sm text-destructive-ink">{errorMessage(pages.error)}</p>
        <a href={downloadUrl(id)} download={fileName} className="flex w-fit items-center gap-1.5 text-xs font-medium text-primary-ink underline-offset-2 hover:underline">
          <Download className="size-3.5" aria-hidden="true" /> Download {fileName}
        </a>
      </div>
    )
  }
  // Each answer lists every page drawn so far: the last is the whole of it.
  const { total, drawn, pages: drawnPages } = pages.data.pages.at(-1)!
  const nextTo = Math.min(total, drawn + pageBatch)
  const images = drawnPages.map((src, i): Media => ({
    key: src, kind: 'image', src, name: fileName, detail: `Page ${i + 1} of ${total}`, download: { href: downloadUrl(id), name: fileName },
  }))
  const page = (src: string, i: number) => <img src={src} alt={`Page ${i + 1} of ${total}`} loading="lazy" className="w-full rounded-md border bg-white shadow-sm" />
  return (
    <div className="grid gap-2">
      <div className="flex flex-wrap items-center gap-1">
        <p className="min-w-0 flex-1 text-xs text-muted-foreground">
          {total} page{total === 1 ? '' : 's'}
          {drawn < total && ` · the first ${drawn} shown`}
        </p>
        <Button variant="ghost" size="icon-sm" onClick={() => setWidth((w) => Math.max(50, w - 25))} disabled={width <= 50} aria-label="Zoom out">
          <ZoomOut />
        </Button>
        <Button variant="ghost" size="sm" className="h-8 w-14 px-1 text-xs tabular-nums" onClick={() => setWidth(100)} aria-label={`Zoom ${width}%: fit ${opens ? 'the panel' : 'the width'}`}>
          {width}%
        </Button>
        <Button variant="ghost" size="icon-sm" onClick={() => setWidth((w) => Math.min(300, w + 25))} disabled={width >= 300} aria-label="Zoom in">
          <ZoomIn />
        </Button>
        {opens && (
          <a href={downloadUrl(id)} download={fileName} className="ml-1 flex items-center gap-1 text-xs font-medium text-primary-ink underline-offset-2 hover:underline">
            <Download className="size-3.5" aria-hidden="true" /> Download
          </a>
        )}
      </div>
      <ol className="grid gap-3 overflow-x-auto" aria-label={`Pages of ${fileName}`}>
        {images.map((p, i) => (
          <li key={p.key} ref={i === images.length - 1 ? end : undefined} style={{ width: `${width}%` }} className="mx-auto max-w-none">
            {opens ? (
              <MediaButton items={images} index={i} label={`Page ${i + 1}: view full size`} className="w-full rounded-md">
                {page(p.key, i)}
              </MediaButton>
            ) : (
              page(p.key, i)
            )}
          </li>
        ))}
      </ol>
      {drawn < total && (
        <div className="grid justify-items-center gap-1.5 py-1 text-center">
          {isFetchingNextPage ? (
            <p className="text-xs text-muted-foreground" aria-live="polite">
              Drawing pages {drawn + 1} to {nextTo}…
            </p>
          ) : (
            <>
              {isFetchNextPageError && <p className="text-xs text-destructive-ink">{errorMessage(pages.error)}</p>}
              <Button variant="outline" size="sm" onClick={() => void fetchNextPage()}>
                {isFetchNextPageError ? 'Try again: pages' : 'Show pages'} {drawn + 1} to {nextTo}
              </Button>
            </>
          )}
        </div>
      )}
    </div>
  )
}

