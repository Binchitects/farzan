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

    def test_masks_are_white_where_they_should_be(self):
        def at(image, *xy):
            return self.pixels.ImageOps.grayscale(image.convert("RGB")).getpixel(xy)
        ellipse = self.run_op("mask_shape", {"soft": "0"})
        self.assertEqual((ellipse.size, at(ellipse, 32, 16), at(ellipse, 1, 1)), ((64, 32), 255, 0))
        down, right = self.run_op("mask_shape", {"shape": "fade down"}), self.run_op("mask_shape", {"shape": "fade right"})
        self.assertGreater(at(down, 32, 30), at(down, 32, 1) + 150)
        self.assertGreater(at(right, 62, 16), at(right, 1, 16) + 150)
        cut = Image.new("RGBA", (64, 32), (9, 9, 9, 0))
        cut.paste((200, 0, 0, 255), (0, 0, 32, 32))
        self.assertEqual([at(self.run_op("mask_clear", {}, cut), x, 5) for x in (5, 60)], [255, 0])
        self.assertEqual([at(self.run_op("mask_clear", {"which": "the background"}, cut), x, 5) for x in (5, 60)], [0, 255])
        half = Image.new("RGB", (64, 32), "black")
        half.paste("white", (0, 0, 32, 32))
        self.assertEqual([at(self.run_op("mask_bright", {}, half), x, 5) for x in (5, 60)], [255, 0])
        # Painted, and part of it rubbed out again (a width under 0).
        painted = self.run_op("mask_paint", {"strokes": "200:500,250 900,250;-200:900,250", "soft": "0"})
        self.assertEqual([at(painted, x, 16) for x in (5, 35, 58)], [0, 255, 0])
        self.assertEqual([at(self.run_op("mask_change", {"turn": "inside out"}, half), x, 5) for x in (5, 60)], [0, 255])
        self.assertEqual(at(self.run_op("mask_change", {"grow": "0.1"}, half), 35, 5), 255)
        self.assertEqual(at(self.run_op("mask_change", {"grow": "-0.1"}, half), 28, 5), 0)
        other = self.pixels.ImageOps.invert(half)
        self.assertEqual([at(self.run_op("mask_join", {"way": w}, half, other), 5, 5) for w in ("both", "where they meet", "the first without the second")], [255, 0, 255])
        self.assertEqual([self.run_op("mask_cut", {}, Image.new("RGB", (64, 32), "red"), half).getpixel((x, 5))[3] for x in (5, 60)], [255, 0])
        # The finder's scores (small): 0 is as likely as not.
        scores = Image.new("L", (16, 16), 0)
        scores.paste(230, (0, 0, 8, 16))
        self.assertEqual([at(self.run_op("mask_found", {}, Image.new("RGB", (64, 32)), scores), x, 5) > 128 for x in (5, 60)], [True, False])
        # Only half sure of a thing that is there (its best point 0.2, most of it -0.6): found whole; nothing over -5: nothing found.
        scores.paste(150, (0, 0, 8, 16))
        scores.paste(163, (0, 0, 1, 1))
        self.assertEqual([at(self.run_op("mask_found", {}, Image.new("RGB", (64, 32)), scores), x, 20) > 200 for x in (15, 60)], [True, False])
        self.assertLess(self.run_op("mask_found", {}, Image.new("RGB", (64, 32)), Image.new("L", (16, 16), 80)).convert("L").getextrema()[1], 10)

    def test_pictures_put_together_by_a_mask_and_made_ready_to_paint(self):
        red, blue, half = Image.new("RGB", (64, 32), "red"), Image.new("RGB", (10, 10), "blue"), Image.new("L", (64, 32), 0)
        half.paste(255, (0, 0, 32, 32))
        merged = self.run_op("merge", {}, red, blue, half)
        self.assertEqual([merged.getpixel((x, 5)) for x in (5, 60)], [(0, 0, 255), (255, 0, 0)])
        self.assertEqual(self.run_op("match", {}, Image.new("RGB", (8, 8), (10, 10, 10)), Image.new("RGB", (8, 8), (200, 90, 40))).getpixel((2, 2)), (200, 90, 40))
        for size in ((64, 32), (3000, 1010), (90, 1500)):
            picture = Image.new("RGB", size, "red")
            a, b = self.run_op("paint_picture", {}, picture), self.run_op("paint_mask", {}, picture, half)
            self.assertEqual(a.size, b.size)
            self.assertTrue(all(v % 16 == 0 and 64 <= v <= 1024 for v in a.size), a.size)
        a, b = self.run_op("extend_picture", {"right": "0.5"}, Image.new("RGB", (512, 512), "red")), self.run_op("extend_mask", {"right": "0.5"}, Image.new("RGB", (512, 512), "red"))
        self.assertEqual((a.size, b.size), ((768, 512), (768, 512)))
        self.assertEqual([b.getpixel((x, 250))[0] for x in (5, 400, 700)], [0, 0, 255])

    def test_what_cannot_be_done_says_so(self):
        for op, params in (("filter", {"filter": "nope"}), ("caption", {}), ("resize", {"scale": "x"}), ("blend", {}), ("mask_clear", {}), ("mask_paint", {}), ("mask_paint", {"strokes": "a:b"}), ("extend_picture", {}), ("merge", {})):
            with self.assertRaises(self.pixels.Bad, msg=op):
                self.run_op(op, params)


if __name__ == "__main__":
    unittest.main()
