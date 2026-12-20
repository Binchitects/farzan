// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useMutation } from '@tanstack/react-query'
import { useState } from 'react'
import { Button } from '@/components/ui/button'
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { toast } from '@/components/ui/toaster'
import { api, errorMessage } from '@/lib/api'
import type { Question } from './pipeline-api'

const unsaid = 'each-line'

const optionsOf = (q: Question) => (q.type === 'noul' ? ['yes', 'no'] : Array.isArray(q.criteria) ? q.criteria : Object.keys(q.criteria ?? {}))

/** Teaches a pipeline's decision model from a file of lines whose answers are known. */
export function TeachDialog({ base, questions, open, onClose }: { base: string; questions: [string, Question][]; open: boolean; onClose: () => void }) {
  const [file, setFile] = useState<File>()
  const [chosen, setChosen] = useState<Record<string, string>>({})
  const close = () => {
    setFile(undefined)
    setChosen({})
    teach.reset()
    onClose()
  }
  const teach = useMutation({
    mutationFn: (f: File) => {
      const answers = Object.fromEntries(
        questions.flatMap(([name, q]) => {
          const value = chosen[name]
          return !value || value === unsaid ? [] : [[name, q.type === 'noul' ? value === 'yes' : value]]
        }),
      )
      const query = new URLSearchParams()
      if (Object.keys(answers).length > 0) query.set('answers', JSON.stringify(answers))
      if (f.name.toLowerCase().endsWith('.csv')) query.set('format', 'csv')
      return api<{ taught: number }>(`${base}/examples?${query}`, { body: f })
    },
    onSuccess: (r) => {
      toast.success(`Taught from ${r.taught.toLocaleString()} lines`)
      close()
    },
  })
  return (
    <Dialog open={open} onOpenChange={(o) => !o && close()}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>Teach from examples</DialogTitle>
          <DialogDescription>
            Log lines whose answers you know: past incidents, and ordinary days. The more examples of what you want caught, the better. Changing the
            questions forgets what was taught.
          </DialogDescription>
        </DialogHeader>
        <form
          className="grid gap-4"
          onSubmit={(e) => {
            e.preventDefault()
            if (file) teach.mutate(file)
          }}
        >
          <Field label="Examples" hint="At most 16 MiB and 50,000 lines. A CSV file needs its column names on the first line.">
            <Input type="file" onChange={(e) => setFile(e.target.files?.[0])} />
          </Field>
          {questions.map(([name, q]) => (
            <Field key={name} label={`Answer to “${name}” for every line`} hint={q.instructions}>
              <Select value={chosen[name] ?? unsaid} onValueChange={(v) => setChosen((all) => ({ ...all, [name]: v }))}>
                <SelectTrigger>
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={unsaid}>Not the same for all</SelectItem>
                  {optionsOf(q).map((o) => (
                    <SelectItem key={o} value={o}>
                      {o}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
            </Field>
          ))}
          <p className="text-xs text-muted-foreground">
            With nothing chosen, each line is JSON with its own answers: {`{"line":"…","answers":{"${questions[0]?.[0] ?? 'question'}":…}}`}
          </p>
          {teach.isError && (
            <p role="alert" className="text-sm text-destructive">
              {errorMessage(teach.error)}
            </p>
          )}
          <DialogFooter>
            <Button type="button" variant="outline" onClick={close}>
              Cancel
            </Button>
            <Button type="submit" disabled={!file || teach.isPending}>
              {teach.isPending ? 'Teaching…' : 'Teach'}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
