# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""deploy/services/studio/server.py: how a text is cut for the voice model, which models are there, and one at a time,
with torch, FastAPI and the audio libraries stubbed (no GPU, no models)."""
from __future__ import annotations

import importlib.util
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest import mock

REPO = Path(__file__).resolve().parents[2]


def _stubs() -> dict[str, types.ModuleType]:
    class App:
        def __init__(self, **_):
            pass

        def _keep(self, *_, **__):
            return lambda f: f

        get = post = exception_handler = _keep

    torch = types.ModuleType("torch")
    torch.cuda = types.SimpleNamespace(is_available=lambda: False, empty_cache=lambda: None, mem_get_info=lambda: (0, 0))
    torch.OutOfMemoryError = type("OutOfMemoryError", (Exception,), {})
    fastapi = types.ModuleType("fastapi")
    fastapi.FastAPI, fastapi.Request = App, object
    responses = types.ModuleType("fastapi.responses")
    responses.JSONResponse = responses.Response = object
    concurrency = types.ModuleType("fastapi.concurrency")
    concurrency.run_in_threadpool = None
    pil = types.ModuleType("PIL")
    pil.Image = types.ModuleType("PIL.Image")
    return {
        "torch": torch, "fastapi": fastapi, "fastapi.responses": responses, "fastapi.concurrency": concurrency, "three_d": types.ModuleType("three_d"), "refine_3d": types.ModuleType("refine_3d"), "pixels": types.ModuleType("pixels"), "numpy": types.ModuleType("numpy"),
        "soundfile": types.ModuleType("soundfile"), "PIL": pil, "PIL.Image": pil.Image,
    }


with mock.patch.dict(sys.modules, _stubs()):
    spec = importlib.util.spec_from_file_location("studio_server", REPO / "deploy/services/studio/server.py")
    server = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(server)


class Pieces(unittest.TestCase):
    def test_sentences_are_put_together_up_to_the_most_and_long_ones_cut_at_a_space(self):
        self.assertEqual(server._pieces("One. Two! Three?", most=10), ["One. Two!", "Three?"])
        self.assertEqual(server._pieces("Hello there.  ", most=280), ["Hello there."])
        long = " ".join(["word"] * 40)
        pieces = server._pieces(long, most=50)
        self.assertTrue(all(len(p) <= 50 for p in pieces))
        self.assertEqual(" ".join(pieces), long)
        self.assertEqual(server._pieces("   "), [])


class Models(unittest.TestCase):
    def test_a_model_is_there_only_with_all_its_files_and_one_missing_is_refused_with_how_to_get_it(self):
        with tempfile.TemporaryDirectory() as d, mock.patch.object(server, "STUDIO_DIR", d):
            self.assertFalse(server._present("cutout"))
            folder = Path(d) / "birefnet-lite"
            folder.mkdir()
            for f in server.MODELS["cutout"][1][:-1]:
                (folder / f).write_text("")
            self.assertFalse(server._present("cutout"))
            (folder / server.MODELS["cutout"][1][-1]).write_text("")
            self.assertTrue(server._present("cutout"))
            with self.assertRaises(server.Refused) as refused:
                server._load("voice")
            self.assertEqual(refused.exception.status, 503)
            self.assertIn("Admin → Models", str(refused.exception))

    def test_the_segmenting_model_missing_is_refused_with_how_to_get_it(self):
        with tempfile.TemporaryDirectory() as d, mock.patch.object(server, "STUDIO_DIR", d), mock.patch.object(server, "_segmenter", None):
            self.assertFalse(server._present("segment"))
            with self.assertRaises(server.Refused) as refused:
                server._segment_model()
            self.assertEqual(refused.exception.status, 503)
            self.assertIn("Admin → Models", str(refused.exception))

    def test_loading_one_unloads_the_other_first(self):
        with mock.patch.dict(server._loaded, {"music": object()}, clear=True), mock.patch.object(server, "_present", return_value=True), \
                mock.patch.object(server, "_free_mb", return_value=1000):
            # Not enough GPU memory for the voice model: refused, and music was unloaded to make room first.
            with self.assertRaises(server.Refused) as refused:
                server._load("voice")
            self.assertIn("1,000 MB free", str(refused.exception))
            self.assertEqual(server._loaded, {})

    def test_a_model_loads_on_the_gpu_with_the_most_free_memory_not_the_first(self):
        for free in ([3000, 9000], [1000, 2000, 8000, 4000], [5000, 1000, 1000, 1000, 1000, 1000, 6000, 1000]):
            chosen = []
            cuda = types.SimpleNamespace(is_available=lambda: True, empty_cache=lambda: None, device_count=lambda f=free: len(f),
                                         set_device=chosen.append, mem_get_info=lambda i=None, f=free, c=chosen: (f[(c[-1] if c else 0) if i is None else i] << 20, 0))
            with self.subTest(gpus=len(free)), mock.patch.object(server, "DEVICE", "cuda"), mock.patch.object(server.torch, "cuda", cuda), \
                    mock.patch.dict(server._loaded, {}, clear=True), mock.patch.object(server, "_present", return_value=True), \
                    mock.patch.dict(server.MODELS, {"voice": ("chatterbox", [], 99999)}):
                # Too big for any of them: refused, but told the free memory of the GPU it chose (CUDA's own is the first).
                with self.assertRaises(server.Refused) as refused:
                    server._load("voice")
                self.assertEqual(chosen, [free.index(max(free))])
                self.assertIn(f"{max(free):,} MB free", str(refused.exception))

    def test_the_music_model_loads_on_the_gpu_chosen_not_on_gpu_0(self):
        # ACE-Step does not follow the current device: it puts itself on cuda:{device_id}, 0 unless told.
        given = []
        acestep = types.ModuleType("acestep")
        acestep.pipeline_ace_step = types.ModuleType("acestep.pipeline_ace_step")
        acestep.pipeline_ace_step.ACEStepPipeline = lambda **kw: given.append(kw) or object()
        free, chosen = [1000, 9000], []
        cuda = types.SimpleNamespace(is_available=lambda: True, empty_cache=lambda: None, device_count=lambda: len(free), set_device=chosen.append,
                                     current_device=lambda: chosen[-1], mem_get_info=lambda i=None: (free[chosen[-1] if i is None else i] << 20, 0))
        with mock.patch.dict(sys.modules, {"acestep": acestep, "acestep.pipeline_ace_step": acestep.pipeline_ace_step, "torchaudio": types.ModuleType("torchaudio")}), \
                mock.patch.object(server, "DEVICE", "cuda"), mock.patch.object(server.torch, "cuda", cuda), mock.patch.dict(server._loaded, {}, clear=True), \
                mock.patch.object(server, "_present", return_value=True), mock.patch.dict(server.MODELS, {"music": ("ace-step", [], 100)}):
            server._load("music")
        self.assertEqual(chosen, [1])
        self.assertEqual(given[0]["device_id"], 1)


if __name__ == "__main__":
    unittest.main()


class Library3d(unittest.TestCase):
    """The 3D models are the app's: each says its engine, folder and memory, and is kept under its folder."""

    def test_a_3d_model_is_there_when_its_folder_holds_its_engines_files_and_is_loaded_by_its_engine(self):
        with tempfile.TemporaryDirectory() as d, mock.patch.dict(server._specs, {}, clear=True), mock.patch.dict(server._loaded, {}, clear=True):
            folder = Path(d) / "my-triposr"
            folder.mkdir()
            kind = "3d:studio/my-triposr"
            server._specs[kind] = ("triposr", str(folder), 3500)
            self.assertFalse(server._present(kind))
            for f in server.ENGINES_3D["triposr"]:
                (folder / f).parent.mkdir(parents=True, exist_ok=True)
                (folder / f).write_text("")
            self.assertTrue(server._present(kind))
            loaded = []
            with mock.patch.object(server.three_d, "load", lambda engine, path, device: loaded.append((engine, path)) or object(), create=True), \
                    mock.patch.object(server, "_free_mb", return_value=20000):
                server._load(kind)
            self.assertEqual(loaded, [("triposr", str(folder))])
            self.assertIn(kind, server._loaded)

    def test_a_3d_model_asks_for_the_memory_the_app_says_and_is_refused_with_the_free_memory(self):
        with mock.patch.dict(server._specs, {"3d:studio/big": ("triposg", "/nowhere", 9000)}, clear=True), mock.patch.dict(server._loaded, {}, clear=True), \
                mock.patch.object(server, "_present", return_value=True), mock.patch.object(server, "_free_mb", return_value=8000):
            with self.assertRaises(server.Refused) as refused:
                server._load("3d:studio/big")
            self.assertIn("8,000 MB free", str(refused.exception))
            self.assertIn("9,000 MB", str(refused.exception))

    def test_a_refiner_is_loaded_as_one_and_neither_kind_is_asked_for_the_others_work(self):
        made = []
        with mock.patch.dict(server._specs, {"3d:studio/fine": ("detailgen3d", "/fine", 6000)}, clear=True), mock.patch.dict(server._loaded, {}, clear=True), \
                mock.patch.object(server, "_present", return_value=True), mock.patch.object(server, "_free_mb", return_value=20000), \
                mock.patch.object(server.refine_3d, "Refiner", lambda path, device: made.append(path) or object(), create=True):
            server._load("3d:studio/fine")
        self.assertEqual(made, ["/fine"])
        makers = [e for e in server.ENGINES_3D if e not in server.REFINERS]
        self.assertEqual(server._asked3d({}, makers)[1][0], "triposg")
        self.assertEqual(server._asked3d({"faces": 5, "seed": -1}, list(server.REFINERS))[2:], (1_000, 2**32 - 1))
        for body, engines in (({"engine": "detailgen3d"}, makers), ({"engine": "triposg"}, list(server.REFINERS)), ({"folder": "studio/../../etc"}, makers), ({"folder": "/etc"}, makers), ({"faces": "many"}, makers)):
            with self.assertRaises(server.Refused) as refused:
                server._asked3d(body, engines)
            self.assertEqual(refused.exception.status, 400)

    def test_the_engines_the_image_has_code_for_are_told_in_health(self):
        self.assertEqual(set(server.ENGINES_3D), {"triposr", "triposg", "detailgen3d"})
