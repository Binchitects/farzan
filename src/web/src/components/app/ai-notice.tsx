// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { Info } from 'lucide-react'
import { infoQuery } from '@/lib/api'
import { cn } from '@/lib/utils'

/** The words when the server has not said yet (Settings → Branding → Notice under answers). */
export const DEFAULT_AI_NOTICE = 'AI can make mistakes. Double-check answers.'

/** The notice's words, as the server says them. */
export function useAiNotice(): string {
  const info = useQuery(infoQuery)
  return info.data?.aiNotice?.trim() || DEFAULT_AI_NOTICE
}

/** Under whatever a model wrote: that it can be wrong. One quiet line. */
export function AiNotice({ className }: { className?: string }) {
  const words = useAiNotice()
  return (
    <p className={cn('flex items-center justify-center gap-1 text-xs text-muted-foreground', className)}>
      <Info className="size-3 shrink-0" aria-hidden />
      {words}
    </p>
  )
}
