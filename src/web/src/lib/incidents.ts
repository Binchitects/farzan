// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { api } from './api'

/** An incident with its cause and fix, and a postmortem a person signs off. */
export interface Incident {
  id: string
  title: string
  severity: string
  status: string
  services: string
  symptoms: string
  cause: string
  fix: string
  timeline: string
  source: string
  sourceRef: string | null
  startedAt: string
  resolvedAt: string | null
  scope: 'person' | 'company'
  /** none, draft (waiting for the person), signed. */
  postmortemState: 'none' | 'draft' | 'signed'
  postmortem: string
  signedAt: string | null
  mine: boolean
  /** How near it is to the alert or ticket asked about (similar lookups only). */
  score?: number | null
}

export interface IncidentLog {
  keepsCompany: boolean
  severities: string[]
  statuses: string[]
  incidents: Incident[]
}

export type IncidentFields = Partial<Pick<Incident, 'title' | 'severity' | 'status' | 'services' | 'symptoms' | 'cause' | 'fix' | 'timeline' | 'sourceRef'>>

export const incidentsQuery = {
  queryKey: ['incident-memory'],
  queryFn: ({ signal }: { signal: AbortSignal }) => api<IncidentLog>('/api/incidents', { signal }),
}

export const logIncident = (fields: IncidentFields) => api<Incident>('/api/incidents', { body: fields })
export const changeIncident = (id: string, fields: IncidentFields) => api<Incident>(`/api/incidents/${id}`, { method: 'PUT', body: fields })
export const deleteIncident = (id: string) => api(`/api/incidents/${id}`, { method: 'DELETE' })
export const similarIncidents = (text: string, link: string) =>
  api<{ ticket: string | null; similar: Incident[] }>('/api/incidents/similar', { body: { text: text || undefined, link: link || undefined } })
export const draftPostmortem = (id: string) => api<Incident>(`/api/incidents/${id}/postmortem/draft`, { body: {} })
export const editPostmortem = (id: string, text: string) => api<Incident>(`/api/incidents/${id}/postmortem`, { method: 'PUT', body: { text } })
export const signPostmortem = (id: string) => api<Incident>(`/api/incidents/${id}/postmortem/sign`, { body: {} })
export const reopenPostmortem = (id: string) => api<Incident>(`/api/incidents/${id}/postmortem/reopen`, { body: {} })
export const shareIncident = (id: string, share: boolean) => api<Incident>(`/api/incidents/${id}/${share ? 'share' : 'unshare'}`, { body: {} })
