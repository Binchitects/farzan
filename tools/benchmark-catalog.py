#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The benchmark catalog (benchmarks/): checked, turned into its manual page, and packed for a release.

    python3 tools/benchmark-catalog.py check           validates every manifest and that docs/benchmark-catalog.md is current
    python3 tools/benchmark-catalog.py --write         renews the generated parts of docs/benchmark-catalog.md
    python3 tools/benchmark-catalog.py build --out D   one zip for each pack, and SHA256SUMS, in D (the benchmark release packs)

A manifest says what a benchmark is and whether Arena can run it; it holds no tasks and downloads nothing.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import re
import sys
import zipfile
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parent.parent
CATALOG = ROOT / "benchmarks"
PAGE = ROOT / "docs" / "benchmark-catalog.md"
STATUSES = {
    "runs": "Arena runs it: download the set, make a bundle with the tool, load it",
    "convertible": "four of Arena's scorers can grade it; the converter is not written yet",
    "needs-harness": "open data, but running it needs something Arena lacks (named in each entry)",
    "external-score-only": "cannot be run here (private, proprietary or human-voted): cite the published score",
}
SCORERS = {"exact", "regex", "code", "judge"}
KEY = re.compile(r"^[a-z0-9][a-z0-9._-]{0,79}$")
REQUIRED = ["benchmark", "name", "pack", "status", "summary", "task_type", "modality", "metric", "tasks", "dataset", "harness", "needs", "sources", "checked"]
DATASET = ["url", "licence", "licence_from", "download_bytes", "gated", "private"]
START, END = "<!-- catalog:start -->", "<!-- catalog:end -->"


def load():
    packs, entries = {}, []
    for d in sorted(p for p in CATALOG.iterdir() if p.is_dir()):
        packs[d.name] = yaml.safe_load((d / "pack.yaml").read_text())
        for f in sorted(d.glob("*.yaml")):
            if f.name != "pack.yaml":
                e = yaml.safe_load(f.read_text())
                e["_file"] = f
                entries.append(e)
    return packs, entries


def converter_sets():
    spec = importlib.util.spec_from_file_location("pb", ROOT / "tools" / "public-benchmarks.py")
    pb = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(pb)
    return pb.SETS, pb.READERS


def problems(packs, entries):
    out = []
    sets, _ = converter_sets()
    keys = {e.get("benchmark") for e in entries}
    seen = set()
    used_sets = set()
    for e in entries:
        k, f = e.get("benchmark"), e["_file"]
        where = f"{f.parent.name}/{f.name}"
        for r in REQUIRED:
            if r not in e:
                out.append(f"{where}: no '{r}'")
        if not isinstance(k, str) or not KEY.match(k) or f.stem != k:
            out.append(f"{where}: 'benchmark' must be the file's name, lower case")
        if k in seen:
            out.append(f"{where}: benchmark {k} twice")
        seen.add(k)
        if e.get("pack") != f.parent.name or e.get("pack") not in packs:
            out.append(f"{where}: 'pack' must be its folder, and the folder needs a pack.yaml")
        st = e.get("status")
        if st not in STATUSES:
            out.append(f"{where}: status {st!r} is not one of {sorted(STATUSES)}")
        d = e.get("dataset") or {}
        for r in DATASET:
            if r not in d:
                out.append(f"{where}: dataset has no '{r}'")
        if not str(d.get("licence", "")).strip() or not str(d.get("licence_from", "")).strip() and d.get("licence") not in ("not a dataset",):
            out.append(f"{where}: say the dataset's licence and where it was read ('not stated' is an answer; empty is not)")
        if d.get("download_bytes") is not None and not isinstance(d["download_bytes"], int):
            out.append(f"{where}: download_bytes is a number of bytes or null")
        if not isinstance(e.get("tasks"), (int, type(None))):
            out.append(f"{where}: tasks is a number or null")
        if not e.get("sources"):
            out.append(f"{where}: name where the facts were read ('sources')")
        h, needs = e.get("harness") or {}, e.get("needs") or []
        sc = h.get("scorer")
        if sc is not None and sc not in SCORERS:
            out.append(f"{where}: scorer {sc!r} is not one of {sorted(SCORERS)}")
        if st == "runs":
            conv = (h.get("converter") or "").split()
            if len(conv) != 2 or conv[0] != "tools/public-benchmarks.py" or conv[1] not in sets:
                out.append(f"{where}: 'runs' needs a converter that exists in tools/public-benchmarks.py")
            else:
                used_sets.add(conv[1])
            if not sc:
                out.append(f"{where}: 'runs' names its scorer")
            if "missing" in h:
                out.append(f"{where}: 'runs' misses nothing")
        else:
            if h.get("converter"):
                out.append(f"{where}: only 'runs' has a converter")
        if st in ("convertible", "needs-harness") and not h.get("missing"):
            out.append(f"{where}: say what is missing (harness.missing)")
        if st == "external-score-only":
            sc_ = e.get("score") or {}
            if not str(sc_.get("cite", "")).startswith("http") or not sc_.get("reason"):
                out.append(f"{where}: an external score cites a page and says why it cannot be run")
            if h.get("converter"):
                out.append(f"{where}: an external score has no runner")
        elif "score" in e:
            out.append(f"{where}: only 'external-score-only' has a score")
        if sc == "code" and "sandbox" not in needs:
            out.append(f"{where}: a code scorer needs the sandbox")
        if sc == "judge" and "judge" not in needs:
            out.append(f"{where}: a judge scorer needs a judge")
        if st == "runs" and e.get("modality") != "text":
            out.append(f"{where}: a bundle holds text only")
        lic = str(d.get("licence", ""))
        if re.search(r"-NC|GPL-", lic) and not (e.get("notes") or h.get("missing")):
            out.append(f"{where}: a non-commercial or copyleft licence needs a note")
    for e in entries:
        for c in e.get("components") or []:
            if c["benchmark"] not in keys:
                out.append(f"{e['_file'].name}: component {c['benchmark']} is not in the catalog")
    for s in sets:
        if s not in used_sets and s not in ("mmlu", "humaneval", "mbpp", "gsm8k") and not any(
                (e.get("harness") or {}).get("converter") == f"tools/public-benchmarks.py {s}" for e in entries):
            out.append(f"tools/public-benchmarks.py has the set {s}, which no catalog entry uses")
    for s in ("mmlu", "humaneval", "mbpp", "gsm8k"):
        if not any((e.get("harness") or {}).get("converter") == f"tools/public-benchmarks.py {s}" for e in entries):
            out.append(f"no catalog entry for the set {s}")
    return out


def size(n):
    if n is None:
        return "not measured"
    for unit, div in (("GB", 1e9), ("MB", 1e6), ("KB", 1e3)):
        if n >= div:
            v = n / div
            return f"{v:.0f} {unit}" if v >= 10 else f"{v:.1f} {unit}"
    return f"{n} B"


def cell(s):
    return str(s).replace("|", "/").replace("\n", " ")


def render(packs, entries):
    lines = []
    counts = {s: sum(1 for e in entries if e["status"] == s) for s in STATUSES}
    lines.append(f"{len(entries)} benchmarks in {len(packs)} packs: " + ", ".join(f"{counts[s]} `{s}`" for s in STATUSES) + ".")
    lines.append("")
    runs = [e for e in entries if e["status"] == "runs"]
    lines += ["### What to download to run the sets Arena can run", "",
              "Sizes are the data files on the source's main branch (read 2026-12-25), not the whole repository. Nothing is downloaded by Arena or by the catalog.", "",
              "| Set | Converter argument | Download | Licence | Gated |", "|---|---|---|---|---|"]
    for e in sorted(runs, key=lambda e: e["benchmark"]):
        d = e["dataset"]
        lines.append(f"| [{cell(e['name'])}]({d['url']}) | `{e['harness']['converter'].split()[1]}` | {size(d['download_bytes'])} | {cell(d['licence'])} | {'yes' if d['gated'] else 'no'} |")
    total = sum(e["dataset"]["download_bytes"] or 0 for e in runs)
    lines += ["", f"All of them together: about {size(total)} (MMLU's 170 MB is most of it).", ""]
    for pk, p in packs.items():
        lines += [f"### {p['name']} (`{pk}`)", "", p["description"], "",
                  "| Benchmark | Status | Tasks | Metric | Dataset licence | Needs |", "|---|---|---|---|---|---|"]
        for e in sorted((x for x in entries if x["pack"] == pk), key=lambda x: x["benchmark"]):
            d = e["dataset"]
            link = f"[{cell(e['name'])}]({d['url']})" if str(d.get("url") or "").startswith("http") else cell(e["name"])
            tasks = f"{e['tasks']:,}" if e["tasks"] else "-"
            needs = ", ".join(e["needs"]) or "-"
            lines.append(f"| {link} | `{e['status']}` | {tasks} | {cell(e['metric'])} | {cell(d['licence'])} | {cell(needs)} |")
        lines.append("")
    gaps = {}
    for e in entries:
        if e["status"] in ("convertible", "needs-harness"):
            for n in e["needs"]:
                gaps.setdefault(n, []).append(e["benchmark"])
    lines += ["### What is missing most", "", "What the sets that are not run yet need, and how many ask for it:", "", "| Needs | Benchmarks |", "|---|---|"]
    for n, ks in sorted(gaps.items(), key=lambda kv: (-len(kv[1]), kv[0])):
        lines.append(f"| {cell(n)} | {len(ks)}: {', '.join(f'`{k}`' for k in sorted(ks)[:6])}{', ...' if len(ks) > 6 else ''} |")
    return "\n".join(lines).rstrip() + "\n"


def page_current(packs, entries):
    text = PAGE.read_text() if PAGE.exists() else ""
    if START not in text or END not in text:
        return False, text
    head, rest = text.split(START, 1)
    _, tail = rest.split(END, 1)
    new = f"{head}{START}\n\n{render(packs, entries)}\n{END}{tail}"
    return new == text, new


def build(out):
    packs, entries = load()
    out.mkdir(parents=True, exist_ok=True)
    sums = []
    for pk in packs:
        target = out / f"benchmark-pack-{pk}.zip"
        with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
            for f in sorted((CATALOG / pk).glob("*.yaml")):
                info = zipfile.ZipInfo(f"{pk}/{f.name}", (2026, 1, 1, 0, 0, 0))  # fixed time: the same files give the same zip
                info.compress_type = zipfile.ZIP_DEFLATED
                z.writestr(info, f.read_bytes())
        sums.append(f"{hashlib.sha256(target.read_bytes()).hexdigest()}  {target.name}")
    (out / "SHA256SUMS").write_text("\n".join(sums) + "\n")
    return len(packs)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("command", nargs="?", default="check", choices=["check", "build"])
    ap.add_argument("--write", action="store_true", help="renew the generated parts of docs/benchmark-catalog.md")
    ap.add_argument("--out")
    a = ap.parse_args()
    packs, entries = load()
    if a.command == "build":
        if not a.out:
            sys.exit("build needs --out DIR")
        print(f"{build(Path(a.out))} packs written to {a.out}")
        return
    bad = problems(packs, entries)
    current, new = page_current(packs, entries)
    if a.write:
        if not bad:
            PAGE.write_text(new)
            print(f"{PAGE.relative_to(ROOT)} written")
            return
    elif not current:
        bad.append("docs/benchmark-catalog.md is not what the manifests say: run tools/benchmark-catalog.py --write")
    for b in bad:
        print("benchmark-catalog:", b)
    if bad:
        sys.exit(1)
    print(f"benchmark-catalog: {len(entries)} benchmarks in {len(packs)} packs, 0 problem(s)")


if __name__ == "__main__":
    main()
