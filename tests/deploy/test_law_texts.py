# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
tools/law-texts.py: copyright law as the law knowledge pack's pages. Each page's headings name the jurisdiction, the version and
that it is not advice; the provenance is of the words, not of the day they were fetched; an article is not lost to a footnote's
number; Circular 38A's wrapped country names are whole; a wrong identifier fails. The sources here are made up in the shapes of
the real ones.
"""
from __future__ import annotations

import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[2] / "tools" / "law-texts.py"
spec = importlib.util.spec_from_file_location("law_texts", SCRIPT)
law = importlib.util.module_from_spec(spec)
spec.loader.exec_module(law)


class LawTexts(unittest.TestCase):
    def writer(self, root: Path, retrieved: str, body: str):
        src, out = root / "src", root / "out"
        src.mkdir(parents=True)
        (src / "manifest.json").write_text(json.dumps({}))
        w = law.Writer(src, out)
        w.page("uk", "CDPA s 30", "UK CDPA s.30 — Quotation", "https://example.test/30", "revised text", retrieved, "OGL", body,
               [law.sym("CDPA s.30", "section", "CDPA", "Quotation")])
        w.page("uk", "CDPA s 30", "UK CDPA s.30 again", "https://example.test/30", "revised text", retrieved, "OGL", body,
               [law.sym("CDPA s.30", "section", "CDPA", "Quotation")])
        return out, w.finish()

    def test_A_pages_headings_carry_the_jurisdiction_the_version_and_the_notice(self):
        with tempfile.TemporaryDirectory() as d:
            out, index = self.writer(Path(d), "2026-12-07", "# not a heading\n~~~\nwords")
            text = (out / "uk/cdpa-s-30.md").read_text(encoding="utf-8")
            self.assertIn("## United Kingdom · revised text · retrieved 2026-12-07 · Legal information, not legal advice", text)
            self.assertIn("\\# not a heading\n\\~~~\nwords", text)
            self.assertIn("Source: https://example.test/30 (OGL).", text)
            self.assertEqual(["uk/cdpa-s-30.md", "uk/cdpa-s-30-2.md"], [x["path"] for x in index["docs"]])
            self.assertEqual([1, 0], [len(x["symbols"]) for x in index["docs"]], "one page answers a citation")

    def test_The_provenance_is_of_the_words_not_the_day_fetched(self):
        with tempfile.TemporaryDirectory() as d:
            first = self.writer(Path(d) / "a", "2026-12-07", "words")[1]["provenance"]
            later = self.writer(Path(d) / "b", "2026-12-14", "words")[1]["provenance"]
            changed = self.writer(Path(d) / "c", "2026-12-14", "other words")[1]["provenance"]
            self.assertEqual(first, later)
            self.assertNotEqual(first, changed)
            self.assertRegex(first, r"^uk=[0-9a-f]{10}$")

    def test_A_footnotes_number_before_an_articles_heading_does_not_hide_it(self):
        page = "<p>Article 50</p><p>Title one</p><p>1. Words.</p><p>(12)</p><p>Article 51</p><p>Title two</p><p>(a)</p><p>a point.</p>"
        _, articles, _ = law.eu_articles(law.html_lines(page))
        self.assertEqual([("50", "Title one"), ("51", "Title two")], [(n, t) for n, t, _ in articles])
        self.assertEqual(["(a) a point."], articles[1][2])

    def test_Circular_38As_names_may_wrap_and_carry_footnotes(self):
        text = ("International Copyright Relations of the United States 4\nAgreements and treaties\nAfghanistan\nNone\n"
                "Germany\nBerne (Paris) Dec. 5, 188721;\nand renewed Nov. 26, 1902;\nFTA15 May 15, 2012;\nWTO Jan. 1, 1995\nSaint Vincent and the\nGrenadines\nUCC Geneva Jan. 22, 1985\n")
        self.assertEqual({"Afghanistan": ["None"], "Germany": ["Berne (Paris) Dec. 5, 1887;", "and renewed Nov. 26, 1902;", "FTA May 15, 2012;", "WTO Jan. 1, 1995"],
                          "Saint Vincent and the Grenadines": ["UCC Geneva Jan. 22, 1985"]}, law.membership_blocks(text))

    def test_A_judgments_number_is_its_CELEX_and_a_case_file_must_name_its_case(self):
        self.assertEqual("62008CJ0005", law.celex_of_case("C-5/08"))
        self.assertEqual("62010CO0302", law.celex_of_case("C-302/10", "CO"))
        case = json.dumps({"name": "CAMPBELL v. ACUFF-ROSE MUSIC, INC.", "name_abbreviation": "Campbell v. Acuff-Rose"}).encode()
        self.assertTrue(law.names_the_case(case, "Acuff"))
        self.assertFalse(law.names_the_case(case, "Feist"))

    def test_A_judgments_date_heads_it_whatever_mark_follows(self):
        self.assertEqual("16 July 2009", law.judgment_date(["Case C-5/08", "received on 4 January 2008, in", "16 July 2009 (*)"]))
        self.assertEqual("26 April 2022", law.judgment_date(["ORDER", "26 April 2022 (", "*1", ")"]))
        self.assertEqual("", law.judgment_date(["made by decision of 16 June 2010, received"]))

    def test_Every_listed_source_group_is_written(self):
        self.assertEqual({"eu", "us", "uk", "ca", "au", "ie", "jp", "de", "es", "ch", "licences"}, set(law.GROUPS))
        written = {f.__name__ for f in law.STEPS}
        self.assertTrue({"summaries", "treaties", "eu", "cjeu", "us_code", "uk", "canada", "australia", "ireland", "japan", "germany",
                         "spain", "switzerland", "licences"} <= written)
        self.assertEqual(len(law.S.CJEU), len({c[0] for c in law.S.CJEU}))
        self.assertEqual(len(law.S.CAP), len({c[:3] for c in law.S.CAP}))


if __name__ == "__main__":
    unittest.main()
