#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Measure the embedder as a lookup for the questionnaire workbench, and pick its similarity threshold.

Run it where the embed module answers (the stack's host). It reads the controls (docs/compliance/controls.yaml) and the
hand-labelled questions (docs/measurements/questionnaire-questions.json), embeds both the way the app does (same prefixes),
and reports, per cut-off on the cosine of the best control:
  - how often the best control is the right one (first) and a right one is in the best three,
  - how many questions that nothing answers still find something (false finds).
It then names the lowest cut-off with no false finds, which is the number to set; the words lookup (PassageIndex) and the
embedder are then combined by the app with that number.

  EMBED_URL=http://embed:8080 EMBED_MODEL=<model name> python3 tools/questionnaire-embedder.py --out docs/measurements/questionnaire-embedder.md
  python3 tools/questionnaire-embedder.py --fake      # no network: a word-hash stand-in, to check the script itself (numbers mean nothing)

Environment: EMBED_URL (default http://embed:8080), EMBED_MODEL (as the app's Knowledge:EmbedModel), EMBED_KEY (if the server
needs one; never printed), EMBED_QUERY_PREFIX / EMBED_DOCUMENT_PREFIX (defaults as the app's). Standard library plus PyYAML only.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import re
import sys
import urllib.error
import urllib.request
from pathlib import Path

import yaml

ROOT = Path(__file__).resolve().parent.parent
BATCH = 32
MAX_CHARS = 6000


def passages(controls_file: Path) -> list[dict]:
    """One passage per control, as Questionnaires.ControlPassages builds it."""
    data = yaml.safe_load(controls_file.read_text(encoding="utf-8"))
    out = []
    for c in data["controls"]:
        text = str(c.get("meets", "")).strip()
        serves = "; ".join(f"{k} {', '.join(map(str, v))}" for k, v in (c.get("frameworks") or {}).items())
        if serves:
            text += "\nServes: " + serves
        if str(c.get("operator") or "").strip():
            text += "\nThe company's part: " + str(c["operator"]).strip()
        out.append({"id": c["id"], "text": f"{c['id']} {c['title']}\n{text}"})
    return out


def embed_http(texts: list[str], url: str, model: str, key: str | None) -> list[list[float]]:
    vectors: list[list[float]] = []
    for start in range(0, len(texts), BATCH):
        batch = [t[:MAX_CHARS] for t in texts[start:start + BATCH]]
        req = urllib.request.Request(
            url.rstrip("/") + "/v1/embeddings",
            data=json.dumps({"model": model, "input": batch}).encode(),
            headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + key} if key else {})},
        )
        try:
            with urllib.request.urlopen(req, timeout=120) as r:  # noqa: S310 (the operator's own embedder)
                body = json.load(r)
        except (urllib.error.URLError, TimeoutError) as e:
            sys.exit(f"the embedder could not be reached at {url}: {e}")
        data = sorted(body.get("data", []), key=lambda d: d.get("index", 0))
        if len(data) != len(batch):
            sys.exit("the embedder's answer has no vector for each text")
        vectors += [d["embedding"] for d in data]
    return [unit(v) for v in vectors]


def embed_fake(texts: list[str]) -> list[list[float]]:
    """Hashed bag of words: only to prove the script runs; it says nothing about any real embedder."""
    out = []
    for t in texts:
        v = [0.0] * 256
        for w in re.findall(r"[a-z]{3,}", t.lower()):
            v[int(hashlib.md5(w.encode()).hexdigest(), 16) % 256] += 1.0
        out.append(unit(v))
    return out


def unit(v: list[float]) -> list[float]:
    n = math.sqrt(sum(x * x for x in v)) or 1.0
    return [x / n for x in v]


def dot(a: list[float], b: list[float]) -> float:
    return sum(x * y for x, y in zip(a, b))


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--controls", type=Path, default=ROOT / "docs/compliance/controls.yaml")
    ap.add_argument("--questions", type=Path, default=ROOT / "docs/measurements/questionnaire-questions.json")
    ap.add_argument("--fake", action="store_true", help="no embedder: a word-hash stand-in (checks the script only)")
    ap.add_argument("--out", type=Path, help="also write the report here (markdown)")
    args = ap.parse_args()

    ps = passages(args.controls)
    qs = json.loads(args.questions.read_text(encoding="utf-8"))
    answerable = [(q["question"], set(q["controls"]), kind) for kind in ("tuned", "held_out") for q in qs[kind]]
    unanswerable = list(qs["unanswerable"])

    if args.fake:
        model = "fake word-hash (numbers mean nothing)"
        pv = embed_fake([p["text"] for p in ps])
        qv = embed_fake([q for q, _, _ in answerable] + unanswerable)
    else:
        url = os.environ.get("EMBED_URL", "http://embed:8080")
        model = os.environ.get("EMBED_MODEL") or sys.exit("set EMBED_MODEL to the embedder's model name (Knowledge:EmbedModel)")
        key = os.environ.get("EMBED_KEY") or None
        dp = os.environ.get("EMBED_DOCUMENT_PREFIX", "search_document: ")
        qp = os.environ.get("EMBED_QUERY_PREFIX", "search_query: ")
        pv = embed_http([dp + p["text"] for p in ps], url, model, key)
        qv = embed_http([qp + q for q, _, _ in answerable] + [qp + q for q in unanswerable], url, model, key)

    def ranked(vec: list[float]) -> list[tuple[str, float]]:
        return sorted(((p["id"], dot(vec, v)) for p, v in zip(ps, pv)), key=lambda x: -x[1])

    rows = []  # (question, wanted, set, ranking)
    for i, (q, wanted, kind) in enumerate(answerable):
        rows.append((q, wanted, kind, ranked(qv[i])))
    noise = [(q, ranked(qv[len(answerable) + i])) for i, q in enumerate(unanswerable)]

    cuts = [round(0.30 + 0.01 * i, 2) for i in range(0, 61)]

    def at(cut: float, kinds: tuple[str, ...]):
        sel = [r for r in rows if r[2] in kinds]
        found = [r for r in sel if r[3][0][1] >= cut]
        first = sum(1 for r in found if r[3][0][0] in r[1])
        three = sum(1 for r in found if any(c in r[1] for c, s in r[3][:3] if s >= cut))
        false = sum(1 for _, rk in noise if rk[0][1] >= cut)
        return len(sel), first, three, false

    lines = [f"# Questionnaire lookup with the embedder: measured {os.popen('date -u +%F').read().strip()}", "",
             f"Model: `{model}`. Passages: {len(ps)} controls. Questions: {len(qs['tuned'])} tuned-on, {len(qs['held_out'])} held-out, "
             f"{len(unanswerable)} that nothing answers. Cosine of the best control against the question, cut at a threshold.", ""]
    lines += ["| Cut-off | First (all) | In three (all) | First (held-out) | False finds |", "|---|---|---|---|---|"]
    for cut in cuts[::3]:
        n, f, t, fa = at(cut, ("tuned", "held_out"))
        nh, fh, _, _ = at(cut, ("held_out",))
        lines.append(f"| {cut:.2f} | {f}/{n} | {t}/{n} | {fh}/{nh} | {fa}/{len(unanswerable)} |")
    clean = [c for c in cuts if at(c, ("tuned", "held_out"))[3] == 0]
    if clean:
        best = clean[0]
        n, f, t, _ = at(best, ("tuned", "held_out"))
        top_noise = max(rk[0][1] for _, rk in noise)
        lines += ["", f"**Lowest cut-off with no false find: {best:.2f}** (first {f}/{n}, in three {t}/{n}; the highest score of a question nothing "
                      f"answers is {top_noise:.3f}). Set the questionnaire lookup's embedder threshold slightly above that, e.g. {best + 0.02:.2f}, and measure again on questions you did not tune on."]
    else:
        lines += ["", "No cut-off in 0.30 to 0.90 separates the questions that nothing answers: the embedder alone cannot gate the lookup; keep the words rule as the gate."]
    lines += ["", "## Misses at the cut-off above (best control wrong or below it)", ""]
    cut = clean[0] if clean else 0.5
    for q, wanted, kind, rk in rows:
        if rk[0][0] not in wanted or rk[0][1] < cut:
            lines.append(f"- ({kind}) \"{q}\": wanted {'/'.join(sorted(wanted))}, got " + ", ".join(f"{c} {s:.3f}" for c, s in rk[:3]))
    lines += ["", "## Questions nothing answers: best control and score", ""]
    lines += [f"- \"{q}\": {rk[0][0]} {rk[0][1]:.3f}" for q, rk in noise]
    lines += ["", "Review the unanswerable list against controls.yaml before trusting a threshold: a question a control does answer must not count as a false find."]
    report = "\n".join(lines) + "\n"
    print(report)
    if args.out:
        args.out.write_text(report, encoding="utf-8")


if __name__ == "__main__":
    main()
