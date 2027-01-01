// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { MediaThumb } from '@/components/ui/media-modal'
import { screenshotMedia, screenshotUrls } from './screenshots'

/** The screenshots sent with feedback, small; each opens large. */
export function FeedbackScreenshots({ base, count }: { base: string; count: number }) {
  if (count <= 0) return null
  const shots = screenshotMedia(screenshotUrls(base, count))
  return (
    <ul aria-label="Screenshots" className="flex flex-wrap gap-2">
      {shots.map((s, n) => (
        <li key={s.key}>
          <MediaThumb items={shots} index={n} className="h-20 w-32 object-cover" buttonClassName="rounded-md hover:opacity-90" />
        </li>
      ))}
    </ul>
  )
}
