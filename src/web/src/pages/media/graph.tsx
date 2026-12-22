// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Copy, Plus, Redo2, Trash2, Undo2, Workflow } from 'lucide-react'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Button, buttonVariants } from '@/components/ui/button'
import { Card, CardContent } from '@/components/ui/card'
import { useConfirm } from '@/components/ui/confirm'
import { EmptyState } from '@/components/ui/empty-state'
import { Input } from '@/components/ui/input'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { cn } from '@/lib/utils'
import {
  addGraph, graphQuery, graphRunQuery, graphsQuery, nodeKindsQuery, removeGraph, runGraph, saveGraph, stopGraphRun,
  type GraphDoc, type GraphRun, type NodeKind, type PortType,
} from './graph-api'
import { GraphPanel, NodePanel } from './graph-panel'
import {
  HEAD, NODE_W, ROW, PREVIEW, addNode, duplicate, inputAt, kindOf, link, linkPath, move, nodeHeight, outputAt, portColour, push, redo, removeNodes, rows, setParam, undo,
  type History,
} from './graph-model'

const stateColour: Record<string, string> = {
  running: 'border-primary', done: 'border-emerald-500', cached: 'border-emerald-500/50', failed: 'border-destructive', waiting: 'border-border', skipped: 'border-border opacity-60',
}

/** The person's graphs: new ones are named here and opened on the canvas. */
export function GraphsPage() {
  const graphs = useQuery(graphsQuery)
  const [name, setName] = useState('')
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const add = useMutation({
    mutationFn: () => addGraph(name.trim()),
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
  if (graphs.error) return <QueryError error={graphs.error} retry={() => graphs.refetch()} />
  return (
    <>
      <PageHeader
        title="Node studio"
        description="Join pictures, clips, sounds, 3D models and words as nodes: what one makes goes into the next. Run all of it or up to one node; what did not change is kept."
        actions={
          <Link to="/media" className={buttonVariants({ variant: 'outline' })}>
            Back to Media
          </Link>
        }
      />
      <div className="grid gap-4">
        <Card>
          <CardContent>
            <form
              className="flex flex-wrap gap-2"
              onSubmit={(e) => {
                e.preventDefault()
                add.mutate()
              }}
            >
              <Input aria-label="Name of the new graph" className="max-w-sm" maxLength={120} value={name} onChange={(e) => setName(e.target.value)} placeholder="A name, e.g. Product pictures" />
              <Button type="submit" loading={add.isPending} disabled={!name.trim()}>
                <Plus /> New graph
              </Button>
            </form>
          </CardContent>
        </Card>
        {graphs.isPending && <Skeleton className="h-24 rounded-xl" />}
        {graphs.data?.length === 0 && <EmptyState icon={Workflow} title="No graphs yet">Name one above to open an empty canvas.</EmptyState>}
        <ul className="grid gap-2">
          {graphs.data?.map((g) => (
            <li key={g.id} className="flex items-center gap-2 rounded-xl border p-3">
              <Link to={`/media/graphs/${g.id}`} className="min-w-0 flex-1 truncate font-medium hover:underline">
                {g.name}
              </Link>
              <span className="text-xs text-muted-foreground">{new Date(g.updatedAt).toLocaleString()}</span>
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
            </li>
          ))}
        </ul>
      </div>
    </>
  )
}

export function GraphPage() {
  const { id = '' } = useParams()
  const graph = useQuery(graphQuery(id))
  const kinds = useQuery(nodeKindsQuery)
  if (graph.error) return <QueryError error={graph.error} retry={() => graph.refetch()} />
  if (kinds.error) return <QueryError error={kinds.error} retry={() => kinds.refetch()} />
  if (!graph.data || !kinds.data) return <Skeleton className="h-96 rounded-xl" />
  return <Editor key={id} id={id} name={graph.data.graph.name} initial={graph.data.graph.doc} firstRun={graph.data.run} kinds={kinds.data} />
}

interface View {
  x: number
  y: number
  k: number
}

/** Runs a drag from a pointer-down: calls move with the pointer's distance, then end with whether it moved. */
function drag(start: { x: number; y: number }, onMove: (dx: number, dy: number) => void, onEnd: (moved: boolean) => void) {
  let moved = false
  const mv = (e: PointerEvent) => {
    const dx = e.clientX - start.x
    const dy = e.clientY - start.y
    if (!moved && Math.hypot(dx, dy) < 3) return
    moved = true
    onMove(dx, dy)
  }
  const up = (e: PointerEvent) => {
    window.removeEventListener('pointermove', mv)
    window.removeEventListener('pointerup', up)
    onEnd(moved)
    void e
  }
  window.addEventListener('pointermove', mv)
  window.addEventListener('pointerup', up)
}

function Editor({ id, name, initial, firstRun, kinds }: { id: string; name: string; initial: GraphDoc; firstRun: GraphRun | null; kinds: NodeKind[] }) {
  const queryClient = useQueryClient()
  const [doc, setDoc] = useState<GraphDoc>(initial)
  const [history, setHistory] = useState<History>({ past: [], future: [] })
  const [selected, setSelected] = useState<string[]>([])
  const [selectedLink, setSelectedLink] = useState<number | null>(null)
  const [view, setView] = useState<View>({ x: 40, y: 40, k: 1 })
  const [linking, setLinking] = useState<{ from: string; out: string; type: PortType; x: number; y: number } | null>(null)
  const [saved, setSaved] = useState<'saved' | 'saving' | 'error'>('saved')
  const [runId, setRunId] = useState<string | null>(firstRun?.id ?? null)
  const canvas = useRef<HTMLDivElement>(null)
  const typing = useRef<string | null>(null)

  const run = useQuery({ ...graphRunQuery(id, runId ?? ''), enabled: !!runId, initialData: firstRun && firstRun.id === runId ? firstRun : undefined })
  const current: GraphRun | null = run.data ?? null
  const working = current?.status === 'working'

  // What a run made comes into the gallery.
  const wasWorking = useRef(working)
  useEffect(() => {
    if (wasWorking.current && !working) void queryClient.invalidateQueries({ queryKey: ['media', 'items'] })
    wasWorking.current = working
  }, [working, queryClient])

  // Saved a moment after the last change.
  useEffect(() => {
    if (doc === initial) return
    setSaved('saving')
    const t = setTimeout(() => {
      saveGraph(id, { doc })
        .then(() => setSaved('saved'))
        .catch((e) => {
          setSaved('error')
          toast.error(errorMessage(e))
        })
    }, 700)
    return () => clearTimeout(t)
  }, [doc, id, initial])

  /** A change the person can undo. */
  const commit = useCallback((next: GraphDoc) => {
    typing.current = null
    setHistory((h) => push(h, doc))
    setDoc(next)
  }, [doc])

  const toCanvas = (cx: number, cy: number) => {
    const r = canvas.current!.getBoundingClientRect()
    return { x: (cx - r.left - view.x) / view.k, y: (cy - r.top - view.y) / view.k }
  }

  const doUndo = () => {
    const r = undo(history, doc)
    if (!r) return
    setHistory(r.history)
    setDoc(r.doc)
    setSelected([])
  }
  const doRedo = () => {
    const r = redo(history, doc)
    if (!r) return
    setHistory(r.history)
    setDoc(r.doc)
    setSelected([])
  }
  const doDuplicate = () => {
    if (selected.length === 0) return
    const r = duplicate(doc, selected)
    commit(r.doc)
    setSelected(r.ids)
  }
  const doRemove = () => {
    if (selectedLink !== null) {
      commit({ ...doc, links: doc.links.filter((_, i) => i !== selectedLink) })
      setSelectedLink(null)
    } else if (selected.length > 0) {
      commit(removeNodes(doc, selected))
      setSelected([])
    }
  }

  const onKeyDown = (e: React.KeyboardEvent) => {
    const t = e.target as HTMLElement
    if (t.closest('input, textarea, select, [role="combobox"]')) return
    const mod = e.ctrlKey || e.metaKey
    const key = e.key.toLowerCase()
    const act = key === 'delete' || key === 'backspace' ? doRemove : mod && key === 'z' ? (e.shiftKey ? doRedo : doUndo) : mod && key === 'y' ? doRedo : mod && (key === 'd' || key === 'c') ? doDuplicate : null
    if (act) {
      e.preventDefault()
      act()
    } else if (key === 'escape') {
      setSelected([])
      setSelectedLink(null)
    }
  }

  // The wheel zooms around the pointer; the page must not scroll with it, which only a listener that is not passive can stop.
  useEffect(() => {
    const el = canvas.current
    if (!el) return
    const onWheel = (e: WheelEvent) => {
      e.preventDefault()
      const r = el.getBoundingClientRect()
      const px = e.clientX - r.left
      const py = e.clientY - r.top
      setView((v) => {
        const k = Math.min(2, Math.max(0.3, v.k * (e.deltaY < 0 ? 1.1 : 1 / 1.1)))
        return { k, x: px - ((px - v.x) / v.k) * k, y: py - ((py - v.y) / v.k) * k }
      })
    }
    el.addEventListener('wheel', onWheel, { passive: false })
    return () => el.removeEventListener('wheel', onWheel)
  }, [])

  const startPan = (e: React.PointerEvent) => {
    if (e.target !== e.currentTarget) return
    typing.current = null
    const was = view
    canvas.current?.focus()
    drag({ x: e.clientX, y: e.clientY }, (dx, dy) => setView({ ...was, x: was.x + dx, y: was.y + dy }), (moved) => {
      if (!moved) {
        setSelected([])
        setSelectedLink(null)
      }
    })
  }

  const startNode = (e: React.PointerEvent, nodeId: string) => {
    e.stopPropagation()
    canvas.current?.focus()
    typing.current = null
    setSelectedLink(null)
    const ids = selected.includes(nodeId) ? selected : e.shiftKey ? [...selected, nodeId] : [nodeId]
    setSelected(ids)
    const was = doc
    drag({ x: e.clientX, y: e.clientY }, (dx, dy) => setDoc(move(was, ids, dx / view.k, dy / view.k)), (moved) => {
      if (moved) setHistory((h) => push(h, was))
    })
  }

  const startLink = (e: React.PointerEvent, from: string, out: string, type: PortType) => {
    e.stopPropagation()
    e.preventDefault()
    setLinking({ from, out, type, ...toCanvas(e.clientX, e.clientY) })
    const mv = (m: PointerEvent) => setLinking((l) => (l ? { ...l, ...toCanvas(m.clientX, m.clientY) } : l))
    const up = (u: PointerEvent) => {
      window.removeEventListener('pointermove', mv)
      window.removeEventListener('pointerup', up)
      setLinking(null)
      const port = (document.elementFromPoint(u.clientX, u.clientY) as HTMLElement | null)?.closest<HTMLElement>('[data-in]')
      if (port?.dataset.node && port.dataset.in) {
        const next = link(doc, kinds, from, out, port.dataset.node, port.dataset.in)
        if (next === doc) toast.error('That cannot be joined: the types differ, or the links would go round in a circle.')
        else commit(next)
      }
    }
    window.addEventListener('pointermove', mv)
    window.addEventListener('pointerup', up)
  }

  const add = (kind: NodeKind) => {
    const r = canvas.current!.getBoundingClientRect()
    const at = toCanvas(r.left + r.width / 2 - NODE_W / 2 + (doc.nodes.length % 5) * 24, r.top + 90 + (doc.nodes.length % 5) * 24)
    const made = addNode(doc, kind, at)
    commit(made.doc)
    setSelected([made.id])
  }

  const start = useMutation({
    mutationFn: async (body: { node?: string; fresh?: boolean }) => {
      await saveGraph(id, { doc })
      setSaved('saved')
      return runGraph(id, body)
    },
    onSuccess: (r) => {
      queryClient.setQueryData(graphRunQuery(id, r.id).queryKey, r)
      setRunId(r.id)
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const stop = useMutation({ mutationFn: () => stopGraphRun(id, runId!), onError: (e) => toast.error(errorMessage(e)) })

  const groups = useMemo(() => [...new Set(kinds.map((k) => k.group))], [kinds])
  const one = selected.length === 1 ? doc.nodes.find((n) => n.id === selected[0]) : undefined
  const oneKind = one ? kindOf(kinds, one) : undefined
  const hasPreview = (n: (typeof doc.nodes)[number]) => !!current?.nodes[n.id]?.items?.length || !!current?.nodes[n.id]?.text

  return (
    <>
      <PageHeader
        title={name}
        description="Drag from a dot on the right of a node to a dot on the left of another. Scroll to zoom, drag the background to move, Delete removes, Ctrl+Z undoes."
        actions={
          <>
            <output className="text-xs text-muted-foreground">{saved === 'saving' ? 'Saving…' : saved === 'error' ? 'Not saved' : 'Saved'}</output>
            <Button variant="outline" size="icon" aria-label="Undo" disabled={history.past.length === 0} onClick={doUndo}>
              <Undo2 />
            </Button>
            <Button variant="outline" size="icon" aria-label="Redo" disabled={history.future.length === 0} onClick={doRedo}>
              <Redo2 />
            </Button>
            <Button variant="outline" size="icon" aria-label="Copy the selected nodes" disabled={selected.length === 0} onClick={doDuplicate}>
              <Copy />
            </Button>
            <Button variant="outline" size="icon" aria-label="Remove the selected" disabled={selected.length === 0 && selectedLink === null} onClick={doRemove}>
              <Trash2 />
            </Button>
            <Link to="/media/graphs" className={buttonVariants({ variant: 'outline' })}>
              All graphs
            </Link>
          </>
        }
      />
      <div className="grid gap-3 xl:grid-cols-[13rem_minmax(0,1fr)_20rem]">
        <nav aria-label="Nodes to add" className="flex flex-wrap content-start gap-x-4 gap-y-2 xl:grid xl:gap-3">
          {groups.map((g) => (
            <div key={g} className="flex flex-wrap items-center gap-1 xl:grid">
              <h3 className="mr-1 text-xs font-medium tracking-wide text-muted-foreground uppercase xl:mr-0">{g}</h3>
              {kinds.filter((k) => k.group === g).map((k) => (
                <Button key={k.type} variant="outline" size="sm" className="justify-start" onClick={() => add(k)}>
                  <Plus /> {k.label}
                </Button>
              ))}
            </div>
          ))}
        </nav>
        <div
          ref={canvas}
          role="application"
          aria-label="The graph"
          tabIndex={0}
          onKeyDown={onKeyDown}
          onPointerDown={startPan}
          className="relative h-[70vh] min-h-96 touch-none overflow-hidden select-none rounded-xl border bg-muted/30 outline-none focus-visible:ring-2 focus-visible:ring-ring"
          style={{ backgroundImage: 'radial-gradient(circle, var(--border) 1px, transparent 1px)', backgroundSize: `${24 * view.k}px ${24 * view.k}px`, backgroundPosition: `${view.x}px ${view.y}px` }}
        >
          <div className="absolute top-0 left-0 origin-top-left" style={{ transform: `translate(${view.x}px, ${view.y}px) scale(${view.k})` }}>
            <svg className="pointer-events-none absolute top-0 left-0 overflow-visible" width="1" height="1" aria-hidden>
              {doc.links.map((l, i) => {
                const a = doc.nodes.find((n) => n.id === l.from)
                const b = doc.nodes.find((n) => n.id === l.to)
                const ka = a && kindOf(kinds, a)
                const kb = b && kindOf(kinds, b)
                if (!a || !b || !ka || !kb) return null
                const d = linkPath(outputAt(a, Math.max(0, ka.outputs.findIndex((p) => p.name === l.out))), inputAt(b, Math.max(0, kb.inputs.findIndex((p) => p.name === l.in))))
                const type = ka.outputs.find((p) => p.name === l.out)?.type ?? 'text'
                return (
                  <g key={`${l.from}.${l.out}-${l.to}.${l.in}`}>
                    <path d={d} fill="none" stroke="transparent" strokeWidth={14} className="pointer-events-auto cursor-pointer" onPointerDown={(e) => {
                      e.stopPropagation()
                      setSelectedLink(i)
                      setSelected([])
                      canvas.current?.focus()
                    }} />
                    <path d={d} fill="none" stroke={portColour[type]} strokeWidth={selectedLink === i ? 4 : 2.5} />
                  </g>
                )
              })}
              {linking && (() => {
                const a = doc.nodes.find((n) => n.id === linking.from)
                const ka = a && kindOf(kinds, a)
                if (!a || !ka) return null
                return <path d={linkPath(outputAt(a, Math.max(0, ka.outputs.findIndex((p) => p.name === linking.out))), linking)} fill="none" stroke={portColour[linking.type]} strokeWidth={2.5} strokeDasharray="6 4" />
              })()}
            </svg>
            {doc.nodes.map((n) => {
              const kind = kindOf(kinds, n)
              if (!kind) return null
              const state = current?.nodes[n.id]
              const preview = hasPreview(n)
              const file = state?.items?.[0] ? current?.files[state.items[0]] : undefined
              return (
                <div
                  key={n.id}
                  data-node-id={n.id}
                  className={cn('absolute rounded-lg border-2 bg-card text-card-foreground shadow-sm', stateColour[state?.state ?? 'waiting'] ?? 'border-border', selected.includes(n.id) && 'ring-2 ring-primary')}
                  style={{ left: n.x, top: n.y, width: NODE_W, height: nodeHeight(kind, preview) }}
                >
                  <div
                    className="flex cursor-grab items-center gap-1 truncate rounded-t-md bg-muted px-2 text-sm font-medium select-none active:cursor-grabbing"
                    style={{ height: HEAD }}
                    onPointerDown={(e) => startNode(e, n.id)}
                  >
                    <span className="truncate">{kind.label}</span>
                    {state && state.state !== 'waiting' && <span className="ml-auto text-xs font-normal text-muted-foreground">{state.state === 'running' ? `${state.progress ?? 0}%` : state.state === 'cached' ? 'kept' : state.state}</span>}
                  </div>
                  {Array.from({ length: rows(kind) }, (_, i) => {
                    const input = kind.inputs[i]
                    const output = kind.outputs[i]
                    return (
                      <div key={i} className="relative flex items-center justify-between px-3 text-xs" style={{ height: ROW }}>
                        {input ? (
                          <>
                            <span
                              role="presentation"
                              data-node={n.id}
                              data-in={input.name}
                              className="absolute -left-2 size-3.5 rounded-full border-2 border-background"
                              style={{ background: portColour[input.type], top: (ROW - 14) / 2 }}
                            />
                            <span>{input.name}{input.required ? '' : ' (optional)'}</span>
                          </>
                        ) : <span />}
                        {output ? (
                          <>
                            <span>{output.name}</span>
                            <button
                              type="button"
                              tabIndex={-1}
                              aria-label={`Link from ${kind.label} ${n.id}`}
                              className="absolute -right-2 size-3.5 cursor-crosshair rounded-full border-2 border-background"
                              style={{ background: portColour[output.type], top: (ROW - 14) / 2 }}
                              onPointerDown={(e) => startLink(e, n.id, output.name, output.type)}
                            ></button>
                          </>
                        ) : <span />}
                      </div>
                    )
                  })}
                  {preview && (
                    <div className="mx-2 mt-2 overflow-hidden rounded-md bg-muted text-xs" style={{ height: PREVIEW - 8 }}>
                      {file?.kind === 'picture' ? <img src={`/api/chat/attachments/${file.attachmentId}/content`} alt="" className="size-full object-contain" /> : file ? <span className="grid size-full place-items-center">{file.kind}</span> : <span className="line-clamp-4 p-1.5">{state?.text}</span>}
                    </div>
                  )}
                </div>
              )
            })}
          </div>
        </div>
        <aside aria-label="Settings" className="min-w-0 rounded-xl border p-3">
          {one && oneKind ? (
            <NodePanel
              kind={oneKind}
              node={one}
              run={current}
              working={working || start.isPending}
              onParam={(key, value) => {
                // A burst of typing in one field is one step to undo.
                const burst = `${one.id}.${key}`
                if (typing.current !== burst) {
                  typing.current = burst
                  setHistory((h) => push(h, doc))
                }
                setDoc(setParam(doc, one.id, key, value))
              }}
              onRunTo={() => start.mutate({ node: one.id })}
            />
          ) : (
            <GraphPanel doc={doc} kinds={kinds} run={current} working={working || start.isPending} onRun={(fresh) => start.mutate({ fresh })} onStop={() => stop.mutate()} />
          )}
        </aside>
      </div>
    </>
  )
}
