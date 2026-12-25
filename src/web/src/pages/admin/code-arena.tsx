// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Rocket, Trash2, Upload, X } from 'lucide-react'
import { useRef, useState } from 'react'
import { PageHeader } from '@/components/app/page-header'
import { PageSkeleton, QueryError } from '@/components/app/query-state'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { sizeLabel } from '@/lib/skills'

interface Build {
  rid: string
  size: number
  sha256: string
  package: string
  packageSize: number
  packageSha256: string
}

interface Release {
  version: string
  published: boolean
  added: string
  builds: Build[]
  /** The systems whose builds are signed. */
  signed: string[]
}

interface Held {
  /** This Arena signs its builds (the host did): only signed ones are offered. */
  signing: boolean
  releases: Release[]
  systems: { rid: string; system: string }[]
}

/** Admin → Code Arena: the versions this Arena holds, and the one Code Arena on people's computers is offered. */
export function CodeArenaPage() {
  const queries = useQueryClient()
  const confirm = useConfirm()
  const file = useRef<HTMLInputElement>(null)
  const [uploading, setUploading] = useState<string | null>(null)
  const held = useQuery({ queryKey: ['admin', 'code-arena'], queryFn: ({ signal }) => api<Held>('/api/admin/code-arena', { signal }) })
  const changed = () => queries.invalidateQueries({ queryKey: ['admin', 'code-arena'] })

  const upload = async (files: File[]) => {
    for (const f of files) {
      setUploading(f.name)
      try {
        await api(`/api/admin/code-arena/packages/${encodeURIComponent(f.name)}`, { method: 'PUT', body: f })
        toast.success(`${f.name} is added`)
      } catch (e) {
        toast.error(`${f.name}: ${errorMessage(e)}`)
      }
      await changed()
    }
    setUploading(null)
  }
  const publish = useMutation({
    mutationFn: (version: string | null) => api('/api/admin/code-arena/published', { method: 'PUT', body: { version } }),
    onSuccess: (_, version) => {
      toast.success(version ? `Code Arena ${version} is offered from now on` : 'No version is offered')
      return changed()
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const remove = useMutation({
    mutationFn: (version: string) => api(`/api/admin/code-arena/versions/${encodeURIComponent(version)}`, { method: 'DELETE' }),
    onSuccess: changed,
    onError: (e) => toast.error(errorMessage(e)),
  })

  const name = (rid: string) => held.data?.systems.find((s) => s.rid === rid)?.system ?? rid
  const published = held.data?.releases.find((r) => r.published)

  return (
    <>
      <PageHeader
        title="Code Arena"
        description="The versions of Code Arena this Arena holds. The published one is offered to Code Arena on people's computers: its IDE checks at start and once a day, says a newer version is there, and installs it when they say so."
        actions={
          <>
            <input
              ref={file}
              type="file"
              multiple
              accept=".gz,.zip"
              className="sr-only"
              aria-label="Code Arena packages"
              tabIndex={-1}
              onChange={(e) => {
                const files = Array.from(e.target.files ?? [])
                e.target.value = ''
                void upload(files)
              }}
            />
            <Button onClick={() => file.current?.click()} disabled={uploading !== null}>
              <Upload /> {uploading ? `Adding ${uploading}…` : 'Add packages'}
            </Button>
          </>
        }
      />
      {held.isPending && <PageSkeleton />}
      {held.isError && <QueryError error={held.error} retry={() => held.refetch()} />}
      {held.data && held.data.releases.length === 0 && (
        <Alert>
          No versions yet. Add the packages of a release as they were published (code-arena-VERSION-SYSTEM.tar.gz, or .zip for Windows), then publish the version.
        </Alert>
      )}
      {held.data && held.data.releases.length > 0 && !published && <Alert>No version is published: Code Arena is told this Arena serves no builds.</Alert>}
      <ul className="grid gap-4">
        {held.data?.releases.map((r) => (
          <li key={r.version}>
            <Card aria-label={`Version ${r.version}`}>
              <CardHeader className="flex-row flex-wrap items-center justify-between gap-3">
                <CardTitle className="flex items-center gap-2">
                  {r.version}
                  {r.published && <Badge variant="success">Published</Badge>}
                  {held.data.signing && <Badge variant={r.signed.length === r.builds.length ? 'secondary' : 'warning'}>{r.signed.length === r.builds.length ? 'Signed' : r.signed.length === 0 ? 'Not signed (offered unsigned)' : 'Partly signed'}</Badge>}
                </CardTitle>
                <div className="flex flex-wrap gap-2">
                  {r.published ? (
                    <Button variant="outline" size="sm" onClick={() => publish.mutate(null)} disabled={publish.isPending}>
                      <X /> Unpublish
                    </Button>
                  ) : (
                    <>
                      <Button size="sm" onClick={() => publish.mutate(r.version)} disabled={publish.isPending}>
                        <Rocket /> Publish
                      </Button>
                      <Button
                        variant="ghost"
                        size="sm"
                        onClick={async () => {
                          if (await confirm({ title: `Remove Code Arena ${r.version}?`, description: 'Its packages are deleted from this Arena.', confirm: 'Remove', destructive: true })) remove.mutate(r.version)
                        }}
                      >
                        <Trash2 /> Remove
                      </Button>
                    </>
                  )}
                </div>
              </CardHeader>
              <CardContent className="grid gap-3">
                {held.data.signing && r.signed.length < r.builds.length && (
                  <p className="text-sm text-muted-foreground">
                    Signing is optional: an unsigned version is published and offered without a signature. To sign it, on the host: <code className="font-mono">sudo arenactl sign {r.version}</code>
                  </p>
                )}
                <ul className="grid gap-1.5 text-sm">
                  {r.builds.map((b) => (
                    <li key={b.rid} className="flex flex-wrap items-baseline justify-between gap-x-4">
                      <span>{name(b.rid)}</span>
                      <span className="text-muted-foreground" title={`SHA-256 ${b.packageSha256}`}>
                        {b.package} · {sizeLabel(b.packageSize)}
                      </span>
                    </li>
                  ))}
                </ul>
              </CardContent>
            </Card>
          </li>
        ))}
      </ul>
    </>
  )
}
