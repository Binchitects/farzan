# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
The loop add-on's vLLM plugin in the vLLM images (deploy/services/vllm.Dockerfile and vllm-pypi.Dockerfile), read without
building or pulling anything: the same commit and SHA-256 in both, the source fetched by the checked script, pip told not to
touch vLLM or torch, and the script refusing what it was not asked for.
"""
from __future__ import annotations

import os
import re
import subprocess
import sys
import unittest

from support import REPO

SERVICES = REPO / "deploy" / "services"
FETCH = SERVICES / "looped-fetch.py"
IMAGES = [SERVICES / "vllm.Dockerfile", SERVICES / "vllm-pypi.Dockerfile"]


def pins(text: str) -> tuple[str, str]:
    commit = re.search(r"(?m)^ARG LOOPED_COMMIT=([0-9a-f]{40})$", text)
    sha = re.search(r"(?m)^ARG LOOPED_SHA256=([0-9a-f]{64})$", text)
    assert commit and sha, "the plugin is not pinned by commit and SHA-256"
    return commit.group(1), sha.group(1)


class LoopedPluginTests(unittest.TestCase):
    def test_both_images_pin_the_same_commit_and_hash(self):
        self.assertEqual(pins(IMAGES[0].read_text()), pins(IMAGES[1].read_text()))

    def test_the_plugin_is_fetched_by_the_checked_script_and_installed_without_dependencies(self):
        for image in IMAGES:
            text = image.read_text()
            self.assertIn("COPY looped-fetch.py /tmp/looped-fetch.py", text, image.name)
            self.assertRegex(text, r"looped-fetch\.py /tmp/looped", image.name)
            self.assertRegex(text, r"pip install --no-deps /tmp/looped", image.name)
            self.assertIn("vllm.general_plugins", text, image.name)

    def test_the_script_refuses_without_its_pins_and_with_a_source_that_is_not_the_pinned_one(self):
        env = {k: v for k, v in os.environ.items() if not k.startswith("LOOPED_")}
        bare = subprocess.run([sys.executable, "-I", str(FETCH), "/nonexistent-dest"], env=env, capture_output=True, text=True)
        self.assertEqual(2, bare.returncode)
        self.assertIn("LOOPED_COMMIT and LOOPED_SHA256 are needed", bare.stderr)
        # It takes the hash from the environment and compares before unpacking anything (checked in the script's text:
        # the fetch itself needs the network).
        text = FETCH.read_text()
        self.assertLess(text.index("hashlib.sha256(data)"), text.index("extractall"))
        self.assertIn('filter="data"', text)


if __name__ == "__main__":
    unittest.main()
