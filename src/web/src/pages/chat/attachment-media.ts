// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import type { Media } from '@/components/ui/media-modal'
import { formatValue } from '@/lib/format'
import { attachmentUrl, downloadUrl } from './api'
import type { Attachment } from './types'

/** A document with pages to show as pictures (its original kept): PDF, Word, PowerPoint, Excel, OpenDocument. */
const paged = /\.(pdf|docx?|odt|rtf|pptx?|odp|xlsx?|ods)$/i
export const hasPages = (a: Attachment) => a.original === true && paged.test(a.fileName)

/** A file of the chat's as the modal shows it; null for one with nothing to look at (text, a .zip). */
export function attachmentMedia(a: Attachment): Media | null {
  const shared = { key: a.id, name: a.fileName, detail: formatValue(a.size, 'bytes'), download: { href: downloadUrl(a.id), name: a.fileName } }
  if (a.kind === 'image') return { ...shared, kind: a.contentType === 'image/svg+xml' ? 'svg' : 'image', src: attachmentUrl(a.id) }
  if (a.kind === 'audio' || a.kind === 'video') return { ...shared, kind: a.kind, src: attachmentUrl(a.id) }
  if (/\.glb$/i.test(a.fileName)) return { ...shared, kind: 'model', src: downloadUrl(a.id) }
  if (hasPages(a)) return { ...shared, kind: 'document', attachmentId: a.id }
  return null
}

/** Those of them the modal shows, in their order. */
export const attachmentsMedia = (files: Attachment[]): Media[] => files.map(attachmentMedia).filter((m) => m !== null)
