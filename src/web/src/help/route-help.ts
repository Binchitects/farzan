// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { matchPath } from 'react-router'
import { topics, type HelpPart, type HelpTopic, type TopicId } from './topics'

/**
 * Every route of app/routes.tsx, by its whole path, and the help for it. A route with
 * no help here fails route-help.test.ts: a new page adds its line here and its topic.
 */
export const routeHelp: Record<string, TopicId> = {
  '/login': 'login',
  '/': 'home',
  '/account': 'account',
  '/ask': 'ask',
  '/design': 'design',
  '/chat': 'chat',
  '/chat/:id': 'chat',
  '/chat/assistants/:assistantId': 'assistant',
  '/shared/:shareId': 'shared',
  '/assistants': 'assistants',
  '/skills': 'skills',
  '/memory': 'memory',
  '/decisions': 'decisions',
  '/incidents': 'incidents',
  '/meetings': 'meetings',
  '/meetings/:id': 'meeting',
  '/checklists': 'checklists',
  '/plans/:id': 'plan',
  '/lab': 'lab',
  '/lab/:id': 'lab-notebook',
  '/apps': 'apps',
  '/apps/:id': 'app-page',
  '/p/:plugin/*': 'plugin-page',
  '/data': 'data',
  '/wiki': 'wiki',
  '/wiki/documents/:id': 'wiki',
  '/wiki/code/:repo': 'wiki',
  '/data/boards': 'boards',
  '/data/boards/:id': 'board',
  '/decks': 'decks',
  '/decks/:id': 'deck',
  '/media': 'media',
  '/media/gallery': 'media',
  '/media/:module': 'media',
  '/media/graphs': 'media',
  '/media/graphs/:id': 'media',
  '/studio': 'studio',
  '/studio/:id': 'workflow',
  '/rooms/join/:token': 'room-join',
  '/code': 'code',
  '/code/reviews/:id': 'review',
  '/code/reviews/batches/:id': 'review-batch',
  '/code-review': 'code-review',
  '/code-review/tasks/new': 'code-review-task',
  '/code-review/tasks/:id': 'code-review-task',
  '/code-review/tasks/:id/edit': 'code-review-task',
  '/code-review/results/:from': 'code-review-results',
  '/code-review/runs/:id': 'code-review-run',
  '/code-review/scans/:id': 'security-review',
  '/code/business/:id': 'business',
  '/code/fixes': 'fixes',
  '/code/fixes/:id': 'fix',
  '/projects': 'projects',
  '/projects/:id': 'project',
  '/usage': 'usage',
  '/live': 'live',
  '/leaderboard': 'leaderboard',
  '/setup': 'setup',
  '/help/*': 'manual',
  '/admin': 'overview',
  '/admin/people': 'people',
  '/admin/logged-on': 'logged-on',
  '/admin/people/:id': 'person',
  '/admin/access': 'access',
  '/admin/safeguards': 'safeguards',
  '/admin/groups': 'groups',
  '/admin/groups/:id': 'group',
  '/admin/tools': 'tools',
  '/admin/plugins': 'plugins',
  '/admin/knowledge': 'knowledge',
  '/admin/knowledge/gaps': 'knowledge',
  '/admin/data-sources': 'data-sources',
  '/admin/storage': 'storage',
  '/admin/sign-in': 'sign-in',
  '/admin/models': 'models',
  '/admin/benchmarks': 'benchmarks',
  '/admin/feeds': 'pipelines',
  '/admin/pipelines': 'pipelines',
  '/admin/pipelines/:id': 'pipelines',
  '/admin/code-arena': 'code-arena-releases',
  '/admin/scorecard': 'scorecard',
  '/admin/settings': 'settings',
  '/admin/audit': 'audit',
  '/admin/security/grc': 'compliance',
  '/admin/security/grc/reviews/:id': 'access-review',
  '/admin/security/grc/incidents/:id': 'incident',
  '/admin/security/overview': 'security-overview',
  '/admin/security/scanners': 'security-scanners',
  '/admin/security/review': 'configuration-review',
  '/admin/security/network': 'security-network',
  '/admin/security/exports': 'security-exports',
  '/admin/security/code': 'admin-security',
  '/admin/line': 'line',
  '/admin/accounting': 'accounting',
  '/admin/memory': 'company-memory',
  '/admin/feedback': 'feedback',
  '/admin/broadcasts': 'broadcasts',
  '/admin/requests': 'requests',
  '/admin/quality': 'quality',
  '/admin/code/indexing': 'indexing',
  '/admin/packs': 'packs',
  '/admin/scopes': 'scopes',
  '/admin/scopes/:id': 'scopes',
  '/scopes': 'scopes',
  '/scopes/:id': 'scopes',
  '/admin/code/explore': 'explore',
  '/admin/monitoring': 'monitoring',
  '/admin/dashboards': 'dashboards',
  '/admin/dashboards/:uid': 'dashboard',
  '/admin/logs': 'logs',
  '/admin/alerts': 'alerts',
  '/admin/traces': 'traces',
}

/** How specific a route is: its fixed segments count most, then all of them. */
function rank(pattern: string): number {
  const segments = pattern.split('/').filter(Boolean)
  return segments.filter((s) => !s.startsWith(':') && s !== '*').length * 100 + segments.length
}

export interface FoundHelp {
  id: TopicId
  topic: HelpTopic
  /** The part of the page the address points at (a Settings group, a dashboard), when it has its own help. */
  section: (HelpPart & { id: string }) | null
}

/**
 * The help for an address: the most specific route that matches it. An admin page's help is
 * for admins; anyone else, and an address no route knows, gets the help around every page.
 */
export function helpFor(pathname: string, hash: string, isAdmin: boolean): FoundHelp {
  const pattern = Object.keys(routeHelp)
    .filter((p) => matchPath(p, pathname))
    .sort((a, b) => rank(b) - rank(a))[0]
  let id: TopicId = pattern ? routeHelp[pattern] : 'app'
  if ((topics[id] as HelpTopic).admin && !isAdmin) id = 'app'
  const topic: HelpTopic = topics[id]
  let anchor = hash.replace(/^#/, '')
  try {
    anchor = decodeURIComponent(anchor)
  } catch {
    // a malformed address: its anchor as written
  }
  const last = pathname.split('/').filter(Boolean).pop() ?? ''
  const key = [anchor, last].find((k) => k && topic.sections && Object.hasOwn(topic.sections, k))
  return { id, topic, section: key ? { ...topic.sections![key], id: key } : null }
}
