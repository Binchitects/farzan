// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { useQuery } from '@tanstack/react-query'
import { useId } from 'react'
import { Checkbox } from '@/components/ui/checkbox'
import { skillsQuery } from '@/lib/skills'

/** The skills a step or a report follows: those the person may use, by name. */
export function SkillPicks({ value, onChange }: { value: string[]; onChange: (names: string[]) => void }) {
  const uid = useId()
  const skills = useQuery({ ...skillsQuery, retry: false })
  const usable = (skills.data?.skills ?? []).filter((s) => !s.off && !s.proposed)
  const names = [...new Set([...usable.map((s) => s.name), ...value])]
  return (
    <fieldset className="grid gap-1.5">
      <legend className="mb-1 text-sm font-medium">Skills it follows</legend>
      {names.length === 0 ? (
        <p className="text-xs text-muted-foreground">No skills yet (Workspace → Skills).</p>
      ) : (
        <div className="grid max-h-40 gap-1 overflow-y-auto rounded-lg border p-2">
          {names.map((name) => (
            <div key={name} className="flex items-center gap-2 text-sm">
              <Checkbox
                id={`${uid}-${name}`}
                checked={value.includes(name)}
                onCheckedChange={(on) => onChange(on ? [...value, name] : value.filter((x) => x !== name))}
              />
              <label htmlFor={`${uid}-${name}`}>{usable.find((s) => s.name === name)?.title ?? `/${name} (not one you may use)`}</label>
            </div>
          ))}
        </div>
      )}
    </fieldset>
  )
}
