// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { AiNotice } from '@/components/app/ai-notice'
import { QueryError } from '@/components/app/query-state'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { DataTable, type ColumnDef } from '@/components/ui/data-table'
import { Skeleton } from '@/components/ui/skeleton'
import { ApiError } from '@/lib/api'
import { changeReportQuery, type ChangeReport, type Judgement, type ReportPerson } from './tasks-api'

const plural = (n: number, one: string, many = `${one}s`) => `${n.toLocaleString()} ${n === 1 ? one : many}`

/** The commits something rests on, by their short ids. */
export function Commits({ ids }: { ids: string[] }) {
  return (
    <span className="text-xs text-muted-foreground">
      {ids.map((c, i) => (
        <span key={c}>
          {i > 0 && ', '}
          <code title={c}>{c.slice(0, 12)}</code>
        </span>
      ))}
    </span>
  )
}

const people: ColumnDef<ReportPerson>[] = [
  {
    id: 'name',
    accessorFn: (p) => p.name,
    header: 'Person',
    cell: ({ row: { original: p } }) => (
      <span>
        {p.bot ? p.name : <a href={`#person-${p.id}`} className="font-medium underline-offset-4 hover:underline">{p.name}</a>}
        {p.bot && <Badge variant="outline" className="ml-2">Automation</Badge>}
        <span className="block text-xs text-muted-foreground">{p.repo ?? p.email}</span>
      </span>
    ),
  },
  { accessorKey: 'commits', header: 'Commits' },
  { accessorKey: 'days', header: 'Days' },
  { id: 'lines', accessorFn: (p) => p.added + p.deleted, header: 'Lines', cell: ({ row: { original: p } }) => <span className="tabular-nums">+{p.added.toLocaleString()} -{p.deleted.toLocaleString()}</span> },
  { id: 'hours', accessorFn: (p) => p.time?.hours ?? -1, header: 'Hours (estimate)', cell: ({ row: { original: p } }) => (p.time ? <span title={p.time.basis}>about {p.time.hours}</span> : '–') },
  { id: 'arena', accessorFn: (p) => p.codeArena.commits, header: 'By Code Arena', cell: ({ row: { original: p } }) => (p.codeArena.commits > 0 ? `${p.codeArena.commits} of ${p.codeArena.of}` : 'not detectable') },
]

function Judgements({ title, of, list, label }: { title: string; of: string; list: Judgement[]; label: (name: string) => string }) {
  if (list.length === 0) return null
  return (
    <table className="w-full text-sm" aria-label={title}>
      <thead>
        <tr className="text-left text-xs text-muted-foreground">
          {[of, '1 to 5', 'Why, and the commits it rests on'].map((h) => (
            <th key={h} className="px-2.5 py-2 font-medium">{h}</th>
          ))}
        </tr>
      </thead>
      <tbody>
        {list.map((j) => (
          <tr key={j.name} className="border-t align-top">
            <th scope="row" className="px-2.5 py-2 text-left font-medium">{label(j.name)}</th>
            <td className="px-2.5 py-2 tabular-nums">{j.score}</td>
            <td className="px-2.5 py-2">
              {j.why} <Commits ids={j.commits} />
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}

/** One person: what they changed, the estimate with its basis, and the judgement with the commits under it. */
function Person({ p, report }: { p: ReportPerson; report: ChangeReport }) {
  const quality = (name: string) => report.rubric.find((r) => r.name === name)?.label ?? name
  return (
    <section id={`person-${p.id}`} aria-label={p.repo ? `${p.name} in ${p.repo}` : p.name} className="grid scroll-mt-20 gap-3 border-t pt-4 first:border-t-0 first:pt-0">
      <h3 className="font-semibold">
        {p.name} <span className="text-sm font-normal text-muted-foreground">{p.repo ?? p.email}</span>
      </h3>
      <dl className="grid gap-x-6 gap-y-2 text-sm sm:grid-cols-[10rem_1fr]">
        <dt className="text-muted-foreground">Time</dt>
        <dd>{p.time ? `About ${p.time.hours} hours, an estimate: ${p.time.basis}.` : 'No estimate: no commit of theirs is dated in the period.'}</dd>
        <dt className="text-muted-foreground">Code Arena</dt>
        <dd>
          {p.codeArenaSaid} <Commits ids={p.codeArena.evidence} />
        </dd>
        {p.codeCommits > 0 && (
          <>
            <dt className="text-muted-foreground">Tests</dt>
            <dd>
              Changed in {p.withTests} of the {plural(p.codeCommits, 'commit')} that change code.
            </dd>
          </>
        )}
        {p.languages.length > 0 && (
          <>
            <dt className="text-muted-foreground">Languages</dt>
            <dd className="flex flex-wrap gap-1.5">
              {p.languages.map((l) => (
                <Badge key={l.name} variant="outline" title={`${l.evidence.map((c) => c.slice(0, 12)).join(', ')}`}>
                  {l.name}: {plural(l.commits, 'commit')}
                </Badge>
              ))}
            </dd>
          </>
        )}
        {p.areas.length > 0 && (
          <>
            <dt className="text-muted-foreground">Parts</dt>
            <dd className="flex flex-wrap gap-1.5">
              {p.areas.map((a) => (
                <Badge key={a.name} variant="outline" title={`${a.evidence.map((c) => c.slice(0, 12)).join(', ')}`}>
                  {a.name}: {plural(a.commits, 'commit')}
                </Badge>
              ))}
            </dd>
          </>
        )}
      </dl>
      {p.assessment?.problem ? (
        <p className="text-sm text-muted-foreground">Quality and skills: not assessed. {p.assessment.problem}</p>
      ) : (
        p.assessment && (
          <div className="grid gap-3">
            <Judgements title={`Quality of ${p.name}'s changes`} of="Quality" list={p.assessment.quality} label={quality} />
            <Judgements title={`Skills ${p.name}'s changes show`} of="Skill" list={p.assessment.skills} label={(n) => n[0]!.toUpperCase() + n.slice(1)} />
            <p className="text-xs text-muted-foreground">A model&apos;s judgement of the changes, not of the person. Basis: {p.assessment.basis}.</p>
          </div>
        )
      )}
      {p.log.length > 0 && (
        <details className="text-sm">
          <summary className="cursor-pointer text-muted-foreground">{p.logTotal > p.log.length ? `The newest ${p.log.length} of ${plural(p.logTotal, 'commit')}` : plural(p.logTotal, 'commit')}</summary>
          <ul className="mt-2 grid gap-1">
            {p.log.map((c) => (
              <li key={`${c.repo}${c.sha}`} className="flex flex-wrap gap-x-2">
                <code className="text-xs" title={c.sha}>{c.sha.slice(0, 12)}</code>
                <span className="min-w-0 flex-1">{c.subject}</span>
                <span className="text-xs text-muted-foreground tabular-nums">+{c.added} -{c.deleted}</span>
                {c.codeArena && <Badge variant="secondary">Code Arena</Badge>}
              </li>
            ))}
          </ul>
        </details>
      )}
    </section>
  )
}

/** A change report: what changed in each repository, who changed what, and the rules its numbers follow. */
export function ChangeReportView({ run }: { run: string }) {
  const report = useQuery(changeReportQuery(run))
  if (report.error instanceof ApiError && report.error.http === 403) return <Alert title="The report is not yours to read">{report.error.message}</Alert>
  if (report.error) return <QueryError error={report.error} retry={() => report.refetch()} />
  if (!report.data) return <Skeleton className="h-64" />
  const r = report.data
  const persons = r.people.filter((p) => !p.bot)
  return (
    <>
      {r.notes.length > 0 && (
        <Alert title="What is not in it">
          <ul className="grid gap-1">
            {r.notes.map((n) => (
              <li key={n}>{n}</li>
            ))}
          </ul>
        </Alert>
      )}
      <Card>
        <CardHeader>
          <CardTitle>What changed</CardTitle>
          <CardDescription>{r.period}. Written by the model from the commits named beside each point.</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-5">
          {r.repos.map((x) => (
            <section key={x.name} aria-label={x.name} className="grid gap-2">
              <h3 className="font-semibold">{x.name}</h3>
              {x.range && (
                <p className="text-sm text-muted-foreground">
                  {x.range}
                  {x.fromCommit && (
                    <>
                      {' '}
                      <Commits ids={[x.fromCommit]} />
                    </>
                  )}
                  , up to {x.ref ?? 'its default branch'}.
                </p>
              )}
              <p className="text-sm text-muted-foreground">
                {plural(x.commits, 'commit')} by {plural(x.authors, 'author')}, {plural(x.files, 'file')}, +{x.added.toLocaleString()} -{x.deleted.toLocaleString()} lines
                {x.generated > 0 && `, and ${x.generated.toLocaleString()} in lock and generated files`}; {x.codeArena > 0 ? `${x.codeArena} made by Code Arena` : 'no commit carries Code Arena’s trailers'}.
              </p>
              {x.changes.length > 0 ? (
                <ul className="grid list-disc gap-1 pl-5 text-sm">
                  {x.changes.map((c) => (
                    <li key={c.text}>
                      {c.text} <Commits ids={c.commits} />
                    </li>
                  ))}
                </ul>
              ) : (
                x.problem && <p className="text-sm text-muted-foreground">No account of it: {x.problem}</p>
              )}
            </section>
          ))}
          <AiNotice className="justify-start" />
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>Who changed what</CardTitle>
          <CardDescription>People as the commits name them. Use it to ask them, not to decide about them.</CardDescription>
        </CardHeader>
        <CardContent className="grid gap-6">
          <DataTable columns={people} data={r.people} noun="people" pageSize={25} getRowId={(p) => p.id} compact empty="Nobody committed in the period." />
          {persons.map((p) => (
            <Person key={p.id} p={p} report={r} />
          ))}
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>How to read it</CardTitle>
        </CardHeader>
        <CardContent>
          <dl className="grid gap-3 text-sm">
            {r.rules.map((x) => (
              <div key={x.about}>
                <dt className="font-medium">{x.about}</dt>
                <dd className="text-muted-foreground">{x.text}</dd>
              </div>
            ))}
          </dl>
        </CardContent>
      </Card>
    </>
  )
}
