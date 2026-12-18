// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Share2, Sparkles, Trash2 } from 'lucide-react'
import { useState } from 'react'
import { Alert } from '@/components/ui/alert'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { useConfirm } from '@/components/ui/confirm'
import { DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Field } from '@/components/ui/field'
import { Input, Textarea } from '@/components/ui/input'
import { Switch } from '@/components/ui/switch'
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs'
import { errorMessage } from '@/lib/api'
import { changeStarter, removeStarter, saveStarter, startersQuery, makeFromStarter, type Deck, type DeckLook, type Starter } from './decks-api'

/**
 * Starters: outlines of the talks people give most (built in), and one's own, saved from a deck. A deck begins from one as it
 * is, or written for a topic by the model on the starter's structure (its slides, order, layouts, animations, transitions).
 */
export function StartersForm({ templateId, look, onMade }: { templateId?: string; look?: DeckLook; onMade: (d: Deck) => void }) {
  const starters = useQuery(startersQuery)
  const queryClient = useQueryClient()
  const confirm = useConfirm()
  const [chosen, setChosen] = useState<Starter | null>(null)
  const [about, setAbout] = useState('')
  const [error, setError] = useState<string | null>(null)
  const make = useMutation({
    mutationFn: (s: Starter) => makeFromStarter(s.id, { about: about.trim() || undefined, templateId, look }),
    onSuccess: onMade,
    onError: (e) => setError(errorMessage(e)),
  })
  const refresh = () => queryClient.invalidateQueries({ queryKey: startersQuery.queryKey })
  const share = useMutation({ mutationFn: (s: Starter) => changeStarter(s.id, { shared: !s.shared }), onSuccess: refresh, onError: (e) => setError(errorMessage(e)) })
  const remove = useMutation({ mutationFn: (s: Starter) => removeStarter(s.id), onSuccess: refresh, onError: (e) => setError(errorMessage(e)) })

  if (chosen) {
    return (
      <form
        className="grid gap-4"
        onSubmit={(e) => {
          e.preventDefault()
          setError(null)
          make.mutate(chosen)
        }}
      >
        <DialogHeader>
          <DialogTitle>{chosen.name}</DialogTitle>
          <DialogDescription>{chosen.description || `${chosen.slides} slides.`}</DialogDescription>
        </DialogHeader>
        <ol className="grid gap-1 text-sm" aria-label="Its slides">
          {chosen.titles.map((t, i) => (
            <li key={i} className="truncate text-muted-foreground">
              {i + 1}. {t.replace(/\{[a-z]+\}$/, '').trim() || '(no title)'}
            </li>
          ))}
        </ol>
        <Field label="About…" hint="Say what the talk is about and the model writes every slide on this structure. Leave it empty to start from the starter as it is, its [brackets] yours to fill in.">
          <Textarea rows={3} maxLength={4000} value={about} onChange={(e) => setAbout(e.target.value)} placeholder="Our third quarter for the board: sales by region, the two new customers, hiring." />
        </Field>
        {error && <Alert variant="destructive">{error}</Alert>}
        <DialogFooter>
          <Button type="button" variant="outline" onClick={() => setChosen(null)}>
            Back
          </Button>
          <Button type="submit" loading={make.isPending}>
            <Sparkles /> {make.isPending ? 'Making the deck…' : about.trim() ? 'Write it' : 'Use it as it is'}
          </Button>
        </DialogFooter>
      </form>
    )
  }

  const list = (items: Starter[] | undefined, empty: string) =>
    !items || items.length === 0 ? (
      <p className="py-6 text-center text-sm text-muted-foreground">{empty}</p>
    ) : (
      <ul className="grid max-h-96 gap-2 overflow-y-auto sm:grid-cols-2" aria-label="Starters">
        {items.map((s) => (
          <li key={s.id} className="flex flex-col gap-2 rounded-lg border bg-card p-3">
            <div className="min-w-0 flex-1">
              <div className="flex items-center gap-2">
                <p className="truncate text-sm font-medium">{s.name}</p>
                {s.mine && s.shared && <Badge variant="secondary">Shared</Badge>}
              </div>
              <p className="text-xs text-muted-foreground">
                {s.slides} slides{s.builtIn || !s.mine ? ` · ${s.category}` : ''}
              </p>
              {s.description && <p className="mt-1 text-xs text-muted-foreground">{s.description}</p>}
            </div>
            <div className="flex items-center gap-1">
              <Button size="sm" onClick={() => setChosen(s)} aria-label={`Use ${s.name}`}>
                Use
              </Button>
              {s.mine && (
                <>
                  <Button size="icon" variant="ghost" aria-label={s.shared ? `Stop sharing ${s.name}` : `Share ${s.name}`} title={s.shared ? 'Stop sharing' : 'Share with everyone who makes decks'} onClick={() => share.mutate(s)}>
                    <Share2 className={s.shared ? 'text-primary' : undefined} />
                  </Button>
                  <Button
                    size="icon"
                    variant="ghost"
                    aria-label={`Remove ${s.name}`}
                    onClick={async () => {
                      if (await confirm({ title: `Remove “${s.name}”?`, description: 'Decks made from it stay. If it is shared, others lose it.', confirm: 'Remove', destructive: true })) remove.mutate(s)
                    }}
                  >
                    <Trash2 />
                  </Button>
                </>
              )}
            </div>
          </li>
        ))}
      </ul>
    )

  return (
    <>
      <DialogHeader>
        <DialogTitle>Starters</DialogTitle>
        <DialogDescription>A deck begins as a real talk: its slides, order, layouts, animations and transitions are there. Use one as it is, or say what it is about and the model writes it.</DialogDescription>
      </DialogHeader>
      {error && <Alert variant="destructive">{error}</Alert>}
      {starters.isPending && <p className="text-sm text-muted-foreground">Loading…</p>}
      {starters.data && (
        <Tabs defaultValue="builtin">
          <TabsList>
            <TabsTrigger value="builtin">Built in</TabsTrigger>
            <TabsTrigger value="mine">Mine ({starters.data.mine.length})</TabsTrigger>
            <TabsTrigger value="shared">Shared ({starters.data.shared.length})</TabsTrigger>
          </TabsList>
          <TabsContent value="builtin">{list(starters.data.builtIn, '')}</TabsContent>
          <TabsContent value="mine">{list(starters.data.mine, 'Open a deck and choose “Save as a starter” to keep its outline here.')}</TabsContent>
          <TabsContent value="shared">{list(starters.data.shared, 'Nobody has shared a starter yet.')}</TabsContent>
        </Tabs>
      )}
    </>
  )
}

/** A deck's outline kept as a starter: named, and kept to oneself or shared with everyone who makes decks. */
export function SaveStarterForm({ deckId, title, onSaved }: { deckId: string; title: string; onSaved: () => void }) {
  const queryClient = useQueryClient()
  const [name, setName] = useState(title)
  const [description, setDescription] = useState('')
  const [shared, setShared] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const save = useMutation({
    mutationFn: () => saveStarter({ name: name.trim(), description: description.trim(), deckId, shared }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: startersQuery.queryKey })
      onSaved()
    },
    onError: (e) => setError(errorMessage(e)),
  })
  return (
    <form
      className="grid gap-4"
      onSubmit={(e) => {
        e.preventDefault()
        setError(null)
        save.mutate()
      }}
    >
      <DialogHeader>
        <DialogTitle>Save as a starter</DialogTitle>
        <DialogDescription>Its slides, layouts, animations and transitions are kept as an outline to begin new decks from. Pictures of this deck and its charts’ numbers are left out.</DialogDescription>
      </DialogHeader>
      <Field label="Name">
        <Input value={name} maxLength={120} onChange={(e) => setName(e.target.value)} autoFocus />
      </Field>
      <Field label="What it is for" hint="Optional.">
        <Input value={description} maxLength={500} onChange={(e) => setDescription(e.target.value)} placeholder="The board’s quarterly update" />
      </Field>
      <div className="flex items-center gap-2 text-sm">
        <Switch id="starter-shared" checked={shared} onCheckedChange={setShared} />
        <label htmlFor="starter-shared">Share with everyone who makes decks</label>
      </div>
      {error && <Alert variant="destructive">{error}</Alert>}
      <DialogFooter>
        <Button type="submit" loading={save.isPending} disabled={!name.trim()}>
          Save
        </Button>
      </DialogFooter>
    </form>
  )
}
