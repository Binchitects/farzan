// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import type { ComponentType } from 'react'
import { Navigate, type RouteObject } from 'react-router'
import { HomePage } from '@/pages/home'
import { NotFoundPage } from '@/pages/not-found'
import { RouteErrorPage } from '@/pages/route-error'
import { MovedPage, TabHub } from '@/pages/admin/hub'
import { codeTabs, movedPages, securityTabs } from './nav'
import { RequireAdmin } from './require-admin'
import { Shell } from './shell'

/**
 * A page's code, fetched when it is first opened. One retry, half a second
 * later, rides out a dropped connection (or a browser reloading its
 * certificates) before the page says it did not load.
 */
const lazy = (load: () => Promise<{ Component: ComponentType }>) => ({
  lazy: () => load().catch(() => new Promise<void>((r) => setTimeout(r, 500)).then(load)),
})

/** The old addresses under a parent route ('' the app's own, 'admin/' the admin area's), each sent to the page's new one. */
const moved = (parent: '' | 'admin/'): RouteObject[] =>
  movedPages
    .filter((m) => m.from.startsWith('/admin/') === (parent === 'admin/'))
    .map((m) => ({ path: `${m.from.slice(1 + parent.length)}/*`, element: <MovedPage />, handle: { moved: true } }))

export const routes: RouteObject[] = [
  { path: '/login', ...lazy(() => import('@/pages/login').then((m) => ({ Component: m.LoginPage }))), errorElement: <RouteErrorPage /> },
  // Code's IDE: the whole window, under its own bar (not the app's).
  {
    path: '/',
    element: <Shell />,
    errorElement: <RouteErrorPage />,
    children: [
      {
        errorElement: <RouteErrorPage />,
        children: [
          { index: true, element: <HomePage /> },
          { path: 'account', ...lazy(() => import('@/pages/account').then((m) => ({ Component: m.AccountPage }))) },
          // The browser extension hands a page or a selection over here (lib/handoff).
          { path: 'ask', ...lazy(() => import('@/pages/ask').then((m) => ({ Component: m.AskPage }))) },
          { path: 'design', ...lazy(() => import('@/pages/design').then((m) => ({ Component: m.DesignPage }))) },
          // The chat uses the whole window below the top bar.
          { path: 'chat', handle: { fullBleed: true }, ...lazy(() => import('@/pages/chat/chat-page').then((m) => ({ Component: m.ChatPage }))) },
          { path: 'chat/:id', handle: { fullBleed: true }, ...lazy(() => import('@/pages/chat/chat-page').then((m) => ({ Component: m.ChatPage }))) },
          { path: 'chat/assistants/:assistantId', handle: { fullBleed: true }, ...lazy(() => import('@/pages/chat/chat-page').then((m) => ({ Component: m.ChatPage }))) },
          { path: 'shared/:shareId', handle: { fullBleed: true }, ...lazy(() => import('@/pages/chat/shared-view').then((m) => ({ Component: m.SharedChatPage }))) },
          { path: 'projects', ...lazy(() => import('@/pages/projects/projects').then((m) => ({ Component: m.ProjectsPage }))) },
          // A scope's own admins (not admins of the app) change it here; the admin space's Scopes page is the same.
          { path: 'scopes', ...lazy(() => import('@/pages/admin/core-intel-scopes').then((m) => ({ Component: m.ScopesPage }))) },
          { path: 'scopes/:id', ...lazy(() => import('@/pages/admin/core-intel-scopes').then((m) => ({ Component: m.ScopesPage }))) },
          { path: 'projects/:id', ...lazy(() => import('@/pages/projects/project').then((m) => ({ Component: m.ProjectPage }))) },
          { path: 'assistants', ...lazy(() => import('@/pages/assistants').then((m) => ({ Component: m.AssistantsPage }))) },
          { path: 'skills', ...lazy(() => import('@/pages/skills').then((m) => ({ Component: m.SkillsPage }))) },
          { path: 'checklists', ...lazy(() => import('@/pages/checklists').then((m) => ({ Component: m.ChecklistsPage }))) },
          { path: 'memory', ...lazy(() => import('@/pages/memory').then((m) => ({ Component: m.MemoryPage }))) },
          { path: 'incidents', ...lazy(() => import('@/pages/incidents').then((m) => ({ Component: m.IncidentsPage }))) },
          { path: 'decisions', ...lazy(() => import('@/pages/decisions').then((m) => ({ Component: m.DecisionsPage }))) },
          { path: 'meetings', ...lazy(() => import('@/pages/meetings/meetings').then((m) => ({ Component: m.MeetingsPage }))) },
          { path: 'meetings/:id', ...lazy(() => import('@/pages/meetings/meeting').then((m) => ({ Component: m.MeetingPage }))) },
          { path: 'live', ...lazy(() => import('@/pages/live').then((m) => ({ Component: m.LivePage }))) },
          { path: 'lab', ...lazy(() => import('@/pages/lab').then((m) => ({ Component: m.LabPage }))) },
          { path: 'lab/:id', ...lazy(() => import('@/pages/lab').then((m) => ({ Component: m.LabNotebookPage }))) },
          { path: 'apps', ...lazy(() => import('@/pages/apps/apps').then((m) => ({ Component: m.AppsPage }))) },
          { path: 'p/:plugin/*', ...lazy(() => import('@/plugins/plugin-page').then((m) => ({ Component: m.PluginPage }))) },
          { path: 'apps/:id', ...lazy(() => import('@/pages/apps/apps').then((m) => ({ Component: m.AppPage }))) },
          { path: 'data', ...lazy(() => import('@/pages/data/data').then((m) => ({ Component: m.DataPage }))) },
          { path: 'wiki', ...lazy(() => import('@/pages/wiki').then((m) => ({ Component: m.WikiPage }))) },
          { path: 'wiki/documents/:id', ...lazy(() => import('@/pages/wiki').then((m) => ({ Component: m.WikiDocumentPage }))) },
          { path: 'wiki/code/:repo', ...lazy(() => import('@/pages/wiki').then((m) => ({ Component: m.WikiFilePage }))) },
          { path: 'data/boards', ...lazy(() => import('@/pages/data/boards').then((m) => ({ Component: m.BoardsPage }))) },
          { path: 'data/boards/:id', ...lazy(() => import('@/pages/data/boards').then((m) => ({ Component: m.BoardPage }))) },
          { path: 'decks', ...lazy(() => import('@/pages/decks/decks').then((m) => ({ Component: m.DecksPage }))) },
          { path: 'decks/:id', ...lazy(() => import('@/pages/decks/decks').then((m) => ({ Component: m.DeckPage }))) },
          { path: 'media', ...lazy(() => import('@/pages/media/media').then((m) => ({ Component: m.MediaPage }))) },
          { path: 'media/gallery', ...lazy(() => import('@/pages/media/media').then((m) => ({ Component: m.GalleryPage }))) },
          { path: 'media/:module', ...lazy(() => import('@/pages/media/media').then((m) => ({ Component: m.MediaModulePage }))) },
          { path: 'media/graphs', ...lazy(() => import('@/pages/media/graph').then((m) => ({ Component: m.GraphsPage }))) },
          { path: 'media/graphs/:id', handle: { fullBleed: true }, ...lazy(() => import('@/pages/media/graph').then((m) => ({ Component: m.GraphPage }))) },
          { path: 'studio', ...lazy(() => import('@/pages/studio/studio').then((m) => ({ Component: m.StudioPage }))) },
          { path: 'studio/:id', ...lazy(() => import('@/pages/studio/workflow').then((m) => ({ Component: m.WorkflowPage }))) },
          { path: 'rooms/join/:token', ...lazy(() => import('@/pages/room-join').then((m) => ({ Component: m.RoomJoinPage }))) },
          { path: 'plans/:id', ...lazy(() => import('@/pages/plans').then((m) => ({ Component: m.PlanPage }))) },
          { path: 'code', ...lazy(() => import('@/pages/code/code').then((m) => ({ Component: m.CodePage }))) },
          { path: 'code/reviews/:id', ...lazy(() => import('@/pages/code/review').then((m) => ({ Component: m.ReviewPage }))) },
          { path: 'code/reviews/batches/:id', ...lazy(() => import('@/pages/code/review-batch').then((m) => ({ Component: m.ReviewBatchPage }))) },
          { path: 'code-review', ...lazy(() => import('@/pages/code-review/code-review').then((m) => ({ Component: m.CodeReviewPage }))) },
          { path: 'code-review/tasks/new', ...lazy(() => import('@/pages/code-review/wizard').then((m) => ({ Component: m.NewReviewTaskPage }))) },
          { path: 'code-review/tasks/:id/edit', ...lazy(() => import('@/pages/code-review/wizard').then((m) => ({ Component: m.EditReviewTaskPage }))) },
          { path: 'code-review/results/:from', ...lazy(() => import('@/pages/code-review/results').then((m) => ({ Component: m.LooseResultsPage }))) },
          { path: 'code-review/tasks/:id', ...lazy(() => import('@/pages/code-review/task').then((m) => ({ Component: m.ReviewTaskPage }))) },
          { path: 'code-review/runs/:id', ...lazy(() => import('@/pages/code-review/runs').then((m) => ({ Component: m.ReviewRunPage }))) },
          // Without an id these have no page of their own: an old address, or one cut short.
          ...['scans', 'runs', 'tasks', 'results'].map((x): RouteObject => ({ path: `code-review/${x}`, element: <Navigate to="/code-review" replace />, handle: { moved: true } })),
          { path: 'code-review/scans/:id', ...lazy(() => import('@/pages/code/security').then((m) => ({ Component: m.SecurityScanPage }))) },
          ...moved(''),
          { path: 'code/business/:id', ...lazy(() => import('@/pages/code/business').then((m) => ({ Component: m.BusinessPage }))) },
          { path: 'code/fixes', ...lazy(() => import('@/pages/code/fixes').then((m) => ({ Component: m.FixesPage }))) },
          { path: 'code/fixes/:id', ...lazy(() => import('@/pages/code/fixes').then((m) => ({ Component: m.FixPage }))) },
          { path: 'usage', ...lazy(() => import('@/pages/usage').then((m) => ({ Component: m.UsagePage }))) },
          { path: 'leaderboard', ...lazy(() => import('@/pages/leaderboard').then((m) => ({ Component: m.LeaderboardPage }))) },
          { path: 'setup', ...lazy(() => import('@/pages/setup').then((m) => ({ Component: m.ConnectPage }))) },
          { path: 'help/*', ...lazy(() => import('@/pages/help').then((m) => ({ Component: m.ManualPage }))) },
          {
            path: 'admin',
            element: <RequireAdmin />,
            children: [
              { index: true, ...lazy(() => import('@/pages/admin/overview').then((m) => ({ Component: m.OverviewPage }))) },
              { path: 'people', ...lazy(() => import('@/pages/admin/people').then((m) => ({ Component: m.PeoplePage }))) },
              { path: 'logged-on', ...lazy(() => import('@/pages/admin/logged-on').then((m) => ({ Component: m.LoggedOnPage }))) },
              { path: 'people/:id', ...lazy(() => import('@/pages/admin/person').then((m) => ({ Component: m.PersonPage }))) },
              { path: 'access', ...lazy(() => import('@/pages/admin/access').then((m) => ({ Component: m.AccessPage }))) },
              { path: 'safeguards', ...lazy(() => import('@/pages/admin/safeguards').then((m) => ({ Component: m.SafeguardsPage }))) },
              { path: 'groups', ...lazy(() => import('@/pages/admin/groups').then((m) => ({ Component: m.GroupsPage }))) },
              { path: 'groups/:id', ...lazy(() => import('@/pages/admin/group').then((m) => ({ Component: m.GroupPage }))) },
              { path: 'tools', ...lazy(() => import('@/pages/admin/tools').then((m) => ({ Component: m.ToolsPage }))) },
              { path: 'plugins', ...lazy(() => import('@/pages/admin/plugins').then((m) => ({ Component: m.PluginsPage }))) },
              { path: 'knowledge', ...lazy(() => import('@/pages/admin/knowledge').then((m) => ({ Component: m.KnowledgePage }))) },
              { path: 'knowledge/gaps', ...lazy(() => import('@/pages/admin/knowledge-gaps').then((m) => ({ Component: m.KnowledgeGapsPage }))) },
              { path: 'data-sources', ...lazy(() => import('@/pages/admin/data-sources').then((m) => ({ Component: m.DataSourcesPage }))) },
              { path: 'storage', ...lazy(() => import('@/pages/admin/storage').then((m) => ({ Component: m.StoragePage }))) },
              { path: 'sign-in', ...lazy(() => import('@/pages/admin/sign-in').then((m) => ({ Component: m.SignInPage }))) },
              { path: 'models', ...lazy(() => import('@/pages/admin/models').then((m) => ({ Component: m.ModelsPage }))) },
              { path: 'scorecard', ...lazy(() => import('@/pages/admin/scorecard').then((m) => ({ Component: m.ScorecardPage }))) },
              { path: 'code-arena', ...lazy(() => import('@/pages/admin/code-arena').then((m) => ({ Component: m.CodeArenaPage }))) },
              { path: 'benchmarks', ...lazy(() => import('@/pages/admin/benchmarks').then((m) => ({ Component: m.BenchmarksPage }))) },
              { path: 'pipelines', ...lazy(() => import('@/pages/admin/pipelines').then((m) => ({ Component: m.PipelinesPage }))) },
              { path: 'feeds', ...lazy(() => import('@/pages/admin/feeds').then((m) => ({ Component: m.FeedsPage }))) },
              { path: 'pipelines/:id', ...lazy(() => import('@/pages/admin/pipeline').then((m) => ({ Component: m.PipelinePage }))) },
              { path: 'settings', ...lazy(() => import('@/pages/admin/settings').then((m) => ({ Component: m.SettingsPage }))) },
              { path: 'audit', ...lazy(() => import('@/pages/admin/audit').then((m) => ({ Component: m.AuditPage }))) },
              {
                path: 'security',
                element: <TabHub label="Security" tabs={securityTabs} />,
                children: [
                  { path: 'overview', ...lazy(() => import('@/pages/admin/security-posture').then((m) => ({ Component: m.SecurityOverviewPage }))) },
                  { path: 'scanners', ...lazy(() => import('@/pages/admin/security-posture').then((m) => ({ Component: m.SecurityScannersPage }))) },
                  { path: 'review', ...lazy(() => import('@/pages/admin/security-posture').then((m) => ({ Component: m.SecurityReviewPage }))) },
                  { path: 'exports', ...lazy(() => import('@/pages/admin/security-exports').then((m) => ({ Component: m.SecurityExportsPage }))) },
                  { path: 'network', ...lazy(() => import('@/pages/admin/security-network').then((m) => ({ Component: m.SecurityNetworkPage }))) },
                  { path: 'code', ...lazy(() => import('@/pages/admin/security').then((m) => ({ Component: m.SecurityPage }))) },
                  { path: 'grc', ...lazy(() => import('@/pages/admin/compliance').then((m) => ({ Component: m.CompliancePage }))) },
                  { path: 'grc/incidents/:id', ...lazy(() => import('@/pages/admin/incidents').then((m) => ({ Component: m.IncidentPage }))) },
                  { path: 'grc/reviews/:id', ...lazy(() => import('@/pages/admin/access-review').then((m) => ({ Component: m.AccessReviewPage }))) },
                  { path: '*', element: null },
                ],
              },
              {
                path: 'code',
                element: <TabHub label="Code" tabs={codeTabs} />,
                children: [
                  { path: 'indexing', ...lazy(() => import('@/pages/admin/core-intel').then((m) => ({ Component: m.IndexingPage }))) },
                  { path: 'explore', ...lazy(() => import('@/pages/admin/core-intel-explore').then((m) => ({ Component: m.ExplorePage }))) },
                          { path: '*', element: null },
                ],
              },
              ...moved('admin/'),
              { path: 'quality', ...lazy(() => import('@/pages/admin/quality').then((m) => ({ Component: m.QualityPage }))) },
              { path: 'packs', ...lazy(() => import('@/pages/admin/core-intel-packs').then((m) => ({ Component: m.PacksPage }))) },
              { path: 'scopes', ...lazy(() => import('@/pages/admin/core-intel-scopes').then((m) => ({ Component: m.ScopesPage }))) },
              { path: 'scopes/:id', ...lazy(() => import('@/pages/admin/core-intel-scopes').then((m) => ({ Component: m.ScopesPage }))) },
              { path: 'monitoring', ...lazy(() => import('@/pages/admin/monitoring').then((m) => ({ Component: m.MonitoringPage }))) },
              { path: 'line', ...lazy(() => import('@/pages/admin/line').then((m) => ({ Component: m.LinePage }))) },
              { path: 'accounting', ...lazy(() => import('@/pages/admin/accounting').then((m) => ({ Component: m.AccountingPage }))) },
              { path: 'memory', ...lazy(() => import('@/pages/admin/company-memory').then((m) => ({ Component: m.CompanyMemoryPage }))) },
              { path: 'feedback', ...lazy(() => import('@/pages/admin/feedback').then((m) => ({ Component: m.FeedbackPage }))) },
              { path: 'broadcasts', ...lazy(() => import('@/pages/admin/broadcasts').then((m) => ({ Component: m.BroadcastsPage }))) },
              { path: 'requests', ...lazy(() => import('@/pages/admin/requests').then((m) => ({ Component: m.RequestLogPage }))) },
              { path: 'dashboards', ...lazy(() => import('@/pages/admin/dashboards').then((m) => ({ Component: m.DashboardsPage }))) },
              { path: 'dashboards/:uid', ...lazy(() => import('@/pages/admin/dashboards').then((m) => ({ Component: m.DashboardPage }))) },
              { path: 'logs', ...lazy(() => import('@/pages/admin/logs').then((m) => ({ Component: m.LogsPage }))) },
              { path: 'alerts', ...lazy(() => import('@/pages/admin/alerts').then((m) => ({ Component: m.AlertsPage }))) },
              { path: 'traces', ...lazy(() => import('@/pages/admin/traces').then((m) => ({ Component: m.TracesPage }))) },
              { path: '*', element: <NotFoundPage /> },
            ],
          },
          { path: '*', element: <NotFoundPage /> },
        ],
      },
    ],
  },
]
