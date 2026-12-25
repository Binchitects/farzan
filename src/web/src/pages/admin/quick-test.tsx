// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { FlaskConical } from 'lucide-react'
import { useId, useState } from 'react'
import { Button } from '@/components/ui/button'
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { api } from '@/lib/api'
import { ModelBenchDialog } from './model-bench'
import { testable } from './model-bench-kinds'

/** Admin → Benchmarks → Quick test: one quick check of a model, what it can do and how many answers at once it gives. */
export function QuickTestPanel() {
  const models = useQuery({
    queryKey: ['admin', 'models'],
    queryFn: ({ signal }) => api<{ models: { name: string; mode: string }[] }>('/api/admin/models', { signal }),
  })
  const [model, setModel] = useState('')
  const [open, setOpen] = useState(false)
  const labelId = useId()
  const list = (models.data?.models ?? []).filter((m) => testable(m.mode))
  const mode = list.find((m) => m.name === model)?.mode
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2 text-base">
          <FlaskConical className="size-4" /> Quick test
        </CardTitle>
        <CardDescription>
          A short check of one model: a set of small tests each checked by a rule (a picture model by what it makes), and its capacity, answers at once raised until more do not make more. For a model under real load, use the load test.
        </CardDescription>
      </CardHeader>
      <CardContent className="flex flex-wrap items-end gap-3">
        <div className="grid gap-1.5">
          <span id={labelId} className="text-sm font-medium">Model</span>
          <Select value={model} onValueChange={setModel}>
            <SelectTrigger aria-labelledby={labelId} className="w-72">
              <SelectValue placeholder="The model to test" />
            </SelectTrigger>
            <SelectContent>
              {list.map((m) => (
                <SelectItem key={m.name} value={m.name}>{m.name}</SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>
        <Button disabled={!model} onClick={() => setOpen(true)}>
          <FlaskConical /> Test
        </Button>
        {open && model && mode && <ModelBenchDialog model={model} mode={mode} open={open} onOpenChange={setOpen} />}
      </CardContent>
    </Card>
  )
}
