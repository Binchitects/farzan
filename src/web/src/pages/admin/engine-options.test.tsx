// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { describe, expect, it } from 'vitest'
import { flagOf, formatLine, parseOptions, withLine, type EngineFlag, type EngineFlagCatalog } from './engine-options-text'

const flag = (name: string, over: Partial<EngineFlag> = {}): EngineFlag => ({
  name, aliases: [], value: 'N', kind: 'int', choices: [], default: null, group: 'Options', help: '', lockedBy: null, ...over,
})
const vllm: EngineFlagCatalog = { kind: 'vllm', version: 'x', flags: [flag('--max-num-seqs'), flag('--enable-prefix-caching', { kind: 'switch', value: null }), flag('--dtype', { kind: 'choice', choices: ['auto', 'bf16'] })] }
const llama: EngineFlagCatalog = { kind: 'llamacpp', version: 'x', flags: [flag('--ctx-size', { aliases: ['-c'], kind: 'number' }), flag('--mlock', { kind: 'switch', value: null })] }

describe('engine options text', () => {
  it('reads lines in each style and drops comments', () => {
    expect(parseOptions('# note\n--max-num-seqs 8\nctx-size = 4096\n--dtype=bf16\n\n')).toEqual([
      { name: '--max-num-seqs', value: '8' }, { name: 'ctx-size', value: '4096' }, { name: '--dtype', value: 'bf16' },
    ])
  })
  it('writes a line in the engine’s own style', () => {
    expect(formatLine('vllm', vllm.flags[0], '8')).toBe('--max-num-seqs 8')
    expect(formatLine('vllm', vllm.flags[1], '')).toBe('--enable-prefix-caching')
    expect(formatLine('llamacpp', llama.flags[0], '4096')).toBe('ctx-size = 4096')
    expect(formatLine('llamacpp', llama.flags[1], '')).toBe('mlock = true')
    expect(formatLine('ollama', flag('OLLAMA_DEBUG'), '1')).toBe('OLLAMA_DEBUG = 1')
  })
  it('finds a flag by name, alias or without dashes', () => {
    expect(flagOf(llama, 'ctx-size')?.name).toBe('--ctx-size')
    expect(flagOf(llama, 'c')).toBeUndefined()
    expect(flagOf(llama, '-c')?.name).toBe('--ctx-size')
    expect(flagOf(vllm, '--nope')).toBeUndefined()
  })
  it('adds, replaces and removes a line', () => {
    let t = withLine('vllm', vllm, '', '--max-num-seqs', '8')
    expect(t).toBe('--max-num-seqs 8')
    t = withLine('vllm', vllm, t, '--dtype', 'auto')
    t = withLine('vllm', vllm, t, '--max-num-seqs', '16')
    expect(t).toBe('--max-num-seqs 16\n--dtype auto')
    expect(withLine('vllm', vllm, t, '--max-num-seqs', null)).toBe('--dtype auto')
  })
})
