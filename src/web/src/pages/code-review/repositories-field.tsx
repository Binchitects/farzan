// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { Check, Copy, FolderGit2, Plus, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { api, mayUse, meQuery } from '@/lib/api'
import { readRepository, type NamedRepository } from '@/lib/repositories'
import { hostOf } from '@/lib/scopes'
import { configQuery } from '@/pages/chat/api'
import { myRepositoriesQuery } from '@/pages/code/api'
import { SuggestInput } from './suggest-input'
import { refProblem, repoRefsQuery, repoSearchQuery, type RefKind, type ReviewRepo } from './tasks-api'

export const mostRepositories = 20
const mostListed = 100

/** A repository as the form has it: each kind's text is kept while it is typed. */
export interface RepoDraft {
  key: string
  project: string
  /** default: the task's ref, else the repository's own default branch. */
  at: RefKind | 'default'
  ref: string
  /** period: what the whole report covers. */
  since: 'period' | 'tag' | 'commit'
  from: string
}

let made = 0
export const draftOf = (r: Pick<ReviewRepo, 'project' | 'refKind' | 'ref' | 'fromKind' | 'from'>): RepoDraft => ({
  key: `repo-${++made}`,
  project: r.project,
  at: r.ref ? (r.refKind ?? 'branch') : 'default',
  ref: r.ref ?? '',
  since: r.from ? (r.fromKind ?? 'tag') : 'period',
  from: r.from ?? '',
})

/** What is saved of it: a boundary is a change report's alone. */
export const repoOf = (d: RepoDraft, bounded: boolean): ReviewRepo => ({
  host: 'gitlab',
  project: d.project,
  refKind: d.at === 'default' ? null : d.at,
  ref: d.at === 'default' ? null : d.ref.trim(),
  ...(bounded && d.since !== 'period' && { fromKind: d.since, from: d.from.trim() }),
})

const atProblem = (d: RepoDraft) => (d.at === 'default' ? null : refProblem(d.at, d.ref.trim()))
const sinceProblem = (d: RepoDraft) => (d.since === 'period' ? null : refProblem(d.since, d.from.trim()))
const same = (a: RepoDraft, b: RepoDraft) => a.project.toLowerCase() === b.project.toLowerCase() && a.at === b.at && (a.at === 'default' || a.ref.trim() === b.ref.trim())

/** Why the repositories will not do yet, or null; the server decides it again. */
export function repositoriesProblem(repos: RepoDraft[], bounded: boolean): string | null {
  if (repos.length === 0) return 'Add at least one repository.'
  if (repos.length > mostRepositories) return `${mostRepositories} repositories at most.`
  for (const [i, r] of repos.entries()) {
    if (atProblem(r)) return `${r.project}: name its ${r.at}.`
    if (bounded && sinceProblem(r)) return `${r.project}: name the ${r.since} its changes start after.`
    if (repos.slice(0, i).some((x) => same(x, r))) return `${r.project} is there twice at the same ref.`
  }
  return null
}

/** The branches of a repository in the index, suggested when its GitLab cannot be asked. Not there for people without the wiki. */
const branchesQuery = {
  queryKey: ['wiki', 'repos'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ repo: string; branches: { branch: string }[] }[]>('/api/wiki/code/repos', { signal }),
  staleTime: 60_000,
  retry: false,
}

/**
 * The repositories of a task, all on one page: a search over the connected GitLab's that suggests as one types, a list of those in the index that
 * one press adds from, or a path or an address pasted (several at once); each with its ref in its own row, and for a change report the tag or commit its changes start after.
 */
export function RepositoriesField({ repos, onChange, defaultRef, bounded }: { repos: RepoDraft[]; onChange: (r: RepoDraft[]) => void; defaultRef: string; bounded: boolean }) {
  const me = useQuery(meQuery)
  const mine = useQuery(myRepositoriesQuery)
  const config = useQuery(configQuery)
  const indexed = useQuery({ ...branchesQuery, enabled: mayUse(me.data, 'feature.wiki') })
  const [words, setWords] = useState('')
  const [refused, setRefused] = useState<string | null>(null)
  const known = (mine.data ?? []).filter((r) => hostOf(r.path) === 'gitlab')
  const q = words.trim().toLowerCase()
  const found = known.filter((r) => !q || r.path.toLowerCase().includes(q))
  const full = repos.length >= mostRepositories
  const gitlab = config.data?.gitlabUrl ? new URL(config.data.gitlabUrl).host : null

  /** Adds what is named, each once; the rest stays in the box with why. */
  const add = (text: string) => {
    const parts = text.split(/[\s,]+/).filter(Boolean)
    const next = [...repos]
    const left: string[] = []
    let why: string | null = null
    for (const part of parts) {
      const r: NamedRepository | null = readRepository(part)
      if (!r) why ??= `${part} is not a path (group/project) or an address.`
      else if (r.host && gitlab && r.host !== gitlab) why ??= `${r.host} is not the connected GitLab (${gitlab}).`
      else if (next.length >= mostRepositories) why ??= `${mostRepositories} repositories at most.`
      else {
        const d = draftOf(r)
        if (!next.some((x) => same(x, d))) next.push(d)
        continue
      }
      left.push(part)
    }
    setWords(left.join(' '))
    setRefused(why)
    if (next.length > repos.length) onChange(next)
  }
  const change = (key: string, by: Partial<RepoDraft>) => onChange(repos.map((r) => (r.key === key ? { ...r, ...by } : r)))

  return (
    <div className="grid gap-4">
      <div className="grid gap-2">
        <div className="flex items-start gap-2">
          <Field label="Find a repository" className="flex-1" hint="Of the connected GitLab, read with your own access. Type part of a name to search it, or paste paths or addresses: a branch's, a tag's or a commit's page brings its ref." error={refused ?? undefined}>
            <SuggestInput
              value={words}
              placeholder="group/project"
              ask={(typed) => (typed ? repoSearchQuery(typed) : null)}
              none={readRepository(words) ? 'None you may read by that path. Add takes it, and the run looks for it.' : 'None you may read by that name.'}
              has={(path) => repos.some((x) => x.project.toLowerCase() === path.toLowerCase())}
              onPick={(s) => add(s.value)}
              onChange={(text) => {
                setWords(text)
                setRefused(null)
              }}
              onPaste={(e) => {
                const text = e.clipboardData.getData('text')
                if (!text.trim() || words.trim() || !text.split(/[\s,]+/).filter(Boolean).every((x) => readRepository(x))) return
                e.preventDefault()
                add(text)
              }}
              onKeyDown={(e) => {
                if (e.key !== 'Enter') return
                e.preventDefault()
                // One match left is the one meant.
                if (words.trim()) add(found.length === 1 ? found[0]!.path : words)
              }}
            />
          </Field>
          <Button type="button" variant="outline" className="mt-[1.625rem]" disabled={!words.trim() || full} onClick={() => add(words)}>
            <Plus /> Add
          </Button>
        </div>
        {known.length > 0 && (
          <div role="group" aria-label="Your repositories" className="grid max-h-52 gap-1 overflow-y-auto rounded-lg border p-2 sm:grid-cols-2">
            {found.slice(0, mostListed).map((r) => {
              const there = repos.some((x) => x.project.toLowerCase() === r.path.toLowerCase())
              return (
                <Button
                  key={r.path}
                  type="button"
                  variant={there ? 'secondary' : 'ghost'}
                  size="sm"
                  className="min-w-0 justify-start"
                  aria-pressed={there}
                  disabled={full && !there}
                  title={r.path}
                  onClick={() => onChange(there ? repos.filter((x) => x.project.toLowerCase() !== r.path.toLowerCase()) : [...repos, draftOf({ project: r.path })])}
                >
                  {there ? <Check /> : <Plus />} <span className="truncate">{r.path}</span>
                </Button>
              )
            })}
            {found.length === 0 && <p className="text-sm text-muted-foreground">None of yours by that name{readRepository(words) ? ': Add takes it, and the run looks for it.' : '.'}</p>}
            {found.length > mostListed && (
              <p className="text-xs text-muted-foreground sm:col-span-2">
                The first {mostListed} of {found.length}: type more of the name.
              </p>
            )}
          </div>
        )}
      </div>
      {repos.length > 0 && (
        <ul className="grid gap-2" aria-label="The repositories">
          {repos.map((r) => {
            const branches = [
              ...new Set([...(indexed.data ?? []).filter((x) => x.repo === r.project).flatMap((x) => x.branches.map((b) => b.branch)), ...known.filter((x) => x.path === r.project).flatMap((x) => (x.defaultBranch ? [x.defaultBranch] : []))]),
            ]
            // A boundary's commits are those of the ref the repository is read at.
            const readAt = r.at === 'default' ? defaultRef.trim() : r.ref.trim()
            const history = readAt && !refProblem(r.at === 'commit' ? 'commit' : null, readAt) ? readAt : null
            return (
              <li key={r.key} className="flex flex-wrap items-center gap-2 rounded-md border px-3 py-2 text-sm">
                <FolderGit2 className="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
                <span className="min-w-40 flex-1 truncate font-medium" title={r.project}>
                  {r.project}
                </span>
                <Select value={r.at} onValueChange={(at) => change(r.key, { at: at as RepoDraft['at'] })}>
                  <SelectTrigger size="sm" className="w-44" aria-label={`Read ${r.project} at`}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="default">{defaultRef.trim() ? `The task's ref (${defaultRef.trim()})` : 'Its default branch'}</SelectItem>
                    <SelectItem value="branch">A branch</SelectItem>
                    <SelectItem value="tag">A tag</SelectItem>
                    <SelectItem value="commit">A commit</SelectItem>
                  </SelectContent>
                </Select>
                {r.at !== 'default' && (
                  <SuggestInput
                    key={r.at}
                    mono
                    className="w-44"
                    aria-label={`${r.at === 'branch' ? 'Branch' : r.at === 'tag' ? 'Tag' : 'Commit'} of ${r.project}`}
                    aria-invalid={!!r.ref.trim() && !!atProblem(r)}
                    placeholder={r.at === 'branch' ? 'release/3.0' : r.at === 'tag' ? 'v1.2.0' : 'message or id'}
                    title={r.ref}
                    ask={(typed) => repoRefsQuery(r.project, r.at as RefKind, typed)}
                    otherwise={r.at === 'branch' ? branches.map((b) => ({ value: b, label: b })) : undefined}
                    none={r.at === 'commit' ? 'None on its default branch says that. One of another branch: give its id.' : `No ${r.at} by that name.`}
                    value={r.ref}
                    onChange={(ref) => change(r.key, { ref })}
                  />
                )}
                {bounded && (
                  <>
                    <Select value={r.since} onValueChange={(since) => change(r.key, { since: since as RepoDraft['since'] })}>
                      <SelectTrigger size="sm" className="w-44" aria-label={`Changes of ${r.project} since`}>
                        <SelectValue />
                      </SelectTrigger>
                      <SelectContent>
                        <SelectItem value="period">The period above</SelectItem>
                        <SelectItem value="tag">Since a tag</SelectItem>
                        <SelectItem value="commit">Since a commit</SelectItem>
                      </SelectContent>
                    </Select>
                    {r.since !== 'period' && (
                      <SuggestInput
                        key={r.since}
                        mono
                        className="w-44"
                        aria-label={`${r.since === 'tag' ? 'Tag' : 'Commit'} the changes of ${r.project} start after`}
                        aria-invalid={!!r.from.trim() && !!sinceProblem(r)}
                        placeholder={r.since === 'tag' ? 'v1.1.0' : 'message or id'}
                        title={r.from}
                        ask={(typed) => repoRefsQuery(r.project, r.since as RefKind, typed, r.since === 'commit' ? history : null)}
                        none={r.since === 'commit' ? 'None says that in what the report reads. Give its id.' : 'No tag by that name.'}
                        value={r.from}
                        onChange={(from) => change(r.key, { from })}
                      />
                    )}
                  </>
                )}
                <Button type="button" variant="ghost" size="icon" aria-label={`Add ${r.project} again, at another ref`} title="Add it again, at another ref" disabled={full} onClick={() => onChange(repos.flatMap((x) => (x.key === r.key ? [x, { ...draftOf({ project: x.project }), at: 'branch' as const }] : [x])))}>
                  <Copy />
                </Button>
                <Button type="button" variant="ghost" size="icon" aria-label={`Remove ${r.project}`} onClick={() => onChange(repos.filter((x) => x.key !== r.key))}>
                  <Trash2 />
                </Button>
              </li>
            )
          })}
        </ul>
      )}
    </div>
  )
}
