#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Which new open models the stack's engines can run: the weekly check.

    tools/model-support.py                       the newest models of the main publishers, last 14 days
    tools/model-support.py --days 30             a longer look back
    tools/model-support.py --models A/B,C/D      these repositories (as well as the newest)
    tools/model-support.py --report FILE         the report written to FILE too

For each model it reads the architecture its config.json names (Hugging Face's API; nothing else is downloaded) and asks
the engines' own images, as this host has them, whether they know it: vLLM's model registry and SGLang's model classes by
that exact name, llama.cpp by the architecture names its library holds (matched on the model's type, so "likely").
A model no engine knows is a gap: exit 1, so a schedule can tell someone. HTTPS_PROXY is honoured; HF_TOKEN reads gated
repositories (a gated one is listed as unread without it).
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import re
import subprocess
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PUBLISHERS = ["Qwen", "nvidia", "tencent", "deepseek-ai", "mistralai", "google", "openai", "meta-llama", "zai-org",
              "moonshotai", "MiniMaxAI", "microsoft", "ibm-granite"]
# A model type llama.cpp's GGUF files call by another name (read from the files' headers).
GGUF_NAMES = {"qwen4moe": "qwen4exp"}
KINDS = ("text-generation", "image-text-to-text", "any-to-any")
# Copies of a model in another number format run as the original does: one row for the model is enough.
COPIES = re.compile(r"-(GGUF|FP8|FP4|NVFP4|AWQ|GPTQ|MLX|BF16|INT4|INT8|[248]bit|OMLX|Base)\b", re.I)


def get(url: str):
    headers = {"User-Agent": "arena-model-support"}
    if os.environ.get("HF_TOKEN"):
        headers["Authorization"] = f"Bearer {os.environ['HF_TOKEN']}"
    with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=40) as r:
        return json.load(r)


def newest(days: int) -> list[str]:
    since = (dt.datetime.now(dt.timezone.utc) - dt.timedelta(days=days)).isoformat()
    found: list[str] = []
    for who in PUBLISHERS:
        query = urllib.parse.urlencode({"author": who, "sort": "createdAt", "direction": "-1", "limit": "60"})
        try:
            rows = get(f"https://huggingface.co/api/models?{query}&full=true")
        except (urllib.error.URLError, TimeoutError) as e:
            print(f"  {who}: not read ({e})", file=sys.stderr)
            continue
        found += [m["id"] for m in rows
                  if m.get("createdAt", "") >= since and m.get("pipeline_tag") in KINDS and not COPIES.search(m["id"])]
    return sorted(set(found))


def architecture(repo: str) -> tuple[str | None, str | None]:
    try:
        c = get(f"https://huggingface.co/{repo}/raw/main/config.json")
    except (urllib.error.URLError, TimeoutError, json.JSONDecodeError):
        return None, None
    return (c.get("architectures") or [None])[0], c.get("model_type")


def in_image(image: str, *cmd: str) -> str:
    entry, *rest = cmd
    out = subprocess.run(["docker", "run", "--rm", "--entrypoint", entry, image, *rest], capture_output=True, text=True, timeout=600)
    return out.stdout if out.returncode == 0 else ""


def image(kind: str) -> str | None:
    """The newest of the engine's images on this host."""
    wanted = {"vllm": "arena-vllm", "sglang": "arena-sglang", "llamacpp": "ghcr.io/ggml-org/llama.cpp"}[kind]
    out = subprocess.run(["docker", "images", wanted, "--format", "{{.Repository}}:{{.Tag}}"], capture_output=True, text=True)
    tags = [t for t in out.stdout.split() if not t.endswith(":<none>")]
    if kind == "llamacpp":
        return max((t for t in tags if "server" in t), key=lambda t: int(re.sub(r"\D", "", t.rsplit("-", 1)[-1]) or 0), default=None)
    return max(tags, key=lambda t: [int(n) for n in re.findall(r"\d+", t)] or [0], default=None)


def vllm_knows(img: str) -> set[str]:
    code = "from vllm.model_executor.models.registry import ModelRegistry as R; print('\\n'.join(R.get_supported_archs()))"
    return set(in_image(img, "python3", "-c", code).split())


def sglang_knows(img: str) -> set[str]:
    code = ("import os,re,sglang\n"
            "root=os.path.join(os.path.dirname(sglang.__file__),'srt','models')\n"
            "for f in os.listdir(root):\n"
            "    if f.endswith('.py'): print('\\n'.join(re.findall(r'class (\\w+For\\w+)\\b', open(os.path.join(root,f),errors='ignore').read())))\n")
    return set(in_image(img, "python3", "-c", code).split())


def llamacpp_knows(img: str) -> set[str]:
    text = in_image(img, "sh", "-c", "cat /app/libllama*.so* | tr -c 'a-z0-9_.-' '\\n' | grep -E '^[a-z][a-z0-9_.-]{2,30}$' | sort -u")
    return {re.sub(r"[_.-]", "", w) for w in text.split()}


def main(argv: list[str]) -> int:
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    p.add_argument("--days", type=int, default=14)
    p.add_argument("--models", default="")
    p.add_argument("--report")
    a = p.parse_args(argv)
    images = {k: image(k) for k in ("vllm", "sglang", "llamacpp")}
    knows = {"vllm": vllm_knows(images["vllm"]) if images["vllm"] else set(),
             "sglang": sglang_knows(images["sglang"]) if images["sglang"] else set(),
             "llamacpp": llamacpp_knows(images["llamacpp"]) if images["llamacpp"] else set()}
    repos = sorted(set(newest(a.days)) | {m.strip() for m in a.models.split(",") if m.strip()})
    rows, gaps, unread = [], [], []
    for repo in repos:
        arch, model_type = architecture(repo)
        if not arch:
            unread.append(repo)
            continue
        flat = re.sub(r"[_.-]", "", (model_type or "").lower())
        by = [k for k in ("vllm", "sglang") if arch in knows[k]] + (["llama.cpp (likely)"] if flat and GGUF_NAMES.get(flat, flat) in knows["llamacpp"] else [])
        rows.append(f"| {repo} | {arch} | {', '.join(by) or '**none**'} |")
        if not by:
            gaps.append(repo)
    lines = [f"# Model support, {dt.date.today()}", "",
             "Engines: " + ", ".join(f"{k} `{v or 'not on this host'}`" for k, v in images.items()), "",
             "| model | architecture | engines that know it |", "|---|---|---|", *rows, "",
             f"{len(gaps)} of {len(rows)} no engine knows: {', '.join(gaps) or 'none'}."]
    if unread:
        lines.append(f"Not read (gated, no config.json, or the network): {', '.join(unread)}.")
    text = "\n".join(lines) + "\n"
    print(text)
    if a.report:
        Path(a.report).write_text(text, encoding="utf-8")
    return 1 if gaps else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
