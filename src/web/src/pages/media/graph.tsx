// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, Copy, Download, LayoutGrid, Maximize, PanelLeft, PanelRight, Play, Plus, Redo2, Square, Trash2, Undo2, Upload, ZoomIn, ZoomOut } from 'lucide-react'
import { useCallback, useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router'
import { QueryError } from '@/components/app/query-state'
import { Button, buttonVariants } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { errorMessage } from '@/lib/api'
import { cn } from '@/lib/utils'
import { uploadFile } from '../chat/api'
import {
  graphQuery, graphRunQuery, graphsQuery, nodeKindsQuery, runGraph, saveGraph, stopGraphRun,
  type GraphDoc, type GraphNode, type GraphRun, type NodeKind, type PortType,
} from './graph-api'
import {
  CLOSED, COLOUR, NODE_W, OFF, TITLE, addNode, arrange, copy, duplicate, fitView, inputAt, joins, kindOf, link, linkPath, move, nodeColours, nodeHeight, outputAt, paste,
  portColour, push, readDoc, redo, removeNodes, search, setParam, taking, undo, type Clip, type History,
} from './graph-model'
import { NodeView, groupColour } from './graph-node'
import { GraphPanel, Made, NodePanel } from './graph-panel'
import { useGraphSave } from './graph-save'
import { QuickAdd } from './graph-search'
import { addUpload } from './media-api'

export { GraphsPage } from './graph-list'

export function GraphPage() {
  const { id = '' } = useParams()
  const graph = useQuery(graphQuery(id))
  const kinds = useQuery(nodeKindsQuery)
  if (graph.error) return <QueryError error={graph.error} retry={() => graph.refetch()} />
  if (kinds.error) return <QueryError error={kinds.error} retry={() => kinds.refetch()} />
  if (!graph.data || !kinds.data) return <Skeleton className="m-4 h-96 rounded-xl" />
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

/** Where a popup opens: in the canvas's pixels, and what it is for. */
interface Popup {
  x: number
  y: number
  /** The canvas point there, in graph pixels. */
  at: { x: number; y: number }
  /** A menu of one node; a search of nodes (after a link dropped on nothing: from it); else the canvas's menu. */
  menu?: 'node' | 'canvas'
  node?: string
  from?: { from: string; out: string; type: PortType }
}

/** What was copied: kept here so it can be pasted into another graph. */
let clipboard: Clip | null = null

function Editor({ id, name: given, initial, firstRun, kinds }: { id: string; name: string; initial: GraphDoc; firstRun: GraphRun | null; kinds: NodeKind[] }) {
  const queryClient = useQueryClient()
  const [name, setName] = useState(given)
  const [doc, setDoc] = useState<GraphDoc>(initial)
  const [history, setHistory] = useState<History>({ past: [], future: [] })
  const [selected, setSelected] = useState<string[]>([])
  const [selectedLink, setSelectedLink] = useState<number | null>(null)
  const [view, setView] = useState<View>({ x: 40, y: 40, k: 1 })
  const [linking, setLinking] = useState<{ from: string; out: string; type: PortType; x: number; y: number } | null>(null)
  const [box, setBox] = useState<{ x: number; y: number; w: number; h: number } | null>(null)
  const [popup, setPopup] = useState<Popup | null>(null)
  const [palette, setPalette] = useState(true)
  const [inspector, setInspector] = useState(true)
  const [find, setFind] = useState('')
  const [shown, setShown] = useState<string | null>(null)
  const { state: saved, flush } = useGraphSave(id, doc, initial)
  const [runId, setRunId] = useState<string | null>(firstRun?.id ?? null)
  const canvas = useRef<HTMLDivElement>(null)
  const file = useRef<HTMLInputElement>(null)
  const typing = useRef<string | null>(null)
  const pointer = useRef<{ x: number; y: number } | null>(null)

  useEffect(() => {
    document.title = `${name} · Media Builder Graph`
  }, [name])

  const run = useQuery({ ...graphRunQuery(id, runId ?? ''), enabled: !!runId, initialData: firstRun && firstRun.id === runId ? firstRun : undefined })
  const current: GraphRun | null = run.data ?? null
  const working = current?.status === 'working'

  // What a run made comes into the gallery.
  const wasWorking = useRef(working)
  useEffect(() => {
    if (wasWorking.current && !working) void queryClient.invalidateQueries({ queryKey: ['media', 'items'] })
    wasWorking.current = working
  }, [working, queryClient])

  /** A change the person can undo. */
  const commit = useCallback((next: GraphDoc) => {
    typing.current = null
    setHistory((h) => push(h, live.current))
    setDoc(next)
  }, [])

  // The graph as it is now, for what is called later (a drag's end, a memoized node).
  const live = useRef(doc)
  useEffect(() => {
    live.current = doc
  }, [doc])
  const viewNow = useRef(view)
  useEffect(() => {
    viewNow.current = view
  }, [view])

  const toCanvas = useCallback((cx: number, cy: number) => {
    const r = canvas.current!.getBoundingClientRect()
    const v = viewNow.current
    return { x: (cx - r.left - v.x) / v.k, y: (cy - r.top - v.y) / v.k }
  }, [])

  const height = useCallback((n: GraphNode) => {
    const kind = kindOf(kinds, n)
    const state = current?.nodes[n.id]
    return kind ? nodeHeight(kind, !!state?.items?.length || !!state?.text, n.params[CLOSED] === '1') : 0
  }, [kinds, current])

  const fit = useCallback(() => {
    const el = canvas.current
    if (el) setView(fitView(live.current, height, el.clientWidth, el.clientHeight))
  }, [height])

  // Opened with all of it in sight.
  const fitted = useRef(false)
  useEffect(() => {
    if (fitted.current || !canvas.current) return
    fitted.current = true
    if (live.current.nodes.length > 0) fit()
  }, [fit])

  const zoom = (by: number) => {
    const el = canvas.current!
    setView((v) => {
      const k = Math.min(2, Math.max(0.2, v.k * by))
      const px = el.clientWidth / 2
      const py = el.clientHeight / 2
      return { k, x: px - ((px - v.x) / v.k) * k, y: py - ((py - v.y) / v.k) * k }
    })
  }

  const doUndo = () => {
    const r = undo(history, doc)
    if (!r) return
    typing.current = null
    setHistory(r.history)
    setDoc(r.doc)
    setSelected([])
  }
  const doRedo = () => {
    const r = redo(history, doc)
    if (!r) return
    typing.current = null
    setHistory(r.history)
    setDoc(r.doc)
    setSelected([])
  }
  const doDuplicate = (ids = selected) => {
    if (ids.length === 0) return
    const r = duplicate(doc, ids)
    commit(r.doc)
    setSelected(r.ids)
  }
  const doCopy = (ids = selected) => {
    if (ids.length === 0) return
    clipboard = copy(doc, ids)
    toast.success(`${ids.length === 1 ? 'A node' : `${ids.length} nodes`} copied.`)
  }
  const doPaste = (at?: { x: number; y: number }) => {
    if (!clipboard) return
    const el = canvas.current!.getBoundingClientRect()
    const r = paste(doc, clipboard, at ?? pointer.current ?? toCanvas(el.left + el.width / 3, el.top + el.height / 3))
    commit(r.doc)
    setSelected(r.ids)
  }
  const doRemove = (ids = selected) => {
    if (ids === selected && selectedLink !== null) {
      commit({ ...doc, links: doc.links.filter((_, i) => i !== selectedLink) })
      setSelectedLink(null)
    } else if (ids.length > 0) {
      commit(removeNodes(doc, ids))
      setSelected([])
    }
  }
  /** Switches the nodes off (passed by), or all on again. */
  const doOff = (ids = selected) => {
    if (ids.length === 0) return
    const on = doc.nodes.some((n) => ids.includes(n.id) && n.params[OFF] !== '1')
    commit(ids.reduce((d, i) => setParam(d, i, OFF, on ? '1' : ''), doc))
  }
  const doArrange = () => {
    const next = arrange(doc, kinds, height)
    commit(next)
    const el = canvas.current!
    setView(fitView(next, height, el.clientWidth, el.clientHeight))
  }

  const onParam = useCallback((nodeId: string, key: string, value: string) => {
    // A burst of typing in one field is one step to undo.
    const burst = `${nodeId}.${key}`
    if (typing.current !== burst) {
      typing.current = burst
      const was = live.current
      setHistory((h) => push(h, was))
    }
    setDoc((d) => setParam(d, nodeId, key, value))
  }, [])

  const onKeyDown = (e: React.KeyboardEvent) => {
    const t = e.target as HTMLElement
    const mod = e.ctrlKey || e.metaKey
    const key = e.key.toLowerCase()
    if (mod && key === 's') {
      e.preventDefault()
      void flush().catch(() => undefined)
      return
    }
    if (t.closest('input, textarea, select, [role="combobox"]')) return
    const act: (() => void) | undefined =
      key === 'delete' || key === 'backspace' ? () => doRemove()
      : mod && key === 'z' ? (e.shiftKey ? doRedo : doUndo)
      : mod && key === 'y' ? doRedo
      : mod && key === 'd' ? () => doDuplicate()
      : mod && key === 'c' ? () => doCopy()
      : mod && key === 'v' ? () => doPaste()
      : mod && key === 'a' ? () => setSelected(doc.nodes.map((n) => n.id))
      : mod && key === 'b' ? () => doOff()
      : !mod && key === 'f' ? fit
      : key === ' ' && t === canvas.current ? () => openSearch()
      : undefined
    if (act) {
      e.preventDefault()
      act()
    } else if (key === 'escape') {
      setSelected([])
      setSelectedLink(null)
      setPopup(null)
    }
  }

  // The wheel zooms around the pointer; the page must not scroll with it, which only a listener that is not passive can stop.
  useEffect(() => {
    const el = canvas.current
    if (!el) return
    const onWheel = (e: WheelEvent) => {
      // A long text or a list scrolls in itself.
      const t = e.target as HTMLElement
      if (t.closest('[role="dialog"]') || (t instanceof HTMLTextAreaElement && t.scrollHeight > t.clientHeight)) return
      e.preventDefault()
      const r = el.getBoundingClientRect()
      const px = e.clientX - r.left
      const py = e.clientY - r.top
      setView((v) => {
        const k = Math.min(2, Math.max(0.2, v.k * (e.deltaY < 0 ? 1.1 : 1 / 1.1)))
        return { k, x: px - ((px - v.x) / v.k) * k, y: py - ((py - v.y) / v.k) * k }
      })
    }
    el.addEventListener('wheel', onWheel, { passive: false })
    return () => el.removeEventListener('wheel', onWheel)
  }, [])

  const local = (cx: number, cy: number) => {
    const r = canvas.current!.getBoundingClientRect()
    return { x: cx - r.left, y: cy - r.top }
  }
  /** A popup at a point of the screen, kept inside the canvas. */
  const popupAt = (cx: number, cy: number, width: number, tall: number) => {
    const el = canvas.current!
    const p = local(cx, cy)
    return { x: Math.max(4, Math.min(p.x, el.clientWidth - width - 4)), y: Math.max(4, Math.min(p.y, el.clientHeight - tall - 4)), at: toCanvas(cx, cy) }
  }
  const openSearch = (cx?: number, cy?: number, from?: Popup['from']) => {
    const r = canvas.current!.getBoundingClientRect()
    setPopup({ ...popupAt(cx ?? r.left + r.width / 2 - 144, cy ?? r.top + 80, 288, 340), from })
  }

  const startPan = (e: React.PointerEvent) => {
    if (e.target !== e.currentTarget || e.button === 2) return
    typing.current = null
    setPopup(null)
    canvas.current?.focus()
    if (e.shiftKey) {
      // A box drawn over the nodes chooses them.
      const from = toCanvas(e.clientX, e.clientY)
      let chosen = { x: from.x, y: from.y, w: 0, h: 0 }
      drag({ x: e.clientX, y: e.clientY }, (dx, dy) => {
        const k = viewNow.current.k
        chosen = { x: Math.min(from.x, from.x + dx / k), y: Math.min(from.y, from.y + dy / k), w: Math.abs(dx / k), h: Math.abs(dy / k) }
        setBox(chosen)
      }, () => {
        setBox(null)
        setSelected(live.current.nodes.filter((n) => n.x < chosen.x + chosen.w && n.x + NODE_W > chosen.x && n.y < chosen.y + chosen.h && n.y + height(n) > chosen.y).map((n) => n.id))
      })
      return
    }
    const was = view
    drag({ x: e.clientX, y: e.clientY }, (dx, dy) => setView({ ...was, x: was.x + dx, y: was.y + dy }), (moved) => {
      if (!moved) {
        setSelected([])
        setSelectedLink(null)
      }
    })
  }

  const selectedNow = useRef(selected)
  useEffect(() => {
    selectedNow.current = selected
  }, [selected])

  const startNode = useCallback((e: React.PointerEvent, nodeId: string) => {
    e.stopPropagation()
    if (e.button === 2) return
    canvas.current?.focus()
    typing.current = null
    setSelectedLink(null)
    setPopup(null)
    const sel = selectedNow.current
    const ids = e.shiftKey ? (sel.includes(nodeId) ? sel.filter((i) => i !== nodeId) : [...sel, nodeId]) : sel.includes(nodeId) ? sel : [nodeId]
    setSelected(ids)
    const was = live.current
    const k = viewNow.current.k
    drag({ x: e.clientX, y: e.clientY }, (dx, dy) => setDoc(move(was, ids, dx / k, dy / k)), (moved) => {
      if (moved) setHistory((h) => push(h, was))
    })
  }, [])

  const startLink = useCallback((e: React.PointerEvent, from: string, out: string, type: PortType) => {
    e.stopPropagation()
    e.preventDefault()
    setPopup(null)
    setLinking({ from, out, type, ...toCanvas(e.clientX, e.clientY) })
    const mv = (m: PointerEvent) => setLinking((l) => (l ? { ...l, ...toCanvas(m.clientX, m.clientY) } : l))
    const up = (u: PointerEvent) => {
      window.removeEventListener('pointermove', mv)
      window.removeEventListener('pointerup', up)
      setLinking(null)
      const under = document.elementFromPoint?.(u.clientX, u.clientY) as HTMLElement | null | undefined
      const port = under?.closest<HTMLElement>('[data-in]')
      const onto = under?.closest<HTMLElement>('[data-node-id]')
      const graph = live.current
      let to = port?.dataset.node
      let input = port?.dataset.in
      // Dropped on a node, not on one of its dots: into its first free input of this type.
      if (!input && onto && onto.dataset.nodeId !== from) {
        const node = graph.nodes.find((n) => n.id === onto.dataset.nodeId)
        const fits = node ? (kindOf(kinds, node)?.inputs.filter((p) => joins(type, p.type)) ?? []) : []
        to = node?.id
        input = (fits.find((p) => !graph.links.some((l) => l.to === node?.id && l.in === p.name)) ?? fits[0])?.name
      }
      if (to && input) {
        const next = link(graph, kinds, from, out, to, input)
        if (next === graph) toast.error('That cannot be joined: the types differ, or the links would go round in a circle.')
        else commit(next)
      } else if (under === canvas.current) {
        openSearch(u.clientX, u.clientY, { from, out, type })
      }
    }
    window.addEventListener('pointermove', mv)
    window.addEventListener('pointerup', up)
    // openSearch reads only refs and the canvas.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [kinds, commit, toCanvas])

  const add = (kind: NodeKind, at?: { x: number; y: number }, from?: Popup['from'], params?: Record<string, string>) => {
    const r = canvas.current!.getBoundingClientRect()
    const n = doc.nodes.length % 6
    const spot = at ?? toCanvas(r.left + r.width / 2 - (NODE_W / 2) * view.k + n * 24, r.top + 70 + n * 24)
    const made = addNode(doc, kind, spot)
    let next = params ? { ...made.doc, nodes: made.doc.nodes.map((x) => (x.id === made.id ? { ...x, params } : x)) } : made.doc
    if (from) {
      const input = kind.inputs.find((p) => joins(from.type, p.type))
      if (input) next = link(next, kinds, from.from, from.out, made.id, input.name)
    }
    commit(next)
    setSelected([made.id])
    setSelectedLink(null)
    setPopup(null)
    canvas.current?.focus()
  }

  const openMenu = useCallback((e: React.MouseEvent, nodeId: string) => {
    if ((e.target as HTMLElement).closest('input, textarea, select')) return
    e.preventDefault()
    e.stopPropagation()
    if (!selectedNow.current.includes(nodeId)) setSelected([nodeId])
    setPopup({ ...popupAt(e.clientX, e.clientY, 200, 300), menu: 'node', node: nodeId })
    // popupAt reads only the canvas and refs.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  /** A picture, clip or sound dropped on the canvas: kept in the gallery, and a node holding it put there. */
  const drop = async (e: React.DragEvent) => {
    e.preventDefault()
    const at = toCanvas(e.clientX, e.clientY)
    for (const f of [...e.dataTransfer.files].slice(0, 6)) {
      const type = f.type.startsWith('image/svg') ? 'vector' : f.type.startsWith('image/') ? 'picture' : f.type.startsWith('video/') ? 'video' : f.type.startsWith('audio/') ? 'sound' : null
      const kind = type && kinds.find((k) => k.item === type)
      if (!kind) {
        toast.error(`${f.name} is not a picture, a clip or a sound.`)
        continue
      }
      try {
        const attachment = await uploadFile(f, () => undefined)
        const item = await addUpload(attachment.id)
        await queryClient.invalidateQueries({ queryKey: ['media', 'items'] })
        const made = addNode(live.current, kind, at)
        live.current = setParam(made.doc, made.id, 'item', item.id)
        commit(live.current)
      } catch (err) {
        toast.error(errorMessage(err))
      }
    }
  }

  const exportGraph = () => {
    const url = URL.createObjectURL(new Blob([JSON.stringify(doc, null, 2)], { type: 'application/json' }))
    const a = document.createElement('a')
    a.href = url
    a.download = `${name.replace(/[^\w\- ]+/g, '').trim() || 'graph'}.graph.json`
    a.click()
    URL.revokeObjectURL(url)
  }
  const importGraph = async (f: File) => {
    const read = readDoc(await f.text())
    if (!read) {
      toast.error(`${f.name} is not a graph saved from here.`)
      return
    }
    const known = read.nodes.filter((n) => kindOf(kinds, n))
    if (known.length < read.nodes.length) toast.error('Some of its nodes are not known here and were left out.')
    const ids = new Set(known.map((n) => n.id))
    commit({ version: 1, nodes: known, links: read.links.filter((l) => ids.has(l.from) && ids.has(l.to)) })
    setSelected([])
    setTimeout(fit, 0)
  }
  const rename = async () => {
    const next = name.trim()
    if (!next || next === given) {
      setName(next || given)
      return
    }
    try {
      await saveGraph(id, { name: next })
      void queryClient.invalidateQueries({ queryKey: graphsQuery.queryKey })
    } catch (e) {
      toast.error(errorMessage(e))
    }
  }

  const start = useMutation({
    mutationFn: async (body: { node?: string; fresh?: boolean }) => {
      await flush()
      return runGraph(id, body)
    },
    onSuccess: (r) => {
      queryClient.setQueryData(graphRunQuery(id, r.id).queryKey, r)
      setRunId(r.id)
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  const stop = useMutation({ mutationFn: () => stopGraphRun(id, runId!), onError: (e) => toast.error(errorMessage(e)) })

  const listed = search(kinds, find)
  const groups = [...new Set(listed.map((k) => k.group))]
  const one = selected.length === 1 ? doc.nodes.find((n) => n.id === selected[0]) : undefined
  const oneKind = one ? kindOf(kinds, one) : undefined
  const shownState = shown ? current?.nodes[shown] : undefined
  const busy = working || start.isPending
  const item = 'flex w-full items-center justify-between gap-4 rounded-md px-2 py-1 text-left text-sm hover:bg-accent'
  const choose = (label: string, keys: string, run: () => void) => (
    <button
      type="button"
      role="menuitem"
      className={item}
      onClick={() => {
        setPopup(null)
        run()
      }}
    >
      {label}
      <span className="text-[11px] text-muted-foreground">{keys}</span>
    </button>
  )

  return (
    <div className="flex h-[calc(100dvh-3.5rem)] min-h-[32rem] flex-col">
      <h1 className="sr-only">{name}</h1>
      <div role="toolbar" aria-label="Graph" className="flex flex-wrap items-center gap-1 border-b bg-card px-2 py-1.5">
        <Link to="/media/graphs" className={buttonVariants({ variant: 'ghost', size: 'sm' })} aria-label="All graphs">
          <ArrowLeft /> <span className="hidden sm:inline">All graphs</span>
        </Link>
        <input
          aria-label="Name of the graph"
          className="h-8 w-44 rounded-md border border-transparent bg-transparent px-2 text-sm font-semibold outline-none hover:border-input focus-visible:border-input focus-visible:ring-2 focus-visible:ring-ring"
          maxLength={120}
          value={name}
          onChange={(e) => setName(e.target.value)}
          onBlur={() => void rename()}
          onKeyDown={(e) => e.key === 'Enter' && e.currentTarget.blur()}
        />
        <output className={cn('mr-2 text-xs', saved === 'error' ? 'text-destructive-ink' : 'text-muted-foreground')}>{saved === 'saving' ? 'Saving…' : saved === 'error' ? 'Not saved' : 'Saved'}</output>
        {saved === 'error' && (
          <Button variant="outline" size="sm" onClick={() => void flush().catch(() => undefined)}>
            Save again
          </Button>
        )}
        <Button variant="ghost" size="icon-sm" aria-label="Show or hide the nodes to add" aria-pressed={palette} onClick={() => setPalette(!palette)}>
          <PanelLeft />
        </Button>
        <Button variant="ghost" size="icon-sm" aria-label="Undo" title="Undo (Ctrl+Z)" disabled={history.past.length === 0} onClick={doUndo}>
          <Undo2 />
        </Button>
        <Button variant="ghost" size="icon-sm" aria-label="Redo" title="Redo (Ctrl+Y)" disabled={history.future.length === 0} onClick={doRedo}>
          <Redo2 />
        </Button>
        <Button variant="ghost" size="icon-sm" aria-label="Copy the selected nodes" title="Duplicate (Ctrl+D)" disabled={selected.length === 0} onClick={() => doDuplicate()}>
          <Copy />
        </Button>
        <Button variant="ghost" size="icon-sm" aria-label="Remove the selected" title="Remove (Delete)" disabled={selected.length === 0 && selectedLink === null} onClick={() => doRemove()}>
          <Trash2 />
        </Button>
        <Button variant="ghost" size="icon-sm" aria-label="Tidy the graph" title="Lay the nodes out in order" disabled={doc.nodes.length === 0} onClick={doArrange}>
          <LayoutGrid />
        </Button>
        <span className="mx-1 h-5 w-px bg-border" aria-hidden />
        <Button variant="ghost" size="icon-sm" aria-label="Zoom out" onClick={() => zoom(1 / 1.2)}>
          <ZoomOut />
        </Button>
        <span className="w-10 text-center text-xs tabular-nums text-muted-foreground">{Math.round(view.k * 100)}%</span>
        <Button variant="ghost" size="icon-sm" aria-label="Zoom in" onClick={() => zoom(1.2)}>
          <ZoomIn />
        </Button>
        <Button variant="ghost" size="icon-sm" aria-label="Show all of it" title="Show all (F)" onClick={fit}>
          <Maximize />
        </Button>
        <span className="mx-1 h-5 w-px bg-border" aria-hidden />
        <Button variant="ghost" size="icon-sm" aria-label="Save the graph to a file" onClick={exportGraph}>
          <Download />
        </Button>
        <Button variant="ghost" size="icon-sm" aria-label="Open a graph file" onClick={() => file.current?.click()}>
          <Upload />
        </Button>
        <input
          ref={file}
          type="file"
          accept="application/json,.json"
          className="hidden"
          aria-label="Graph file"
          onChange={(e) => {
            const f = e.target.files?.[0]
            e.target.value = ''
            if (f) void importGraph(f)
          }}
        />
        <div className="ml-auto flex items-center gap-1">
          {working ? (
            <Button size="sm" variant="destructive" aria-label="Stop the run" onClick={() => stop.mutate()}>
              <Square /> Stop
            </Button>
          ) : (
            <Button size="sm" aria-label="Run the graph" loading={start.isPending} disabled={doc.nodes.length === 0} onClick={() => start.mutate({})}>
              <Play /> Run all
            </Button>
          )}
          <Button variant="ghost" size="icon-sm" aria-label="Show or hide the settings" aria-pressed={inspector} onClick={() => setInspector(!inspector)}>
            <PanelRight />
          </Button>
        </div>
      </div>
      <div className="flex min-h-0 flex-1 flex-col lg:flex-row">
        {palette && (
          <nav aria-label="Nodes to add" className="flex max-h-44 shrink-0 flex-col border-b bg-card lg:max-h-none lg:w-56 lg:border-r lg:border-b-0">
            <div className="p-2">
              <input
                type="search"
                aria-label="Search nodes"
                placeholder="Search nodes…"
                className="h-8 w-full rounded-md border border-input bg-background px-2 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring"
                value={find}
                onChange={(e) => setFind(e.target.value)}
                onKeyDown={(e) => e.key === 'Enter' && listed[0] && add(listed[0])}
              />
            </div>
            <div className="min-h-0 flex-1 overflow-y-auto px-2 pb-3">
              {groups.map((g) => (
                <details key={g} open className="group mb-1">
                  <summary className="flex cursor-pointer items-center gap-2 py-1 text-xs font-semibold tracking-wide text-muted-foreground uppercase select-none">
                    <span className="size-2 rounded-full" style={{ background: groupColour[g] }} aria-hidden />
                    {g}
                  </summary>
                  <div className="flex flex-wrap gap-0.5 lg:grid">
                    {listed.filter((k) => k.group === g).map((k) => (
                      <button
                        key={k.type}
                        type="button"
                        title={k.about}
                        draggable
                        onDragStart={(e) => e.dataTransfer.setData('node-type', k.type)}
                        className="flex items-center gap-2 rounded-md px-2 py-1 text-left text-[13px] hover:bg-accent focus-visible:ring-2 focus-visible:ring-ring"
                        onClick={() => add(k)}
                      >
                        <Plus className="size-3.5 text-muted-foreground" aria-hidden /> {k.label}
                      </button>
                    ))}
                  </div>
                </details>
              ))}
              {listed.length === 0 && <p className="p-2 text-sm text-muted-foreground">No node is called that.</p>}
            </div>
          </nav>
        )}
        <div
          ref={canvas}
          role="application"
          aria-label="The graph"
          tabIndex={0}
          onKeyDown={onKeyDown}
          onPointerDown={startPan}
          onPointerMove={(e) => (pointer.current = toCanvas(e.clientX, e.clientY))}
          onDoubleClick={(e) => e.target === e.currentTarget && openSearch(e.clientX, e.clientY)}
          onContextMenu={(e) => {
            if (e.target !== e.currentTarget) return
            e.preventDefault()
            setPopup({ ...popupAt(e.clientX, e.clientY, 200, 220), menu: 'canvas' })
          }}
          onDragOver={(e) => e.preventDefault()}
          onDrop={(e) => {
            const type = e.dataTransfer.getData('node-type')
            const kind = kinds.find((k) => k.type === type)
            if (kind) {
              e.preventDefault()
              add(kind, toCanvas(e.clientX, e.clientY))
            } else void drop(e)
          }}
          className="relative min-h-96 flex-1 touch-none overflow-hidden bg-muted/40 outline-none select-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-inset"
          style={{ backgroundImage: 'radial-gradient(circle, var(--border) 1.2px, transparent 1.2px)', backgroundSize: `${22 * view.k}px ${22 * view.k}px`, backgroundPosition: `${view.x}px ${view.y}px` }}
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
                const flowing = current?.nodes[b.id]?.state === 'running'
                return (
                  <g key={`${l.from}.${l.out}-${l.to}.${l.in}`}>
                    <path d={d} fill="none" stroke="transparent" strokeWidth={16} className="pointer-events-auto cursor-pointer" onPointerDown={(e) => {
                      e.stopPropagation()
                      setSelectedLink(i)
                      setSelected([])
                      canvas.current?.focus()
                    }} />
                    <path d={d} fill="none" stroke={portColour[type]} strokeWidth={selectedLink === i ? 5 : 3} strokeLinecap="round" />
                    {flowing && <path d={d} fill="none" stroke="var(--background)" strokeWidth={1.5} strokeDasharray="4 10" className="motion-safe:animate-pulse" />}
                  </g>
                )
              })}
              {linking && (() => {
                const a = doc.nodes.find((n) => n.id === linking.from)
                const ka = a && kindOf(kinds, a)
                if (!a || !ka) return null
                return <path d={linkPath(outputAt(a, Math.max(0, ka.outputs.findIndex((p) => p.name === linking.out))), linking)} fill="none" stroke={portColour[linking.type]} strokeWidth={3} strokeDasharray="6 4" />
              })()}
            </svg>
            {doc.nodes.map((n) => {
              const kind = kindOf(kinds, n)
              if (!kind) return null
              return (
                <NodeView
                  key={n.id}
                  node={n}
                  kind={kind}
                  selected={selected.includes(n.id)}
                  state={current?.nodes[n.id]}
                  files={current?.files}
                  onDrag={startNode}
                  onLink={startLink}
                  onMenu={openMenu}
                  onParam={onParam}
                  onOpen={setShown}
                />
              )
            })}
            {box && <div className="pointer-events-none absolute rounded border-2 border-primary bg-primary/10" style={{ left: box.x, top: box.y, width: box.w, height: box.h }} />}
          </div>
          {doc.nodes.length === 0 && (
            <p className="pointer-events-none absolute inset-0 grid place-items-center p-8 text-center text-sm text-muted-foreground">
              Double-click to add a node, pick one from the list, or drop a picture here.
            </p>
          )}
          {popup && !popup.menu && (
            <QuickAdd
              kinds={popup.from ? taking(kinds, popup.from.type) : kinds}
              x={popup.x}
              y={popup.y}
              onPick={(k) => add(k, popup.at, popup.from)}
              onClose={() => setPopup(null)}
            />
          )}
          {popup?.menu && (
            <div role="menu" aria-label={popup.menu === 'node' ? 'Node' : 'Canvas'} className="absolute z-30 w-52 rounded-xl border bg-popover p-1 text-popover-foreground shadow-2xl" style={{ left: popup.x, top: popup.y }} onPointerDown={(e) => e.stopPropagation()}>
              {popup.menu === 'node' ? (
                <>
                  {choose('Run up to here', '', () => start.mutate({ node: popup.node }))}
                  {choose('Duplicate', 'Ctrl+D', () => doDuplicate())}
                  {choose('Copy', 'Ctrl+C', () => doCopy())}
                  {choose('Switch off or on', 'Ctrl+B', () => doOff())}
                  {choose('Remove', 'Del', () => doRemove([...selected]))}
                  <div className="flex gap-1 border-t px-2 pt-2 pb-1">
                    {nodeColours.map((c) => (
                      <button
                        key={c || 'own'}
                        type="button"
                        aria-label={c ? `Colour ${c}` : 'Its own colour'}
                        className="size-5 rounded-full border"
                        style={{ background: c || 'var(--muted)' }}
                        onClick={() => {
                          commit(selected.reduce((d, i) => setParam(d, i, COLOUR, c), doc))
                          setPopup(null)
                        }}
                      />
                    ))}
                  </div>
                </>
              ) : (
                <>
                  {choose('Add a node…', 'Space', () => setPopup({ ...popup, menu: undefined }))}
                  {clipboard && choose('Paste', 'Ctrl+V', () => doPaste(popup.at))}
                  {choose('Select all', 'Ctrl+A', () => setSelected(doc.nodes.map((n) => n.id)))}
                  {choose('Tidy the graph', '', doArrange)}
                  {choose('Show all of it', 'F', fit)}
                </>
              )}
            </div>
          )}
          {doc.nodes.length > 0 && <MiniMap doc={doc} kinds={kinds} height={height} view={view} canvas={canvas} onView={setView} />}
        </div>
        {inspector && (
          <aside aria-label="Settings" className="max-h-72 min-w-0 shrink-0 overflow-y-auto border-t bg-card p-3 lg:max-h-none lg:w-80 lg:border-t-0 lg:border-l">
            {one && oneKind ? (
              <>
                <input
                  aria-label="Name of the node"
                  className="mb-3 h-8 w-full rounded-md border border-input bg-background px-2 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring"
                  placeholder={`Call it… (${oneKind.label})`}
                  maxLength={60}
                  value={one.params[TITLE] ?? ''}
                  onChange={(e) => onParam(one.id, TITLE, e.target.value)}
                />
                <NodePanel kind={oneKind} node={one} run={current} working={busy} onParam={(key, value) => onParam(one.id, key, value)} onRunTo={() => start.mutate({ node: one.id })} />
              </>
            ) : (
              <GraphPanel doc={doc} kinds={kinds} run={current} working={busy} onRun={(fresh) => start.mutate({ fresh })} onStop={() => stop.mutate()} />
            )}
          </aside>
        )}
      </div>
      <Dialog open={!!shownState} onOpenChange={(o) => !o && setShown(null)}>
        <DialogContent className="max-h-[94vh] overflow-y-auto sm:max-w-4xl">
          <DialogHeader>
            <DialogTitle>What it made</DialogTitle>
            <DialogDescription>Also in your gallery under Media.</DialogDescription>
          </DialogHeader>
          {shownState && current && <Made run={current} node={shownState} large />}
        </DialogContent>
      </Dialog>
    </div>
  )
}

/** The whole graph small in a corner, with what is in sight marked; a click goes there. */
function MiniMap({ doc, kinds, height, view, canvas, onView }: {
  doc: GraphDoc
  kinds: NodeKind[]
  height: (n: GraphNode) => number
  view: View
  canvas: React.RefObject<HTMLDivElement | null>
  onView: (v: View) => void
}) {
  const [size, setSize] = useState({ w: 0, h: 0 })
  useEffect(() => {
    const el = canvas.current
    if (!el || typeof ResizeObserver === 'undefined') return
    const seen = new ResizeObserver(() => setSize({ w: el.clientWidth, h: el.clientHeight }))
    seen.observe(el)
    return () => seen.disconnect()
  }, [canvas])
  const sight = { x: -view.x / view.k, y: -view.y / view.k, w: size.w / view.k, h: size.h / view.k }
  const left = Math.min(sight.x, ...doc.nodes.map((n) => n.x))
  const top = Math.min(sight.y, ...doc.nodes.map((n) => n.y))
  const width = Math.max(sight.x + sight.w, ...doc.nodes.map((n) => n.x + NODE_W)) - left
  const tall = Math.max(sight.y + sight.h, ...doc.nodes.map((n) => n.y + height(n))) - top
  return (
    <svg
      viewBox={`${left} ${top} ${width || 1} ${tall || 1}`}
      className="absolute right-3 bottom-3 hidden h-28 w-44 cursor-pointer rounded-lg border bg-card/90 shadow-lg sm:block"
      role="img"
      aria-label="The whole graph, small"
      onPointerDown={(e) => {
        e.stopPropagation()
        const m = e.currentTarget.getScreenCTM?.()
        if (!m) return
        const p = new DOMPoint(e.clientX, e.clientY).matrixTransform(m.inverse())
        onView({ ...view, x: size.w / 2 - p.x * view.k, y: size.h / 2 - p.y * view.k })
      }}
    >
      {doc.nodes.map((n) => (
        <rect key={n.id} x={n.x} y={n.y} width={NODE_W} height={height(n)} rx={14} fill={n.params[COLOUR] || groupColour[kindOf(kinds, n)?.group ?? ''] || '#64748b'} fillOpacity={0.8} />
      ))}
      <rect x={sight.x} y={sight.y} width={sight.w} height={sight.h} fill="none" stroke="currentColor" strokeWidth={Math.max(width, tall) / 120} />
    </svg>
  )
}
