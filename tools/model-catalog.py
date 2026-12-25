#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The Hugging Face models Arena fetches by itself, kept the same in the code, in tools/model-catalog.json and in the README.

    python3 tools/model-catalog.py            checks (offline): the repositories the code names are the ones the catalog lists, and the
                                              README's table is what the catalog says; exits 1, naming each difference
    python3 tools/model-catalog.py --write    renews the README's table from the catalog
    python3 tools/model-catalog.py --refresh  asks Hugging Face (small metadata requests, no model files) for each repository's
                                              licence, revision and the size of the files Arena fetches, and rewrites the catalog

The code names them in src/Llm.Api/Models/MediaModels.cs and Models3d.cs (the file servers and the speech server) and in the
first chat model, MODEL in deploy/.env.example and `model:` in the Helm values, and the sample files of the standalone Core Intel
(deploy/core-intel-standalone/env-samples/*.env, LLAMACPP_HF_REPO). A model an admin adds under Admin -> Models is
not here: any Hugging Face repository can be fetched from there. No benchmark scores are listed: Arena has measured none of
these models for quality (docs/benchmark-catalog.md says how to measure them).
"""
from __future__ import annotations

import argparse
import json
import re
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CATALOG = ROOT / "tools" / "model-catalog.json"
README = ROOT / "README.md"
SOURCES = [ROOT / "src/Llm.Api/Models/MediaModels.cs", ROOT / "src/Llm.Api/Models/Models3d.cs"]
START, END = "<!-- models:start -->", "<!-- models:end -->"
REPO = r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+"


def named_in_code():
    """repo -> the file names the code writes out (the ones it computes are not seen)."""
    repos, files = set(), {}
    for p in SOURCES:
        text = p.read_text()
        for m in re.finditer(rf'new\("({REPO})",\s*([\w"][^,)]*)', text):
            repos.add(m.group(1))
            if m.group(2).startswith('"'):
                files.setdefault(m.group(1), set()).add(m.group(2).strip('"'))
        for m in re.finditer(rf'ServerFile\("({REPO})"', text):
            repos.add(m.group(1))
        for m in re.finditer(rf'\(\w+,\s*"({REPO})",\s*"audio_', text):
            repos.add(m.group(1))
    for f in sorted((ROOT / "deploy/core-intel-standalone/env-samples").glob("*.env")):
        for m in re.finditer(rf"^LLAMACPP_HF_REPO=({REPO})", f.read_text(), re.M):
            repos.add(m.group(1))
    env = re.search(rf"^MODEL=({REPO})", (ROOT / "deploy/.env.example").read_text(), re.M)
    helm = re.search(rf"^model:\s*({REPO})", (ROOT / "deploy/helm/arena/values.yaml").read_text(), re.M)
    return repos, files, env and env.group(1), helm and helm.group(1)


def size(n):
    for unit, div in (("GB", 1e9), ("MB", 1e6), ("KB", 1e3)):
        if n >= div:
            v = n / div
            return f"{v:.0f} {unit}" if v >= 10 else f"{v:.1f} {unit}"
    return f"{n} B"


def render(models):
    rows = ["| Model | Hugging Face repository | Task | Size | Licence | Used for |", "|---|---|---|---|---|---|"]
    for m in models:
        lic = m.get("licence_table") or m["licence"]
        rows.append(f"| {m['model']} | [`{m['repo']}`](https://huggingface.co/{m['repo']}) | {m['task']} | {size(m['size_bytes'])} | {lic} | {m['used_by']}{'' if m['default_download'] else ' *' } |")
    default = sum(m["size_bytes"] for m in models if m["default_download"])
    return "\n".join([
        "", "These are the models Arena fetches from Hugging Face by itself: the first chat model and the models of the media, speech, knowledge and",
        "decision services you switch on, once at the first start (`DEFAULT_MODELS=download`) or from **Admin → Models → Default models**. Size is",
        f"the files it fetches, as Hugging Face lists them; with every service on they come to about {size(default)}. Any other repository can be added under **Admin → Models**.", "",
        *rows, "", "\\* Not among the default models: fetched only when an admin asks.", "",
        "Licences are those on each model's card, read on the date in [`tools/model-catalog.json`](tools/model-catalog.json); check them before you rely on a model, and the "
        "card of any model you add. No benchmark scores are listed: Arena has not measured these models for quality. Score yours under "
        "**Admin → Benchmarks** ([benchmark catalog](docs/benchmark-catalog.md)). `python3 tools/model-catalog.py` keeps this table, the catalog and the code the same.", ""])


def problems():
    models = json.loads(CATALOG.read_text())
    out = []
    repos, files, env, helm = named_in_code()
    listed = {m["repo"] for m in models}
    for r in sorted(repos - listed):
        out.append(f"the code names {r}, which tools/model-catalog.json does not list")
    for r in sorted(listed - repos - {x for x in (env, helm) if x}):
        out.append(f"tools/model-catalog.json lists {r}, which the code does not name")
    if env != helm:
        out.append(f"the first chat model differs: deploy/.env.example has {env}, the Helm values {helm}")
    if env and env not in listed:
        out.append(f"the first chat model {env} is not in the catalog")
    seen = set()
    for m in models:
        if m["repo"] in seen:
            out.append(f"{m['repo']} twice")
        seen.add(m["repo"])
        for k in ("model", "task", "used_by", "licence", "licence_from", "revision", "checked"):
            if not str(m.get(k, "")).strip():
                out.append(f"{m['repo']}: no {k}")
        if not isinstance(m.get("size_bytes"), int) or m["size_bytes"] < 0 or not m.get("files"):
            out.append(f"{m['repo']}: size_bytes and files are needed")
        for f in sorted(files.get(m["repo"], set()) - set(m.get("files", []))):
            out.append(f"{m['repo']}: the code fetches {f}, which the catalog's files do not list")
    text = README.read_text()
    if START not in text or END not in text:
        out.append(f"README.md has no {START} ... {END} section")
    elif text.split(START, 1)[1].split(END, 1)[0] != render(models):
        out.append("README.md's models table is not what the catalog says: run tools/model-catalog.py --write")
    return out


def write():
    text = README.read_text()
    head, rest = text.split(START, 1)
    _, tail = rest.split(END, 1)
    README.write_text(f"{head}{START}{render(json.loads(CATALOG.read_text()))}{END}{tail}")


def refresh():
    def get(u):
        with urllib.request.urlopen(urllib.request.Request(u, headers={"User-Agent": "model-catalog"}), timeout=30) as r:
            return json.load(r)
    models = json.loads(CATALOG.read_text())
    for m in models:
        info = get(f"https://huggingface.co/api/models/{m['repo']}")
        card = info.get("cardData") or {}
        lic = card.get("license") or next((t[8:] for t in info.get("tags", []) if t.startswith("license:")), None)
        tree = {f["path"]: f.get("size") or 0 for f in get(f"https://huggingface.co/api/models/{m['repo']}/tree/main?recursive=true") if f.get("type") == "file"}
        missing = [f for f in m["files"] if f not in tree]
        if missing:
            sys.exit(f"{m['repo']} no longer has {missing}")
        if lic:
            m["licence"], m["licence_from"] = lic, "model card on Hugging Face"
        m["revision"], m["gated"] = info["sha"], bool(info.get("gated"))
        if "mmproj" not in " ".join(m["files"]):
            m["size_bytes"] = sum(tree[f] for f in m["files"])
        print(f"{m['repo']}: {lic}, {size(m['size_bytes'])}")
    CATALOG.write_text(json.dumps(models, indent=1, ensure_ascii=False) + "\n")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--write", action="store_true")
    ap.add_argument("--refresh", action="store_true")
    a = ap.parse_args()
    if a.refresh:
        refresh()
        return
    if a.write:
        write()
    bad = problems()
    for b in bad:
        print("model-catalog:", b)
    if bad:
        sys.exit(1)
    print(f"model-catalog: {len(json.loads(CATALOG.read_text()))} models, 0 problem(s)")


if __name__ == "__main__":
    main()
