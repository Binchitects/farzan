// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { Activity, AppWindow, AudioLines, BadgeCheck, BarChart, BarChart3, Blocks, BookOpenText, Bot, Boxes, Brain, Calculator, Database, FileCode, FileSearch, FlaskConical, FolderKanban, Gauge, Gavel, GitPullRequest, Globe, HardDrive, Home, KeyRound, LayoutDashboard, Library, LineChart, ListChecks, ListOrdered, ListTodo, Logs, Megaphone, MessageSquare, MessageSquareHeart, Package, Palette, Plug, Presentation, Radio, ScanSearch, ScrollText, Settings, Shield, ShieldAlert, ShieldCheck, Siren, Sparkles, SquareSlash, Telescope, ThumbsUp, Timer, Trophy, UserCheck, Users, UsersRound, Workflow, Wrench, type LucideIcon, SquareTerminal } from 'lucide-react'
import { coreIntelName } from '@/lib/brand'

export interface NavItem {
  title: string
  path: string
  icon: LucideIcon
  /** Words the command palette also matches. */
  keywords?: string[]
  /** In an admin section: the permission that shows it (an Owner holds every one). */
  permission?: string
  /** ... or any of these. */
  anyOf?: string[]
  /** The feature it is part of (deploy/features): left out while that feature is off. */
  feature?: string
  /** The feature permissions it needs, any of them (Admin → Access): left out for a person who holds none. */
  may?: string[]
  /** A page made of tabs: shown while any tab is (each tab keeps its own permission and feature). */
  tabs?: NavItem[]
}

export interface NavSection {
  title: string
  /** The sidebar's tab it is under: the tools and chats, the dashboards, or the administration. */
  space: Space
  adminOnly?: boolean
  /** Shown folded (its title a button) until opened; open while the current page is in it. */
  fold?: boolean
  items: NavItem[]
}

/** The sidebar's three tabs, each a sidebar of its own: what people use, what is happening, how it is run. */
export type Space = 'work' | 'monitor' | 'admin'
export const spaces: { id: Space; title: string; icon: LucideIcon }[] = [
  { id: 'work', title: 'Workspace', icon: Sparkles },
  { id: 'monitor', title: 'Monitoring', icon: Gauge },
  { id: 'admin', title: 'Admin', icon: Shield },
]
export const spaceTitle = (id: Space) => spaces.find((s) => s.id === id)!.title

/** Admin → Security's tabs, each with its own gate: the entry shows while any of them does. */
export const securityTabs: NavItem[] = [
  { title: 'Overview', path: '/admin/security/overview', icon: Shield, permission: 'security.read' },
  { title: 'Scanners and policies', path: '/admin/security/scanners', icon: ShieldAlert, keywords: ['prompt scanning', 'skill scanning', 'skillspector', 'tool poisoning', 'injection', 'packs'], permission: 'security.read' },
  { title: 'Configuration review', path: '/admin/security/review', icon: BadgeCheck, keywords: ['configuration', 'hardening', 'posture', 'misconfiguration'], permission: 'security.read' },
  { title: 'Exports', path: '/admin/security/exports', icon: FileSearch, keywords: ['leak', 'watermark', 'label', 'drm', 'who exported', 'trace', 'classification'], permission: 'security.read' },
  { title: 'Network', path: '/admin/security/network', icon: Globe, keywords: ['ip', 'addresses', 'blocked', 'unblock', 'ban', 'allow list', 'firewall', 'admins', 'owners', 'api keys'], permission: 'security.read' },
  { title: 'Code findings', path: '/admin/security/code', icon: ScanSearch, permission: 'reviews.admin', feature: 'code-studio' },
  { title: 'GRC', path: '/admin/security/grc', icon: BadgeCheck, permission: 'compliance.read' },
]

/** Admin → Core Intel → Code's tabs. */
export const codeTabs: NavItem[] = [
  { title: 'Indexing', path: '/admin/code/indexing', icon: Database, permission: 'core-intel.manage', feature: 'core-intel' },
  { title: 'Explore', path: '/admin/code/explore', icon: Telescope, permission: 'core-intel.explore', feature: 'core-intel' },
]

/** Each tab's groups, the most used first. */
export const navigation: NavSection[] = [
  {
    title: 'Start',
    space: 'work',
    items: [
      { title: 'Home', path: '/', icon: Home },
      { title: 'Chat', path: '/chat', icon: MessageSquare, keywords: ['conversation', 'ask', 'model', 'core-intel'], may: ['feature.chat'] },
      { title: 'Assistants', path: '/assistants', icon: Bot, keywords: ['gpts', 'gems', 'projects', 'instructions', 'knowledge', 'shared', 'team'] },
      { title: 'Projects', path: '/projects', icon: FolderKanban, keywords: ['project', 'team', 'accounting', 'budget', 'progress', 'goals', 'milestones', 'tasks', 'report', 'export', 'pdf', 'excel', 'global', 'plan', 'plans', 'board', 'kanban', 'steps'] },
    ],
  },
  {
    title: 'Find',
    space: 'work',
    items: [
      { title: 'Wiki', path: '/wiki', icon: BookOpenText, keywords: ['search', 'knowledge', 'documents', 'docs', 'handbook', 'code', 'files', 'tables', 'find', 'browse'], may: ['feature.wiki'] },
      { title: 'Data', path: '/data', icon: BarChart, keywords: ['ask your data', 'sql', 'database', 'query', 'chart', 'dashboard', 'board', 'report', 'analytics', 'bi'], feature: 'data', may: ['feature.data'] },
      { title: 'Incidents', path: '/incidents', icon: Siren, keywords: ['incident', 'postmortem', 'post-mortem', 'outage', 'alert', 'similar incident', 'root cause', 'runbook', 'sev1'], may: ['feature.wiki'] },
      { title: 'Decisions', path: '/decisions', icon: Gavel, keywords: ['decision log', 'decided', 'adr', 'rfc', 'why', 'reason', 'meeting decisions', 'record'], may: ['feature.memory'] },
      { title: 'Memory', path: '/memory', icon: Brain, keywords: ['remember', 'memories', 'recall', 'preferences', 'facts', 'decisions', 'lessons', 'pinned', 'context', 'what it knows about me'], may: ['feature.memory'] },
    ],
  },
  {
    title: 'Make',
    space: 'work',
    items: [
      { title: 'Media', path: '/media', icon: Palette, keywords: ['media studio', 'pictures', 'images', 'photo', 'edit', 'inpaint', 'paint', 'variations', 'upscale', 'enlarge', 'animate', 'video', 'clip', 'midjourney', 'photoshop'], feature: 'media', may: ['feature.pictures'] },
      { title: 'Decks', path: '/decks', icon: Presentation, keywords: ['slides', 'presentation', 'powerpoint', 'pptx', 'pdf', 'deck', 'keynote', 'template'], feature: 'decks', may: ['feature.decks'] },
      { title: 'Meetings', path: '/meetings', icon: AudioLines, keywords: ['meeting', 'record', 'recording', 'transcript', 'minutes', 'notes', 'action items', 'decisions', 'who said', 'speakers', 'otter', 'fireflies', 'call'], feature: 'meetings', may: ['feature.meetings'] },
      { title: 'Apps', path: '/apps', icon: AppWindow, keywords: ['app', 'apps', 'tool', 'publish', 'page', 'component', 'gallery', 'remix'], feature: 'apps' },
      { title: 'Automations', path: '/studio', icon: Workflow, keywords: ['agent studio', 'studio', 'workflow', 'automation', 'agent', 'zapier', 'n8n', 'flow', 'trigger', 'approval', 'webhook', 'form', 'scheduled tasks', 'tasks', 'schedule', 'cron', 'daily', 'weekly', 'report', 'digest', 'email', 'slack'], feature: 'agents', may: ['feature.studio'] },
    ],
  },
  {
    title: 'Code',
    space: 'work',
    items: [
      { title: 'Code', path: '/code', icon: GitPullRequest, keywords: ['code studio', 'review', 'merge request', 'mr', 'gitlab', 'diff', 'code assistant', 'branch', 'core-intel', 'security', 'vulnerability', 'cwe', 'owasp'], feature: 'code-studio', may: ['code.read', 'review.run'] },
      { title: 'Code review', path: '/code-review', icon: ShieldCheck, keywords: ['security review', 'security', 'vulnerabilities', 'sast', 'cwe', 'injection', 'secrets', 'dependencies', 'cve', 'scanners', 'several repositories', 'cross-repo', 'audit', 'pentest'], feature: 'code-studio', may: ['review.run', 'code.read'] },
    ],
  },
  {
    title: 'More',
    space: 'work',
    /** Folded away until opened: the pages used now and then. */
    fold: true,
    items: [
      { title: 'Skills', path: '/skills', icon: SquareSlash, keywords: ['slash commands', 'prompts', 'prompt library', 'templates', 'snippets', 'instructions', 'parameters'] },
      { title: 'Checklists', path: '/checklists', icon: ListTodo, keywords: ['checklist', 'definition of done', 'steps', 'review', 'before merge', 'tick', 'todo'] },
      { title: 'Live', path: '/live', icon: Radio, keywords: ['live', 'stream', 'watch', 'tail', 'log', 'camera', 'microphone', 'real time', 'monitor', 'screen'] },
      { title: 'Science lab', path: '/lab', icon: FlaskConical, keywords: ['science', 'lab', 'mathematics', 'math', 'physics', 'chemistry', 'statistics', 'proof', 'sympy', 'units', 'notebook', 'wolfram'], feature: 'lab', may: ['feature.lab'] },
      { title: 'Connect your tools', path: '/setup', icon: Plug, keywords: ['api key', 'token', 'claude code', 'qwen code', 'opencode', 'continue', 'mcp', 'harness', 'sdk', 'certificate'], may: ['feature.api_keys'] },
      { title: 'Usage & cost', path: '/usage', icon: BarChart3, keywords: ['tokens', 'spend', 'credit', 'budget'] },
      { title: 'Leaderboard', path: '/leaderboard', icon: Trophy, keywords: ['arena', 'compare', 'models', 'elo', 'vote', 'ranking'] },
    ],
  },
  {
    title: 'Live',
    space: 'monitor',
    adminOnly: true,
    items: [
      { title: 'Overview', path: '/admin', icon: LayoutDashboard, keywords: ['status', 'health', 'services'], permission: 'monitoring.read' },
      { title: 'Dashboards', path: '/admin/dashboards', icon: LineChart, keywords: ['gpu', 'performance', 'metrics', 'charts', 'hardware', 'system', 'users'], anyOf: ['usage.read', 'monitoring.read', 'hardware.read'], feature: 'monitoring' },
      { title: 'Line', path: '/admin/line', icon: ListOrdered, keywords: ['queue', 'waiting', 'busy', 'running', 'who waits', 'at once', 'remove', 'kick out', 'stop a request'], permission: 'usage.read' },
      { title: 'Monitoring', path: '/admin/monitoring', icon: Activity, keywords: ['prometheus', 'probes', 'health', 'services'], permission: 'monitoring.read' },
      { title: 'Alerts', path: '/admin/alerts', icon: Siren, keywords: ['alertmanager', 'firing', 'rules', 'incidents'], permission: 'monitoring.read' },
    ],
  },
  {
    title: 'Investigate',
    space: 'monitor',
    adminOnly: true,
    items: [
      { title: 'Logs', path: '/admin/logs', icon: Logs, keywords: ['loki', 'errors', 'containers', 'tail'], permission: 'logs.read', feature: 'monitoring' },
      { title: 'Traces', path: '/admin/traces', icon: Timer, keywords: ['slow', 'answers', 'latency', 'timeline', 'sub-agents', 'speed', 'tokens'], permission: 'traces.read' },
      { title: 'Quality', path: '/admin/quality', icon: ThumbsUp, keywords: ['feedback', 'thumbs', 'ratings', 'arena', 'leaderboard', 'answers'], permission: 'monitoring.read' },
    ],
  },
  {
    title: 'Cost',
    space: 'monitor',
    adminOnly: true,
    items: [
      { title: 'Accounting', path: '/admin/accounting', icon: Calculator, keywords: ['accountant', 'finance', 'cost', 'power', 'electricity', 'kwh', 'hardware', 'depreciation', 'chargeback', 'cost centre', 'budget', 'report'], permission: 'billing.read' },
    ],
  },
  {
    title: 'Organization',
    space: 'admin',
    adminOnly: true,
    items: [
      { title: 'Scorecard', path: '/admin/scorecard', icon: Gauge, keywords: ['kpi', 'kpis', 'metrics', 'score', 'adoption', 'report', 'on track', 'objectives', 'dashboard', 'skills'], permission: 'scorecard.read' },
      { title: 'People', path: '/admin/people', icon: Users, keywords: ['users', 'accounts', 'credit', 'keys'], permission: 'people.read' },
      { title: 'Logged-on users', path: '/admin/logged-on', icon: UserCheck, keywords: ['sessions', 'online', 'who is signed in', 'active', 'sign out', 'devices'], permission: 'people.read' },
      { title: 'Groups', path: '/admin/groups', icon: UsersRound, keywords: ['teams', 'access', 'directory groups', 'permissions'], permission: 'people.read' },
      { title: 'Access', path: '/admin/access', icon: ShieldCheck, keywords: ['roles', 'permissions', 'rules', 'who may', 'deny', 'allow', 'check'], permission: 'access.read' },
      { title: 'Sign-in', path: '/admin/sign-in', icon: KeyRound, keywords: ['ldap', 'directory', 'active directory', '2fa'], permission: 'settings.read' },
      { title: 'Company memory', path: '/admin/memory', icon: Brain, keywords: ['memory', 'shared', 'approve', 'proposals', 'compact', 'merge', 'agents', 'skills'], anyOf: ['company-memory.review', 'company-memory.manage', 'knowledge.manage', 'sharing.skills'] },
      { title: 'Broadcasts', path: '/admin/broadcasts', icon: Megaphone, keywords: ['announce', 'announcement', 'message everyone', 'banner', 'maintenance', 'notice'], permission: 'broadcasts.send' },
      { title: 'Feedback', path: '/admin/feedback', icon: MessageSquareHeart, keywords: ['ideas', 'problems', 'praise', 'send feedback', 'suggestions', 'bugs'], permission: 'feedback.manage' },
    ],
  },
  {
    title: 'Infrastructure',
    space: 'admin',
    adminOnly: true,
    items: [
      { title: 'Models', path: '/admin/models', icon: Boxes, keywords: ['switch', 'load', 'llama', 'library', 'gguf', 'permissions'], permission: 'models.read' },
      { title: 'Benchmarks', path: '/admin/benchmarks', icon: ListChecks, keywords: ['evaluate', 'evaluation', 'test models', 'compare models', 'score', 'guardrails', 'accuracy'], permission: 'models.manage' },
      { title: 'Feeds', path: '/admin/feeds', icon: Radio, keywords: ['data stream', 'siem', 'syslog', 'logs', 'push', 'sources', 'events'], permission: 'tools.manage' },
      { title: 'Pipelines', path: '/admin/pipelines', icon: Workflow, keywords: ['logs', 'stream', 'audit logs', 'forensics', 'triage', 'events', 'alerts', 'siem', 'decisions'], permission: 'tools.manage' },
      { title: 'Tools', path: '/admin/tools', icon: Wrench, keywords: ['mcp', 'core-intel', 'image generation', 'calculator', 'permissions', 'openapi', 'api'], permission: 'tools.read' },
      { title: 'Code Arena', path: '/admin/code-arena', icon: SquareTerminal, keywords: ['update server', 'versions', 'releases', 'cli', 'agent', 'ide', 'download'], permission: 'settings.manage' },
      { title: 'Plugins', path: '/admin/plugins', icon: Blocks, keywords: ['catalog', 'install', 'jira', 'gitlab issues', 'oauth', 'integrations'], permission: 'plugins.read' },
      { title: 'Storage', path: '/admin/storage', icon: HardDrive, keywords: ['disk', 'space', 'files', 'uploads', 'database', 'backups', 'quota', 'clean up', 'models', 'logs'], permission: 'storage.read' },
    ],
  },
  {
    title: 'Security and Setup',
    space: 'admin',
    adminOnly: true,
    items: [
      { title: 'Settings', path: '/admin/settings', icon: Settings, keywords: ['configuration', 'config', 'env', 'network access', 'ip', 'prices'], permission: 'settings.read' },
      { title: 'Safeguards', path: '/admin/safeguards', icon: ShieldAlert, keywords: ['guardrails', 'dlp', 'secrets', 'personal data', 'pii', 'blocked words', 'moderation', 'jailbreak', 'prompt injection', 'review', 'refused'], permission: 'safeguards.read' },
      { title: 'Security', path: '/admin/security', icon: ScanSearch, keywords: ['vulnerabilities', 'cve', 'findings', 'exploited', 'sbom', 'risks accepted', 'secrets', 'advisories', 'scanners', 'policies', 'grc', 'compliance', 'iso 27001', 'soc 2', 'hipaa', 'gdpr', 'controls', 'evidence', 'attest', 'auditor'], tabs: securityTabs },
      { title: 'Audit log', path: '/admin/audit', icon: ScrollText, keywords: ['events', 'history', 'security'], permission: 'audit.read' },
      { title: 'Request log', path: '/admin/requests', icon: ScrollText, keywords: ['prompts', 'questions', 'answers', 'review', 'what people asked', 'log', 'report', 'injection'], permission: 'requests.review' },
    ],
  },
  {
    title: `${coreIntelName}`,
    space: 'admin',
    adminOnly: true,
    items: [
      { title: 'Knowledge', path: '/admin/knowledge', icon: Library, keywords: ['documents', 'wiki', 'gitlab', 'folder', 'website', 'confluence', 'sharepoint', 'search', 'embeddings', 'rag'], permission: 'knowledge.read' },
      { title: 'Data sources', path: '/admin/data-sources', icon: Database, keywords: ['ask your data', 'postgres', 'postgresql', 'sql', 'database', 'connection', 'read only', 'tables'], permission: 'data.manage', feature: 'data' },
      { title: 'Packs', path: '/admin/packs', icon: Package, keywords: ['knowledge packs'], permission: 'core-intel.manage', feature: 'core-intel' },
      { title: 'Code', path: '/admin/code', icon: FileCode, keywords: ['gitlab', 'repositories', 'index', 'indexing', 'explore', 'symbols', 'search code'], tabs: codeTabs },
      { title: 'Scopes', path: '/admin/scopes', icon: Boxes, keywords: ['scope', 'product', 'version', 'branches', 'access', 'repositories', 'documents', 'data'], permission: 'core-intel.scopes' },
    ],
  },
]

/** Pages that moved (8.5, 8.14): their old address, and where it is now (the rest of the path, query and anchor kept). */
export const movedPages: { from: string; to: string }[] = [
  { from: '/code/security', to: '/code-review/scans' },
  // A review of several repositories from before the tasks is a run by the same id.
  { from: '/security/batches', to: '/code-review/runs' },
  { from: '/security', to: '/code-review' },
  { from: '/code-review/batches', to: '/code-review/runs' },
  { from: '/admin/compliance', to: '/admin/security/grc' },
  { from: '/admin/indexing', to: '/admin/code/indexing' },
  { from: '/admin/explore', to: '/admin/code/explore' },
]

/** Whether a person may open an admin page (or tab): its permission, or an Owner; its feature on; a feature permission held. */
function itemVisible(me: { isAdmin: boolean; permissions?: string[]; featuresOff?: string[]; denied?: string[] }, item: NavItem, adminOnly: boolean): boolean {
  if (item.tabs) return visibleTabs(me, item.tabs).length > 0
  const held = new Set(me.permissions ?? [])
  const off = new Set(me.featuresOff ?? [])
  if (adminOnly && !me.isAdmin && !((item.permission && held.has(item.permission)) || item.anyOf?.some((k) => held.has(k)))) return false
  return (!item.feature || !off.has(item.feature)) && mayOpen(me, item)
}

/** The tabs of a page the person may open, in order. */
export function visibleTabs(me: { isAdmin: boolean; permissions?: string[]; featuresOff?: string[]; denied?: string[] }, tabs: NavItem[]): NavItem[] {
  return tabs.filter((t) => itemVisible(me, t, true))
}

/** What a person sees: an admin section's pages by the permissions they hold (all of them for an Owner), without the features that are off or that they may not use. */
export function visibleNavigation(me: { isAdmin: boolean; permissions?: string[]; featuresOff?: string[]; denied?: string[] }): NavSection[] {
  return navigation
    .map((s) => ({ ...s, items: s.items.filter((i) => itemVisible(me, i, !!s.adminOnly)) }))
    .filter((s) => s.items.length > 0)
}

/** Whether the person holds a feature permission the page needs (or it needs none). */
export const mayOpen = (me: { denied?: string[] }, item: NavItem) => !item.may || item.may.some((k) => !me.denied?.includes(k))

/** Pages inside a menu entry that need a permission of their own: opened by their link, never listed. */
export const innerPages: NavItem[] = [
  { title: 'Media gallery', path: '/media/gallery', icon: Palette, feature: 'media', may: ['feature.pictures'] },
  { title: 'Media Builder Graph', path: '/media/graphs', icon: Workflow, feature: 'media', may: ['feature.pictures'] },
  { title: 'Fix it', path: '/code/fixes', icon: Wrench, feature: 'code-studio', may: ['feature.fixit'] },
]

/** The nav item a path belongs to: the longest matching prefix. */
/** The tab a path's page is under; the workspace for one not in the sidebar. */
export function spaceOf(pathname: string): Space {
  const item = findNavItem(pathname)
  return (item && navigation.find((s) => s.items.some((i) => i === item || i.tabs?.includes(item)))?.space) ?? 'work'
}

export function findNavItem(pathname: string): NavItem | undefined {
  const all = [...navigation.flatMap((s) => [...s.items, ...s.items.flatMap((i) => i.tabs ?? [])]), ...innerPages]
  return all
    .filter((i) => (i.path === '/' ? pathname === '/' : pathname === i.path || pathname.startsWith(i.path + '/')))
    .sort((a, b) => b.path.length - a.path.length)[0]
}

/** https://metrics.llm.example.com/ from llm.example.com: a service beside this one. */
export function serviceUrl(subdomain: string, location: Pick<Location, 'protocol' | 'host'> = window.location): string {
  return `${location.protocol}//${subdomain}.${location.host}/`
}
