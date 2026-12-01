// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Boxes, Check, Lock } from 'lucide-react'
import { Link } from 'react-router'
import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuLabel, DropdownMenuSeparator, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { toast } from '@/components/ui/toaster'
import { Tooltip } from '@/components/ui/tooltip'
import { api, errorMessage } from '@/lib/api'
import { coreIntelName } from '@/lib/brand'
import { scopeName, scopesQuery } from '@/lib/scopes'

/** Locks the chat to a scope by its key (or none): what the menu and /scope both do. */
export async function setChatScope(chatId: string, scope: string | null) {
  return api<{ scopeId: string | null; scope: string | null; name: string | null }>(`/api/core-intel/chats/${chatId}/scope`, { method: 'PUT', body: { scope } })
}

/**
 * The scope the chat is locked to, always on screen once it is: its name (or that it is one the person may no longer use), and
 * the scopes they may use to lock it to instead, or none. Only the person changes it: the model never does.
 */
export function ChatScopeMenu({ chatId, scopeId }: { chatId: string; scopeId: string | null }) {
  const queryClient = useQueryClient()
  const scopes = useQuery(scopesQuery)
  const list = scopes.data?.scopes ?? []
  const name = scopeName(list, scopeId)
  const move = useMutation({
    mutationFn: (key: string | null) => setChatScope(chatId, key),
    onSuccess: async (r) => {
      await queryClient.invalidateQueries({ queryKey: ['chat', 'conversation', chatId] })
      toast.success(r.name ? `Locked to ${r.name}` : 'No scope', { description: r.name ? `Answers come only from ${r.name}'s sources.` : `Every source you may read in ${coreIntelName}.` })
    },
    onError: (e) => toast.error(errorMessage(e)),
  })
  // Nothing to choose and none set: nothing shown.
  if (!scopeId && list.length === 0) return null
  return (
    <DropdownMenu>
      <Tooltip content={scopeId ? `Locked to the scope ${name}: answers come only from it` : `Lock this chat to a ${coreIntelName} scope`}>
        <DropdownMenuTrigger asChild>
          <Button variant={scopeId ? 'secondary' : 'ghost'} size="sm" className="h-8 max-w-56 gap-1.5" aria-label={scopeId ? `Scope: ${name}` : 'Scope: none'}>
            {scopeId ? <Lock /> : <Boxes />}
            <span className="hidden truncate sm:inline">{scopeId ? name : 'No scope'}</span>
          </Button>
        </DropdownMenuTrigger>
      </Tooltip>
      <DropdownMenuContent align="end" className="max-h-80 w-72 overflow-y-auto">
        <DropdownMenuLabel>Scope of this chat</DropdownMenuLabel>
        {list.map((s) => (
          <DropdownMenuItem key={s.id} role="menuitemcheckbox" aria-checked={s.id === scopeId} onSelect={() => s.id !== scopeId && move.mutate(s.key)}>
            {s.id === scopeId ? <Check /> : <span className="size-4" aria-hidden="true" />}
            <span className="min-w-0 truncate">{s.name}</span>
            <code className="ms-auto text-xs text-muted-foreground">{s.key}</code>
          </DropdownMenuItem>
        ))}
        <DropdownMenuSeparator />
        <DropdownMenuItem onSelect={() => scopeId && move.mutate(null)} disabled={!scopeId}>
          No scope: every source I may read
        </DropdownMenuItem>
        {list.some((s) => s.role !== 'read') && (
          <DropdownMenuItem asChild>
            <Link to="/scopes">Manage scopes</Link>
          </DropdownMenuItem>
        )}
      </DropdownMenuContent>
    </DropdownMenu>
  )
}
