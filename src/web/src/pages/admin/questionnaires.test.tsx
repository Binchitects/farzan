// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it } from 'vitest'
import { admin, fakeApi, renderApp } from '@/test/utils'
import type { QuestionItem, QuestionnaireView } from './questionnaires'

const view = (over: Partial<QuestionnaireView> = {}): QuestionnaireView => ({
  id: 'q1', title: 'Acme CAIQ', fileName: 'acme.xlsx', kind: 'caiq', createdBy: 'admin', createdAt: '2026-12-01T10:00:00Z', questions: 2, approved: 0, suggested: 1, uncovered: 1, pending: 0,
  drafting: false, sheets: [], ...over,
})
const item = (over: Partial<QuestionItem>): QuestionItem => ({
  id: 'i1', sheet: 'Q', row: 1, ref: 'A-1', question: 'Do you use MFA?', state: 'suggested', answer: 'We meet this through IAM-03.', covered: 'yes', answeredBy: 'model', approvedBy: null, approvedAt: null,
  evidence: [{ id: 'control:IAM-03', title: 'IAM-03 Two-factor sign-in', kind: 'control', link: null, docs: ['security.md#two-factor'] }], ...over,
})

describe('the questionnaire workbench', () => {
  it('shows a drafted answer with its evidence, leaves an uncovered one empty, and approves one answer', async () => {
    let items = [item({}), item({ id: 'i2', ref: 'A-2', question: 'Catering?', state: 'uncovered', answer: '', covered: 'no', answeredBy: '', evidence: [] })]
    const calls = fakeApi(admin, {
      'GET /api/admin/compliance': () => ({ json: { checks: [], controls: [], frameworks: {}, retention: null } }),
      'GET /api/admin/compliance/questionnaires': () => ({ json: { questionnaires: [view()] } }),
      'GET /api/admin/compliance/questionnaires/q1': () => ({ json: { questionnaire: view(), items } }),
      'POST /api/admin/compliance/questionnaires/q1/approve': () => {
        items = items.map((i) => (i.id === 'i1' ? { ...i, state: 'approved', approvedBy: 'admin' } : i))
        return { json: { approved: 1 } }
      },
    })
    renderApp('/admin/security/grc?tab=questionnaires')
    await userEvent.click(await screen.findByRole('button', { name: 'Open Acme CAIQ' }))
    const mfa = await screen.findByRole('listitem', { name: 'Question A-1' })
    expect(within(mfa).getByRole('textbox', { name: 'Answer to A-1' })).toHaveValue('We meet this through IAM-03.')
    expect(within(mfa).getByText('IAM-03 Two-factor sign-in')).toBeInTheDocument()
    const catering = screen.getByRole('listitem', { name: 'Question A-2' })
    expect(within(catering).getByRole('textbox', { name: 'Answer to A-2' })).toHaveValue('')
    expect(within(catering).getByText(/Nothing covers it/)).toBeInTheDocument()
    // An empty answer cannot be approved.
    expect(within(catering).queryByRole('button', { name: /Approve the answer/ })).not.toBeInTheDocument()

    await userEvent.click(within(mfa).getByRole('button', { name: 'Approve the answer to A-1' }))
    await waitFor(() => expect(calls.find((c) => c.path === '/api/admin/compliance/questionnaires/q1/approve')?.body).toEqual({ items: ['i1'] }))
    expect(await screen.findByRole('button', { name: 'Take back the approval of A-1' })).toBeInTheDocument()
  })
})
