// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { EyeOff, FileText, X } from 'lucide-react'
import { MediaButton, type Media } from '@/components/ui/media-modal'
import { formatValue } from '@/lib/format'
import { cn } from '@/lib/utils'
import { attachmentMedia } from './attachment-media'
import type { ChatModel } from './types'
import type { Upload, Uploads } from './uploads'

/** A file going with the message as the modal shows it: a picture as soon as it is picked, another once it is uploaded. */
const uploadMedia = (u: Upload): Media | null =>
  u.isImage && u.preview ? { key: u.key, kind: 'image', src: u.preview, name: u.name, detail: formatValue(u.size, 'bytes') } : u.attachment ? attachmentMedia(u.attachment) : null

/**
 * The files going with the next message, above the box: a picture as itself, another file by its name and size, each
 * with how far its upload is and a button to take it away. The web chat's and Code Arena's boxes show them so.
 */
export function UploadChips({ uploads, model }: { uploads: Uploads; model?: ChatModel }) {
  const blindImages = model && !model.vision && uploads.uploads.some((u) => u.isImage && !u.error)
  const media = uploads.uploads.flatMap((u) => uploadMedia(u) ?? [])
  const at = (u: Upload) => media.findIndex((m) => m.key === u.key || m.key === u.attachment?.id)
  return (
    <>
      {uploads.uploads.length > 0 && (
        <ul className="flex flex-wrap gap-2 px-3 pt-3" aria-label="Files to send">
          {uploads.uploads.map((u) => (
            <li key={u.key} className={cn('relative flex items-center gap-2 overflow-hidden rounded-lg border bg-muted/40 text-sm', u.error && 'border-destructive/50', u.isImage && u.preview ? 'p-0' : 'py-1.5 pr-8 pl-2.5')}>
              {u.isImage && u.preview ? (
                <MediaButton items={media} index={at(u)}>
                  <img src={u.preview} alt={u.name} className="size-16 object-cover" />
                </MediaButton>
              ) : (
                <>
                  <FileText className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
                  <span className="grid">
                    {at(u) >= 0 ? (
                      <MediaButton items={media} index={at(u)} className="max-w-44 truncate rounded-sm text-left underline-offset-2 hover:underline">
                        {u.name}
                      </MediaButton>
                    ) : (
                      <span className="max-w-44 truncate">{u.name}</span>
                    )}
                    <span className={cn('text-xs', u.error ? 'text-destructive-ink' : 'text-muted-foreground')}>
                      {u.error ?? (u.attachment ? `${formatValue(u.size, 'bytes')}${u.attachment.truncated ? ', cut to fit' : ''}` : `Uploading ${Math.round(u.progress * 100)}%`)}
                    </span>
                  </span>
                </>
              )}
              {!u.attachment && !u.error && (
                <span className="absolute inset-x-0 bottom-0 h-0.5 bg-muted" aria-hidden="true">
                  <span className="block h-full bg-primary transition-[width]" style={{ width: `${u.progress * 100}%` }} />
                </span>
              )}
              {u.isImage && u.error && <span className="px-2 text-xs text-destructive-ink">{u.error}</span>}
              <button
                type="button"
                onClick={() => uploads.remove(u.key)}
                className="absolute top-1 right-1 flex size-5 items-center justify-center rounded-full bg-background/90 text-muted-foreground shadow-sm outline-none hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring"
                aria-label={`Remove ${u.name}`}
              >
                <X className="size-3" />
              </button>
            </li>
          ))}
        </ul>
      )}
      {blindImages && (
        <p className="flex items-center gap-1.5 px-4 pt-2 text-xs text-muted-foreground">
          <EyeOff className="size-3.5" aria-hidden="true" /> {model.name} cannot see images: it gets their names only.
        </p>
      )}
    </>
  )
}
