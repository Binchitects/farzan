# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""deploy/services/studio/pixels.py: the node studio's picture work, with real Pillow (skipped where it is not installed)."""
from __future__ import annotations

import importlib.util
import unittest
from pathlib import Path

try:
    from PIL import Image
except ImportError:  # pragma: no cover
    Image = None

REPO = Path(__file__).resolve().parents[2]


@unittest.skipIf(Image is None, "Pillow is not installed")
class Pixels(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location("studio_pixels", REPO / "deploy/services/studio/pixels.py")
        cls.pixels = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.pixels)

    def run_op(self, op, params, *pictures):
        return self.pixels.apply(op, list(pictures) or [Image.new("RGB", (64, 32), "#336699")], params)

    def test_sizes_crops_and_turns(self):
        self.assertEqual(self.run_op("resize", {"width": "32"}).size, (32, 16))
        self.assertEqual(self.run_op("resize", {"width": "20", "height": "20", "fit": "cover"}).size, (20, 20))
        self.assertEqual(self.run_op("resize", {"scale": "2"}).size, (128, 64))
        self.assertEqual(self.run_op("crop", {"shape": "1:1"}).size, (32, 32))
        self.assertEqual(self.run_op("rotate", {"angle": "90"}).size, (32, 64))
        self.assertEqual(self.run_op("rotate", {"angle": "45"}).mode, "RGBA")
        self.assertEqual(self.run_op("frame", {"width": "0.25"}).size, (80, 48))

    def test_every_filter_keeps_the_size(self):
        for name in ("grayscale", "sepia", "invert", "blur", "sharpen", "edges", "emboss", "posterize", "pixelate", "vignette", "autocontrast"):
            self.assertEqual(self.run_op("filter", {"filter": name}).size, (64, 32), name)
        self.assertEqual(self.run_op("adjust", {"brightness": "1.5", "warmth": "0.5"}).size, (64, 32))

    def test_two_and_more_pictures(self):
        a, b = Image.new("RGB", (64, 32), "black"), Image.new("RGBA", (16, 16), (255, 0, 0, 255))
        self.assertEqual(self.run_op("blend", {"opacity": "1"}, a, b).getpixel((0, 0)), (255, 0, 0))
        self.assertEqual(self.run_op("overlay", {"size": "0.25", "across": "0", "down": "0"}, a, b).getpixel((1, 1)), (255, 0, 0))
        self.assertEqual(self.run_op("grid", {"across": "2", "gap": "4"}, a, a.copy()).size, (64 * 2 + 12, 32 + 8))
        self.assertEqual(self.run_op("caption", {"words": "Hello there, a long line that wraps"}).size, (64, 32))

    def test_what_cannot_be_done_says_so(self):
        for op, params in (("filter", {"filter": "nope"}), ("caption", {}), ("resize", {"scale": "x"}), ("blend", {})):
            with self.assertRaises(self.pixels.Bad, msg=op):
                self.run_op(op, params)


if __name__ == "__main__":
    unittest.main()
