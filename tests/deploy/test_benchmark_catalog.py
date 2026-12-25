# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The benchmark catalog (benchmarks/): every manifest is complete and honest, the manual page is what the manifests say, the
release packs are the same every time, and every benchmark said to run has a converter proved on stand-in rows."""
import copy
import importlib.util
import pathlib
import tempfile
import unittest
import zipfile

ROOT = pathlib.Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("bc", ROOT / "tools" / "benchmark-catalog.py")
bc = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bc)
BUNDLES = ROOT / "tests" / "fixtures" / "public-benchmarks" / "bundles"


class Catalog(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.packs, cls.entries = bc.load()

    def test_every_manifest_passes_the_checks(self):
        self.assertEqual(bc.problems(self.packs, self.entries), [])

    def test_the_manual_page_is_what_the_manifests_say(self):
        self.assertTrue(bc.page_current(self.packs, self.entries)[0], "run: python3 tools/benchmark-catalog.py --write")

    def test_the_catalog_is_broad_and_covers_what_was_asked_for(self):
        keys = {e["benchmark"] for e in self.entries}
        asked = """swe-bench-verified swe-bench-lite swe-bench-multimodal swe-bench-pro swe-bench-multilingual aa-intelligence-index aa-briefcase
            mmlu mmlu-pro mmlu-redux gpqa-diamond hle aime-2024 aime-2025 hmmt-feb-2025 math-500 omni-math livecodebench humaneval mbpp
            humaneval-plus mbpp-plus bigcodebench aider-polyglot terminal-bench tau-bench tau2-bench bfcl ifeval ifbench simpleqa arc-agi-1
            arc-agi-2 longbench ruler mrcr mmmu mathvista chartqa docvqa gaia browsecomp osworld lmarena-elo xstest mgsm global-mmlu mteb beir
            librispeech vbench geneval""".split()
        self.assertEqual([k for k in asked if k not in keys], [])
        self.assertGreaterEqual(len(self.entries), 100)

    def test_a_benchmark_that_cannot_be_run_says_so_and_cites_its_score(self):
        external = [e for e in self.entries if e["status"] == "external-score-only"]
        self.assertTrue(external)
        for e in external:
            self.assertNotIn("converter", e["harness"], e["benchmark"])
            self.assertTrue(e["score"]["cite"].startswith("http") and e["score"]["reason"], e["benchmark"])
        self.assertIn("aa-briefcase", {e["benchmark"] for e in external})
        self.assertIn("lmarena-elo", {e["benchmark"] for e in external})

    def test_every_set_said_to_run_has_a_converter_proved_on_stand_in_rows_with_arenas_scorers(self):
        for e in self.entries:
            if e["status"] != "runs":
                continue
            kind = e["harness"]["converter"].split()[1]
            self.assertTrue(list(BUNDLES.glob(f"{kind}-*.zip")), f"{e['benchmark']}: no stand-in bundle for {kind}")
            self.assertTrue((BUNDLES / f"{kind}.reference.json").exists(), f"{e['benchmark']}: no reference answers for {kind}")

    def _broken(self, change):
        entries = copy.deepcopy(self.entries)
        change(next(e for e in entries if e["benchmark"] == "mmlu-pro"))
        return bc.problems(self.packs, entries)

    def test_the_checks_catch_what_they_are_for(self):
        def say(m):
            return lambda p: p.__setitem__("status", m)
        self.assertTrue(any("not one of" in x for x in self._broken(say("maybe"))))
        self.assertTrue(any("licence" in x for x in self._broken(lambda e: e["dataset"].__setitem__("licence", ""))))
        self.assertTrue(any("converter" in x for x in self._broken(lambda e: e["harness"].__setitem__("converter", "tools/public-benchmarks.py nothing"))))
        self.assertTrue(any("only 'runs'" in x for x in self._broken(lambda e: (e.__setitem__("status", "needs-harness"), e["harness"].__setitem__("missing", "x")))))
        self.assertTrue(any("needs the sandbox" in x for x in self._broken(lambda e: e["harness"].__setitem__("scorer", "code"))))
        self.assertTrue(any("external score" in x for x in self._broken(lambda e: (e.__setitem__("status", "external-score-only"), e["harness"].pop("converter"), e.__setitem__("score", {})))))
        self.assertTrue(any("missing" in x for x in self._broken(lambda e: (e.__setitem__("status", "convertible"), e["harness"].pop("converter")))))
        self.assertTrue(any("text only" in x for x in self._broken(lambda e: e.__setitem__("modality", "image"))))

    def test_the_release_packs_are_one_zip_a_pack_and_the_same_every_time(self):
        with tempfile.TemporaryDirectory() as a, tempfile.TemporaryDirectory() as b:
            self.assertEqual(bc.build(pathlib.Path(a)), len(self.packs))
            bc.build(pathlib.Path(b))
            self.assertEqual((pathlib.Path(a) / "SHA256SUMS").read_text(), (pathlib.Path(b) / "SHA256SUMS").read_text())
            with zipfile.ZipFile(pathlib.Path(a) / "benchmark-pack-knowledge.zip") as z:
                names = z.namelist()
            self.assertIn("knowledge/pack.yaml", names)
            self.assertIn("knowledge/mmlu-pro.yaml", names)


if __name__ == "__main__":
    unittest.main()
