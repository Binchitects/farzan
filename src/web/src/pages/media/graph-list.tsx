// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Copy, Plus, Sparkles, Trash2, Workflow } from 'lucide-react'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Button } from '@/components/ui/button'
import { useConfirm } from '@/components/ui/confirm'
import { EmptyState } from '@/components/ui/empty-state'
import { Input, Textarea } from '@/components/ui/input'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import { addGraph, graphsQuery, makeGraph, nodeKindsQuery, removeGraph, type GraphDoc, type GraphSummary, type NodeKind } from './graph-api'
import { cn } from '@/lib/utils'
import { GROUP, NODE_W, kindOf } from './graph-model'
import { groupColour } from './graph-node'
import { templateCategories, templates } from './graph-templates'
import { MediaNav } from './modules'

/** A graph's shape, small: its nodes where they stand, coloured by what they are, and their links. */
function Shape({ doc: whole, kinds }: { doc: GraphDoc | null | undefined; kinds: NodeKind[] }) {
  const doc = whole && { ...whole, nodes: whole.nodes.filter((n) => n.type !== GROUP) }
  if (!doc || doc.nodes.length === 0) return <Workflow className="m-auto size-8 text-muted-foreground" aria-hidden="true" />
  const tall = 120
  const left = Math.min(...doc.nodes.map((n) => n.x)) - 40
  const top = Math.min(...doc.nodes.map((n) => n.y)) - 40
  const width = Math.max(...doc.nodes.map((n) => n.x + NODE_W)) - left + 40
  const height = Math.max(...doc.nodes.map((n) => n.y + tall)) - top + 40
  return (
    <svg viewBox={`${left} ${top} ${width} ${height}`} className="size-full" aria-hidden="true">
      {doc.links.map((l, i) => {
        const a = doc.nodes.find((n) => n.id === l.from)
        const b = doc.nodes.find((n) => n.id === l.to)
        return a && b ? <line key={i} x1={a.x + NODE_W} y1={a.y + tall / 2} x2={b.x} y2={b.y + tall / 2} stroke="currentColor" strokeOpacity={0.35} strokeWidth={6} /> : null
      })}
      {doc.nodes.map((n) => (
        <rect key={n.id} x={n.x} y={n.y} width={NODE_W} height={tall} rx={18} fill={groupColour[kindOf(kinds, n)?.group ?? ''] ?? '#64748b'} fillOpacity={0.75} />
      ))}
    </svg>
  )
}

const day = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' })

/** The person's graphs: new ones are named here or started from a template, and opened on the canvas. */
export function GraphsPage() {
  const graphs = useQuery(graphsQuery)
  const kinds = useQuery(nodeKindsQuery)
  const [name, setName] = useState('')
  const [words, setWords] = useState('')
  const [category, setCategory] = useState('')
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const add = useMutation({
    mutationFn: ({ name, doc }: { name: string; doc?: GraphDoc }) => addGraph(name, doc),
    onSuccess: (g) => {
      void queryClient.invalidateQueries({ queryKey: graphsQuery.queryKey })
      void navigate(`/media/graphs/${g.id}`)
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const make = useMutation({
    mutationFn: () => makeGraph(words.trim()),
    onSuccess: (g) => {
      void queryClient.invalidateQueries({ queryKey: graphsQuery.queryKey })
      void navigate(`/media/graphs/${g.id}`)
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const remove = useMutation({
    mutationFn: removeGraph,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: graphsQuery.queryKey }),
    onError: (e) => toast.error(errorMessage(e)),
  })
  const duplicate = async (g: GraphSummary) => {
    try {
      const whole = await api<{ graph: { doc: GraphDoc } }>(`/api/media/graphs/${g.id}`)
      add.mutate({ name: `${g.name} (copy)`.slice(0, 120), doc: whole.graph.doc })
    } catch (e) {
      toast.error(errorMessage(e))
    }
  }
  if (graphs.error) return <QueryError error={graphs.error} retry={() => graphs.refetch()} />
  return (
    <>
      <PageHeader
        title="Media Builder Graph"
        description="Chain the modules: what one makes goes into the next. Say what you want and have it built, start from a template, or draw it yourself."
      />
      <MediaNav />
      <div className="grid gap-8">
        <section aria-label="Graph maker" className="grid gap-3 rounded-2xl border bg-gradient-to-br from-fuchsia-500/10 to-indigo-500/10 p-5">
          <h2 className="flex items-center gap-2 text-lg font-bold">
            <Sparkles className="size-5 text-primary" aria-hidden="true" /> Graph maker
          </h2>
          <p className="max-w-3xl text-sm text-muted-foreground">Say what you want to end up with. Your chat model chooses the steps and links them; you look it over, change what you like and run it.</p>
          <form
            className="grid gap-3"
            onSubmit={(e) => {
              e.preventDefault()
              make.mutate()
            }}
          >
            <Textarea aria-label="What the graph should make" rows={3} maxLength={2000} value={words} onChange={(e) => setWords(e.target.value)} placeholder="Product shots of a red coffee mug on three different backgrounds, and a short clip of the best one" />
            <div className="flex flex-wrap items-center gap-2">
              {['A logo, traced into a vector and gently animated', 'A poster with a title written on the picture', 'A short song about our team, with lyrics written for me'].map((example) => (
                <button key={example} type="button" onClick={() => setWords(example)} className="min-h-8 rounded-full border bg-card px-3 text-xs text-muted-foreground transition outline-none hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring">
                  {example}
                </button>
              ))}
              <Button type="submit" className="ml-auto" loading={make.isPending} disabled={!words.trim()}>
                <Workflow /> Build the graph
              </Button>
            </div>
          </form>
        </section>
        <section aria-label="Start a graph" className="grid gap-3">
          <form
            className="flex flex-wrap gap-2"
            onSubmit={(e) => {
              e.preventDefault()
              add.mutate({ name: name.trim() })
            }}
          >
            <Input aria-label="Name of the new graph" className="max-w-sm" maxLength={120} value={name} onChange={(e) => setName(e.target.value)} placeholder="A name, e.g. Product pictures" />
            <Button type="submit" loading={add.isPending} disabled={!name.trim()}>
              <Plus /> New graph
            </Button>
          </form>
          <div className="mt-2 flex flex-wrap items-center gap-1.5">
            <h2 className="mr-2 text-sm font-semibold text-muted-foreground">Or start from a template</h2>
            {['', ...templateCategories].map((c) => (
              <button
                key={c}
                type="button"
                aria-pressed={category === c}
                onClick={() => setCategory(c)}
                className={cn('min-h-8 rounded-full border px-3 text-xs transition outline-none focus-visible:ring-[3px] focus-visible:ring-ring', category === c ? 'border-primary bg-primary text-primary-foreground' : 'bg-card text-muted-foreground hover:text-foreground')}
              >
                {c || 'All'}
              </button>
            ))}
          </div>
          <ul className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
            {templates.filter((t) => !category || t.category === category).map((t) => (
              <li key={t.name}>
                <button
                  type="button"
                  className="group flex h-full w-full flex-col overflow-hidden rounded-xl border bg-card text-left outline-none transition hover:-translate-y-0.5 hover:shadow-lg focus-visible:ring-[3px] focus-visible:ring-ring"
                  onClick={() => add.mutate({ name: t.name, doc: t.doc })}
                >
                  <span className="flex h-24 bg-muted/50 p-2">
                    <Shape doc={t.doc} kinds={kinds.data ?? []} />
                  </span>
                  <span className="p-3">
                    <span className="block font-medium">{t.name}</span>
                    <span className="block text-xs text-muted-foreground">{t.about}</span>
                  </span>
                </button>
              </li>
            ))}
          </ul>
        </section>
        <section aria-label="Your graphs" className="grid gap-3">
          <h2 className="text-base font-semibold">Your graphs</h2>
          {graphs.isPending && <Skeleton className="h-24 rounded-xl" />}
          {graphs.data?.length === 0 && <EmptyState icon={Workflow} title="No graphs yet">Name one above, or start from a template.</EmptyState>}
          <ul className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4">
            {graphs.data?.map((g) => (
              <li key={g.id} className="overflow-hidden rounded-xl border bg-card transition hover:shadow-lg">
                <Link to={`/media/graphs/${g.id}`} className="flex h-36 bg-muted/50 p-3" aria-label={`Open ${g.name}`}>
                  <Shape doc={g.doc} kinds={kinds.data ?? []} />
                </Link>
                <div className="flex items-center gap-1 p-2 pl-3">
                  <Link to={`/media/graphs/${g.id}`} className="min-w-0 flex-1 hover:underline">
                    <span className="block truncate font-medium">{g.name}</span>
                    <span className="block text-xs text-muted-foreground">{day.format(new Date(g.updatedAt))}</span>
                  </Link>
                  <Button variant="ghost" size="icon-sm" aria-label={`Copy ${g.name}`} onClick={() => void duplicate(g)}>
                    <Copy />
                  </Button>
                  <Button
                    variant="ghost"
                    size="icon-sm"
                    aria-label={`Remove ${g.name}`}
                    onClick={async () => {
                      if (await confirm({ title: `Remove ${g.name}?`, description: 'The graph and its runs go; what it made stays in your gallery.', confirm: 'Remove', destructive: true })) remove.mutate(g.id)
                    }}
                  >
                    <Trash2 />
                  </Button>
                </div>
              </li>
            ))}
          </ul>
        </section>
      </div>
    </>
  )
}
