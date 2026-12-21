// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { MediaConfig } from './media-api'
import { Model3dForm, Model3dFromPicture } from './model3d'

const config: MediaConfig = { picture: 'FLUX', video: null, enlarge: false, cutout: true, model3d: true, models3d: [{ name: 'TripoSG', isDefault: true, colour: false, seconds: 180 }, { name: 'TripoSR', isDefault: false, colour: true, seconds: 12 }], voice: false, music: false, going: 0, mostGoing: 3 }

function sent() {
  const bodies: unknown[] = []
  vi.stubGlobal('fetch', vi.fn(async (_: string, init?: RequestInit) => {
    if (init?.method === 'POST') bodies.push(JSON.parse(String(init.body)))
    return new Response('{}', { status: 202, headers: { 'Content-Type': 'application/json' } })
  }))
  return bodies
}

const show = (node: React.ReactNode) => render(<QueryClientProvider client={new QueryClient()}>{node}</QueryClientProvider>)

describe('3D models in the media studio', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('makes one from words with the model chosen', async () => {
    const bodies = sent()
    show(<Model3dForm config={config} />)
    await userEvent.type(screen.getByRole('textbox'), 'a red mug')
    await userEvent.click(screen.getByText(/TripoSR/))
    await userEvent.click(screen.getByRole('button', { name: 'Make the model' }))
    await waitFor(() => expect(bodies).toEqual([{ action: 'model3d', prompt: 'a red mug', model: 'TripoSR' }]))
  })

  it('makes one from a picture, with no choice when there is only one way', async () => {
    const bodies = sent()
    show(<Model3dFromPicture config={{ ...config, models3d: [config.models3d![0]] }} sourceId="p1" />)
    expect(screen.queryByText(/TripoSR/)).toBeNull()
    await userEvent.click(screen.getByRole('button', { name: 'Make it 3D' }))
    await waitFor(() => expect(bodies).toEqual([{ action: 'model3d', sourceId: 'p1', model: 'TripoSG' }]))
  })

  it('asks for a picture to start from when no picture model can draw', () => {
    show(<Model3dForm config={{ ...config, picture: null }} />)
    expect(screen.getByText(/open an uploaded picture/)).toBeInTheDocument()
  })
})
