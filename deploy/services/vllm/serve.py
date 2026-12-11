#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
vLLM's server as the supervisor starts it (services/vllm/supervisor.sh, ENGINE_SERVER=vllm): `vllm serve` with its arguments
as given. For a GGUF file from the library it first writes the model's config, tokenizer and generation config from the
file's own header (gguf_config.py), which vLLM's GGUF plugin reads, and names them with --tokenizer. Arguments that name a
tokenizer or a config already (a snapshot's) are left as they are. A file split in parts is named by its first part: the
plugin reads the others beside it. It also marks the process as serving one (ARENA_GGUF, read by the images' vLLM plugin) and
keeps vLLM from recording the weights' layout for direct reloads (VLLM_RELOAD_MODE=layerwise): the GGUF plugin's weights
are not filled in when the nightly's recording reads them, and the model would not load.

    serve.py serve /library/ORG/REPO/model-Q4_K_M.gguf --max-model-len 8192 ... --served-model-name NAME --host HOST --port PORT

A Qwen 4 snapshot is loaded with the plain tokenizer it ships beside its own, which is code of the repository
(plain_tokenizer.py).

A file transformers cannot read (an architecture it does not know) ends here with why, in the model's log.
"""
from __future__ import annotations

import os
import sys

import gguf_config
import plain_tokenizer


def args(argv: list[str]) -> list[str]:
    """`vllm serve`'s arguments: a GGUF file's config and tokenizer folder added (written first), a Qwen 4 snapshot's
    folder with its plain tokenizer in its place, else as given."""
    if (len(argv) >= 2 and argv[0] == "serve" and plain_tokenizer.needed(argv[1])
            and not gguf_config.named(argv, ("--tokenizer", "--tokenizer-mode", "--trust-remote-code"))):
        return ["serve", plain_tokenizer.folder(argv[1]), *argv[2:], "--tokenizer-mode", "hf"]
    if len(argv) < 2 or argv[0] != "serve" or not argv[1].lower().endswith(".gguf") or gguf_config.named(argv, ("--tokenizer", "--hf-config-path")):
        return argv
    folder = gguf_config.prepare(argv[1], "vLLM")
    return [*argv, "--tokenizer", folder] if folder else argv


def gguf_environment(argv: list[str]) -> None:
    """What a GGUF file's server needs in its environment, which vLLM's own processes take on."""
    if len(argv) >= 2 and argv[0] == "serve" and argv[1].lower().endswith(".gguf"):
        os.environ["ARENA_GGUF"] = "1"
        os.environ.setdefault("VLLM_RELOAD_MODE", "layerwise")


def main(argv: list[str]) -> int:
    gguf_environment(argv)
    try:
        run = args(argv)
    except ValueError as e:
        print(f"serve.py: {e}", file=sys.stderr, flush=True)
        return 1
    os.execvp("vllm", ["vllm", *run])
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
