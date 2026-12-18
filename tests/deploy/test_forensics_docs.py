# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
tools/forensics-docs.py: the forensics pack's pages. A page is filed under its area and source, its heading names the source, the
release and the area, and it ends with its source and licence; event ids, rule ids, artifact names and RFCs are symbols; the guides
written for the pack and the links to what is not redistributable are pages too; a source that was not fetched is skipped. The fixture
(tests/fixtures/core-intel/forensics-sources) is a few made-up files in the layout --fetch makes.
"""
from __future__ import annotations

import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SOURCES = ROOT / "tests" / "fixtures" / "core-intel" / "forensics-sources"
FIXTURE = ROOT / "tests" / "fixtures" / "core-intel" / "packs" / "forensics"
spec = importlib.util.spec_from_file_location("forensics_docs", ROOT / "tools" / "forensics-docs.py")
fx = importlib.util.module_from_spec(spec)
spec.loader.exec_module(fx)


class Forensics(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with tempfile.TemporaryDirectory() as d:
            out = Path(d) / "forensics"
            cls.index = fx.write(SOURCES, out)
            cls.pages = {x["path"]: (out / x["path"]).read_text(encoding="utf-8") for x in cls.index["docs"]}
        cls.docs = {x["path"]: x for x in cls.index["docs"]}

    def names(self, path: str) -> set[str]:
        return {s["name"] for s in self.docs[path]["symbols"]}

    def test_The_committed_fixture_is_what_the_tool_writes(self):
        self.assertEqual(json.loads((FIXTURE / "index.json").read_text(encoding="utf-8")), self.index)
        for path, body in self.pages.items():
            self.assertEqual((FIXTURE / path).read_text(encoding="utf-8"), body, path)

    def test_A_page_says_its_source_release_area_and_licence(self):
        page = self.pages["detection/zeek/protocols/conn/main.zeek.md"]
        self.assertTrue(page.startswith("# Zeek conn.log fields (Zeek 8.0.0, log analysis and detection)\n"))
        self.assertIn("Source: Zeek 8.0.0, https://github.com/zeek/zeek/blob/master/scripts/base/protocols/conn/main.zeek (BSD-3-Clause", page)
        for path, body in self.pages.items():
            self.assertIn("\nSource: ", body, path)

    def test_Event_ids_rules_artifacts_and_RFCs_are_symbols(self):
        self.assertIn("4688", self.names("os/ossem-dd/windows/etw-providers/microsoft-windows-security-auditing/events/event-4688_v2.md"))
        self.assertEqual({"WindowsPrefetchFiles"}, self.names("os/artifacts/windowsprefetchfiles.md"))
        self.assertEqual({"RFC 3164", "RFC3164"}, self.names("methods/rfc/rfc3164.md"))
        sigma = self.names("detection/sigma/rules/windows/process_creation/proc_creation_win_susp_certutil_download.md")
        self.assertIn("Suspicious Certutil Download", sigma)
        self.assertIn("19b08b1c-861d-4e75-a1ef-ea0c1baf202b", sigma)
        self.assertIn("attack.t1105", sigma)

    def test_A_Zeek_log_lists_each_field_with_its_words(self):
        page = self.pages["detection/zeek/protocols/conn/main.zeek.md"]
        self.assertIn("### duration\n\nType: interval (optional)", page)
        self.assertIn("`id.orig_h`", page)
        self.assertEqual({"conn.log"}, self.names("detection/zeek/protocols/conn/main.zeek.md"))

    def test_An_RFC_keeps_its_text_without_its_page_furniture(self):
        page = self.pages["methods/rfc/rfc3164.md"]
        self.assertIn("no year and no", page)
        self.assertNotIn("[Page 1]", page)

    def test_The_guides_written_for_the_pack_and_the_links_are_pages(self):
        self.assertIn("show archive log config all", self.pages["device/vendors/cisco.md"])
        self.assertIn("ISO/IEC 27037", self.pages["methods/links/links.md"])

    def test_Wikipedia_is_cut_before_its_references_and_names_its_revision(self):
        page = self.pages["os/wikipedia/timestomping.md"]
        self.assertIn("oldid=1", page)
        self.assertIn("## Detection", page)
        self.assertNotIn("Nothing", page)

    def test_What_was_not_fetched_is_skipped_and_the_provenance_names_what_was(self):
        prov = self.index["provenance"]
        self.assertTrue(prov.startswith("zeek=v8.0.0,rfc="), prov)
        self.assertTrue(prov.endswith(",fixture=forensics1"), prov)
        self.assertIn(",wikipedia=", prov)
        self.assertIn(",guides=", prov)
        self.assertFalse([p for p in self.pages if p.startswith("tools/")])


if __name__ == "__main__":
    unittest.main()
