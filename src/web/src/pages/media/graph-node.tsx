// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { AudioLines, Box, ChevronDown, ChevronRight, Film, PowerOff } from 'lucide-react'
import { memo } from 'react'
import { cn } from '@/lib/utils'
import type { GraphNode, GraphRun, NodeKind, NodeRun, NodeSetting, PortType } from './graph-api'
import { Compare } from './graph-compare'
import { AREA, CLOSED, COLOUR, FIELD, HEAD, NODE_W, OFF, PREVIEW, ROW, TITLE, groupHeight, nodeHeight, nodeWidth, onNode, portColour, rows } from './graph-model'

export const groupColour: Record<string, string> = {
  Inputs: '#64748b', Words: '#d97706', Picture: '#2563eb', 'Picture tools': '#0891b2', Vector: '#0d9488', Video: '#9333ea', Sound: '#16a34a', '3D': '#dc2626', Masks: '#4f46e5', Flow: '#475569',
}

const stateBorder: Record<string, string> = {
  running: 'border-primary', done: 'border-emerald-500', cached: 'border-emerald-500/50', failed: 'border-destructive',
}

const control = 'w-full rounded-md border border-input bg-background px-1.5 text-xs outline-none focus-visible:ring-2 focus-visible:ring-ring'

/** A setting on the node: typed here or in the side panel, the same. */
function Widget({ setting, value, label, onChange }: { setting: NodeSetting; value: string; label: string; onChange: (value: string) => void }) {
  if (setting.field === 'words') {
    return (
      <textarea aria-label={label} className={cn(control, 'resize-none py-1 leading-snug')} style={{ height: AREA - 6 }} maxLength={4000} value={value} placeholder={setting.label} onChange={(e) => onChange(e.target.value)} />
    )
  }
  return (
    <label className="flex items-center gap-2" style={{ height: FIELD - 6 }}>
      <span className="w-20 shrink-0 truncate text-[11px] text-muted-foreground">{setting.label}</span>
      {setting.field === 'choice' ? (
        <select aria-label={label} className={cn(control, 'h-6')} value={value || setting.default || ''} onChange={(e) => onChange(e.target.value)}>
          {setting.choices?.map((c) => <option key={c} value={c}>{c || 'auto'}</option>)}
        </select>
      ) : setting.field === 'colour' ? (
        <input type="color" aria-label={label} className="h-6 w-full cursor-pointer rounded-md border border-input bg-background" value={value || setting.default || '#ffffff'} onChange={(e) => onChange(e.target.value)} />
      ) : setting.field !== 'number' && setting.field !== 'line' ? (
        <span className="truncate text-[11px]">{value ? (setting.field === 'item' ? 'Chosen' : setting.field === 'strokes' ? 'Painted' : value) : setting.field === 'strokes' ? 'Paint in the panel →' : setting.field === 'item' || setting.field === 'lora' ? 'Choose in the panel →' : 'The default'}</span>
      ) : (
        <input
          aria-label={label}
          className={cn(control, 'h-6')}
          type={setting.field === 'number' ? 'number' : 'text'}
          min={setting.min ?? undefined}
          max={setting.max ?? undefined}
          step={setting.step ?? undefined}
          placeholder={setting.default ?? 'auto'}
          value={value}
          onChange={(e) => onChange(e.target.value)}
        />
      )}
    </label>
  )
}

export interface NodeViewProps {
  node: GraphNode
  kind: NodeKind
  selected: boolean
  /** What leaves it: of a node that passes on, what came in. */
  gives: PortType | 'any'
  state: NodeRun | undefined
  files: GraphRun['files'] | undefined
  onDrag: (e: React.PointerEvent, id: string) => void
  onLink: (e: React.PointerEvent, from: string, out: string, type: PortType | 'any') => void
  /** A drag from an input: its link taken off, or one looked for from there. */
  onInput: (e: React.PointerEvent, id: string, input: string, type: PortType | 'any') => void
  onMenu: (e: React.MouseEvent, id: string) => void
  onParam: (id: string, key: string, value: string) => void
  onOpen: (id: string) => void
}

export const NodeView = memo(function NodeView({ node: n, kind, selected, gives, state, files, onDrag, onLink, onInput, onMenu, onParam, onOpen }: NodeViewProps) {
  const closed = n.params[CLOSED] === '1'
  const off = n.params[OFF] === '1'
  const made = (state?.items ?? []).flatMap((id) => (files?.[id] ? [{ ...files[id], id }] : []))
  const preview = made.length > 0 || !!state?.text
  const colour = n.params[COLOUR] || groupColour[kind.group] || '#64748b'
  const title = n.params[TITLE] || kind.label
  const name = `${kind.label} ${n.id}`
  return (
    <div
      data-node-id={n.id}
      onContextMenu={(e) => onMenu(e, n.id)}
      className={cn(
        'absolute overflow-visible rounded-xl border-2 bg-card text-card-foreground shadow-lg',
        stateBorder[state?.state ?? ''] ?? 'border-border',
        selected && 'ring-2 ring-primary ring-offset-2 ring-offset-background',
        off && 'opacity-55',
      )}
      style={{ left: n.x, top: n.y, width: NODE_W, height: nodeHeight(kind, preview, closed) }}
    >
      <div
        className="flex cursor-grab items-center gap-1.5 rounded-t-[10px] pr-2 pl-1 text-[13px] font-semibold select-none active:cursor-grabbing"
        style={{ height: HEAD - 2, background: `color-mix(in oklab, ${colour} 22%, transparent)`, boxShadow: `inset 0 3px 0 ${colour}` }}
        onPointerDown={(e) => onDrag(e, n.id)}
      >
        <button
          type="button"
          aria-label={`${closed ? 'Open' : 'Fold'} ${name}`}
          aria-expanded={!closed}
          className="grid size-5 place-items-center rounded hover:bg-foreground/10"
          onPointerDown={(e) => e.stopPropagation()}
          onClick={() => onParam(n.id, CLOSED, closed ? '' : '1')}
        >
          {closed ? <ChevronRight className="size-3.5" /> : <ChevronDown className="size-3.5" />}
        </button>
        <span className="truncate">{title}</span>
        {off && <PowerOff className="size-3.5 shrink-0" aria-label="Switched off" />}
        {state && state.state !== 'waiting' && (
          <span className="ml-auto shrink-0 rounded-full bg-background/80 px-1.5 text-[10px] font-medium">
            {state.state === 'running' ? `${state.progress ?? 0}%` : state.state === 'cached' ? 'kept' : state.state}
          </span>
        )}
      </div>
      {state?.state === 'running' && <div className="absolute inset-x-0 h-0.5 bg-primary transition-all" style={{ top: HEAD - 2, width: `${Math.max(4, state.progress ?? 0)}%` }} />}
      {(kind.inputs.length > 0 || kind.outputs.length > 0) &&
        Array.from({ length: rows(kind) }, (_, i) => {
          const input = kind.inputs[i]
          const output = kind.outputs[i]
          return (
            <div key={i} className="relative flex items-center justify-between px-3 text-[11px] text-muted-foreground" style={{ height: ROW }}>
              {input ? (
                <>
                  <span role="presentation" data-node={n.id} data-in={input.name} onPointerDown={(e) => onInput(e, n.id, input.name, input.type)} className="absolute -left-2 size-3.5 cursor-crosshair rounded-full border-2 border-background transition-transform hover:scale-150" style={{ background: portColour[input.type], top: (ROW - 14) / 2 }} />
                  <span>{input.name}{input.required ? '' : ' (optional)'}</span>
                </>
              ) : <span />}
              {output ? (
                <>
                  <span>{gives === 'any' ? 'whatever comes' : gives}</span>
                  <button
                    type="button"
                    tabIndex={-1}
                    aria-label={`Link from ${name}`}
                    className="absolute -right-2 size-3.5 cursor-crosshair rounded-full border-2 border-background transition-transform hover:scale-150"
                    data-out={output.name}
                    data-node={n.id}
                    style={{ background: portColour[gives], top: (ROW - 14) / 2 }}
                    onPointerDown={(e) => onLink(e, n.id, output.name, gives)}
                  />
                </>
              ) : <span />}
            </div>
          )
        })}
      {!closed && (
        <>
          <div className="px-2">
            {onNode(kind).map((s) => (
              <div key={s.key} style={{ height: s.field === 'words' ? AREA : FIELD }}>
                <Widget setting={s} value={n.params[s.key] ?? ''} label={`${name}: ${s.label}`} onChange={(v) => onParam(n.id, s.key, v)} />
              </div>
            ))}
          </div>
          {preview && n.type === 'compare' && made.length === 2 && (
            <div className="mx-2" style={{ height: PREVIEW - 8 }}>
              <Compare first={`/api/chat/attachments/${made[0].attachmentId}/content`} second={`/api/chat/attachments/${made[1].attachmentId}/content`} className="size-full" />
            </div>
          )}
          {preview && !(n.type === 'compare' && made.length === 2) && (
            <button
              type="button"
              aria-label={`See what ${name} made`}
              className="mx-2 block overflow-hidden rounded-lg bg-muted text-left text-xs"
              style={{ height: PREVIEW - 8, width: NODE_W - 20 }}
              onClick={() => onOpen(n.id)}
            >
              {made.length === 0 ? (
                <span className="line-clamp-[8] p-2">{state?.text}</span>
              ) : (
                <span className={cn('grid size-full gap-0.5', made.length > 1 && 'grid-cols-2')}>
                  {made.slice(0, 4).map((f) =>
                    f.kind === 'picture' || f.kind === 'vector' ? (
                      <img key={f.attachmentId} src={`/api/chat/attachments/${f.attachmentId}/content`} alt="" className="size-full min-h-0 object-contain" />
                    ) : f.kind === 'model' && f.thumb ? (
                      <span key={f.attachmentId} className="relative block size-full min-h-0">
                        <img src={`/api/media/items/${f.id}/thumb`} alt="" className="size-full object-contain" />
                        <span className="absolute right-1 bottom-1 flex items-center gap-1 rounded bg-background/85 px-1.5 py-0.5 text-[10px]">
                          <Box className="size-3" /> Turn it in 3D
                        </span>
                      </span>
                    ) : f.kind === 'video' ? (
                      <video key={f.attachmentId} src={`/api/chat/attachments/${f.attachmentId}/content`} muted loop autoPlay playsInline className="size-full min-h-0 object-contain" />
                    ) : (
                      <span key={f.attachmentId} className="grid place-items-center gap-1 text-muted-foreground">
                        {f.kind === 'sound' ? <AudioLines className="size-8" /> : f.kind === 'model' ? <Box className="size-8" /> : <Film className="size-8" />}
                        {f.kind === 'model' ? '3D model' : f.kind}
                      </span>
                    ),
                  )}
                </span>
              )}
            </button>
          )}
        </>
      )}
    </div>
  )
})

/** A frame around nodes that belong together: dragged by its name, sized by its corner; the nodes in it move with it. */
export const GroupView = memo(function GroupView({ node: n, selected, onDrag, onResize, onMenu, onParam }: {
  node: GraphNode
  selected: boolean
  onDrag: (e: React.PointerEvent, id: string) => void
  onResize: (e: React.PointerEvent, id: string) => void
  onMenu: (e: React.MouseEvent, id: string) => void
  onParam: (id: string, key: string, value: string) => void
}) {
  const colour = n.params[COLOUR] || '#64748b'
  return (
    <div
      data-group-id={n.id}
      onContextMenu={(e) => onMenu(e, n.id)}
      className={cn('pointer-events-none absolute rounded-2xl border-2', selected && 'ring-2 ring-primary')}
      style={{ left: n.x, top: n.y, width: nodeWidth(n), height: groupHeight(n), borderColor: `color-mix(in oklab, ${colour} 60%, transparent)`, background: `color-mix(in oklab, ${colour} 10%, transparent)` }}
    >
      <div className="pointer-events-auto flex h-9 cursor-grab items-center rounded-t-[14px] px-2 active:cursor-grabbing" style={{ background: `color-mix(in oklab, ${colour} 25%, transparent)` }} onPointerDown={(e) => onDrag(e, n.id)}>
        <input
          aria-label={`Name of group ${n.id}`}
          className="h-7 w-2/3 rounded bg-transparent px-1 text-sm font-bold outline-none placeholder:text-muted-foreground focus-visible:bg-background focus-visible:ring-2 focus-visible:ring-ring"
          placeholder="Group"
          maxLength={60}
          value={n.params[TITLE] ?? ''}
          onPointerDown={(e) => e.stopPropagation()}
          onChange={(e) => onParam(n.id, TITLE, e.target.value)}
        />
      </div>
      <span role="presentation" className="pointer-events-auto absolute right-0 bottom-0 size-5 cursor-nwse-resize rounded-br-[14px] border-r-4 border-b-4" style={{ borderColor: colour }} onPointerDown={(e) => onResize(e, n.id)} />
    </div>
  )
})
