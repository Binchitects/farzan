// SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
// Copyright (C) 2026 Binchitects
import { defineConfig, type Plugin } from 'vite'
import { plainFontNames } from './src/preview/font-names.ts'

// On the built stylesheet: the packages' own files, imported by fonts.css, are inlined before any plugin's transform sees them.
const fontNames: Plugin = {
  name: 'plain-font-names',
  generateBundle(_, bundle) {
    for (const file of Object.values(bundle)) {
      if (file.type === 'asset' && file.fileName.endsWith('.css') && typeof file.source === 'string') {
        file.source = plainFontNames(file.source)
      }
    }
  },
}

export default defineConfig({
  plugins: [fontNames],
  build: {
    outDir: 'dist',
    emptyOutDir: false,
    assetsDir: 'preview/assets',
    minify: process.env.NO_MINIFY ? false : 'oxc',
    assetsInlineLimit: 0,
    // Mermaid is one 5.5 MB file, loaded only for a diagram.
    chunkSizeWarningLimit: 6000,
    rolldownOptions: {
      input: 'preview.html',
      // lucide-react marks its files "use client", which means nothing here.
      onLog: (level, log, handler) => (log.code === 'MODULE_LEVEL_DIRECTIVE' ? undefined : handler(level, log)),
    },
  },
})
