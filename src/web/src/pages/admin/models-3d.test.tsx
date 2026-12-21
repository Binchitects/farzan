// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'

const row = (over: object = {}) => ({
  name: 'TripoSG', engine: 'triposg', engineTitle: 'TripoSG (fine shape)', folder: 'studio/triposg', isDefault: true, note: null, colour: false,
  gpuMb: { amount: 6500, own: false }, seconds: { amount: 180, own: false }, unitPrice: { unit: 'model', amount: 0.1, own: false }, missing: [], test: null, ...over,
})

const view = (models: object[]) => ({
  studio: 'running', freeMb: 20000, folders: ['studio/triposg', 'studio/triposr'],
  engines: [
    { id: 'triposr', title: 'TripoSR (quick, in colour)', files: ['config.yaml'], gpuMb: 3500, seconds: 12, colour: true, available: true },
    { id: 'triposg', title: 'TripoSG (fine shape)', files: ['model_index.json'], gpuMb: 6500, seconds: 180, colour: false, available: true },
  ],
  models,
})

describe('3D models in Admin → Models', () => {
  const base = {
    'GET /api/admin/models': () => ({ json: { engine: { enabled: false, gpus: [], kept: [], loaded: [], loading: [] }, models: [], small: null, gpu: null } }),
  }

  it('lists the library with the default, and tests a model', async () => {
    const calls = fakeApi(admin, {
      ...base,
      'GET /api/admin/models/3d': () => ({ json: view([row(), row({ name: 'TripoSR', engine: 'triposr', engineTitle: 'TripoSR (quick, in colour)', isDefault: false, colour: true, missing: ['studio/triposr/model.ckpt'] })]) }),
      'POST /api/admin/models/3d/TripoSG/test': () => ({ json: { ok: true, seconds: 41, faces: 4980, error: null } }),
    })
    renderApp('/admin/models')
    const list = await screen.findByRole('list', { name: '3D models' })
    const [first, second] = within(list).getAllByRole('listitem')
    expect(within(first).getByText('Default')).toBeInTheDocument()
    expect(within(second).getByText('Files missing')).toBeInTheDocument()
    expect(within(second).getByRole('button', { name: /Test/ })).toBeDisabled()
    await userEvent.click(within(first).getByRole('button', { name: /Test/ }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.path === '/api/admin/models/3d/TripoSG/test')).toBe(true))
  })

  it('makes another the default, and adds a model', async () => {
    const calls = fakeApi(admin, {
      ...base,
      'GET /api/admin/models/3d': () => ({ json: view([row(), row({ name: 'TripoSR', engine: 'triposr', isDefault: false })]) }),
      'POST /api/admin/models/3d/TripoSR/default': () => ({ json: {} }),
      'POST /api/admin/models/3d': () => ({ status: 201, json: { warning: null } }),
    })
    renderApp('/admin/models')
    await userEvent.click(await screen.findByRole('button', { name: 'Make TripoSR the default' }))
    await waitFor(() => expect(calls.some((c) => c.path === '/api/admin/models/3d/TripoSR/default')).toBe(true))
    await userEvent.click(screen.getByRole('button', { name: /Add a 3D model/ }))
    const dialog = await screen.findByRole('dialog', { name: 'Add a 3D model' })
    await userEvent.type(within(dialog).getByLabelText('Name'), 'TripoSG-big')
    await userEvent.type(within(dialog).getByLabelText('Folder in the library'), 'studio/triposg')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST' && c.path === '/api/admin/models/3d')?.body).toMatchObject({ name: 'TripoSG-big', engine: 'triposr', folder: 'studio/triposg' }))
  })
})
