// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation } from '@tanstack/react-query'
import { FileSearch } from 'lucide-react'
import { useRef } from 'react'
import { Link } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'

interface Lookup {
  found: boolean
  code?: string
  person?: string
  what?: string
  format?: string
  label?: string | null
  at?: string
  how?: string
}

/**
 * Admin → Security → Exports: who exported a file that turned up where it should not. Every report, written report, canvas
 * and chat saved leaves with a signed code and its hash kept (Settings → Exports); a file dropped here is matched by its
 * bytes, or by its code when it was changed since. Each look is audited.
 */
export function SecurityExportsPage() {
  const input = useRef<HTMLInputElement>(null)
  const look = useMutation({
    mutationFn: (file: File) => {
      const form = new FormData()
      form.append('file', file)
      return api<Lookup>('/api/admin/security/exports/lookup', { body: form })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const pick = (files: FileList | null) => {
    if (files?.[0]) look.mutate(files[0])
  }
  const r = look.data
  return (
    <>
      <PageHeader
        title="Exports"
        description="Who exported a file that turned up where it should not. Every export carries a signed code, and its hash is kept: an exact copy is found by its bytes, a changed one by its code."
      />
      <div
        className="grid place-items-center gap-3 rounded-xl border-2 border-dashed p-10 text-center text-sm text-muted-foreground"
        onDragOver={(e) => e.preventDefault()}
        onDrop={(e) => {
          e.preventDefault()
          pick(e.dataTransfer.files)
        }}
      >
        <FileSearch className="size-8" aria-hidden />
        <p>Drop the file here: a PDF, Word, Excel, CSV, Markdown or web page, or a picture.</p>
        <input ref={input} type="file" className="sr-only" aria-label="The file to look up" onChange={(e) => pick(e.target.files)} />
        <Button variant="outline" loading={look.isPending} onClick={() => input.current?.click()}>
          Choose a file
        </Button>
      </div>
      {r && (
        <Alert variant={r.found ? 'success' : undefined} className="mt-4" aria-label="What the file says">
          {r.found ? (
            <div className="grid gap-1 text-sm">
              <p className="font-medium">
                Exported by {r.person} on {new Date(r.at!).toLocaleString()}.
              </p>
              <p>
                {r.what} ({r.format}), export {r.code}
                {r.label ? `, labelled "${r.label}"` : ''}.
              </p>
              <p className="text-muted-foreground">How it was found: {r.how}.</p>
            </div>
          ) : (
            <p className="text-sm">No export of this Arena: the file carries no mark signed here, and no export had these bytes.</p>
          )}
        </Alert>
      )}
      <p className="mt-4 text-sm text-muted-foreground">
        Labels and marks are set in <Link to="/admin/settings#exports" className="text-primary-ink underline-offset-2 hover:underline">Settings → Exports</Link>.
      </p>
    </>
  )
}
