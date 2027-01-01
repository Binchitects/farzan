// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { useOutletContext } from 'react-router'
import { CompactCard } from '@/components/app/compact-card'
import { CompanyMemoryPolicyCard, CompanyMemoryQueue } from '@/components/app/company-memory-admin'
import { PageHeader } from '@/components/app/page-header'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { api, type Me } from '@/lib/api'
import { type CompactTotals } from '@/lib/compact'
import { memoriesQuery } from '@/lib/memory'
import { skillsQuery } from '@/lib/skills'

/** People's own compactions, in numbers: nobody else reads their memories, admins included. */
function PeoplesTotals({ stores }: { stores: ('memories' | 'skills')[] }) {
  const memories = useQuery({ queryKey: ['compact-totals', 'memories'], queryFn: ({ signal }) => api<CompactTotals>('/api/admin/memories/compact/totals', { signal }), enabled: stores.includes('memories') })
  const skills = useQuery({ queryKey: ['compact-totals', 'skills'], queryFn: ({ signal }) => api<CompactTotals>('/api/admin/skills/compact/totals', { signal }), enabled: stores.includes('skills') })
  const rows = [
    { name: 'Memories', t: memories.data },
    { name: 'Skills', t: skills.data },
  ].filter((r) => r.t)
  if (rows.length === 0) return null
  return (
    <Card className="mt-6">
      <CardHeader>
        <CardTitle className="text-base">What people compacted themselves</CardTitle>
        <CardDescription>In numbers only: a person&apos;s own memories and skills are read by nobody else.</CardDescription>
      </CardHeader>
      <CardContent>
        <dl className="grid gap-2 text-sm">
          {rows.map(({ name, t }) => (
            <div key={name} className="flex flex-wrap gap-x-2">
              <dt className="font-medium">{name}</dt>
              <dd className="text-muted-foreground">
                {t!.changes} changes by {t!.people} {t!.people === 1 ? 'person' : 'people'}, {t!.undone} of {t!.applied} undone, {t!.savedTokens.toLocaleString()} tokens saved
              </dd>
            </div>
          ))}
        </dl>
      </CardContent>
    </Card>
  )
}

/** The company's own notes and skills, compacted by the admins who keep them. */
export function CompanyCompaction() {
  const me = useOutletContext<Me>()
  const queryClient = useQueryClient()
  const holds = (p: string) => me.isAdmin || !!me.permissions?.includes(p)
  const [mayMemories, maySkills] = [holds('knowledge.manage'), holds('sharing.skills')]
  const memories = useQuery({ ...memoriesQuery, enabled: mayMemories })
  const skills = useQuery({ ...skillsQuery, enabled: maySkills })
  return (
    <>
      {mayMemories && (
        <section aria-label="The company's notes">
          <h2 className="text-lg font-semibold">The company&apos;s notes</h2>
          <p className="text-sm text-muted-foreground">Those admins keep on the Memory page, which every answer may read.</p>
          <CompactCard base="/api/admin/memories" what="memory" textOf={(id) => memories.data?.memories.find((m) => m.id === id)?.text} onChanged={() => queryClient.invalidateQueries({ queryKey: memoriesQuery.queryKey })} />
        </section>
      )}
      {maySkills && (
        <section aria-label="The company's skills" className="mt-8">
          <h2 className="text-lg font-semibold">The company&apos;s skills</h2>
          <CompactCard base="/api/admin/skills" what="skill" textOf={(id) => skills.data?.skills.find((s) => s.id === id)?.instructions} onChanged={() => queryClient.invalidateQueries({ queryKey: skillsQuery.queryKey })} />
        </section>
      )}
      <PeoplesTotals stores={[...(mayMemories ? (['memories'] as const) : []), ...(maySkills ? (['skills'] as const) : [])]} />
    </>
  )
}

/** Admin → Company memory. */
export function CompanyMemoryPage() {
  const me = useOutletContext<Me>()
  const holds = (p: string) => me.isAdmin || !!me.permissions?.includes(p)
  const manages = holds('company-memory.manage')
  return (
    <>
      <PageHeader title="Company memory" description="What people and agents share with each other once you approve it, and the company's own notes and skills, kept short." />
      {(manages || holds('company-memory.review')) && <CompanyMemoryQueue manages={manages} />}
      {manages && <CompanyMemoryPolicyCard />}
      <div className="mt-8">
        <CompanyCompaction />
      </div>
    </>
  )
}
