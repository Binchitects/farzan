// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { api } from '@/lib/api'

export type EngineFlag = {
  name: string
  aliases: string[]
  value: string | null
  kind: 'switch' | 'choice' | 'int' | 'float' | 'number' | 'value'
  choices: string[]
  default: string | null
  group: string
  help: string
  /** What sets it itself (the model's field, or the engine's owner): the flag is shown, locked. */
  lockedBy: string | null
}

export type EngineFlagCatalog = { kind: string; version: string; flags: EngineFlag[] }

/** One option line: its flag as written (a name with dashes, or without) and its value ('' for a switch). */
export type OptionLine = { name: string; value: string }

export function formatLine(kind: string, flag: EngineFlag, value: string): string {
  if (kind === 'ollama') return `${flag.name} = ${value}`
  if (kind === 'llamacpp') return `${flag.name.replace(/^-+/, '')} = ${flag.kind === 'switch' ? 'true' : value}`
  return flag.kind === 'switch' ? flag.name : `${flag.name} ${value}`
}

/** The lines of an options text: comments and blanks dropped. */
export function parseOptions(text: string): OptionLine[] {
  const out: OptionLine[] = []
  for (const raw of text.split('\n')) {
    const line = raw.trim()
    if (!line || line.startsWith('#') || line.startsWith(';')) continue
    const m = /^(-{0,2}[A-Za-z0-9][A-Za-z0-9_.-]*)(?:\s*=\s*|\s+)?(.*)$/.exec(line)
    if (!m) continue
    let value = m[2].trim()
    if (value.length > 1 && value[0] === value[value.length - 1] && (value[0] === '"' || value[0] === "'")) value = value.slice(1, -1)
    out.push({ name: m[1], value })
  }
  return out
}

/** The flag a line names: by its name or an alias, with or without its dashes (llama.cpp's keys have none). */
export function flagOf(catalog: EngineFlagCatalog | undefined, written: string): EngineFlag | undefined {
  if (!catalog) return undefined
  const dashed = written.startsWith('-') ? written : `--${written}`
  return catalog.flags.find((f) => f.name === written || f.name === dashed || f.aliases.includes(written) || f.aliases.includes(dashed))
}

/** The text of the lines of a model, with a line replaced, added or dropped. */
export function withLine(kind: string, catalog: EngineFlagCatalog | undefined, text: string, name: string, value: string | null): string {
  const lines = text.split('\n')
  const at = lines.findIndex((l) => {
    const m = parseOptions(l)[0]
    return m && flagOf(catalog, m.name)?.name === flagOf(catalog, name)?.name
  })
  const flag = flagOf(catalog, name)
  const next = value === null || !flag ? null : formatLine(kind, flag, value)
  if (at >= 0) {
    if (next === null) lines.splice(at, 1)
    else lines[at] = next
  } else if (next !== null) {
    if (lines.length === 1 && lines[0].trim() === '') lines.length = 0
    lines.push(next)
  }
  return lines.join('\n')
}

export function useEngineFlags(kind: string | undefined) {
  return useQuery({
    queryKey: ['admin', 'models', 'engine-flags', kind],
    queryFn: ({ signal }) => api<EngineFlagCatalog>(`/api/admin/models/engine-flags/${kind}`, { signal }),
    enabled: !!kind,
    staleTime: Infinity,
  })
}
