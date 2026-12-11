# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
tools/qa-docs.py: the qa pack's pages. A page is filed under its area and tool, its heading names the tool, the release and
the area, and it ends with its source and licence; code is not taken for headings; includes are followed inside a checkout
only; the standards are catalogue entries without texts. The fixture (tests/fixtures/core-intel/qa-sources) is a few
made-up files in the layout --fetch makes.
"""
from __future__ import annotations

import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SOURCES = ROOT / "tests" / "fixtures" / "core-intel" / "qa-sources"
FIXTURE = ROOT / "tests" / "fixtures" / "core-intel" / "packs" / "qa"
spec = importlib.util.spec_from_file_location("qa_docs", ROOT / "tools" / "qa-docs.py")
qa = importlib.util.module_from_spec(spec)
spec.loader.exec_module(qa)


class Qa(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with tempfile.TemporaryDirectory() as d:
            out = Path(d) / "qa"
            cls.index = qa.write(SOURCES, out)
            cls.pages = {x["path"]: (out / x["path"]).read_text(encoding="utf-8") for x in cls.index["docs"]}
        cls.docs = {x["path"]: x for x in cls.index["docs"]}

    def names(self, path: str) -> set[str]:
        return {s["name"] for s in self.docs[path]["symbols"]}

    def test_The_committed_fixture_is_what_the_tool_writes(self):
        self.assertEqual(json.loads((FIXTURE / "index.json").read_text(encoding="utf-8")), self.index)
        for path, body in self.pages.items():
            self.assertEqual((FIXTURE / path).read_text(encoding="utf-8"), body, path)

    def test_A_page_says_its_tool_release_area_source_and_licence(self):
        page = self.pages["functional/playwright/actionability.md"]
        self.assertTrue(page.startswith("# Auto-waiting (Playwright 1.60.0, functional testing)\n"))
        self.assertIn("Source: Playwright 1.60.0, https://playwright.dev/docs/actionability (Apache-2.0).", page)
        self.assertIn("Languages: js", page)
        for path, body in self.pages.items():
            if not path.startswith("licenses/"):
                self.assertIn("\nSource: ", body, path)
                self.assertEqual(1, sum(1 for ln in qa.outside_fences(body, lambda x: x).split("\n") if ln.startswith("# ") and not self._fenced(body, ln)), path)

    @staticmethod
    def _fenced(body: str, line: str) -> bool:
        plain: list[str] = []
        qa.outside_fences(body, lambda x: plain.append(x) or x)
        return line not in plain

    def test_Code_and_markup_are_told_apart(self):
        jest = self.pages["unit/jest/api.md"]
        self.assertNotIn("import Tabs", jest)
        self.assertNotIn("<Tabs>", jest)
        self.assertIn("> Tip:\nKeep one behaviour per test.", jest)
        self.assertIn("const list: List<string> = [];\n# not a heading", jest)
        self.assertEqual({"test.each"}, self.names("unit/jest/api.md"))
        self.assertIn('extern "C" int LLVMFuzzerTestOneInput', self.pages["security/libfuzzer/libfuzzer.md"])

    def test_Included_code_comes_from_the_checkout_only(self):
        self.assertIn("wait.until(d -> revealed.isDisplayed());", self.pages["functional/selenium/waits.md"])
        self.assertNotIn("class Waits", self.pages["functional/selenium/waits.md"])
        self.assertIn("@Test void adds() {}", self.pages["unit/junit/writing-tests/annotations.md"])
        self.assertNotIn("tag::", self.pages["unit/junit/writing-tests/annotations.md"])
        self.assertIn("assert 1 + 1 == 2", self.pages["unit/pytest/reference.md"])
        with tempfile.TemporaryDirectory() as d:
            (Path(d) / "secret").write_text("outside", encoding="utf-8")
            (Path(d) / "checkout").mkdir()
            self.assertNotIn("outside", qa.rst_includes(".. literalinclude:: ../secret\n", Path(d) / "checkout", Path(d) / "checkout"))

    def test_WCAG_criteria_are_numbered_and_their_words_unchanged(self):
        self.assertEqual({"SC 1.1.1", "Contrast (Minimum)"}, self.names("accessibility/wcag/sc/contrast-minimum.md"))
        self.assertIn("Text has a contrast ratio of at least 4.5:1 against its background", self.pages["accessibility/wcag/sc/contrast-minimum.md"])
        self.assertEqual({"G18"}, self.names("accessibility/wcag/techniques/general/g18.md"))

    def test_The_standards_are_catalogue_entries_without_texts(self):
        page = self.pages["standards/iso/iso-iec-ieee-29119-4.md"]
        self.assertIn("it is not in this pack", page)
        self.assertIn("## ISO/IEC/IEEE 29119-4:2015", page)
        self.assertFalse([p for p in self.pages if "9001" in p])  # not a testing standard

    def test_What_a_site_adds_to_its_pages_is_not_taken_for_text(self):
        jest = self.pages["unit/jest/api.md"]
        self.assertNotIn("DocsImage", jest)
        self.assertNotIn("A picture", jest)
        self.assertIn("Text after the picture.", jest)
        self.assertIn("https://jestjs.io/docs/api (MIT)", jest)  # the page's id, not its file
        self.assertIn("## 1. Samplers", self.pages["performance/jmeter/component_reference.md"])  # an entity of the manual's own
        markup = qa.wcag_markup('{% include "understanding/techniques.html" %} {% include "./img/a.svg" %}', "https://example.org/u")
        self.assertIn("Not copied here: the list of associated techniques, on the published page, https://example.org/u", markup)
        self.assertNotIn("{%", markup)
        self.assertEqual("## 1.1 Authority", qa.nist_markdown("1.1\n\nAuthority\n").split("\n")[0].replace("###", "##"))

    def test_The_newest_release_is_taken_by_its_numbers(self):
        tags = "a\trefs/tags/v9.9.0\nb\trefs/tags/v10.1.0\nc\trefs/tags/v11.0.0-beta.1\n"
        git, qa.dev.git = qa.dev.git, lambda *args, **kw: tags
        try:
            self.assertEqual("v10.1.0", qa.newest_tag("any/repo", r"v(\d+\.\d+\.\d+)"))
        finally:
            qa.dev.git = git


if __name__ == "__main__":
    unittest.main()
