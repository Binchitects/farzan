#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Questions for the company-knowledge retrieval eval (evals/run_knowledge_retrieval.sh), made from a corpus of Markdown
files, never from whoever runs the eval. The corpus is the repository's own docs/ (minus docs/measurements, which holds
this eval's results, and plan.md, which repeats the others).

Two kinds, each answered by the passages of the one file that cover the section it was cut from:
  sentence: a section's first sentence (>= 10 words), its backticked names and paths taken out, so the question says what
            the section says in its own words but not by its names;
  heading:  the section's heading path as a question ("Rollback under Deploy"), the file's own title left out.
Split by a hash of the id: dev (to choose on), test (read once a way is chosen).
"""
import hashlib, json, re, sys
from pathlib import Path

root = Path(sys.argv[1] if len(sys.argv) > 1 else "docs")
out = Path(sys.argv[2] if len(sys.argv) > 2 else "evals/knowledge-questions.json")

def strip(s):
    s = re.sub(r"`[^`]*`", "", s)
    s = re.sub(r"\[([^\]]*)\]\([^)]*\)", r"\1", s)
    s = re.sub(r"[*_>#|]", "", s)
    return re.sub(r"\s+", " ", s).strip()

questions = []
for f in sorted(root.rglob("*.md")):
    rel = f.relative_to(root).as_posix()
    if rel.startswith("measurements/") or rel == "plan.md":
        continue
    lines = f.read_text(encoding="utf-8").split("\n")
    heads = []  # (level, text, line index)
    fence = False
    for i, l in enumerate(lines):
        if l.startswith("```"):
            fence = not fence
        m = None if fence else re.match(r"^(#{1,4}) +(.+?)\s*$", l)
        if m:
            heads.append((len(m.group(1)), m.group(2), i))
    for n, (lvl, title, at) in enumerate(heads):
        if lvl < 2:
            continue
        end = next((h[2] for h in heads[n + 1:] if h[0] <= lvl), len(lines))
        body = [l for l in lines[at + 1:end]]
        text = " ".join(l.strip() for l in body if l.strip() and not l.lstrip().startswith(("```", "|", "-", "*", "#", "<")))
        if len(text) < 200:
            continue
        sentence = re.split(r"(?<=[.!?])\s", strip(text))[0]
        parent = [h[1] for h in heads[:n] if 1 < h[0] < lvl][-1:]
        base = {"file": rel, "line": at + 1, "endLine": end}
        if len(sentence.split()) >= 10 and sentence[:1].isupper():
            questions.append({**base, "kind": "sentence", "question": sentence})
        words = re.sub(r"^[0-9.]+\s*", "", strip(title)) + (f" under {strip(parent[0])}" if parent else "")
        if len(words.split()) >= 4:
            questions.append({**base, "kind": "heading", "question": f"What does the documentation say about {words}?"})

for q in questions:
    q["id"] = hashlib.sha1(f"{q['file']}:{q['line']}:{q['kind']}".encode()).hexdigest()[:10]
    q["split"] = "test" if int(q["id"], 16) % 100 < 40 else "dev"
out.write_text(json.dumps(questions, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
by = {}
for q in questions:
    by[(q["kind"], q["split"])] = by.get((q["kind"], q["split"]), 0) + 1
print(len(questions), "questions", by)
