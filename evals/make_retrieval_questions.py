# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Scope-wide questions for Core Intel's retrieval, with the files that answer them, from the repositories' own text.

Ground truth never comes from whoever writes the test (evals/README.md). Two kinds, both taken from a repository at the
commit the index holds:

* **docs**: a section of a repository's documentation (a heading and its text) that cites at least two of the
  repository's own source files. The question is the heading and the section's first sentence, with every file name,
  path and backticked name taken out, so it is asked in words, not by name. The answer: the files it cites.
* **commits**: a commit that changed three to eight source files (no tests, no generated files) that are all still
  there. The question is the commit's subject, its file names taken out. The answer: the files it changed.

Both answer with several files, often across modules: the questions a person asks of a whole product ("how does an
upgrade carry the old names", "where does a chat's tool call go"), which one symbol's vector cannot answer.

    python3 evals/make_retrieval_questions.py ~/measure-sets/core-intel evals/retrieval-questions.json

Each corpus folder is a git repository named as the index names it (binchitects/<folder>). A question's split (dev or
test) is fixed by a hash of its id, so improving on dev never sees test.
"""
from __future__ import annotations

import hashlib
import json
import pathlib
import re
import subprocess
import sys

SOURCE = (".cs", ".ts", ".tsx", ".js", ".mjs", ".py", ".rs", ".sh", ".go", ".sql", ".yml", ".yaml", ".toml")
MOST_PER_REPO_DOCS = 80
MOST_PER_REPO_COMMITS = 60
WORDS = 6


def git(repo: pathlib.Path, *args: str) -> str:
    return subprocess.run(["git", "-C", str(repo), *args], check=True, capture_output=True, text=True).stdout


def is_test(path: str) -> bool:
    name = path.rsplit("/", 1)[-1]
    return (path.startswith("tests/") or "/tests/" in path or "/test/" in path or "/e2e/" in path or name.startswith("test_")
            or name.endswith(("Tests.cs", ".test.ts", ".test.tsx", ".test.mjs", "_test.go", "_test.rs", ".spec.ts")))


def is_source(path: str) -> bool:
    return path.endswith(SOURCE) and not is_test(path) and "/Migrations/" not in path and not path.endswith((".Designer.cs", "ModelSnapshot.cs"))


def split_of(qid: str) -> str:
    return "test" if int(hashlib.sha256(qid.encode()).hexdigest(), 16) % 3 == 0 else "dev"


PATHISH = re.compile(r"`[^`]+`|\[[^\]]*\]\([^)]*\)|\b[\w./-]+\.(?:cs|ts|tsx|js|mjs|py|rs|sh|md|json|yml|yaml|sql|toml)\b|\b(?:src|deploy|tools|crates|docs|tests)/[\w./-]+")


def words_only(text: str) -> str:
    """The text with every path, link and backticked name taken out, and its spaces made one."""
    text = PATHISH.sub(" ", text)
    text = re.sub(r"[*_#>|]", " ", text)
    return re.sub(r"\s+", " ", text).strip(" .,:;-")


def cited(section: str, files: set[str], base: str) -> list[str]:
    """The repository's source files a section names: as a path, a link, or a backticked name, relative to it or to the root."""
    found: list[str] = []
    for m in re.finditer(r"\]\(([^)#\s]+)|`([^`\s]+)`|\b((?:src|deploy|tools|crates|tests|clients|packs|evals|web)/[\w./-]+)", section):
        ref = next(g for g in m.groups() if g)
        ref = ref.split(":")[0].strip("./") if not ref.startswith("../") else ref
        for cand in (ref, str(pathlib.PurePosixPath(base, ref)) if base else ref):
            norm = str(pathlib.PurePosixPath(cand))
            parts: list[str] = []
            for p in norm.split("/"):
                if p == "..":
                    if parts:
                        parts.pop()
                elif p not in ("", "."):
                    parts.append(p)
            norm = "/".join(parts)
            if norm in files and is_source(norm) and norm not in found:
                found.append(norm)
    return found


def doc_questions(repo: pathlib.Path, name: str, files: set[str]) -> list[dict]:
    out = []
    docs = sorted(p for p in files if p.endswith(".md") and (p.startswith("docs/") or p.count("/") == 0) and "CHANGELOG" not in p)
    for doc in docs:
        text = (repo / doc).read_text(encoding="utf-8", errors="replace")
        base = str(pathlib.PurePosixPath(doc).parent)
        if base == ".":
            base = ""
        sections = re.split(r"(?m)^(#{2,4} .+)$", text)
        for i in range(1, len(sections) - 1, 2):
            heading = sections[i].lstrip("#").strip()
            body = sections[i + 1]
            answer = cited(body, files, base)
            if len(answer) < 2:
                continue
            first = next((s for s in re.split(r"(?<=[.!?])\s+", words_only(body)) if len(s.split()) >= WORDS), "")
            question = words_only(heading) + (": " + first if first else "")
            if len(question.split()) < WORDS:
                continue
            qid = f"{name}:doc:{doc}#{heading}"
            out.append({"id": qid, "kind": "docs", "repo": name, "question": question[:400], "answers": [f"{name}:{a}" for a in answer], "split": split_of(qid)})
    return out[:MOST_PER_REPO_DOCS]


def commit_questions(repo: pathlib.Path, name: str, files: set[str]) -> list[dict]:
    out = []
    log = git(repo, "log", "--no-merges", "--format=%H%x09%s", "-n", "3000")
    for line in log.splitlines():
        sha, _, subject = line.partition("\t")
        changed = [p for p in git(repo, "show", "--name-only", "--format=", sha).split("\n") if p]
        source = [p for p in changed if is_source(p)]
        if not 3 <= len(source) <= 8 or any(p not in files for p in source) or len(changed) > 25:
            continue
        question = words_only(re.sub(r"^\w+(\([^)]*\))?!?:\s*", "", subject))
        if len(question.split()) < WORDS:
            continue
        qid = f"{name}:commit:{sha[:12]}"
        out.append({"id": qid, "kind": "commits", "repo": name, "question": question[:400], "answers": [f"{name}:{p}" for p in source], "split": split_of(qid)})
        if len(out) >= MOST_PER_REPO_COMMITS:
            break
    return out


def main() -> int:
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    corpus, target = pathlib.Path(sys.argv[1]).expanduser(), pathlib.Path(sys.argv[2])
    questions = []
    for repo in sorted(p for p in corpus.iterdir() if (p / ".git").exists()):
        name = f"binchitects/{repo.name}"
        files = set(git(repo, "ls-files").splitlines())
        questions += doc_questions(repo, name, files) + commit_questions(repo, name, files)
    target.write_text(json.dumps(questions, indent=1, ensure_ascii=False) + "\n")
    by = {}
    for q in questions:
        by[(q["repo"], q["kind"], q["split"])] = by.get((q["repo"], q["kind"], q["split"]), 0) + 1
    for k, v in sorted(by.items()):
        print(*k, v)
    print(len(questions), "questions:", target)
    return 0


if __name__ == "__main__":
    sys.exit(main())
