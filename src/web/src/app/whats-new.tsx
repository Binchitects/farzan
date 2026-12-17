// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ArrowLeft, ArrowRight, Bot, Calculator, ExternalLink, Gauge, Layers, Network, Palette, Plug, Repeat, ShieldCheck, type LucideIcon } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { api, infoQuery, meQuery } from '@/lib/api'
import { cn } from '@/lib/utils'
import { findNavItem, mayOpen } from './nav'
import { coreIntelName, productName } from '@/lib/brand'

/** One page of a release's tour: what changed for people, in a few words, and where to try it. */
interface Slide {
  icon: LucideIcon
  title: string
  text: string
  /** Where to try it, and what the button says. */
  to: string
  action: string
  /** Shown only to those who hold it (an admin page's permission); everyone else skips the page. */
  permission?: string
  /** The feature it is about, when its page is not that feature's own (deploy/features): skipped where it is off. */
  feature?: string
}

/** A release's tour: shown once to each person after it is deployed (the newest one only). */
interface Tour {
  /** The release line it is for (7.0): its patch releases (7.0.1) share it. */
  release: string
  title: string
  slides: Slide[]
}

const latestTour: Tour = {
  release: '8.10',
  title: `What's new in ${productName}`,
  slides: [
    {
      icon: Palette,
      title: 'A bolder, quieter look',
      text: 'Bold titles and big numbers, flat tinted surfaces instead of outlines, a menu grouped by task (Start, Find, Make, Code) with the rest under More, and fewer words on every page.',
      to: '/',
      action: 'Go to Home',
    },
    {
      icon: Layers,
      title: 'Review all your repositories',
      text: 'Code and Security review list the repositories you may read: tick some, or choose All my repositories for one report. You only ever see and review what your own access allows.',
      to: '/code',
      action: 'Open Code',
      permission: 'review.run',
      feature: 'code-studio',
    },
    {
      icon: Network,
      title: `${coreIntelName}, one place for code, documents and data`,
      text: `Lock a chat to a scope (/scope product-v3.5) and its code, documents and data answer only from inside it; a scope narrows what you read and never opens more.`,
      to: '/chat',
      action: 'Start a chat',
      feature: 'core-intel',
    },
    {
      icon: Repeat,
      title: 'Answers that run until done',
      text: 'An answer cut at its limit carries on by itself in the same message, and under every answer you see where the time went: the model’s, the tools’ and yours.',
      to: '/chat',
      action: 'Start a chat',
    },
    {
      icon: Plug,
      title: 'Plugins with pages and tools',
      text: 'Plugins can add tools for models, pages in the menu, panels beside a chat and scheduled jobs; each runs on its own, so one that breaks takes only itself down.',
      to: '/help/plugins',
      action: 'Read about plugins',
    },
    {
      icon: Bot,
      title: 'Code Arena updates itself',
      text: `${productName} now offers Code Arena's updates: it says when a new version is there and replaces itself after checking it.`,
      to: '/setup',
      action: 'Open Connect your tools',
    },
    {
      icon: Gauge,
      title: 'Benchmarks and a scorecard',
      text: 'Score any model on tasks you choose, and see five domains of how the company is doing, week by week.',
      to: '/admin/benchmarks',
      action: 'Open Benchmarks',
      permission: 'models.manage',
    },
    {
      icon: Calculator,
      title: 'Accounts and payments',
      text: 'Accounts for people and groups with payments, refunds and a ledger; a prepaid account that runs out refuses new requests, and Usage & cost shows what is left.',
      to: '/admin/accounting',
      action: 'Open Accounting',
      permission: 'billing.read',
    },
    {
      icon: ShieldCheck,
      title: 'Security in one place',
      text: 'Admin → Security gathers the posture, scanners, configuration review, exports and GRC, with daily advisories and the images checked before each release.',
      to: '/admin/security/overview',
      action: 'Open Security',
      permission: 'security.read',
    },
  ],
}

/** Whether release a (7.0) comes before release b: by their numbers, so a later one seen counts as this one seen. */
const before = (a: string, b: string) => {
  const x = a.split('.').map(Number)
  const y = b.split('.').map(Number)
  for (let i = 0; i < Math.max(x.length, y.length); i++) {
    if ((x[i] ?? 0) !== (y[i] ?? 0)) return (x[i] ?? 0) < (y[i] ?? 0)
  }
  return false
}

/** Whether a person who has seen <seen> (null: none) should see the newest tour. */
/** The release the tour is for (8.10): a release's tour is written before it ships, and a test holds this to VERSION. */
export const tourRelease = latestTour.release

export const wantsTour = (seen: string | null | undefined) => !seen || before(seen, latestTour.release)

const seenQuery = {
  queryKey: ['account', 'whats-new'] as const,
  queryFn: ({ signal }: { signal: AbortSignal }) => api<{ seen: string | null }>('/api/account/whats-new', { signal }),
}

/**
 * "What's new": the newest release's tour, opened once for each person who has not seen it (then kept as seen), and again
 * from the account menu or the command palette. Each page says what changed and takes them where to try it.
 */
export function WhatsNew({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const queryClient = useQueryClient()
  const navigate = useNavigate()
  const seen = useQuery(seenQuery)
  const info = useQuery(infoQuery).data
  const me = useQuery(meQuery).data
  const off = new Set(me?.featuresOff ?? [])
  // A page about a feature that is off here (deploy/features), or that the person may not use, is skipped too.
  const slides = latestTour.slides.filter((s) => {
    const item = findNavItem(s.to)
    return (!s.permission || me?.isAdmin || me?.permissions?.includes(s.permission)) && !off.has(item?.feature ?? '') && !off.has(s.feature ?? '') && (!item || !me || mayOpen(me, item))
  })
  const [page, setPage] = useState(0)
  const opened = useRef(false)
  const markSeen = useMutation({
    mutationFn: () => api('/api/account/whats-new', { method: 'PUT', body: { release: latestTour.release } }),
    onSuccess: () => queryClient.setQueryData(seenQuery.queryKey, { seen: latestTour.release }),
  })

  // Once per release: the first page after it is deployed opens it.
  useEffect(() => {
    if (opened.current || !seen.data || !wantsTour(seen.data.seen)) return
    opened.current = true
    onOpenChange(true)
  }, [seen.data, onOpenChange])

  const close = (to?: string) => {
    onOpenChange(false)
    setPage(0)
    if (wantsTour(seen.data?.seen)) markSeen.mutate()
    if (to) navigate(to)
  }
  // Every page about a feature that is off here: no tour.
  if (slides.length === 0) return null
  const slide = slides[Math.min(page, slides.length - 1)]!
  const Icon = slide.icon
  const last = page >= slides.length - 1
  const notes = info?.source && info.version ? `${info.source.replace(/\/$/, '')}/releases/tag/v${info.version}` : null

  return (
    <Dialog open={open} onOpenChange={(o) => (o ? onOpenChange(true) : close())}>
      <DialogContent className="gap-0 overflow-hidden p-0 sm:max-w-lg">
        <div className="relative grid h-40 place-items-center overflow-hidden bg-gradient-to-br from-primary/90 via-primary/70 to-violet-600/80" aria-hidden="true">
          <div className="absolute -top-10 -left-10 size-40 rounded-full bg-white/10" />
          <div className="absolute -right-8 -bottom-12 size-48 rounded-full bg-white/10" />
          <div key={page} className="grid size-20 animate-pop place-items-center rounded-3xl bg-white/15 shadow-lg ring-1 ring-white/30 backdrop-blur">
            <Icon className="size-10 text-white" />
          </div>
        </div>
        <div className="grid gap-4 p-6">
          <DialogHeader className="gap-1 text-left">
            <p className="text-xs font-medium tracking-wide text-primary-ink uppercase">{latestTour.title}</p>
            <DialogTitle className="text-xl">{slide.title}</DialogTitle>
            <DialogDescription className="text-sm leading-relaxed">{slide.text}</DialogDescription>
          </DialogHeader>
          <nav className="flex items-center gap-1.5" aria-label="Pages">
            {slides.map((s, i) => (
              <button
                key={s.title}
                type="button"
                onClick={() => setPage(i)}
                aria-label={`${s.title} (${i + 1} of ${slides.length})`}
                aria-current={i === page ? 'step' : undefined}
                className={cn('h-1.5 rounded-full transition-all', i === page ? 'w-6 bg-primary' : 'w-1.5 bg-muted-foreground/30 hover:bg-muted-foreground/60')}
              />
            ))}
          </nav>
          <DialogFooter className="flex-row flex-wrap items-center gap-2 sm:justify-between">
            <Button variant="outline" size="sm" onClick={() => close(slide.to)}>
              {slide.action}
            </Button>
            <div className="ms-auto flex items-center gap-2">
              {page > 0 && (
                <Button variant="ghost" size="sm" onClick={() => setPage(page - 1)} aria-label="Back">
                  <ArrowLeft />
                </Button>
              )}
              {last ? (
                <Button size="sm" onClick={() => close()}>
                  Done
                </Button>
              ) : (
                <Button size="sm" onClick={() => setPage(page + 1)}>
                  Next <ArrowRight />
                </Button>
              )}
            </div>
          </DialogFooter>
          {notes && (
            <a href={notes} target="_blank" rel="noopener noreferrer" className="flex items-center gap-1 text-xs text-muted-foreground hover:text-foreground">
              All of what changed in {info!.version} <ExternalLink className="size-3" aria-hidden="true" />
            </a>
          )}
        </div>
      </DialogContent>
    </Dialog>
  )
}
