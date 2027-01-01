// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useState } from 'react'
import { Link } from 'react-router'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { severities, severityVariant } from '@/pages/code/severity'
import type { Across, RunFinding } from './tasks-api'

const head = 'text-left text-xs text-muted-foreground'

/** What the repositories of a security review share: a weakness, a vulnerable package, and whose history holds a secret. */
export function AcrossCard({ across: d }: { across: Across }) {
  return (
    <Card>
      <CardHeader>
        <CardTitle>What they share</CardTitle>
        <CardDescription>From the findings of each repository.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4 lg:grid-cols-2">
        <div className="grid content-start gap-2">
          <h3 className="text-sm font-semibold">Weaknesses in more than one</h3>
          {d.weaknesses.length === 0 ? (
            <p className="text-sm text-muted-foreground">None: each weakness is in one repository only.</p>
          ) : (
            <table className="w-full text-sm" aria-label="Weaknesses in more than one">
              <thead>
                <tr className={head}>
                  <th className="py-1.5 pr-3 font-medium">Weakness</th>
                  <th className="py-1.5 pr-3 font-medium">Worst</th>
                  <th className="py-1.5 pr-3 text-right font-medium">Findings</th>
                  <th className="py-1.5 font-medium">In</th>
                </tr>
              </thead>
              <tbody>
                {d.weaknesses.map((w) => (
                  <tr key={w.cwe} className="border-t align-top">
                    <td className="py-1.5 pr-3">
                      <span className="font-medium">{w.cwe}</span> <span className="text-muted-foreground">{w.title.replace(`${w.cwe}: `, '')}</span>
                    </td>
                    <td className="py-1.5 pr-3">
                      <Badge variant={severityVariant[w.worst]}>{w.worst}</Badge>
                    </td>
                    <td className="py-1.5 pr-3 text-right tabular-nums">{w.findings}</td>
                    <td className="py-1.5 text-xs">{w.repositories.join(', ')}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>
        <div className="grid content-start gap-2">
          <h3 className="text-sm font-semibold">Vulnerable packages in more than one</h3>
          {d.packages.length === 0 ? (
            <p className="text-sm text-muted-foreground">None shared.</p>
          ) : (
            <table className="w-full text-sm" aria-label="Vulnerable packages in more than one">
              <thead>
                <tr className={head}>
                  <th className="py-1.5 pr-3 font-medium">Package</th>
                  <th className="py-1.5 pr-3 font-medium">Worst</th>
                  <th className="py-1.5 font-medium">In</th>
                </tr>
              </thead>
              <tbody>
                {d.packages.map((p) => (
                  <tr key={p.package} className="border-t align-top">
                    <td className="py-1.5 pr-3">
                      <span className="font-medium">{p.package}</span> <span className="text-xs text-muted-foreground">{p.advisories}</span>
                    </td>
                    <td className="py-1.5 pr-3">
                      <Badge variant={severityVariant[p.worst]}>{p.worst}</Badge>
                    </td>
                    <td className="py-1.5 text-xs">{p.repositories.join(', ')}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          {d.withSecrets.length > 0 && (
            <Alert variant="destructive" className="mt-2">
              Secrets in the code or history of {d.withSecrets.join(', ')}: revoke them, and check none is used in another repository.
            </Alert>
          )}
        </div>
      </CardContent>
    </Card>
  )
}

/** Every finding of a run, the worst first; each opens its repository's own review, where it is decided. */
export function FindingsCard({ findings }: { findings: RunFinding[] }) {
  const [repo, setRepo] = useState('all')
  const [severity, setSeverity] = useState('all')
  const repos = [...new Set(findings.map((f) => f.project))].sort()
  const shown = findings.filter((f) => (repo === 'all' || f.project === repo) && (severity === 'all' || f.severity === severity))
  return (
    <Card>
      <CardHeader>
        <CardTitle>Every finding</CardTitle>
        <CardDescription>The worst first; each opens in its repository&apos;s review, to fix, accept or mark wrong.</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        <div className="flex flex-wrap gap-2">
          {repos.length > 1 && (
            <Select value={repo} onValueChange={setRepo}>
              <SelectTrigger className="h-9 w-56" aria-label="Repository">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="all">Every repository</SelectItem>
                {repos.map((r) => (
                  <SelectItem key={r} value={r}>
                    {r}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          )}
          <Select value={severity} onValueChange={setSeverity}>
            <SelectTrigger className="h-9 w-40" aria-label="Severity">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              <SelectItem value="all">Every severity</SelectItem>
              {severities.map((v) => (
                <SelectItem key={v} value={v}>
                  {v}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          <span className="self-center text-sm text-muted-foreground">{shown.length} shown</span>
        </div>
        <ul className="grid gap-1" aria-label="Every finding">
          {shown.map((f) => (
            <li key={f.id}>
              <Link to={`/code-review/scans/${f.scanId}`} className="flex flex-wrap items-center gap-2 rounded-md px-2 py-1.5 text-sm hover:bg-accent">
                <Badge variant={severityVariant[f.severity]}>{f.severity}</Badge>
                {f.exploited && <Badge variant="destructive">known exploited</Badge>}
                {f.state !== 'open' && <Badge variant="secondary">{f.state}</Badge>}
                <span className="min-w-0 flex-1 truncate">{f.title}</span>
                <code className="text-xs text-muted-foreground">
                  {f.project} · {f.path}
                  {f.line > 0 ? `:${f.line}` : ''}
                </code>
              </Link>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  )
}
