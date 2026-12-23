// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'

// Picture, video and speech models are found as chat models are: a picture model's files picked from its repository (its
// diffusion model, encoders, decoder), a speech model fetched by the speech server from its registry.

const view = {
  engine: {
    enabled: true, error: null, checkedAt: '2026-10-11T10:00:00Z', kept: [], pinned: [], max: 2, hours: null, onRequest: true, loaded: [], loading: [], unloading: [],
    gpus: [], plan: null,
  },
  small: null,
  models: [],
}

const kinds = [
  { id: 'any', group: 'Everything', label: 'Any type', about: 'Every model on Hugging Face.', examples: 'a name' },
  { id: 'chat', group: 'Language', label: 'Chat (GGUF)', about: 'GGUF models.', examples: 'qwen3' },
  { id: 'snapshot', group: 'Language', label: 'Chat (snapshots)', about: 'Repositories with safetensors weights, for vLLM and SGLang.', examples: 'qwen3' },
  { id: 'image', group: 'Pictures', label: 'Make pictures', about: 'Text to image models.', examples: 'flux' },
  { id: 'make3d', group: '3D', label: 'Make 3D', about: 'Models that make a 3D model from a picture.', examples: 'triposg' },
  { id: 'refine3d', group: '3D', label: 'Refine and texture 3D', about: 'Models that sharpen a 3D model.', examples: 'detailgen3d' },
]

describe('admin models: finding picture, video and speech models', () => {
  it('searches picture models and downloads the files picked', async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/models': () => ({ json: view }),
      'GET /api/admin/models/hf/downloads': () => ({ json: [] }),
      'GET /api/admin/models/hf/kinds': () => ({ json: kinds }),
      'GET /api/admin/models/hf/search': (_b, _i, url) => ({
        json: url.searchParams.get('kind') === 'image' ? [{ id: 'leejet/FLUX.2-klein-4B-GGUF', downloads: 1200, likes: 40, lastModified: null, gated: false, pipelineTag: 'text-to-image', tags: [] }] : [],
      }),
      'GET /api/admin/models/hf/repo': () => ({
        json: {
          id: 'leejet/FLUX.2-klein-4B-GGUF', sha: 'abc', gated: false, license: 'apache-2.0', architecture: null, parameters: null, context: null, downloads: 1200, likes: 40,
          gpuForModels: null, ramForModels: null, models: [],
          files: [
            { path: 'flux-2-klein-4b-Q4_0.gguf', size: 2.4e9, role: 'diffusion', library: 'leejet/FLUX.2-klein-4B-GGUF/flux-2-klein-4b-Q4_0.gguf', inLibrary: false },
            { path: 'flux-2-klein-4b-Q8_0.gguf', size: 4.3e9, role: 'diffusion', library: 'leejet/FLUX.2-klein-4B-GGUF/flux-2-klein-4b-Q8_0.gguf', inLibrary: true },
          ],
        },
      }),
      'POST /api/admin/models/hf/downloads': () => ({ status: 201, json: {} }),
    })
    renderApp('/admin/models')
    await userEvent.click(await screen.findByRole('button', { name: /Find on Hugging Face/ }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Make pictures' }))
    await userEvent.type(within(dialog).getByRole('searchbox', { name: 'Search Hugging Face' }), 'flux')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Search' }))
    await userEvent.click(await within(dialog).findByRole('button', { name: /leejet\/FLUX/ }))
    expect(calls.filter((c) => c.path.startsWith('/api/admin/models/hf/search')).at(-1)!.path).toContain('kind=image')
    const q8 = await within(dialog).findByRole('checkbox', { name: 'flux-2-klein-4b-Q8_0.gguf' })
    expect(q8).toBeDisabled()
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'flux-2-klein-4b-Q4_0.gguf' }))
    await userEvent.click(within(dialog).getByRole('button', { name: /^Download/ }))
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Download' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.path === '/api/admin/models/hf/downloads')).toBe(true))
    expect(calls.find((c) => c.method === 'POST')!.body).toEqual({ repo: 'leejet/FLUX.2-klein-4B-GGUF', files: ['flux-2-klein-4b-Q4_0.gguf'] })
  })

  it("lists the speech server's models of a task and asks it to fetch one", async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/models': () => ({ json: view }),
      'GET /api/admin/models/hf/downloads': () => ({ json: [] }),
      'GET /api/admin/models/hf/kinds': () => ({ json: kinds }),
      'GET /api/admin/models/hf/speech': (_b, _i, url) => ({
        json:
          url.searchParams.get('task') === 'text-to-speech'
            ? [
                { id: 'speaches-ai/Kokoro-82M-v1.0-ONNX', task: 'text-to-speech', language: ['multilingual'], downloaded: true },
                { id: 'speaches-ai/piper-de_DE-thorsten-medium', task: 'text-to-speech', language: ['de'], downloaded: false },
              ]
            : [{ id: 'Systran/faster-whisper-small', task: 'automatic-speech-recognition', language: [], downloaded: false }],
      }),
      'POST /api/admin/models/hf/speech': () => ({ status: 201, json: {} }),
    })
    renderApp('/admin/models')
    await userEvent.click(await screen.findByRole('button', { name: /Find on Hugging Face/ }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Speech server' }))
    expect(await within(dialog).findByText('speaches-ai/piper-de_DE-thorsten-medium')).toBeInTheDocument()
    expect(within(dialog).getByText('Downloaded')).toBeInTheDocument()
    await userEvent.type(within(dialog).getByRole('searchbox', { name: 'Filter the speech models' }), 'de')
    expect(within(dialog).queryByText('speaches-ai/Kokoro-82M-v1.0-ONNX')).not.toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: /^Download/ }))
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Download' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.path === '/api/admin/models/hf/speech')).toBe(true))
    expect(calls.find((c) => c.method === 'POST')!.body).toEqual({ id: 'speaches-ai/piper-de_DE-thorsten-medium' })
  })
})

// A chat model for vLLM or SGLang is a repository's snapshot (safetensors), not a GGUF file: found and downloaded here too.

describe('admin models: snapshots for vLLM and SGLang from Hugging Face', () => {
  const sha = '9c925d64d72725edaf899c6cb9c377fd0709d9c5'
  const repo = {
    id: 'Qwen/Qwen3-8B', sha, gated: false, license: 'apache-2.0', architecture: null, parameters: null, context: null, downloads: 9000, likes: 800,
    gpuForModels: 100e9, ramForModels: 60e9, models: [], files: [],
    snapshot: { size: 16.4e9, skipped: 2e9, files: 12, path: `hf/Qwen/Qwen3-8B@${sha}`, inLibrary: false },
  }

  it("searches repositories with safetensors, shows a snapshot's size and licence, and downloads it alone", async () => {
    const calls = fakeApi(admin, {
      'GET /api/admin/models': () => ({ json: view }),
      'GET /api/admin/models/hf/downloads': () => ({ json: [] }),
      'GET /api/admin/models/hf/kinds': () => ({ json: kinds }),
      'GET /api/admin/models/hf/search': (_b, _i, url) => ({
        json: url.searchParams.get('kind') === 'snapshot' ? [{ id: 'Qwen/Qwen3-8B', downloads: 9000, likes: 800, lastModified: null, gated: false, pipelineTag: 'text-generation', tags: [] }] : [],
      }),
      'GET /api/admin/models/hf/repo': () => ({ json: repo }),
      'POST /api/admin/models/hf/downloads': () => ({ status: 201, json: {} }),
    })
    renderApp('/admin/models')
    await userEvent.click(await screen.findByRole('button', { name: /Find on Hugging Face/ }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Chat (snapshots)' }))
    expect(within(dialog).getByText(/Repositories with safetensors weights, for vLLM and SGLang/)).toBeInTheDocument()
    await userEvent.type(within(dialog).getByRole('searchbox', { name: 'Search Hugging Face' }), 'qwen3')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Search' }))
    await userEvent.click(await within(dialog).findByRole('button', { name: /Qwen\/Qwen3-8B/ }))
    expect(calls.filter((c) => c.path.startsWith('/api/admin/models/hf/search')).at(-1)!.path).toContain('kind=snapshot')
    const snapshot = await within(dialog).findByRole('checkbox', { name: 'Snapshot for vLLM and SGLang' })
    expect(within(dialog).getByText(/12 files · 15\.3 GiB · leaves out 1\.9 GiB neither engine reads/)).toBeInTheDocument()
    expect(within(dialog).getByText(/licence apache-2\.0/)).toBeInTheDocument()
    await userEvent.click(snapshot)
    expect(within(dialog).getByText('15.3 GiB to download')).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: /^Download/ }))
    const confirm = await screen.findByRole('alertdialog', { name: 'Download the snapshot of Qwen/Qwen3-8B?' })
    expect(confirm).toHaveTextContent(`into the model library (hf/Qwen/Qwen3-8B@${sha}/), under its licence (apache-2.0)`)
    await userEvent.click(within(confirm).getByRole('button', { name: 'Download' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST' && c.path === '/api/admin/models/hf/downloads')).toBe(true))
    expect(calls.find((c) => c.method === 'POST')!.body).toEqual({ repo: 'Qwen/Qwen3-8B', snapshot: true })
  })

  it('says when a repository has no snapshot vLLM or SGLang can load, and shows one in the library as there', async () => {
    fakeApi(admin, {
      'GET /api/admin/models': () => ({ json: view }),
      'GET /api/admin/models/hf/downloads': () => ({ json: [] }),
      'GET /api/admin/models/hf/kinds': () => ({ json: kinds }),
      'GET /api/admin/models/hf/search': () => ({
        json: [
          { id: 'Qwen/Qwen3-8B', downloads: 9000, likes: 800, lastModified: null, gated: false, pipelineTag: null, tags: [] },
          { id: 'acme/Only-GGUF', downloads: 10, likes: 1, lastModified: null, gated: false, pipelineTag: null, tags: [] },
        ],
      }),
      'GET /api/admin/models/hf/repo': (_b, _i, url) => ({
        json: url.searchParams.get('id') === 'acme/Only-GGUF' ? { ...repo, id: 'acme/Only-GGUF', snapshot: null } : { ...repo, snapshot: { ...repo.snapshot, inLibrary: true } },
      }),
    })
    renderApp('/admin/models')
    await userEvent.click(await screen.findByRole('button', { name: /Find on Hugging Face/ }))
    const dialog = await screen.findByRole('dialog')
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Chat (snapshots)' }))
    await userEvent.type(within(dialog).getByRole('searchbox', { name: 'Search Hugging Face' }), 'qwen3')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Search' }))
    await userEvent.click(await within(dialog).findByRole('button', { name: /acme\/Only-GGUF/ }))
    expect(await within(dialog).findByText(/This repository has no snapshot vLLM or SGLang can load/)).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('button', { name: 'Back to the search' }))
    await userEvent.click(await within(dialog).findByRole('button', { name: /Qwen\/Qwen3-8B/ }))
    expect(await within(dialog).findByRole('checkbox', { name: 'Snapshot for vLLM and SGLang' })).toBeDisabled()
    expect(within(dialog).getByText('In the library')).toBeInTheDocument()
  })
})

// Every type is found from one place: the first ones without words, a 3D model with all its engine needs, and one nothing here runs kept whole.

describe('admin models: any type of model', () => {
  const base = { sha: 'abc', gated: false, license: 'mit', architecture: null, parameters: null, context: null, downloads: 9, likes: 1, gpuForModels: 24e9, ramForModels: 60e9, models: [], files: [], snapshot: null }
  const found = (id: string) => ({ id, downloads: 9, likes: 1, lastModified: null, gated: false, pipelineTag: 'image-to-3d', tags: [], uses: [{ id: 'make3d', label: 'Makes 3D models', how: '' }] })
  const fakes = () =>
    fakeApi(admin, {
      'GET /api/admin/models': () => ({ json: view }),
      'GET /api/admin/models/hf/downloads': () => ({
        json: [
          { id: '1', kind: 'files', repo: 'acme/Fine-Shapes', state: 'done', bytes: 9, total: 9, speed: null, error: null, createdAt: '2026-12-24T10:00:00Z', files: [{ path: 'model_index.json', size: 9, library: 'x' }], model3d: { engine: 'triposg', folder: 'studio/3d--acme--Fine-Shapes', name: 'Fine-Shapes' }, part: true },
          { id: '2', kind: 'files', repo: 'facebook/dino-vitb16', state: 'done', bytes: 9, total: 9, speed: null, error: null, createdAt: '2026-12-24T10:00:00Z', files: [{ path: 'config.json', size: 9, library: 'x' }], model3d: null, part: true },
        ],
      }),
      'GET /api/admin/models/hf/kinds': () => ({ json: kinds }),
      'GET /api/admin/models/hf/search': () => ({ json: [found('acme/Fine-Shapes'), found('acme/Voxels-4B')] }),
      'GET /api/admin/models/hf/repo': (_b, _i, url) => {
        const id = url.searchParams.get('id')!
        return {
          json: id === 'acme/Voxels-4B'
            ? { ...base, id, uses: found(id).uses, here: { state: 'none', text: 'The studio has no engine for this 3D model.' }, model3d: null, whole: { size: 7e9, files: 3, path: id, inLibrary: false } }
            : { ...base, id, uses: found(id).uses, here: { state: 'runs', text: 'The studio runs it with its TripoSG engine.' }, model3d: { engine: 'triposg', title: 'TripoSG', folder: 'studio/3d--acme--Fine-Shapes', size: 8e9, files: 9, gpuMb: 6500, seconds: 180, from: [id], inLibrary: false }, whole: { size: 8e9, files: 9, path: id, inLibrary: false } },
        }
      },
      'POST /api/admin/models/hf/downloads': () => ({ status: 201, json: {} }),
      'GET /api/admin/models/3d': () => ({ json: { studio: 'running', freeMb: 20000, folders: [], engines: [{ id: 'triposg', title: 'TripoSG', files: ['model_index.json'], gpuMb: 6500, seconds: 180, colour: false, available: true }], models: [] } }),
      'POST /api/admin/models/3d': () => ({ status: 201, json: { warning: null } }),
    })
  const open = async () => {
    renderApp('/admin/models')
    await userEvent.click(await screen.findByRole('button', { name: /Find on Hugging Face/ }))
    return screen.findByRole('dialog')
  }

  it('shows the first ones of a type without words, and downloads a 3D model with all it needs', async () => {
    const calls = fakes()
    const dialog = await open()
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Make 3D' }))
    await userEvent.click(await within(dialog).findByRole('button', { name: /acme\/Fine-Shapes/ }))
    expect(calls.some((c) => c.path.includes('q=&kind=make3d'))).toBe(true)
    expect(await within(dialog).findByText(/The studio runs it with its TripoSG engine/)).toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'As a 3D model' }))
    await userEvent.click(within(dialog).getByRole('button', { name: /^Download/ }))
    const confirm = await screen.findByRole('alertdialog')
    expect(confirm).toHaveTextContent('studio/3d--acme--Fine-Shapes/')
    await userEvent.click(within(confirm).getByRole('button', { name: 'Download' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ repo: 'acme/Fine-Shapes', as: '3d' }))
  })

  it('opens a pasted address, says when nothing here runs it, and keeps it whole', async () => {
    const calls = fakes()
    const dialog = await open()
    await userEvent.type(await within(dialog).findByRole('searchbox', { name: 'Search Hugging Face' }), 'https://huggingface.co/acme/Voxels-4B/tree/main{Enter}')
    expect(await within(dialog).findByText('The studio has no engine for this 3D model.')).toBeInTheDocument()
    expect(within(dialog).queryByRole('checkbox', { name: 'As a 3D model' })).not.toBeInTheDocument()
    await userEvent.click(within(dialog).getByRole('checkbox', { name: 'Keep all of it in the library' }))
    await userEvent.click(within(dialog).getByRole('button', { name: /^Download/ }))
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Download' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ repo: 'acme/Voxels-4B', as: 'whole' }))
  })

  it('adds a downloaded 3D model by its engine and folder; a part of one is not added', async () => {
    const calls = fakes()
    renderApp('/admin/models')
    const add = await screen.findAllByRole('button', { name: /Add as a/ })
    expect(add).toHaveLength(1)
    await userEvent.click(add[0]!)
    const dialog = await screen.findByRole('dialog', { name: 'Add a 3D model' })
    expect(within(dialog).getByLabelText('Name')).toHaveValue('Fine-Shapes')
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add' }))
    await waitFor(() => expect(calls.find((c) => c.method === 'POST')?.body).toMatchObject({ name: 'Fine-Shapes', engine: 'triposg', folder: 'studio/3d--acme--Fine-Shapes' }))
  })
})
