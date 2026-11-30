// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import { findNavItem, navigation, serviceUrl, visibleNavigation } from './nav'

/** The features deploy/features lists, by id. */
const features = readFileSync(`${process.cwd()}/../../deploy/features`, 'utf8')
  .split('\n')
  .filter((l) => l.trim() && !l.startsWith('#'))
  .map((l) => l.split('|')[0]!.trim())

describe('nav', () => {
  it('finds the page a path belongs to by the longest prefix', () => {
    expect(findNavItem('/')?.title).toBe('Home')
    expect(findNavItem('/admin')?.title).toBe('Overview')
    expect(findNavItem('/admin/people/123')?.title).toBe('People')
    expect(findNavItem('/chat/abc')?.title).toBe('Chat')
    expect(findNavItem('/nope')).toBeUndefined()
  })

  it('shows Dashboards to whoever holds any of its areas, and Line to who reads usage', () => {
    const titles = (permissions: string[]) => visibleNavigation({ isAdmin: false, permissions }).flatMap((s) => s.items.map((i) => i.title))
    for (const p of ['usage.read', 'monitoring.read', 'hardware.read']) expect(titles([p]), p).toContain('Dashboards')
    expect(titles(['hardware.read'])).not.toContain('Line')
    expect(titles(['usage.read'])).toContain('Line')
    expect(titles(['audit.read'])).not.toContain('Dashboards')
  })

  it('leaves out the pages of the features that are off, and names only features deploy/features lists', () => {
    const titles = (off: string[]) => visibleNavigation({ isAdmin: true, featuresOff: off }).flatMap((s) => s.items.map((i) => i.title))
    expect(titles([])).toContain('Science lab')
    const without = titles(['lab', 'core-intel', 'monitoring'])
    expect(without).not.toContain('Science lab')
    expect(without).not.toContain('Indexing')
    expect(without).not.toContain('Logs')
    expect(without).toContain('Chat')
    // Without the code index the section keeps only Scopes, which documents and data have too.
    const section = visibleNavigation({ isAdmin: true, featuresOff: ['core-intel'] }).find((s) => s.title === 'Core Intel')
    expect(section?.items.map((i) => i.title)).toEqual(['Scopes'])
    for (const item of navigation.flatMap((s) => s.items)) if (item.feature) expect(features, item.title).toContain(item.feature)
  })

  it('leaves out the pages whose feature permissions a person holds none of', () => {
    const titles = (denied: string[]) => visibleNavigation({ isAdmin: false, denied }).flatMap((s) => s.items.map((i) => i.title))
    expect(titles([])).toEqual(expect.arrayContaining(['Chat', 'Decks', 'Code', 'Automations']))
    const without = titles(['feature.chat', 'feature.decks', 'feature.studio', 'code.studio'])
    for (const t of ['Chat', 'Decks', 'Automations']) expect(without).not.toContain(t)
    // Code is for reviews too: shown while any of its permissions is held.
    expect(without).toContain('Code')
    expect(titles(['code.studio', 'code.read', 'review.run'])).not.toContain('Code')
    expect(findNavItem('/decks/d1')?.may).toEqual(['feature.decks'])
  })

  it('links a service beside this one, keeping the port', () => {
    expect(serviceUrl('metrics', { protocol: 'https:', host: 'llm.example.com' })).toBe('https://metrics.llm.example.com/')
    expect(serviceUrl('metrics', { protocol: 'https:', host: 'llm.example.com:8443' })).toBe('https://metrics.llm.example.com:8443/')
  })
})
