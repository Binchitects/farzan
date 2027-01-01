// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { Link } from 'react-router'
import { Alert } from '@/components/ui/alert'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { api, mayUse, meQuery } from '@/lib/api'
import { hostOf } from '@/lib/scopes'
import { myRepositoriesQuery } from '@/pages/code/api'
import { addressProblem, hostName, pathProblem, refLabel, refProblem, type RefKind, type RepoHost, type ReviewRepo } from './tasks-api'

type Step = 'host' | 'repository' | 'ref' | 'confirm'
const steps: Step[] = ['host', 'repository', 'ref', 'confirm']
const hosts: RepoHost[] = ['gitlab', 'github', 'gitea', 'url']
const most = 100
const choice = 'flex cursor-pointer items-center gap-2 rounded-md border px-3 py-2 text-sm hover:bg-accent'
const radio = 'size-4 accent-primary'

const hostHint: Record<RepoHost, string> = {
  gitlab: 'The company’s, read with your own access',
  github: 'Read with the account you linked',
  gitea: 'Read with the account you linked',
  url: 'Any public repository, by its https address',
}

/** The branches the person may read of a repository in the index. Not there for people without the wiki: they type the name. */
const branchesQuery = {
  queryKey: ['wiki', 'repos'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ repo: string; branches: { branch: string }[] }[]>('/api/wiki/code/repos', { signal }),
  staleTime: 60_000,
  retry: false,
}

/**
 * Adding a repository to a task, one question at a time: where it lives, then which one (a search over those the person may
 * read, or its path or address typed), then at which branch, tag or commit (or the task's own), then a look at what is added.
 * Given one to change, it starts at the ref.
 */
export function PickRepository({ start, defaultRef, taken, onClose, onAdd }: { start?: ReviewRepo; defaultRef: string; taken: ReviewRepo[]; onClose: () => void; onAdd: (r: ReviewRepo) => void }) {
  const me = useQuery(meQuery)
  const mine = useQuery(myRepositoriesQuery)
  const accounts = useQuery({ queryKey: ['account', 'code-hosts'], queryFn: ({ signal }) => api<{ kind: string; linked: boolean }[]>('/api/account/code-hosts', { signal }), retry: false })
  const indexed = useQuery({ ...branchesQuery, enabled: mayUse(me.data, 'feature.wiki') })
  const [step, setStep] = useState<Step>(start ? 'ref' : 'host')
  const [host, setHost] = useState<RepoHost | null>(start?.host ?? null)
  const [project, setProject] = useState(start?.project ?? '')
  const [kind, setKind] = useState<RefKind | 'default'>(start?.ref ? (start.refKind ?? 'branch') : 'default')
  const [ref, setRef] = useState(start?.ref ?? '')

  const known = (mine.data ?? []).map((r) => ({ host: hostOf(r.path), path: r.path.slice(r.path.indexOf(':') + 1), defaultBranch: r.defaultBranch }))
  const here = known.filter((r) => r.host === host)
  const q = project.trim().toLowerCase()
  const found = here.filter((r) => !q || r.path.toLowerCase().includes(q))
  const exact = here.find((r) => r.path.toLowerCase() === q)
  const path = project.trim().replace(/^\/+|\/+$/g, '')
  const name = host === 'url' ? project.trim().replace(/\/+$/, '') : path
  const nameProblem = !host ? null : host === 'url' ? addressProblem(name) : pathProblem(host, name)
  const branches = (indexed.data ?? []).filter((r) => r.repo === (host === 'gitlab' ? name : `${host}:${name}`)).flatMap((r) => r.branches.map((b) => b.branch))
  const offered = [...new Set([...branches, ...(exact?.defaultBranch ? [exact.defaultBranch] : [])])]
  const typed = ref.trim()
  const badRef = kind === 'default' ? null : refProblem(kind, typed)
  const made: ReviewRepo | null = host && !nameProblem ? { host, project: name, refKind: kind === 'default' ? null : kind, ref: kind === 'default' ? null : typed } : null
  const already = !!made && taken.some((t) => t.host === made.host && t.project.toLowerCase() === made.project.toLowerCase() && t.refKind === made.refKind && t.ref === made.ref)
  const ok = step === 'host' ? !!host : step === 'repository' ? !nameProblem : step === 'ref' ? !badRef && !already : true
  const unlinked = (host === 'github' || host === 'gitea') && accounts.data?.find((a) => a.kind === host)?.linked === false
  const go = (by: 1 | -1) => setStep(steps[steps.indexOf(step) + by]!)

  return (
    <Dialog open onOpenChange={(o) => !o && onClose()}>
      <DialogContent className="max-w-xl">
        <form
          className="contents"
          onSubmit={(e) => {
            e.preventDefault()
            // The dialog sits in the task's own form: its Enter is not the task's.
            e.stopPropagation()
            if (!ok) return
            if (step === 'confirm') onAdd(made!)
            else go(1)
          }}
        >
          <DialogHeader>
            <DialogTitle>{start ? `Change ${start.project}` : 'Add a repository'}</DialogTitle>
            <DialogDescription>
              {step === 'host' && 'Where does it live?'}
              {step === 'repository' && (host === 'url' ? 'What is its address?' : `Which one on ${hostName(host!)}?`)}
              {step === 'ref' && 'At which branch, tag or commit? Each run looks up the commit it is then.'}
              {step === 'confirm' && 'This is what is added. It is kept when the task is saved.'}
            </DialogDescription>
          </DialogHeader>
          {step === 'host' && (
            <div role="radiogroup" aria-label="Where it lives" className="grid gap-2 sm:grid-cols-2">
              {hosts.map((h) => (
                <label key={h} className={`${choice} ${host === h ? 'border-primary bg-accent' : ''}`}>
                  <input
                    type="radio"
                    name="host"
                    className={radio}
                    checked={host === h}
                    onChange={() => {
                      setHost(h)
                      setProject('')
                    }}
                  />
                  <span>
                    <span className="block font-medium">{hostName(h)}</span>
                    <span className="block text-xs text-muted-foreground">{hostHint[h]}</span>
                  </span>
                </label>
              ))}
            </div>
          )}
          {step === 'repository' && host === 'url' && (
            <Field label="Address" hint="https only, with no name or password in it, and not one of a private network. It is copied for the run alone, and removed after." error={project.trim() ? (nameProblem ?? undefined) : undefined}>
              <Input value={project} onChange={(e) => setProject(e.target.value)} placeholder="https://git.example.com/owner/repository" autoFocus />
            </Field>
          )}
          {step === 'repository' && host !== 'url' && (
            <div className="grid gap-3">
              {unlinked && (
                <Alert variant="warning">
                  Your {hostName(host!)} account is not linked, and its repositories are read with it: <Link to="/account" className="underline">link it</Link> first, or add a public one by its address.
                </Alert>
              )}
              <Field label="Repository" hint={here.length > 0 ? 'Search those you may read, or type its path.' : 'Type its path.'}>
                <Input value={project} onChange={(e) => setProject(e.target.value)} placeholder={host === 'gitlab' ? 'group/project' : 'owner/repository'} autoFocus />
              </Field>
              {here.length > 0 && (
                <div role="radiogroup" aria-label="Your repositories" className="grid max-h-64 gap-1 overflow-y-auto">
                  {found.slice(0, most).map((r) => (
                    <label key={r.path} className={`${choice} py-1.5 ${exact === r ? 'border-primary bg-accent' : ''}`}>
                      <input type="radio" name="repository" className={radio} checked={exact === r} onChange={() => setProject(r.path)} />
                      <span className="min-w-0 flex-1 truncate">{r.path}</span>
                    </label>
                  ))}
                  {found.length === 0 && <p className="text-sm text-muted-foreground">None of yours by that name{nameProblem ? '.' : ': it is looked for when the task runs.'}</p>}
                  {found.length > most && <p className="text-xs text-muted-foreground">The first {most} of {found.length}: type more of the name.</p>}
                </div>
              )}
            </div>
          )}
          {step === 'ref' && (
            <div className="grid gap-3">
              <div className="truncate text-sm font-medium">{name}</div>
              <div role="radiogroup" aria-label="Which ref" className="flex flex-wrap gap-2">
                {(['default', 'branch', 'tag', 'commit'] as const).map((k) => (
                  <label key={k} className={`${choice} py-1.5 ${kind === k ? 'border-primary bg-accent' : ''}`}>
                    <input type="radio" name="kind" className={radio} checked={kind === k} onChange={() => setKind(k)} />
                    {k === 'default' ? (defaultRef.trim() ? `The task's (${defaultRef.trim()})` : 'Its default branch') : k === 'branch' ? 'A branch' : k === 'tag' ? 'A tag' : 'A commit'}
                  </label>
                ))}
              </div>
              {kind !== 'default' && (
                <Field label={kind === 'branch' ? 'Branch' : kind === 'tag' ? 'Tag' : 'Commit'} error={typed ? (badRef ?? undefined) : undefined}>
                  <Input
                    value={ref}
                    onChange={(e) => setRef(e.target.value)}
                    className="font-mono text-xs"
                    list={kind === 'branch' ? 'its-branches' : undefined}
                    placeholder={kind === 'branch' ? 'release/3.0' : kind === 'tag' ? 'v1.2.0' : '1a2b3c4'}
                  />
                </Field>
              )}
              {kind === 'branch' && offered.length > 0 && (
                <div className="flex flex-wrap gap-1" role="group" aria-label="Its branches">
                  {offered.slice(0, 20).map((b) => (
                    <Button key={b} type="button" variant={ref === b ? 'secondary' : 'outline'} size="sm" className="font-mono text-xs" aria-pressed={ref === b} onClick={() => setRef(b)}>
                      {b}
                    </Button>
                  ))}
                </div>
              )}
              <datalist id="its-branches">{offered.map((b) => <option key={b} value={b} />)}</datalist>
              {already && <p className="text-sm text-muted-foreground">The task has it at that ref already.</p>}
            </div>
          )}
          {step === 'confirm' && (
            <dl className="grid grid-cols-[6rem_1fr] gap-1 text-sm">
              <dt className="text-muted-foreground">Where</dt>
              <dd>{hostName(host!)}</dd>
              <dt className="text-muted-foreground">Repository</dt>
              <dd className="font-medium break-all">{name}</dd>
              <dt className="text-muted-foreground">At</dt>
              <dd className="break-all">{refLabel(made!, defaultRef.trim())}</dd>
            </dl>
          )}
          <DialogFooter>
            {step !== 'host' && !(start && step === 'ref') && (
              <Button type="button" variant="outline" onClick={() => go(-1)}>
                Back
              </Button>
            )}
            <Button type="button" variant="outline" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" disabled={!ok}>
              {step === 'confirm' ? (start ? 'Change it' : 'Add to the task') : 'Next'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
