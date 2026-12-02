// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { render, screen } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { Providers } from '@/app/providers'
import { admin, fakeApi } from '@/test/utils'
import { AiNotice } from './ai-notice'

describe('the notice under answers', () => {
  it('says the words an admin chose', async () => {
    fakeApi(admin, { 'GET /api/info': () => ({ json: { name: 'Arena', version: '1', aiNotice: 'Models err. Check what matters.' } }) })
    render(<Providers><AiNotice /></Providers>)
    expect(await screen.findByText('Models err. Check what matters.')).toBeInTheDocument()
  })

  it('says the default until the server has', () => {
    fakeApi(admin, { 'GET /api/info': () => ({ hang: true }) })
    render(<Providers><AiNotice /></Providers>)
    expect(screen.getByText('AI can make mistakes. Double-check answers.')).toBeInTheDocument()
  })
})
