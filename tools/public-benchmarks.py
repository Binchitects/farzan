#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Known public benchmarks as bundles for Admin -> Benchmarks. Reads files you have downloaded; fetches nothing.

    python3 tools/public-benchmarks.py humaneval HumanEval.jsonl[.gz] --out bench/
    python3 tools/public-benchmarks.py gsm8k     test.jsonl           --out bench/ [--limit 200]
    python3 tools/public-benchmarks.py mbpp      sanitized-mbpp.json  --out bench/
    python3 tools/public-benchmarks.py mmlu      data/test/           --out bench/ [--per-subject 10]

Then press "Load a benchmark" and pick the .zip. Code tasks run in the Python sandbox, which must be on.
The scores are comparable between your models in Arena, not with published leaderboards: the prompts and the answer
rules are Arena's, a sample is a sample, and a model may have seen these public tasks in training.

SWE-bench is not here: it asks for a patch to a real repository, checked by that repository's tests in its own image,
which the four scorers cannot express (see docs/benchmarks.md).
"""
import argparse, csv, gzip, json, pathlib, random, sys, zipfile

SEED = 20261218
# "B", "B.", "B) 2", "**B**", "Answer: B", "The correct answer is B"; not a sentence that merely starts with "A".
LETTER = r"\A\W*(?:(?:the\s+)?(?:correct\s+)?answer(?:\s+is)?\W*)?(?-i:X)(?![A-Za-z]|[ \t]+[A-Za-z])"


def lines(path):
    path = pathlib.Path(path)
    opener = gzip.open if path.suffix == ".gz" else open
    with opener(path, "rt", encoding="utf-8") as f:
        text = f.read()
    if text.lstrip().startswith("["):
        return json.loads(text)
    return [json.loads(x) for x in text.splitlines() if x.strip()]


def code_task(tid, category, prompt, tests):
    return {"id": tid, "category": category, "prompt": prompt, "scorer": {"type": "code", "tests": tests}}


def humaneval(src):
    for r in lines(src):
        prompt = ("Complete this Python function. Reply with the whole function, imports included, in one code block.\n\n```python\n"
                  + r["prompt"] + "\n```")
        yield code_task(r["task_id"].replace("/", "-"), "code", prompt, r["test"].rstrip() + f"\n\ncheck({r['entry_point']})\n")


def mbpp(src):
    for r in lines(src):
        asserts = r["test_list"]
        first = asserts[0]
        prompt = (f"{r.get('prompt') or r.get('text')}\nYour code must pass this test:\n{first}\n"
                  "Reply with the function, imports included, in one Python code block.")
        setup = "\n".join(r.get("test_imports") or [])
        setup += ("\n" + r["test_setup_code"]) if r.get("test_setup_code") else ""
        yield code_task(f"mbpp-{r['task_id']}", "code", prompt, (setup + "\n" + "\n".join(asserts)).strip() + "\n")


def gsm8k(src):
    for i, r in enumerate(lines(src)):
        answer = r["answer"].rsplit("####", 1)[-1].strip().replace(",", "")
        yield {"id": f"gsm8k-{i}", "category": "math", "prompt": r["question"] + "\nEnd with the answer as a number.",
               "max_tokens": 1024, "scorer": {"type": "exact", "match": "number", "expected": [answer]}}


def mmlu(src, per_subject):
    rnd = random.Random(SEED)
    files = sorted(pathlib.Path(src).glob("*.csv"))
    if not files:
        sys.exit(f"no .csv files in {src}")
    for f in files:
        subject = f.stem.removesuffix("_test")
        with open(f, encoding="utf-8", newline="") as h:
            rows = list(csv.reader(h))
        picked = rows if per_subject <= 0 else rnd.sample(rows, min(per_subject, len(rows)))
        for i, (q, a, b, c, d, answer) in enumerate(picked):
            yield {"id": f"{subject}-{i}", "category": subject[:60],
                   "prompt": f"{q}\nA. {a}\nB. {b}\nC. {c}\nD. {d}\nAnswer with the letter only.",
                   "scorer": {"type": "regex", "pattern": LETTER.replace("X", answer.strip())}}


SETS = {
    "humaneval": ("HumanEval", "MIT", "Write Python functions; hidden unit tests decide (OpenAI's HumanEval, 164 tasks).", 1024),
    "mbpp": ("MBPP (sanitized)", "CC-BY-4.0", "Short Python programming problems with assert tests (Google Research).", 1024),
    "gsm8k": ("GSM8K", "MIT", "Grade-school math word problems (OpenAI).", 1024),
    "mmlu": ("MMLU", "MIT", "Multiple choice across 57 subjects (Hendrycks et al.), a fixed sample per subject.", 64),
}


def build(kind, src, out, limit=0, per_subject=10):
    tasks = list(mmlu(src, per_subject) if kind == "mmlu" else {"humaneval": humaneval, "mbpp": mbpp, "gsm8k": gsm8k}[kind](src))
    if limit and len(tasks) > limit:
        keep = set(random.Random(SEED).sample(range(len(tasks)), limit))
        tasks = [t for i, t in enumerate(tasks) if i in keep]
    if not tasks:
        sys.exit("no tasks in the input")
    if len(tasks) > 5000:
        sys.exit(f"{len(tasks)} tasks: a benchmark holds at most 5000; use --limit or --per-subject")
    name, licence, what, max_tokens = SETS[kind]
    version = f"1.{len(tasks)}"  # a sample of another size is another version: only same versions are compared
    manifest = {"benchmark": kind, "name": name, "version": version, "license": licence, "description": what,
                "kind": "quality", "defaults": {"max_tokens": max_tokens, "temperature": 0, "thinking": "off"}}
    out = pathlib.Path(out); out.mkdir(parents=True, exist_ok=True)
    target = out / f"{kind}-{version}.zip"
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as z:
        z.writestr("benchmark.yaml", json.dumps(manifest, indent=1))  # JSON is YAML
        z.writestr("tasks.jsonl", "".join(json.dumps(t) + "\n" for t in tasks))
    if target.stat().st_size > 8 * 1024 * 1024:
        sys.exit(f"{target} is over 8 MB; use --limit")
    return target, len(tasks)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("set", choices=sorted(SETS)); ap.add_argument("input"); ap.add_argument("--out", required=True)
    ap.add_argument("--limit", type=int, default=0, help="a fixed random sample of this many tasks")
    ap.add_argument("--per-subject", type=int, default=10, help="mmlu: tasks per subject (0: all, too many for one bundle)")
    a = ap.parse_args()
    target, n = build(a.set, a.input, a.out, a.limit, a.per_subject)
    print(f"{target}: {n} tasks")


if __name__ == "__main__":
    main()
