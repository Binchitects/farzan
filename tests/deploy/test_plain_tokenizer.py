# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
Qwen 4 without its repository's code (deploy/services/vllm/plain_tokenizer.py): the plain tokenizer takes the place of
the checkpoint's own, the processor configs stop naming repository code, the weights are linked, and vLLM's and SGLang's
launchers load that folder.
"""
from __future__ import annotations

import importlib.util
import json
import sys
import tempfile
import unittest
from pathlib import Path

from support import REPO

SERVICES = REPO / "deploy" / "services"
sys.path.insert(0, str(SERVICES / "vllm"))
import plain_tokenizer  # noqa: E402


def load(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class PlainTokenizer(unittest.TestCase):
    def setUp(self) -> None:
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.model = Path(tmp.name) / "snapshot"
        (self.model / "tokenizer-compat").mkdir(parents=True)
        own = {"architectures": ["Qwen4MoeForConditionalGeneration"]}
        auto = {"processor_class": "Qwen4VLProcessor", "auto_map": {"AutoProcessor": "processing_qwen4.Qwen4VLProcessor"}, "patch_size": 16}
        for name, data in {"config.json": own, "tokenizer_config.json": {"auto_map": {}}, "preprocessor_config.json": auto,
                           "tokenizer-compat/tokenizer.json": {}, "tokenizer-compat/tokenizer_config.json": {"tokenizer_class": "TokenizersBackend"}}.items():
            (self.model / name).write_text(json.dumps(data))
        for name in ("model.safetensors", "tokenization_qwen4.py", "tiktoken.model"):
            (self.model / name).write_text("x")
        self.root = str(Path(tmp.name) / "views")

    def test_the_plain_tokenizer_stands_in_and_no_code_is_named(self) -> None:
        self.assertTrue(plain_tokenizer.needed(str(self.model)))
        out = Path(plain_tokenizer.folder(str(self.model), self.root))
        self.assertEqual(sorted(p.name for p in out.iterdir()),
                         ["config.json", "model.safetensors", "preprocessor_config.json", "tokenizer.json", "tokenizer_config.json"])
        self.assertEqual(json.loads((out / "tokenizer_config.json").read_text())["tokenizer_class"], "TokenizersBackend")
        self.assertEqual(json.loads((out / "preprocessor_config.json").read_text()), {"processor_class": "Qwen3VLProcessor", "patch_size": 16})
        self.assertEqual((out / "model.safetensors").resolve(), self.model / "model.safetensors")
        # The snapshot is as it was.
        self.assertIn("auto_map", json.loads((self.model / "preprocessor_config.json").read_text()))

    def test_other_models_are_left_as_they_are(self) -> None:
        (self.model / "config.json").write_text(json.dumps({"architectures": ["Qwen3ForCausalLM"]}))
        self.assertFalse(plain_tokenizer.needed(str(self.model)))
        self.assertFalse(plain_tokenizer.needed(str(self.model / "model.gguf")))

    def test_the_launchers_load_the_view(self) -> None:
        vllm = load("vllm_serve_q4", SERVICES / "vllm" / "serve.py")
        sglang = load("sglang_serve_q4", SERVICES / "sglang" / "serve.py")
        made = plain_tokenizer.folder
        plain_tokenizer.folder = lambda model: made(model, self.root)
        self.addCleanup(setattr, plain_tokenizer, "folder", made)
        args = vllm.args(["serve", str(self.model), "--port", "1"])
        self.assertEqual((args[2:], Path(args[1]).parent), (["--port", "1", "--tokenizer-mode", "hf"], Path(self.root)))
        args = sglang.args(["--model-path", str(self.model), "--port", "1"])
        self.assertEqual((Path(args[1]).parent, args[2:]), (Path(self.root), ["--port", "1"]))
        mine = ["serve", str(self.model), "--trust-remote-code"]
        self.assertEqual(vllm.args(mine), mine)


if __name__ == "__main__":
    unittest.main()
