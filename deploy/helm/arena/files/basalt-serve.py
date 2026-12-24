#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""
Basalt's server as the supervisor starts it (services/vllm/supervisor.sh, ENGINE_SERVER=basalt): `basalt serve` with the
app's arguments, the model's `.basalt` pack as its --model, the supervisor's name as its --alias, its host and port, its
one GPU and the key.

    serve.py /library/NAME.basalt --max-context N --max-running N --served-model-name NAME --host HOST --port PORT

- The pack is one `.basalt` file, or its first part (NAME-01.basalt: Basalt finds the others beside it).
- Basalt runs on NVIDIA Blackwell GPUs (compute capability 12.x) and Arena runs a model on one: the supervisor's
  CUDA_VISIBLE_DEVICES, one GPU, given to Basalt as its --gpu (nvidia-smi's number, which is how Basalt numbers them) and taken
  out of the environment, so Basalt does not number the GPUs again. More than one is refused.
- The key (VLLM_API_KEY, from the supervisor) goes to Basalt by a file of mode 0600 in a folder of its own (--api-key-file:
  Basalt takes its key on the command line only, and a command line is seen by every process), removed when it ends. Basalt asks it
  on /v1/*; /health needs none, which the supervisor reads to know it is ready (--health-loading 503: not ready while it loads).
- Nothing is written beside the pack or the image: the totals file is off, the engine's own folder (HOME) is /data.

Never run against a real Basalt by this project: no Blackwell GPU was at hand.
"""
from __future__ import annotations

import os
import shutil
import signal
import subprocess
import sys
import tempfile

BASALT = os.environ.get("BASALT_CLI", "/opt/basalt/bin/basalt")


def value(argv: list[str], flag: str) -> str | None:
    return argv[argv.index(flag) + 1] if flag in argv[:-1] else None


def serve_args(argv: list[str], gpus: str | None, key_file: str | None) -> list[str]:
    """`basalt serve`'s arguments for the supervisor's; a ValueError says why not."""
    if not argv or argv[0].startswith("--"):
        raise ValueError("the first argument is the model's .basalt pack")
    if not argv[0].lower().endswith(".basalt"):
        raise ValueError(f"Basalt runs .basalt packs, and {argv[0]} is not one")
    name = value(argv, "--served-model-name")
    if not name or not (value(argv, "--port") or "").isdigit():
        raise ValueError("--served-model-name and --port are the supervisor's, and both are needed")
    if any(a in ("--api-key", "--api-key-file", "--gpu", "--alias", "--model", "--config") for a in argv):
        raise ValueError("the key, the GPU, the name and the pack are the launcher's to give, not arguments")
    rest, skip = [], False
    for a in argv[1:]:
        if skip:
            skip = False
        elif a == "--served-model-name":
            skip = True
        else:
            rest.append(a)
    out = ["serve", "--model", argv[0], "--alias", name, "--health-loading", "503", "--totals-file", "none", *rest]
    if gpus:
        if "," in gpus:
            raise ValueError(f"Basalt runs a model on one GPU here, and this one was given {gpus}")
        out += ["--gpu", gpus]
    if key_file:
        out += ["--api-key-file", key_file]
    return out


def main(argv: list[str]) -> int:
    gpus = os.environ.pop("CUDA_VISIBLE_DEVICES", None)
    os.environ.pop("HIP_VISIBLE_DEVICES", None)
    key = os.environ.pop("VLLM_API_KEY", "")
    folder = tempfile.mkdtemp(prefix="basalt-key-")
    try:
        key_file = None
        if key:
            key_file = os.path.join(folder, "key")
            fd = os.open(key_file, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
            with os.fdopen(fd, "w") as f:
                f.write(key + "\n")
        try:
            args = serve_args(argv, gpus, key_file)
        except ValueError as e:
            print(f"serve.py: {e}", file=sys.stderr, flush=True)
            return 1
        os.environ.setdefault("HOME", "/data")
        # The key's file is named, never the key.
        print(f"serve.py: {BASALT} {' '.join(args)}", flush=True)
        child = subprocess.Popen([BASALT, *args])

        def forward(sig, _frame):
            if child.poll() is None:
                child.send_signal(sig)

        signal.signal(signal.SIGTERM, forward)
        signal.signal(signal.SIGINT, forward)
        return child.wait()
    finally:
        shutil.rmtree(folder, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
