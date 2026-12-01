# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Core Intel's retrieval on scope-wide questions: each way of searching graded on the files that answer each question.

    python3 evals/run_retrieval.py run [--method semantic --method bm25 ...]    # ask (core-intel retrieval-eval), then grade
    python3 evals/run_retrieval.py grade                                       # grade the last answers again

The questions are evals/retrieval-questions.json (evals/make_retrieval_questions.py: from the repositories' docs and
commits, never written by hand). The index is the corpus's, made with `core-intel index-local` and `embed` in a
throwaway folder (CI_DEV, default /var/tmp/ci-dev), by the image Core Intel runs in (its ctags), with this checkout's
build mounted over it. Graded per question, then averaged over each split and kind:

* recall@10, recall@20: the share of its answer files among the first 10 and 20 files returned;
* nDCG@10: the same, each found file counted more the higher it came;
* hit@5: any answer file among the first 5.

The answers are source files, so each ranking is graded on its source files only (the same filter for every way: the
docs, the changelog and the plan, which say the question's words over again, are left out of every list alike).
Choose on dev; test is read once a way is chosen (n is small: compare dev with the paired bootstrap, `--compare A B`).

Results: evals/retrieval-results.json, and the table printed; docs/measurements/retrieval.md keeps each round's.
"""
from __future__ import annotations

import argparse
import json
import math
import os
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from make_retrieval_questions import is_source  # noqa: E402

ROOT = pathlib.Path(__file__).resolve().parent.parent
QUESTIONS = ROOT / "evals" / "retrieval-questions.json"
ANSWERS = ROOT / "evals" / "retrieval-answers.json"
OUT = ROOT / "evals" / "retrieval-results.json"
DEV = pathlib.Path(os.environ.get("CI_DEV", "/var/tmp/ci-dev"))
IMAGE = os.environ.get("CI_IMAGE", "arena-code-intel")


def ask(methods: list[str], k: int) -> None:
    (DEV / "questions.json").write_text(QUESTIONS.read_text())
    cmd = ["docker", "run", "--rm", "--network", "arena_default", "-u", f"{os.getuid()}:{os.getgid()}", "-e", "HOME=/tmp",
           "-e", "CORE_INTEL_EMBED_URL=" + os.environ.get("CORE_INTEL_EMBED_URL", "http://embed:8080"),
           "-e", "CORE_INTEL_RERANK_URL=" + os.environ.get("CORE_INTEL_RERANK_URL", ""),
           "-v", f"{DEV}/app:/app:ro", "-v", f"{DEV}/data:/data", "-v", f"{DEV}/config.yaml:/etc/ci.yaml:ro",
           "--entrypoint", "dotnet", IMAGE, "/app/core-intel.dll", "retrieval-eval", "--config", "/etc/ci.yaml",
           "--questions", "/data/questions.json", "--out", "/data/answers.json", "--k", str(k)]
    (DEV / "data" / "questions.json").write_text(QUESTIONS.read_text())
    for m in methods:
        cmd += ["--method", m]
    subprocess.run(cmd, check=True)
    ANSWERS.write_text((DEV / "data" / "answers.json").read_text())


def grade_one(found: list[str], answer: list[str]) -> dict:
    truth = set(answer)
    def recall(k: int) -> float:
        return len(truth & set(found[:k])) / len(truth)
    dcg = sum(1 / math.log2(i + 2) for i, f in enumerate(found[:10]) if f in truth)
    ideal = sum(1 / math.log2(i + 2) for i in range(min(10, len(truth))))
    return {"recall@10": recall(10), "recall@20": recall(20), "ndcg@10": dcg / ideal if ideal else 0.0, "hit@5": 1.0 if truth & set(found[:5]) else 0.0}


def grade() -> dict:
    questions = {q["id"]: q for q in json.loads(QUESTIONS.read_text())}
    answers = json.loads(ANSWERS.read_text())
    per: dict[tuple, list[dict]] = {}
    ms: dict[str, list[float]] = {}
    errors: dict[str, int] = {}
    for row in answers["rows"]:
        q = questions[row["id"]]
        for method, a in row["answers"].items():
            g = grade_one([f for f in a["files"] if is_source(f.split(":", 1)[1])], q["answers"])
            for group in (("all", "all"), (q["split"], "all"), (q["split"], q["kind"])):
                per.setdefault((method,) + group, []).append(g)
            ms.setdefault(method, []).append(a["ms"])
            if a.get("error"):
                errors[method] = errors.get(method, 0) + 1
    table = {}
    for key, rows in sorted(per.items()):
        table["/".join(key)] = {m: round(sum(r[m] for r in rows) / len(rows), 3) for m in rows[0]} | {"n": len(rows)}
    result = {"table": table, "ms_median": {m: sorted(v)[len(v) // 2] for m, v in ms.items()}, "errors": errors}
    OUT.write_text(json.dumps(result, indent=1) + "\n")
    print(f"{'method/split/kind':40} {'n':>4} {'r@10':>6} {'r@20':>6} {'nDCG10':>7} {'hit@5':>6}")
    for key, row in table.items():
        print(f"{key:40} {row['n']:>4} {row['recall@10']:>6} {row['recall@20']:>6} {row['ndcg@10']:>7} {row['hit@5']:>6}")
    print("median ms:", result["ms_median"], "errors:", errors)
    return result


def main() -> int:
    p = argparse.ArgumentParser()
    p.add_argument("action", choices=["run", "grade"])
    p.add_argument("--method", action="append", default=[])
    p.add_argument("--k", type=int, default=40)
    p.add_argument("--compare", nargs=2, metavar=("A", "B"), help="paired bootstrap of nDCG@10 on dev: B against A")
    a = p.parse_args()
    if a.action == "run":
        ask(a.method, a.k)
    grade()
    if a.compare:
        compare(*a.compare)
    return 0


def compare(base: str, other: str, split: str = "dev", rounds: int = 10000) -> None:
    """B's nDCG@10 minus A's, per question of the split, resampled: the mean difference and its 95% interval."""
    import random
    questions = {q["id"]: q for q in json.loads(QUESTIONS.read_text())}
    diffs = []
    for row in json.loads(ANSWERS.read_text())["rows"]:
        q = questions[row["id"]]
        if q["split"] != split or base not in row["answers"] or other not in row["answers"]:
            continue
        g = lambda m: grade_one([f for f in row["answers"][m]["files"] if is_source(f.split(":", 1)[1])], q["answers"])["ndcg@10"]
        diffs.append(g(other) - g(base))
    rng = random.Random(1)
    means = sorted(sum(rng.choice(diffs) for _ in diffs) / len(diffs) for _ in range(rounds))
    print(f"{other} - {base} on {split} (n={len(diffs)}): nDCG@10 {sum(diffs) / len(diffs):+.3f}, 95% [{means[int(rounds * .025)]:+.3f}, {means[int(rounds * .975)]:+.3f}]")


if __name__ == "__main__":
    sys.exit(main())
