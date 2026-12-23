// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useCallback, useEffect, useRef, useState } from 'react'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { saveGraph, type GraphDoc } from './graph-api'

export type Saved = 'saved' | 'saving' | 'error'

/**
 * Keeps a graph saved: a moment after the last change, at once when the editor is left or `flush` is asked, and with the
 * browser's warning when the tab is closed before it is.
 */
export function useGraphSave(id: string, doc: GraphDoc, initial: GraphDoc) {
  const [state, setState] = useState<Saved>('saved')
  const latest = useRef(doc)
  /** The graph last handed to the server; null after a save that failed, so the next one sends again. */
  const sent = useRef<GraphDoc | null>(initial)
  const onWay = useRef(0)

  const flush = useCallback(async () => {
    if (sent.current === latest.current) return
    const now = latest.current
    sent.current = now
    onWay.current++
    setState('saving')
    try {
      await saveGraph(id, { doc: now })
      if (--onWay.current === 0 && sent.current === latest.current) setState('saved')
    } catch (e) {
      onWay.current--
      if (sent.current === now) sent.current = null
      setState('error')
      toast.error(errorMessage(e))
      throw e
    }
  }, [id])

  useEffect(() => {
    latest.current = doc
    if (sent.current === doc) return
    setState('saving')
    const t = setTimeout(() => void flush().catch(() => undefined), 500)
    return () => clearTimeout(t)
  }, [doc, flush])

  useEffect(() => {
    const leaving = (e: BeforeUnloadEvent) => {
      if (sent.current === latest.current && onWay.current === 0) return
      e.preventDefault()
      void flush().catch(() => undefined)
    }
    window.addEventListener('beforeunload', leaving)
    return () => {
      window.removeEventListener('beforeunload', leaving)
      void flush().catch(() => undefined)
    }
  }, [flush])

  return { state, flush }
}
