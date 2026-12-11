# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
Qwen 4 without the checkpoint's own code. Its snapshot's tokenizer and processor are Python files in the repository
(auto_map), which Arena never runs (trust_remote_code stays off); Qwen ships a plain tokenizer with a Jinja chat template
beside them, in tokenizer-compat/. This makes a folder of links to the snapshot in which those take the tokenizer's
place, and the processor configs name the processor transformers has (Qwen 3 VL's, the same files and token names),
for vLLM and SGLang to load in the snapshot's place. The snapshot itself (mounted read-only) is not touched.
"""
from __future__ import annotations

import hashlib
import json
import os
import tempfile

COMPAT = "tokenizer-compat"
ARCHITECTURE = "Qwen4MoeForConditionalGeneration"
PROCESSORS = ("processor_config.json", "preprocessor_config.json", "video_preprocessor_config.json")
#: The checkpoint's own tokenizer, which the plain one stands in for.
OWN = ("tiktoken.model", "tokenizer_config.json")


def _json(path: str) -> dict:
    try:
        with open(path, encoding="utf-8") as f:
            data = json.load(f)
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
        return {}


def needed(model: str) -> bool:
    """Whether this is a Qwen 4 snapshot's folder with the plain tokenizer beside its own."""
    return (os.path.isfile(os.path.join(model, COMPAT, "tokenizer.json"))
            and ARCHITECTURE in (_json(os.path.join(model, "config.json")).get("architectures") or []))


def folder(model: str, root: str = "/tmp/arena-plain-tokenizer") -> str:
    """The folder to load in the snapshot's place: a new one each time, so a server starting never takes another's away."""
    os.makedirs(root, exist_ok=True)
    out = tempfile.mkdtemp(prefix=hashlib.sha256(model.encode()).hexdigest()[:16] + "-", dir=root)
    compat = os.path.join(model, COMPAT)
    plain = set(os.listdir(compat))
    for name in os.listdir(model):
        if name == COMPAT or name in plain or name in OWN or name.endswith(".py") or name in PROCESSORS:
            continue
        os.symlink(os.path.join(os.path.abspath(model), name), os.path.join(out, name))
    for name in plain:
        os.symlink(os.path.join(os.path.abspath(compat), name), os.path.join(out, name))
    for name in PROCESSORS:
        data = _json(os.path.join(model, name))
        if not data:
            continue
        data.pop("auto_map", None)
        if "processor_class" in data:
            data["processor_class"] = "Qwen3VLProcessor"
        with open(os.path.join(out, name), "w", encoding="utf-8") as f:
            json.dump(data, f)
    return out
