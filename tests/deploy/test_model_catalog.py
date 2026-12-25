# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""tools/model-catalog.py: the README's table of the Hugging Face models Arena fetches, the catalog behind it and the code that
fetches them say the same; and the check fails when one of them moves without the others."""
import importlib.util
import json
import pathlib
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("mc", ROOT / "tools" / "model-catalog.py")
mc = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mc)


class ModelCatalog(unittest.TestCase):
    def test_the_readme_the_catalog_and_the_code_agree(self):
        self.assertEqual(mc.problems(), [])

    def test_the_code_names_the_first_chat_model_the_media_models_and_the_speech_models(self):
        repos, files, env, helm = mc.named_in_code()
        self.assertEqual(env, helm)
        self.assertIn(env, {m["repo"] for m in json.loads(mc.CATALOG.read_text())})
        for r in ("leejet/FLUX.2-klein-4B-GGUF", "nomic-ai/nomic-embed-text-v1.5-GGUF", "deepdml/faster-whisper-large-v3-turbo-ct2",
                  "VAST-AI/DetailGen3D", "convaiinnovations/laya", "Comfy-Org/Real-ESRGAN_repackaged"):
            self.assertIn(r, repos)
        self.assertIn("flux-2-klein-4b-Q4_0.gguf", files["leejet/FLUX.2-klein-4B-GGUF"])

    def test_a_model_the_code_fetches_but_the_catalog_lacks_is_found(self):
        original = mc.CATALOG.read_text()
        try:
            models = json.loads(original)
            mc.CATALOG.write_text(json.dumps([m for m in models if m["repo"] != "ResembleAI/chatterbox"]))
            bad = mc.problems()
            self.assertTrue(any("ResembleAI/chatterbox" in b and "does not list" in b for b in bad), bad)
            self.assertTrue(any("README.md's models table" in b for b in bad), bad)
        finally:
            mc.CATALOG.write_text(original)

    def test_a_table_edited_by_hand_is_found(self):
        original = mc.README.read_text()
        try:
            mc.README.write_text(original.replace("| mit |", "| gpl |", 1))
            self.assertTrue(any("not what the catalog says" in b for b in mc.problems()))
        finally:
            mc.README.write_text(original)

    def test_every_model_says_its_licence_where_it_was_read_and_its_size(self):
        for m in json.loads(mc.CATALOG.read_text()):
            self.assertTrue(m["licence"] and m["licence_from"] and m["files"], m["repo"])
            self.assertGreaterEqual(m["size_bytes"], 0)
        big = [m for m in json.loads(mc.CATALOG.read_text()) if m["repo"] == "ACE-Step/ACE-Step-v1-3.5B"][0]
        self.assertAlmostEqual(big["size_bytes"] / 1e9, 8.3, delta=0.1)  # the code's own comment says 8.3 GB


if __name__ == "__main__":
    unittest.main()
