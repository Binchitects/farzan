// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useInfiniteQuery } from '@tanstack/react-query'
import { Button } from '@/components/ui/button'
import { cn } from '@/lib/utils'
import { mediaItemsQuery, thumbUrl, type Shown } from './media-api'

/** One item of the person's gallery, of a type, chosen from its small pictures. */
export function GalleryPick({ type, value, onChange }: { type: string; value: string; onChange: (id: string) => void }) {
  const kind: Shown = type === 'mesh' ? 'model' : (type as Shown)
  const items = useInfiniteQuery(mediaItemsQuery(kind))
  const all = items.data?.pages.flatMap((p) => p.items) ?? []
  if (all.length === 0) return <p className="text-sm text-muted-foreground">{items.isPending ? 'Loading…' : 'Nothing of this kind in your gallery yet.'}</p>
  return (
    <div className="grid grid-cols-3 gap-1.5">
      {all.map((i) => (
        <button
          key={i.id}
          type="button"
          aria-pressed={value === i.id}
          aria-label={i.prompt ?? i.action}
          onClick={() => onChange(i.id)}
          className={cn('aspect-square overflow-hidden rounded-md border bg-muted text-xs focus-visible:ring-2', value === i.id && 'ring-2 ring-primary')}
        >
          {i.kind === 'picture' ? <img src={thumbUrl(i)} alt="" className="size-full object-cover" /> : <span className="grid size-full place-items-center p-1">{i.kind}</span>}
        </button>
      ))}
      {items.hasNextPage && (
        <Button variant="outline" size="sm" className="col-span-3" loading={items.isFetchingNextPage} onClick={() => void items.fetchNextPage()}>
          More
        </Button>
      )}
    </div>
  )
}
