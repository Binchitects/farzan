// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery } from '@tanstack/react-query'
import { ScanSearch, ShieldAlert, SquareSlash, Wrench } from 'lucide-react'
import { Link, useOutletContext } from 'react-router'
import { PageHeader } from '@/components/app/page-header'
import { QueryError } from '@/components/app/query-state'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import { Skeleton } from '@/components/ui/skeleton'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage, type Me } from '@/lib/api'
import type { CheckResult, State } from './compliance-api'
import { FixButton, StateBadge } from './compliance'

export interface PromptRule {
  id: string
  name: string
  detector: string
  action: string
  monitor: boolean
  enabled: boolean
  stages: string[]
}

export interface Posture {
  review: CheckResult[]
  prompts: { rules: PromptRule[]; week: { detector: string; outcome: string; monitor: boolean; count: number }[] }
  skills: { scanners: boolean; refuseUnsafe: boolean; total: number; checked: number; unsafeHeld: number; unsafeAllowed: number }
  tools: { mcpServers: number; apis: number; fromPlugins: number; certificateUnchecked: number; customTools: number; flaggedCustom: FlaggedTool[] }
  code: { scanners: boolean; codeStudio: boolean }
}

export interface FlaggedTool {
  tool: string
  signs: string[]
}

export interface ScannedServer {
  id: string
  name: string
  kind: 'mcp' | 'api'
  tools: number
  flagged: FlaggedTool[]
  error: string | null
}

const postureQuery = {
  queryKey: ['admin', 'security', 'posture'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<Posture>('/api/admin/security/posture', { signal }),
}

const DETECTORS: Record<string, string> = {
  injection: 'Prompt injection and jailbreaks',
  secrets: 'Secrets',
  pii: 'Personal data',
  exfiltration: 'Data sent out',
  commands: 'Dangerous commands',
}

const holds = (me: Me, permission: string) => me.isAdmin || !!me.permissions?.includes(permission)

/** The checks by state: red first, then amber, unknown, then met. */
const ORDER: State[] = ['fail', 'warn', 'unknown', 'ok']
const byState = (checks: CheckResult[]) => [...checks].sort((a, b) => ORDER.indexOf(a.state) - ORDER.indexOf(b.state))

function usePosture() {
  return useQuery(postureQuery)
}

function Loading() {
  return (
    <div className="grid gap-3" aria-busy="true">
      <Skeleton className="h-8 w-64" />
      <Skeleton className="h-40 w-full" />
    </div>
  )
}

function Count({ n, of, label, tone }: { n: number; of?: number; label: string; tone?: string }) {
  return (
    <div className="rounded-lg border bg-card px-4 py-3.5">
      <div className={`text-3xl font-bold tracking-tight tabular-nums ${tone ?? ''}`}>
        {n}
        {of !== undefined && <span className="text-base font-normal text-muted-foreground"> / {of}</span>}
      </div>
      <div className="text-sm text-muted-foreground">{label}</div>
    </div>
  )
}

/** Admin → Security → Overview: the review's red and amber first, then what the scanners and policies did this week. */
export function SecurityOverviewPage() {
  const me = useOutletContext<Me>()
  const posture = usePosture()
  if (posture.isPending) return <Loading />
  if (posture.error) return <QueryError error={posture.error} retry={() => posture.refetch()} />
  const p = posture.data
  const n = (s: State) => p.review.filter((c) => c.state === s).length
  const blocked = p.prompts.week.filter((w) => !w.monitor && w.outcome !== 'allowed').reduce((a, w) => a + w.count, 0)
  const injection = p.prompts.week.filter((w) => w.detector === 'injection').reduce((a, w) => a + w.count, 0)
  const open = byState(p.review).filter((c) => c.state === 'fail' || c.state === 'warn')
  return (
    <>
      <PageHeader title="Security" description="How Arena is set up, the scanners and policies in force, and what they did in the last 7 days. Each part links where it is changed." />
      <div className="mb-6 grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <Count n={n('fail')} label="Not met in the configuration" tone={n('fail') ? 'text-destructive-ink' : ''} />
        <Count n={n('warn')} label="Met in part" tone={n('warn') ? 'text-warning-ink' : ''} />
        <Count n={blocked} label="Prompts the safeguards acted on this week" />
        <Count n={injection} label="Injection signs found this week" />
      </div>
      <Card className="mb-4">
        <CardHeader>
          <CardTitle>What to look at first</CardTitle>
        </CardHeader>
        <CardContent>
          {open.length === 0 ? (
            <p className="text-sm text-muted-foreground">Every check of the configuration is met.</p>
          ) : (
            <ul className="grid gap-3" aria-label="What to look at first">
              {open.slice(0, 6).map((c) => (
                <li key={c.id} className="flex flex-wrap items-start gap-2">
                  <StateBadge state={c.state} />
                  <div className="min-w-0 flex-1">
                    <div className="font-medium">{c.title}</div>
                    <p className="text-sm text-muted-foreground">{c.detail}</p>
                  </div>
                </li>
              ))}
            </ul>
          )}
          <Link to="/admin/security/review" className="mt-3 inline-block text-sm text-primary-ink underline-offset-2 hover:underline">
            The whole review
          </Link>
        </CardContent>
      </Card>
      <div className="grid gap-3 sm:grid-cols-2">
        {holds(me, 'requests.review') && (
          <Card>
            <CardHeader>
              <CardTitle>Request log</CardTitle>
            </CardHeader>
            <CardContent className="text-sm text-muted-foreground">
              Every question and answer, filtered by person, model and verdict, with reports on them.{' '}
              <Link to="/admin/requests" className="text-primary-ink underline-offset-2 hover:underline">
                Open the request log
              </Link>
            </CardContent>
          </Card>
        )}
        <Card>
          <CardHeader>
            <CardTitle>Scanners and policies</CardTitle>
          </CardHeader>
          <CardContent className="text-sm text-muted-foreground">
            {p.prompts.rules.filter((r) => r.enabled).length} safeguard rules read prompts; {p.skills.checked} of {p.skills.total} skills checked
            {p.skills.unsafeHeld > 0 && `, ${p.skills.unsafeHeld} held`}; {p.tools.mcpServers + p.tools.apis} tool servers.{' '}
            <Link to="/admin/security/scanners" className="text-primary-ink underline-offset-2 hover:underline">
              See them
            </Link>
          </CardContent>
        </Card>
      </div>
    </>
  )
}

/** Admin → Security → Configuration review: every check of how Arena is set up, red first, each with its step. */
export function SecurityReviewPage() {
  const me = useOutletContext<Me>()
  const posture = usePosture()
  if (posture.isPending) return <Loading />
  if (posture.error) return <QueryError error={posture.error} retry={() => posture.refetch()} />
  const mayFix = holds(me, 'compliance.manage')
  return (
    <>
      <PageHeader
        title="Configuration review"
        description="Each setting that decides how safe Arena is, checked against what is expected, with why and how to put it right. These checks are evidence in GRC too."
      />
      <ul className="grid gap-3">
        {byState(posture.data.review).map((c) => (
          <li key={c.id}>
            <Card>
              <CardContent className="flex flex-wrap items-start gap-3 pt-4">
                <StateBadge state={c.state} />
                <div className="min-w-0 flex-1">
                  <h2 className="font-medium">{c.title}</h2>
                  <p className="text-sm text-muted-foreground">{c.detail}</p>
                  {c.fix && mayFix && <FixButton fix={c.fix} />}
                </div>
              </CardContent>
            </Card>
          </li>
        ))}
      </ul>
    </>
  )
}

/** Admin → Security → Scanners and policies: prompt scanning, skill scanning, tool scanning and the code scanners, each where it is set. */
export function SecurityScannersPage() {
  const me = useOutletContext<Me>()
  const posture = usePosture()
  const scan = useMutation({
    mutationFn: () => api<{ servers: ScannedServer[] }>('/api/admin/security/scan-tools', { method: 'POST', body: {} }),
    onError: (e) => toast.error(errorMessage(e)),
  })
  if (posture.isPending) return <Loading />
  if (posture.error) return <QueryError error={posture.error} retry={() => posture.refetch()} />
  const p = posture.data
  const week = (detector: string) => p.prompts.week.filter((w) => w.detector === detector).reduce((a, w) => a + w.count, 0)
  return (
    <>
      <PageHeader title="Scanners and policies" description="What reads prompts, skills, tools and code before they reach a model or a person, and what each did this week." />
      <div className="grid gap-4">
        <Card>
          <CardHeader className="flex-row items-center gap-2">
            <ShieldAlert className="size-4" aria-hidden />
            <CardTitle>Prompt scanning</CardTitle>
          </CardHeader>
          <CardContent>
            <p className="mb-3 text-sm text-muted-foreground">
              The safeguards' rules that read questions, files, answers and what tools bring.{' '}
              {holds(me, 'safeguards.read') && (
                <Link to="/admin/safeguards" className="text-primary-ink underline-offset-2 hover:underline">
                  Change them in Safeguards
                </Link>
              )}
            </p>
            <ul className="grid gap-2">
              {Object.entries(DETECTORS).map(([d, title]) => {
                const rules = p.prompts.rules.filter((r) => r.detector === d && r.enabled)
                const acting = rules.filter((r) => !r.monitor && r.action !== 'log' && r.action !== 'allow')
                return (
                  <li key={d} className="flex flex-wrap items-center gap-2 text-sm">
                    <span className="min-w-56 font-medium">{title}</span>
                    {acting.length > 0 ? (
                      <Badge variant="success">{acting.map((r) => r.action).join(', ')}</Badge>
                    ) : rules.length > 0 ? (
                      <Badge variant="warning">Only watched</Badge>
                    ) : (
                      <Badge variant="secondary">No rule</Badge>
                    )}
                    <span className="text-muted-foreground">
                      {rules.length} rule{rules.length === 1 ? '' : 's'} · {week(d)} this week
                    </span>
                  </li>
                )
              })}
            </ul>
          </CardContent>
        </Card>

        <Card>
          <CardHeader className="flex-row items-center gap-2">
            <SquareSlash className="size-4" aria-hidden />
            <CardTitle>Skill scanning</CardTitle>
          </CardHeader>
          <CardContent className="grid gap-2 text-sm">
            {p.skills.scanners ? (
              <p>
                SkillSpector checks each skill as it is made, imported, learned or changed: {p.skills.checked} of {p.skills.total} checked, {p.skills.unsafeHeld} held as unsafe,{' '}
                {p.skills.unsafeAllowed} let through by an admin.
              </p>
            ) : (
              <p className="text-warning">The scanners feature is not installed: skills are used unchecked (arenactl features add scanners).</p>
            )}
            <p className="text-muted-foreground">
              An import found unsafe is {p.skills.refuseUnsafe ? 'refused' : 'taken in, and held'} (Settings → Chat → Refuse skills found unsafe).{' '}
              <Link to="/skills" className="text-primary-ink underline-offset-2 hover:underline">
                The skills
              </Link>
            </p>
          </CardContent>
        </Card>

        <Card>
          <CardHeader className="flex-row items-center gap-2">
            <Wrench className="size-4" aria-hidden />
            <CardTitle>Tool scanning</CardTitle>
          </CardHeader>
          <CardContent className="grid gap-3 text-sm">
            <p>
              {p.tools.mcpServers} MCP server{p.tools.mcpServers === 1 ? '' : 's'} and {p.tools.apis} API{p.tools.apis === 1 ? '' : 's'} ({p.tools.fromPlugins} from plugins),{' '}
              {p.tools.customTools} company tool{p.tools.customTools === 1 ? '' : 's'}.
              {p.tools.certificateUnchecked > 0 && <span className="text-destructive"> {p.tools.certificateUnchecked} reached without checking the certificate.</span>}
            </p>
            <p className="text-muted-foreground">
              A tool's name and description go to the model as they are: words that order it about (tool poisoning) are looked for there, as the safeguards look at what tools bring.
            </p>
            {p.tools.flaggedCustom.length > 0 && <Flagged title="Company tools" tools={p.tools.flaggedCustom} />}
            <div>
              <Button size="sm" variant="outline" onClick={() => scan.mutate()} loading={scan.isPending}>
                <ScanSearch className="size-4" aria-hidden /> Scan every server's tools now
              </Button>
            </div>
            {scan.data && (
              <ul className="grid gap-2" aria-label="Scanned servers">
                {scan.data.servers.length === 0 && <li className="text-muted-foreground">No MCP server or API is added.</li>}
                {scan.data.servers.map((s) => (
                  <li key={s.id} className="rounded-md border p-2">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="font-medium">{s.name}</span>
                      {s.error ? (
                        <Badge variant="secondary">Not reached</Badge>
                      ) : s.flagged.length ? (
                        <Badge variant="destructive">{s.flagged.length} flagged</Badge>
                      ) : (
                        <Badge variant="success">Clean</Badge>
                      )}
                      <span className="text-muted-foreground">{s.error ?? `${s.tools} tools read`}</span>
                    </div>
                    {s.flagged.length > 0 && <Flagged tools={s.flagged} />}
                  </li>
                ))}
              </ul>
            )}
          </CardContent>
        </Card>

        <Card>
          <CardHeader className="flex-row items-center gap-2">
            <ScanSearch className="size-4" aria-hidden />
            <CardTitle>Code and packs</CardTitle>
          </CardHeader>
          <CardContent className="grid gap-2 text-sm">
            {p.code.scanners ? (
              <p>Security reviews run opengrep with Arena's rules, Bandit, gitleaks and Trivy, and check packages against the advisories each day.</p>
            ) : (
              <p className="text-warning">The scanners feature is not installed: security reviews read the code with the model alone.</p>
            )}
            <p className="text-muted-foreground">
              A knowledge pack installs only with its SHA-256, and only one built with Core Intel's embedding model loads.{' '}
              {p.code.codeStudio && holds(me, 'reviews.admin') && (
                <Link to="/admin/security/code" className="text-primary-ink underline-offset-2 hover:underline">
                  Code findings
                </Link>
              )}
            </p>
          </CardContent>
        </Card>
      </div>
    </>
  )
}

function Flagged({ title, tools }: { title?: string; tools: FlaggedTool[] }) {
  return (
    <div className="mt-1">
      {title && <div className="mb-1 font-medium">{title}</div>}
      <ul className="grid gap-1">
        {tools.map((t) => (
          <li key={t.tool} className="flex flex-wrap items-center gap-2">
            <code className="text-xs">{t.tool}</code>
            {t.signs.map((s) => (
              <Badge key={s} variant="destructive">
                {s}
              </Badge>
            ))}
          </li>
        ))}
      </ul>
    </div>
  )
}
