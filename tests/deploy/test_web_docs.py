# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
tools/web-docs.py: the web pack's pages. MDN's macros keep a link's words and drop sidebars and tables, MDX loses its imports
and tag lines but not what is in code, headings that are code spans and MDN's titles are symbols, translations and other
frameworks' folders are left out, each source's licence travels as a page, and a source whose folder moved stops the build.
"""
from __future__ import annotations

import importlib.util
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[2] / "tools" / "web-docs.py"
spec = importlib.util.spec_from_file_location("web_docs", SCRIPT)
wd = importlib.util.module_from_spec(spec)
spec.loader.exec_module(wd)

LONG = "A sentence long enough that the page says something a search could use. " * 3


def build(files: dict[str, str], require_all: bool = False) -> tuple[dict[str, str], dict[str, dict]]:
    with tempfile.TemporaryDirectory() as d:
        raw, out = Path(d) / "raw", Path(d) / "out"
        raw.mkdir()
        for rel, text in files.items():
            f = raw / rel
            f.parent.mkdir(parents=True, exist_ok=True)
            f.write_text(text, encoding="utf-8")
        index = wd.write(raw, out, require_all=require_all)
        pages = {x["path"]: (out / x["path"]).read_text(encoding="utf-8") for x in index["docs"]}
        return pages, {x["path"]: x for x in index["docs"]}


def names(doc: dict) -> set[str]:
    return {s["name"] for s in doc["symbols"]}


class Mdn(unittest.TestCase):
    def test_Macros_keep_their_words_and_the_title_is_the_symbol(self):
        pages, docs = build({"mdn/files/en-us/web/api/window/fetch/index.md":
                             '---\ntitle: "Window: fetch() method"\nslug: Web/API/Window/fetch\npage-type: web-api-instance-method\n---\n'
                             '{{APIRef("Fetch API")}}\n\nReturns a {{jsxref("Promise")}} of a {{domxref("Response","response")}} for the {{HTMLElement("a")}} link.\n\n'
                             '## Browser compatibility\n\n{{Compat}}\n\n' + LONG})
        path = "mdn/web/api/window/fetch.md"
        self.assertIn("Returns a `Promise` of a `response` for the `<a>` link.", pages[path])
        self.assertNotIn("{{", pages[path])
        self.assertEqual({"Window.fetch", "fetch"}, names(docs[path]))
        self.assertEqual("https://developer.mozilla.org/en-US/docs/Web/API/Window/fetch", docs[path]["url"])


class Mdx(unittest.TestCase):
    def test_Imports_and_tag_lines_go_code_stays_and_code_span_headings_are_symbols(self):
        pages, docs = build({"react/src/content/reference/react/useState.md":
                             "---\ntitle: useState\n---\nimport {Note} from './note';\n\n<Intro>\n\n" + LONG +
                             "\n\n</Intro>\n\n### `useState(initialState)` {/*usestate*/}\n\n```js\nimport { useState } from 'react';\n<input />\n```\n"})
        page = pages["react/reference/react/useState.md"]
        self.assertNotIn("<Intro>", page)
        self.assertNotIn("./note", page)
        self.assertIn("import { useState } from 'react';\n<input />", page)
        self.assertEqual({"useState"}, names(docs["react/reference/react/useState.md"]))
        self.assertEqual("https://react.dev/reference/react/useState", docs["react/reference/react/useState.md"]["url"])
        self.assertTrue(page.startswith("# useState\n\nSource: react\n"))

    def test_Another_frameworks_pages_and_translations_are_left_out(self):
        pages, _ = build({"tanstack-query/docs/framework/react/overview.md": "# Overview\n\n" + LONG,
                          "tanstack-query/docs/framework/vue/overview.md": "# Overview\n\n" + LONG,
                          "antd/components/button/index.en-US.md": "---\ntitle: Button\n---\n" + LONG,
                          "antd/components/button/index.zh-CN.md": "---\ntitle: 按钮\n---\n" + LONG,
                          "antd/components/button/demo/basic.md": LONG})
        self.assertEqual(["antd/components/button/index.en-US.md", "licenses/antd.md", "licenses/tanstack-query.md",
                          "tanstack-query/framework/react/overview.md"], sorted(pages))


class Names(unittest.TestCase):
    def test_Calls_and_members_that_head_a_section_without_a_code_span_are_symbols(self):
        _, docs = build({"vue/src/api/core.md": "# Core\n\n" + LONG + "\n\n## ref() {#ref}\n\nText.\n",
                         "playwright/docs/src/api/class-page.md": "# Page\n\n" + LONG + "\n\n## async method: Page.goto\n\nText.\n"})
        self.assertEqual({"ref"}, names(docs["vue/api/core.md"]))
        self.assertEqual({"Page.goto", "page.goto"}, names(docs["playwright/api/class-page.md"]))

    def test_A_page_titled_by_an_API_defines_it_and_lint_rules_of_Bun_are_left_out(self):
        pages, docs = build({"tanstack-query/docs/framework/react/reference/useQuery.md": "---\ntitle: useQuery\n---\n" + LONG,
                             "bun/docs/lint/rules/x.md": LONG, "bun/docs/runtime/index.md": "# Runtime\n\n" + LONG})
        self.assertEqual({"useQuery"}, names(docs["tanstack-query/framework/react/reference/useQuery.md"]))
        self.assertIn("bun/runtime.md", pages)
        self.assertNotIn("bun/lint/rules/x.md", pages)

    def test_A_header_tag_titles_the_page_and_release_notes_are_left_out(self):
        pages, docs = build({"angular/adev/src/content/guide/signals/overview.md":
                             '<docs-decorative-header title="Angular Signals" imgSrc="x.svg"> <!-- lint -->\n' + LONG + "\n</docs-decorative-header>\n",
                             "angular/adev/src/content/guide/CHANGELOG.md": LONG})
        self.assertEqual("Angular Signals", docs["angular/guide/signals/overview.md"]["title"])
        self.assertNotIn("angular/guide/CHANGELOG.md", pages)


class Licences(unittest.TestCase):
    def test_A_sources_licence_file_is_a_page_of_the_pack(self):
        pages, _ = build({"vite/LICENSE": "MIT License\n\nCopyright (c) 2019-present, the authors", "vite/docs/guide/index.md": "# Guide\n\n" + LONG})
        self.assertIn("Copyright (c) 2019-present, the authors", pages["licenses/vite.md"])
        self.assertIn("under MIT", pages["licenses/vite.md"])

    def test_A_source_with_no_pages_stops_the_build(self):
        with self.assertRaises(SystemExit) as e:
            build({"vite/docs/guide/index.md": "# Guide\n\n" + LONG}, require_all=True)
        self.assertIn("its documentation moved", str(e.exception))

    def test_Every_source_is_openly_licensed_and_named_once(self):
        allowed = {"MIT", "ISC", "BSD-2-Clause", "Apache-2.0", "CC-BY-4.0", "CC-BY-SA-2.5", "CC-BY-SA-4.0"}
        self.assertEqual(set(), {s.licence for s in wd.SOURCES} - allowed)
        self.assertEqual(len(wd.SOURCES), len({s.name for s in wd.SOURCES}))


if __name__ == "__main__":
    unittest.main()
