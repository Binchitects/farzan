// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeAll, describe, expect, it } from 'vitest'
import { fakeApi, member, renderApp, warmChat } from '@/test/utils'
import { blank } from './live'
import type { ChatConfig, Conversation, Message } from './types'

const config: ChatConfig = {
  model: 'Main-Model',
  models: [{ name: 'Main-Model', context: 32768, maxOutput: 8192, vision: false, tools: true, thinking: true, loaded: true, prices: { input: null, cachedInput: null, output: null } }],
  presets: [],
  coreIntel: false,
  tools: [{ id: 'company-memory', title: "The company's memory", description: 'What colleagues shared.', icon: 'brain', onByDefault: true, askFirst: false }],
  gitlabUrl: null,
  maxUploadBytes: 1024 * 1024,
  imageTypes: [],
}
const msg = (id: string, parentId: string | null, role: Message['role'], over: Partial<Message> = {}): Message => ({ ...blank(id, role, parentId), ...over })
const read = (id: string, text: string, author: string) => ({ id, text, author, scope: 'person' })
const call = (id: string) => ({ id, function: { name: 'search_company_memory', arguments: '{"query":"release"}' } })
const chat: Conversation = {
  id: 'c1', title: 'Releases', thinking: null, tools: ['company-memory'], useCoreIntel: false, model: null, systemPrompt: null, temperature: null, topP: null, maxTokens: null,
  currentLeafId: 'a3', archivedAt: null, forkedFrom: null, createdAt: '', updatedAt: '',
  messages: [
    msg('q1', null, 'user', { content: 'When do we release?' }),
    msg('a1', 'q1', 'assistant', { toolCalls: [call('call_1')] }),
    msg('t1', 'a1', 'tool', { toolCallId: 'call_1', toolName: 'search_company_memory', content: 'Found', details: { companyMemories: [read('m1', 'Releases go out on Tuesdays.', 'Ana')] } }),
    msg('a2', 't1', 'assistant', { toolCalls: [call('call_2')] }),
    msg('t2', 'a2', 'tool', { toolCallId: 'call_2', toolName: 'search_company_memory', content: 'Found', details: { companyMemories: [read('m1', 'Releases go out on Tuesdays.', 'Ana'), read('m2', 'The nightly run must be green.', '')] } }),
    msg('a3', 't2', 'assistant', { content: 'On Tuesday.' }),
  ],
}

beforeAll(warmChat, 60_000)

describe("the company's memory under an answer", () => {
  it('lists each memory its tools were given once, with who shared it', async () => {
    fakeApi(member, {
      'GET /api/chat/config': () => ({ json: config }),
      'GET /api/chat/conversations': () => ({ json: [] }),
      'GET /api/chat/conversations/c1': () => ({ json: chat }),
    })
    renderApp('/chat/c1')
    const note = await screen.findByRole('note', { name: "The company's memories it read" })
    expect(within(note).queryByRole('list')).not.toBeInTheDocument()
    await userEvent.click(within(note).getByRole('button', { name: "Read 2 memories of the company's" }))
    const items = within(note).getAllByRole('listitem').map((i) => i.textContent)
    expect(items).toEqual(['Releases go out on Tuesdays. (from Ana)', 'The nightly run must be green. (from a former colleague)'])
  })
})
