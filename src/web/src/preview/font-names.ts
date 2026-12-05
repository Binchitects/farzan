// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
/**
 * Each preview font by its plain name as well ('Inter' beside 'Inter Variable'): the name a page or a model writes.
 * Run on the built stylesheet (vite.preview.config.ts), quoted or not as the minifier left it.
 */
export function plainFontNames(css: string): string {
  const named = /font-family:\s*(["']?)([^;"'}]+?) Variable\1\s*;/
  const faces = css.match(/@font-face\s*{[^}]*}/g) ?? []
  return [css, ...faces.filter((f) => named.test(f)).map((f) => f.replace(named, "font-family:'$2';"))].join('\n')
}
