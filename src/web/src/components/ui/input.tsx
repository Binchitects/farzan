// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import type { ComponentProps } from 'react'
import { cn } from '@/lib/utils'
import { useFieldControl } from './field'

export const fieldClass =
  'w-full min-w-0 rounded-md border border-border-strong border-b-input bg-card px-2.5 text-sm transition-[color,box-shadow,border-color] outline-none placeholder:text-muted-foreground focus-visible:border-b-2 focus-visible:border-b-primary focus-visible:ring-0 disabled:cursor-not-allowed disabled:opacity-50 aria-invalid:border-destructive aria-invalid:ring-destructive/20'

export function Input({ className, type = 'text', ...props }: ComponentProps<'input'>) {
  return <input type={type} {...useFieldControl()} className={cn(fieldClass, 'h-8 py-1 file:border-0 file:bg-transparent file:text-sm file:font-medium dark:scheme-dark', className)} {...props} />
}

export function Textarea({ className, ...props }: ComponentProps<'textarea'>) {
  return <textarea {...useFieldControl()} className={cn(fieldClass, 'min-h-20 py-2', className)} {...props} />
}
