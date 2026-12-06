#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Fetches the loop add-on's vLLM plugin (vllm-looped-qwen38, MIT) for the image build: the pinned commit's source, checked by its
SHA-256, its plugin folder unpacked to the folder named. Standard library only (a proxy in the environment is used).

    looped-fetch.py DEST     with LOOPED_COMMIT and LOOPED_SHA256 in the environment (the Dockerfile's build arguments)
"""
import hashlib
import io
import os
import sys
import tarfile
import urllib.request


def main(dest: str) -> int:
    commit, want = os.environ.get("LOOPED_COMMIT", ""), os.environ.get("LOOPED_SHA256", "")
    if not commit or not want:
        print("looped-fetch: LOOPED_COMMIT and LOOPED_SHA256 are needed", file=sys.stderr)
        return 2
    data = urllib.request.urlopen(f"https://github.com/jasontitus/loopedqwen/archive/{commit}.tar.gz", timeout=120).read()
    got = hashlib.sha256(data).hexdigest()
    if got != want:
        print(f"looped-fetch: the source is not the pinned one (sha256 {got}, wanted {want})", file=sys.stderr)
        return 1
    os.makedirs(dest, exist_ok=True)
    with tarfile.open(fileobj=io.BytesIO(data)) as t:
        members = []
        for m in t.getmembers():
            rest = m.name.split("/", 1)[-1]
            if m.isfile() and rest.startswith("vllm_looped_qwen38/"):
                # The plugin's own folder is the project to install: its pyproject.toml and its package at the top.
                m.name = rest.split("/", 1)[1]
                members.append(m)
        t.extractall(dest, members=members, filter="data")
    if not os.path.exists(os.path.join(dest, "pyproject.toml")) or not os.path.isdir(os.path.join(dest, "vllm_looped_qwen38")):
        print("looped-fetch: the plugin's folder is not in the source", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
