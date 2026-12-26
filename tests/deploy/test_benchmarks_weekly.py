# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""tools/benchmarks-weekly.py: a bundle is checked before it is kept (loads, ids unique, not far fewer tasks than before), the
index and checksums list what was built, the recipes name real converter sets, and the timer's unit exists."""
from __future__ import annotations

import importlib.util
import json
import tempfile
import unittest
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, ROOT / "tools" / file)
    m = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(m)
    return m


bw = load("benchmarks_weekly", "benchmarks-weekly.py")
pb = load("public_benchmarks", "public-benchmarks.py")


def bundle(path: Path, n: int, dup: bool = False, manifest: dict | None = None) -> Path:
    m = manifest if manifest is not None else {"benchmark": "x", "name": "X", "version": f"1.{n}", "license": "MIT", "kind": "quality"}
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("benchmark.yaml", json.dumps(m))
        z.writestr("tasks.jsonl", "".join(json.dumps({"id": "t0" if dup else f"t{i}", "prompt": "p"}) + "\n" for i in range(n)))
    return path


class Checks(unittest.TestCase):
    def test_check_bundle(self):
        with tempfile.TemporaryDirectory() as d:
            d = Path(d)
            self.assertIsNone(bw.check_bundle(bundle(d / "a.zip", 100), None))
            self.assertIsNone(bw.check_bundle(bundle(d / "b.zip", 100), 110))
            self.assertIn("changed shape", bw.check_bundle(bundle(d / "c.zip", 50), 100))
            self.assertIn("duplicate", bw.check_bundle(bundle(d / "d.zip", 5, dup=True), None))
            self.assertIn("lacks", bw.check_bundle(bundle(d / "e.zip", 5, manifest={"benchmark": "x"}), None))
            (d / "f.zip").write_bytes(b"not a zip")
            self.assertIn("does not load", bw.check_bundle(d / "f.zip", None))

    def test_recipes_use_known_sets(self):
        for name, r in bw.load_recipes().items():
            self.assertIn(r["kind"], pb.SETS, name)
            self.assertEqual(1, sum(k in r for k in ("hf", "gh", "url")), name)
            if "hf" in r:
                self.assertTrue(r["files"], name)
            if "licence" not in r:
                self.assertIsNotNone(pb.SETS[r["kind"]][1], f"{name}: the converter has no licence of its own, the recipe must give one")

    def test_recipes_match_catalog_runs(self):
        import yaml
        runs = set()
        for f in (ROOT / "benchmarks").glob("*/*.yaml"):
            e = yaml.safe_load(f.read_text()) if f.name != "pack.yaml" else None
            if e and e.get("status") == "runs":
                runs.add(e["benchmark"])
        # A runs entry whose set is gated needs the user's own download (GPQA and the like): no recipe for it.
        gated = {e for e in runs if e not in bw.load_recipes() and self._gated(e)}
        self.assertEqual(set(), runs - set(bw.load_recipes()) - gated, "a `runs` catalog entry has no recipe in tools/benchmarks-weekly.py")

    @staticmethod
    def _gated(name: str) -> bool:
        import yaml
        for f in (ROOT / "benchmarks").glob(f"*/{name}.yaml"):
            return bool(yaml.safe_load(f.read_text())["dataset"].get("gated"))
        return False

    def test_index_and_sums(self):
        with tempfile.TemporaryDirectory() as d:
            old = bw.DATA
            bw.DATA = Path(d)
            try:
                state = {"bundles": {"x": {"file": "benchmark-data-x-1.5.zip", "name": "X", "tasks": 5, "licence": "MIT", "source": "https://h/x",
                                           "revision": "a" * 40, "sha256": "b" * 64, "built": "2026.12.26", "release": "benchmarks-2026.12.26"}}}
                bw.save_state(state)
                bw.write_index(state, "2026.12.26")
                idx = json.loads((Path(d) / "index.json").read_text())
                self.assertEqual("benchmark-data-x-1.5.zip", idx["bundles"]["x"]["file"])
                self.assertEqual(f"{'b' * 64}  benchmark-data-x-1.5.zip\n", (Path(d) / "SHA256SUMS").read_text())
                self.assertIn("| X |", (Path(d) / "README.md").read_text())
            finally:
                bw.DATA = old

    def test_timer_unit(self):
        timer = (ROOT / "tools/systemd/arena-benchmarks-weekly.timer").read_text()
        service = (ROOT / "tools/systemd/arena-benchmarks-weekly.service").read_text()
        self.assertIn("OnCalendar=Sat", timer)
        self.assertIn("Persistent=true", timer)
        self.assertIn("tools/benchmarks-weekly.py --drift --publish", service)


if __name__ == "__main__":
    unittest.main()
