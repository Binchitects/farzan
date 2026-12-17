<!-- SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial -->
<!-- Copyright (C) 2026 Binchitects -->
# Arena 8.10: the web UI, deslopped

Design brief. Written with the ui-ux-pro-max design data (style, palette, type, UX and chart searches for
"admin dashboard, chat, AI, enterprise, dense, calm"), then checked against screenshots of the live 8.8 UI
(light and dark, 1280 px; `src/web/e2e/shots.spec.ts` takes them).

## Who and how

A company's AI: an admin console and a chat product, open all day by many roles (people chatting, team leads,
admins, security and compliance, developers). Dense but calm. Used for hours, so quiet beats striking; read
quickly, so hierarchy beats decoration. Behaviour does not change: same features, routes, API calls,
permissions and keys.

## Direction

- Style: **Minimalism / Swiss**. The search's top match for enterprise apps, dashboards and professional tools:
  grid, whitespace, high contrast, flat surfaces, sharp or no shadows, clear type hierarchy.
- Dials: variance 2 (consistent, centred on the content), motion 3 (subtle, 150-250 ms, off for
  reduced-motion), density 8 (the pages are working tools: 8-32 px spacing steps, 36 px controls, 32 px rows).
- Palette: keep the tokens and the six colour themes. They are already oklch, contrast-computed
  (`themes.test.ts`) and the chart palette is validated against them. Slate neutrals + one blue accent +
  status colours that mean state only. No new colours.
- Type: **Inter Variable and JetBrains Mono, already shipped** (the search suggests Fira Sans/Code for
  dashboards: not worth a font download, and the stack is airgapped). Scale: 12 caption, 13 body in tables
  and dense lists, 14 body, 16 section title, 20 page title (24 only on Home). Tabular numerals for every number.
- Icons: lucide only, one stroke width, 16 px in text and controls. No emoji as icons.

## What "slop" means here, and the rule for each

| Found in the audit | Rule |
|---|---|
| A tiled owl logo behind every page and the sidebar | Brand pattern stays on the sign-in page and empty states only. Working surfaces are flat. |
| Cards in cards, bordered boxes around every block (Downloads, Engine, Services) | One level of container. A section is a heading and its content; a border only where it separates. Rows in lists are divided by hairlines, not boxed. |
| Stat tiles: five equal outlined boxes with icons, then an orphan row | Compact stat strip: label, value, hint; no icon tile; grid fills its row. |
| Home: nine equal cards with icon tiles and three-line blurbs | A dense list of destinations: icon, name, one short line. |
| Help text under every heading, several lines long | One line. Detail goes behind the page's help (already there) or a tooltip. |
| Two "AI can make mistakes" notices under one composer | One notice. |
| Radii: sm 30, md 193, lg 249, xl 76, 2xl 6, 3xl 1 | Three: 6 px controls (md), 8 px containers (lg), full for pills and avatars. xl and above are retired. |
| Text sizes 953 x `text-xs` against 1005 x `text-sm`: caption size used for real content | 12 px is for captions, badges and meta only; content is 13-14. |
| Floating "Assistant" button sits on top of tables and forms | Quiet icon button, smaller, still reachable; never covers a row's last column. |
| Shadows on cards and buttons | None on resting surfaces; a single shadow level for popovers and dialogs. |
| Mixed focus, hover and disabled looks | One focus ring (the token), one hover tint, one disabled opacity. |

## Rules for every page

1. Page = title (20 px), one line of description, actions on the right, content. Max two levels of nesting.
2. Spacing on a 4 px grid: 4, 8, 12, 16, 24, 32. Gaps between sections 24; inside a section 12-16.
3. Tables: 32-36 px rows, hairline row dividers, sticky header, right-aligned numbers, tabular figures, sorted
   column marked, empty and error states inside the table's own frame.
4. Forms: label above or beside consistently, one-line hint, error under the field in destructive-ink with an
   icon, primary action bottom-right of the form.
5. Empty states: icon, a sentence saying what goes here, the one action. Error states: what failed, what to do,
   Retry. Loading: skeletons of the real layout, never a bare spinner on a page.
6. Charts: the validated palette, direct labels or a legend, a tooltip, and a text or table alternative; no
   gradients or glow fills.
7. Accessibility must not go down: 4.5:1 text, 3:1 controls and focus, 24 px minimum targets (36 px default),
   visible focus on everything, labels on icon buttons, reduced motion honoured, keyboard order unchanged.
8. Dark and light first-class; 320 px reflow keeps working.

## Order of work

1. Shared layer: `styles/index.css` (radii, shadows, the pattern), `components/ui/*`, `components/app/stat.tsx`,
   `page-header.tsx`, `empty-state.tsx`, `data-table.tsx`, the shell (sidebar, top bar, Assistant button).
2. Chat (composer, notices, sidebar lists, empty state), Home.
3. Admin: Overview and Monitoring dashboards, Models, People and Access, Settings, Security, Tools.
4. Code pages, Media and Studio, Account.
5. Docs and screenshots that show the old look.

Measured by: before and after screenshots of the main pages in light, dark and two colour themes, the axe suites,
and the unit and browser tests staying green.
