// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeAll, describe, expect, it, vi } from 'vitest'
import { fakeApi, member, renderApp, warmChat } from '@/test/utils'
import type { ChatConfig, Conversation, Message } from './types'

vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  // XMLHttpRequest (for upload progress) has no server in tests.
  uploadFile: vi.fn(async (file: File) => ({ id: `att-${file.name}`, fileName: file.name, size: file.size, truncated: false, kind: 'text', contentType: file.type })),
}))

const config: ChatConfig = {
  model: 'Main-Model',
  models: [{ name: 'Main-Model', context: 32768, maxOutput: 8192, vision: false, tools: true, thinking: false, loaded: true, prices: { input: 0.2, cachedInput: 0.02, output: 0.8 } }],
  presets: [{ level: 'off', label: 'No thinking' }],
  defaultThinking: 'off',
  coreIntel: false,
  tools: [],
  gitlabUrl: null,
  maxUploadBytes: 20 * 1024 * 1024,
  imageTypes: [],
}

const conversation: Conversation = {
  id: 'c1', title: 'New chat', thinking: null, tools: [], useCoreIntel: false, model: null, systemPrompt: null, temperature: null, topP: null, maxTokens: null,
  currentLeafId: 'a1', archivedAt: null, forkedFrom: null, createdAt: '', updatedAt: '', messages: [],
}

const msg = (id: string, parentId: string | null, role: 'user' | 'assistant', content: string): Message => ({
  id, parentId, role, content, reasoning: null, toolName: null, toolCallId: null, toolCalls: null, attachments: [], status: 'complete', error: null, model: null,
  promptTokens: null, cachedTokens: null, completionTokens: null, thinkingMs: null, durationMs: null, createdAt: '2026-11-28T00:00:00Z', noAccess: false,
})

const desk = {
  name: 'desk', title: 'Desk', version: '1.0.0', base: '/api/plugin-ui/desk/1.0.0/k/', dev: false, writes: [], pages: [], menu: [], panels: [], settings: null, idePanels: [],
  composerActions: [{ id: 'pick', title: 'Mention a ticket', entry: 'ui/pick.html' }],
  messageActions: [{ id: 'sum', title: 'Sum it up', run: 'tool:summarize' }],
}

beforeAll(warmChat, 60_000)

describe('plugins in the chat', () => {
  it('runs a message action from an answer’s own menu, with that answer', async () => {
    const calls = fakeApi(member, {
      'GET /api/chat/config': () => ({ json: config }),
      'GET /api/chat/conversations': () => ({ json: [] }),
      'GET /api/chat/conversations/c1': () => ({ json: { ...conversation, messages: [msg('q1', null, 'user', 'Is the VPN down?'), msg('a1', 'q1', 'assistant', 'T-1 says it is.')] } }),
      'GET /api/plugins/mine': () => ({ json: [desk] }),
      'POST /api/plugins/desk/tools/summarize': () => ({ json: { content: 'Summed up.', isError: false } }),
    })
    renderApp('/chat/c1')
    await userEvent.click(await screen.findByRole('button', { name: 'Plugins for this answer' }))
    await userEvent.click(await screen.findByRole('menuitem', { name: /Sum it up/ }))
    await waitFor(() => expect(calls.some((c) => c.path === '/api/plugins/desk/tools/summarize')).toBe(true))
    expect(calls.find((c) => c.path === '/api/plugins/desk/tools/summarize')!.body).toMatchObject({ arguments: { text: 'T-1 says it is.' }, chatId: 'c1' })
    expect(await screen.findByText('Summed up.')).toBeInTheDocument()
    // The composer's action opens its frame from the chat's Plugins sheet.
    await userEvent.click(screen.getByRole('button', { name: 'Plugins' }))
    const sheet = await screen.findByRole('dialog', { name: 'Plugins' })
    await userEvent.click(within(sheet).getByRole('button', { name: 'Mention a ticket' }))
    expect(sheet.querySelector('iframe[data-slot="composer-action"]')).not.toBeNull()
  })
})
