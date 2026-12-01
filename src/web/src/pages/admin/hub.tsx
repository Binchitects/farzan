// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { ShieldAlert } from 'lucide-react'
import { Navigate, NavLink, Outlet, useLocation, useOutletContext } from 'react-router'
import { movedPages, visibleTabs, type NavItem } from '@/app/nav'
import { EmptyState } from '@/components/ui/empty-state'
import type { Me } from '@/lib/api'
import { cn } from '@/lib/utils'

/** A page made of tabs (Admin → Security, Core Intel → Code): the tabs the person may open, each its own address. */
export function TabHub({ label, tabs }: { label: string; tabs: NavItem[] }) {
  const me = useOutletContext<Me>()
  const shown = visibleTabs(me, tabs)
  const { pathname } = useLocation()
  if (shown.length === 0) {
    return (
      <div className="mx-auto max-w-lg py-16">
        <h1 className="sr-only">{label}</h1>
        <EmptyState icon={ShieldAlert} title={`Nothing in ${label} for you`}>
          Each part of this page needs a permission of its own. Ask an admin if you need one.
        </EmptyState>
      </div>
    )
  }
  const open = shown.find((t) => pathname === t.path || pathname.startsWith(t.path + '/'))
  // The hub's own address opens its first tab; a tab the person may not open says so, the API refuses it too.
  if (!open) {
    const hidden = tabs.find((t) => pathname === t.path || pathname.startsWith(t.path + '/'))
    if (!hidden) return <Navigate to={shown[0]!.path} replace />
  }
  return (
    <>
      {shown.length > 1 && (
        <nav aria-label={label} className="mb-4 inline-flex h-9 w-fit max-w-full items-center overflow-x-auto rounded-lg bg-muted p-1 text-muted-foreground">
          {shown.map((t) => (
            <NavLink
              key={t.path}
              to={t.path}
              className={({ isActive }) =>
                cn('inline-flex h-full items-center gap-1.5 rounded-md px-3 text-sm font-medium whitespace-nowrap outline-none focus-visible:ring-[3px] focus-visible:ring-ring', isActive && 'bg-card text-foreground shadow-sm')
              }
            >
              <t.icon className="size-4" aria-hidden />
              {t.title}
            </NavLink>
          ))}
        </nav>
      )}
      {open ? (
        <Outlet context={me} />
      ) : (
        <div className="mx-auto max-w-lg py-16">
          <h1 className="sr-only">{label}</h1>
          <EmptyState icon={ShieldAlert} title="Not for you">
            This part needs a permission you do not hold.
          </EmptyState>
        </div>
      )}
    </>
  )
}

/** A page's old address (before 8.5): the same page at its new one, the rest of the path, the query and the anchor kept. */
export function MovedPage() {
  const { pathname, search, hash } = useLocation()
  const moved = movedPages.find((m) => pathname === m.from || pathname.startsWith(m.from + '/'))
  const to = moved ? moved.to + pathname.slice(moved.from.length) : '/admin'
  return <Navigate to={`${to}${search}${hash}`} replace />
}
