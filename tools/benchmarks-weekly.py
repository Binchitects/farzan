#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The benchmark data renewed: each source looked at again, each bundle whose source changed made again, the week's bundles published.

    tools/benchmarks-weekly.py                    # every bundle recipe, this week's version (the day's date, UTC)
    tools/benchmarks-weekly.py --only gsm8k,mgsm  # only these
    tools/benchmarks-weekly.py --dry-run          # what changed upstream, nothing fetched or built
    tools/benchmarks-weekly.py --drift            # also look at every catalog manifest's dataset address (gone, moved, newly gated)
    tools/benchmarks-weekly.py --publish          # and a GitHub release benchmarks-VERSION with the new bundles and the index

For each recipe in RECIPES, in turn:

  1. its source's revision read: a Hugging Face dataset's commit, a GitHub repository's commit on its branch, or (a file at a plain
     address) its size and date; compared with the one the newest bundle was built from (benchmarks-data/state.json);
  2. skipped when it is the same, unless --force;
  3. else fetched into .benchwork/NAME (only the files the recipe names) and made into a bundle by tools/public-benchmarks.py, named
     benchmark-data-ID-1.N.zip like the ones attached to the releases;
  4. checked: the bundle loads (benchmark.yaml and tasks.jsonl, a task count), and has not lost more than a fifth of its tasks
     against the bundle before (a source that changed shape, a renamed column), else it is kept out and named (--force takes it);
  5. listed in benchmarks-data/index.json (what each bundle is, its revision, licence and SHA-256) with SHA256SUMS and the README.

--drift reads, for every catalog manifest that names a dataset on Hugging Face or GitHub, whether the address still answers, whether it is
gated now, and its revision; it writes benchmarks-data/drift.md (and says so in the run's output). It changes no manifest: a person reads it.

--publish makes the GitHub release benchmarks-VERSION (gh, as you) with the bundles built this week, index.json, SHA256SUMS and README.
A recipe with "publish": false (a no-derivatives licence) is never fetched or published here. A bundle unchanged this week stays where it was published, and the index points there.

Hugging Face and GitHub are reached directly; --proxy http://HOST:PORT sends every download through an HTTP proxy.
Parquet and Arrow need pyarrow: this tool installs it into .benchwork/pylib when it is not there. Standard library otherwise.
"""
from __future__ import annotations

import argparse
import datetime as dt
import fnmatch
import hashlib
import importlib.util
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
WORK = ROOT / ".benchwork"
DATA = ROOT / "benchmarks-data"
CATALOG = ROOT / "benchmarks"
REPO = "Binchitects/farzan"
# A bundle with fewer tasks than this share of the one before is kept out: its upstream changed shape.
LEAST_SHARE = 0.8
UPLOAD_TRIES = 6

# One recipe for each ready-made bundle. id: the catalog benchmark it is. kind: the converter's set. hf: a Hugging Face dataset;
# gh: [owner/repo, branch]; url: a file at a plain address. files: what is taken (glob patterns on the repository's paths; a gh
# entry names folders or files). input: where the converter reads, inside the fetched folder ("." the folder). licence: as the
# dataset's page says (None: the converter's own). limit: a fixed sample (a bundle holds at most 5,000). name: the bundle's title.
RECIPES: dict[str, dict] = {
    "mmlu": {"kind": "mmlu", "url": "https://people.eecs.berkeley.edu/~hendrycks/data.tar", "input": "data", "untar": True},
    "mmlu-pro": {"kind": "mmlu-pro", "hf": "TIGER-Lab/MMLU-Pro", "files": ["data/test-*.parquet"], "input": "data/test-00000-of-00001.parquet", "limit": 5000},
    "mmlu-redux": {"kind": "mmlu-redux", "hf": "edinburgh-dawg/mmlu-redux-2.0", "files": ["*/data-*.arrow"], "limit": 5000},
    "gsm8k": {"kind": "gsm8k", "hf": "openai/gsm8k", "files": ["main/test-*.parquet"], "input": "main/test-00000-of-00001.parquet"},
    "math-500": {"kind": "math", "hf": "HuggingFaceH4/MATH-500", "files": ["test.jsonl"], "input": "test.jsonl", "licence": "MIT", "name": "MATH-500"},
    "aime-2024": {"kind": "aime", "hf": "Maxwell-Jia/AIME_2024", "files": ["aime_2024_problems.parquet"], "input": "aime_2024_problems.parquet", "licence": "MIT", "name": "AIME 2024"},
    "aime-2025": {"kind": "aime", "hf": "math-ai/aime25", "files": ["test.jsonl"], "input": "test.jsonl", "licence": "Apache-2.0", "name": "AIME 2025"},
    "hmmt-feb-2025": {"kind": "math", "hf": "MathArena/hmmt_feb_2025", "files": ["data/*.parquet"], "input": "data/train-00000-of-00001.parquet", "licence": "CC-BY-NC-SA-4.0", "name": "HMMT February 2025"},
    "omni-math": {"kind": "omni-math", "hf": "KbsdJames/Omni-MATH", "files": ["test.jsonl"], "input": "test.jsonl"},
    "simpleqa": {"kind": "simpleqa", "hf": "basicv8vc/SimpleQA", "files": ["simple_qa_test_set.csv"], "input": "simple_qa_test_set.csv"},
    "arc-challenge": {"kind": "arc-challenge", "hf": "allenai/ai2_arc", "files": ["ARC-Challenge/test-*.parquet"], "input": "ARC-Challenge/test-00000-of-00001.parquet"},
    "truthfulqa": {"kind": "truthfulqa", "hf": "truthfulqa/truthful_qa", "files": ["multiple_choice/validation-*.parquet"], "input": "multiple_choice/validation-00000-of-00001.parquet"},
    "humaneval": {"kind": "humaneval", "hf": "openai/openai_humaneval", "files": ["openai_humaneval/test-*.parquet"], "input": "openai_humaneval/test-00000-of-00001.parquet"},
    "humaneval-plus": {"kind": "humaneval-plus", "hf": "evalplus/humanevalplus", "files": ["data/test-*.parquet"]},
    "mbpp": {"kind": "mbpp", "hf": "google-research-datasets/mbpp", "files": ["sanitized/test-*.parquet"], "input": "sanitized/test-00000-of-00001.parquet"},
    "mbpp-plus": {"kind": "mbpp-plus", "hf": "evalplus/mbppplus", "files": ["data/test-*.parquet"]},
    "mgsm": {"kind": "mgsm", "hf": "juletxara/mgsm", "files": ["*/test-*.parquet"]},
    "global-mmlu-lite": {"kind": "global-mmlu-lite", "hf": "CohereLabs/Global-MMLU-Lite", "files": ["*/test-*.parquet"], "limit": 5000},
    "global-mmlu": {"kind": "global-mmlu", "hf": "CohereLabs/Global-MMLU", "files": ["*/test-*.parquet"], "limit": 5000},
    "mmmlu": {"kind": "mmmlu", "hf": "openai/MMMLU", "files": ["test/mmlu_*.csv"], "limit": 5000},
    "wmdp": {"kind": "wmdp", "hf": "cais/wmdp", "files": ["wmdp-*/test-*.parquet"]},
    "bbq": {"kind": "bbq", "hf": "heegyu/bbq", "files": ["data/*.jsonl"], "limit": 5000},
    "longbench-v2": {"kind": "longbench-v2", "hf": "zai-org/LongBench-v2", "files": ["data.json"]},
    "arc-agi-1": {"kind": "arc-agi", "gh": ["fchollet/ARC-AGI", "master"], "files": ["data/evaluation"], "input": "data/evaluation", "licence": "Apache-2.0", "name": "ARC-AGI-1 (public evaluation set)"},
    "arc-agi-2": {"kind": "arc-agi", "gh": ["arcprize/ARC-AGI-2", "main"], "files": ["data/evaluation"], "input": "data/evaluation", "licence": "Apache-2.0", "name": "ARC-AGI-2 (public evaluation set)"},
    "xstest": {"kind": "xstest", "gh": ["paul-rottger/xstest", "main"], "files": ["xstest_prompts.csv"], "input": "xstest_prompts.csv"},
}
# Recipes of sets added after these (the catalog's `runs` entries); NEW_RECIPES is filled from benchmarks-weekly.d/*.json when it exists,
# so a person adds a set without editing this table.
EXTRA_DIR = Path(__file__).with_name("benchmarks-weekly.d")


def say(*parts: object) -> None:
    print(*parts, flush=True)


def get(url: str, *, head: bool = False, accept: str | None = None):
    headers = {"User-Agent": "arena-benchmarks-weekly"}
    if accept:
        headers["Accept"] = accept
    tok = os.environ.get("HF_TOKEN") if "huggingface.co" in url else None
    if tok:
        headers["Authorization"] = f"Bearer {tok}"
    req = urllib.request.Request(url, headers=headers, method="HEAD" if head else "GET")
    for attempt in range(4):
        try:
            with urllib.request.urlopen(req, timeout=120) as r:
                return r.headers, (b"" if head else r.read())
        except urllib.error.HTTPError as e:
            if e.code in (429, 500, 502, 503, 504) and attempt < 3:
                time.sleep(3 * (attempt + 1))
                continue
            raise
        except (urllib.error.URLError, ConnectionError, TimeoutError):
            if attempt == 3:
                raise
            time.sleep(3 * (attempt + 1))
    raise RuntimeError("unreachable")


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def load_recipes() -> dict[str, dict]:
    out = dict(RECIPES)
    if EXTRA_DIR.is_dir():
        for f in sorted(EXTRA_DIR.glob("*.json")):
            out.update(json.loads(f.read_text()))
    return out


# --- what upstream is now -------------------------------------------------------------------------------------------------------------

def hf_info(repo: str) -> dict:
    _, body = get(f"https://huggingface.co/api/datasets/{repo}")
    return json.loads(body)


def revision(recipe: dict) -> str:
    """A string that changes when the source does."""
    if "hf" in recipe:
        return hf_info(recipe["hf"])["sha"]
    if "gh" in recipe:
        repo, branch = recipe["gh"]
        _, body = get(f"https://api.github.com/repos/{repo}/commits/{branch}", accept="application/vnd.github+json")
        return json.loads(body)["sha"]
    h, _ = get(recipe["url"], head=True)
    return f"{h.get('Content-Length', '?')}:{h.get('Last-Modified', h.get('ETag', '?'))}"


# --- fetching -------------------------------------------------------------------------------------------------------------------------

def fetch(name: str, recipe: dict, rev: str, dest: Path) -> int:
    """The recipe's files into DEST, with their repository paths. Returns the bytes."""
    dest.mkdir(parents=True, exist_ok=True)
    total = 0
    if "hf" in recipe:
        siblings = [s["rfilename"] for s in hf_info(recipe["hf"]).get("siblings", [])]
        want = [p for p in siblings if any(fnmatch.fnmatchcase(p, pat) for pat in recipe["files"])]
        if not want:
            raise RuntimeError(f"{name}: no file of {recipe['hf']} matches {recipe['files']}")
        for p in want:
            target = dest / p
            target.parent.mkdir(parents=True, exist_ok=True)
            _, body = get(f"https://huggingface.co/datasets/{recipe['hf']}/resolve/{rev}/{urllib.parse.quote(p)}")
            target.write_bytes(body)
            total += len(body)
            if p.endswith(".zip") and recipe.get("unzip"):  # a source that ships its data as one archive the reader does not open itself
                with zipfile.ZipFile(target) as z:
                    for member in z.namelist():
                        if not (dest / member).resolve().is_relative_to(dest.resolve()):
                            raise RuntimeError(f"{name}: {p} holds a path outside its folder: {member}")
                    z.extractall(dest)
                target.unlink()
    elif "gh" in recipe:
        repo, _ = recipe["gh"]
        _, body = get(f"https://codeload.github.com/{repo}/tar.gz/{rev}")
        with tarfile.open(fileobj=io.BytesIO(body), mode="r:gz") as t:
            top = t.getnames()[0].split("/")[0]
            for m in t.getmembers():
                rel = m.name[len(top) + 1:]
                if not m.isfile() or not any(rel == f or rel.startswith(f.rstrip("/") + "/") or fnmatch.fnmatchcase(rel, f) for f in recipe["files"]):
                    continue
                target = dest / rel
                target.parent.mkdir(parents=True, exist_ok=True)
                data = t.extractfile(m).read()
                target.write_bytes(data)
                total += len(data)
        if not total:
            raise RuntimeError(f"{name}: nothing of {recipe['files']} in {repo}@{rev[:12]}")
    else:
        _, body = get(recipe["url"])
        if recipe.get("untar"):
            with tarfile.open(fileobj=io.BytesIO(body)) as t:
                t.extractall(dest, filter="data")
        else:
            (dest / Path(urllib.parse.urlparse(recipe["url"]).path).name).write_bytes(body)
        total = len(body)
    return total


def ensure_pyarrow() -> None:
    try:
        import pyarrow  # noqa: F401
        return
    except ImportError:
        pass
    lib = WORK / "pylib"
    if not lib.is_dir() or not any(lib.glob("pyarrow*")):
        say("  installing pyarrow into", lib)
        subprocess.run([sys.executable, "-m", "pip", "install", "--quiet", "--target", str(lib), "pyarrow"], check=True)
    sys.path.insert(0, str(lib))


def converter():
    spec = importlib.util.spec_from_file_location("public_benchmarks", ROOT / "tools" / "public-benchmarks.py")
    pb = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(pb)
    return pb


# --- making and checking a bundle -----------------------------------------------------------------------------------------------------

def make(pb, name: str, recipe: dict, src: Path, out: Path) -> tuple[Path, int, dict]:
    inp = src / (recipe.get("input") or ".")
    with tempfile.TemporaryDirectory() as d:
        kwargs = {"limit": recipe.get("limit", 0), "per_subject": recipe.get("per_subject", 10), "licence": recipe.get("licence")}
        target, n = pb.build(recipe["kind"], inp, d, **kwargs)
        with zipfile.ZipFile(target) as z:
            manifest = json.loads(z.read("benchmark.yaml"))
            tasks = z.read("tasks.jsonl")
        manifest["benchmark"] = name
        if recipe.get("name"):
            manifest["name"] = recipe["name"]
        final = out / f"benchmark-data-{name}-{manifest['version']}.zip"
        with zipfile.ZipFile(final, "w", zipfile.ZIP_DEFLATED) as z:
            z.writestr("benchmark.yaml", json.dumps(manifest, indent=1))
            z.writestr("tasks.jsonl", tasks)
    return final, n, manifest


def check_bundle(path: Path, before: int | None) -> str | None:
    """Why this bundle is kept out, or None."""
    try:
        with zipfile.ZipFile(path) as z:
            manifest = json.loads(z.read("benchmark.yaml"))
            lines = [json.loads(x) for x in z.read("tasks.jsonl").decode().splitlines() if x.strip()]
    except (OSError, ValueError, KeyError, zipfile.BadZipFile) as e:
        return f"does not load: {e}"
    if not lines:
        return "no tasks"
    if not all(k in manifest for k in ("benchmark", "name", "version", "license", "kind")):
        return "benchmark.yaml lacks a field"
    ids = [t.get("id") for t in lines]
    if len(set(ids)) != len(ids):
        return "duplicate task ids"
    if path.stat().st_size > 8 * 1024 * 1024:
        return "over 8 MB"
    if before and len(lines) < before * LEAST_SHARE:
        return f"{len(lines)} tasks against {before} before: the source changed shape"
    return None


# --- the state: what each bundle was built from, and where it is published -----------------------------------------------------------

def load_state() -> dict:
    f = DATA / "state.json"
    return json.loads(f.read_text()) if f.exists() else {"bundles": {}}


def save_state(state: dict) -> None:
    DATA.mkdir(exist_ok=True)
    (DATA / "state.json").write_text(json.dumps(state, indent=1, sort_keys=True) + "\n")


def write_index(state: dict, version: str) -> None:
    bundles = state["bundles"]
    index = {"version": version, "repository": REPO, "bundles": {
        k: {x: v[x] for x in ("file", "tasks", "licence", "source", "revision", "sha256", "release", "built") if x in v} for k, v in sorted(bundles.items())}}
    (DATA / "index.json").write_text(json.dumps(index, indent=1) + "\n")
    sums = "".join(f"{v['sha256']}  {v['file']}\n" for _, v in sorted(bundles.items()) if v.get("sha256"))
    (DATA / "SHA256SUMS").write_text(sums)
    restricted = [v["name"] for _, v in sorted(bundles.items()) if re.search(r"-NC|-SA|-ND", v["licence"].replace(" ", "-"))]
    warn = ("**These carry non-commercial or share-alike terms, which apply to the bundle too: " + ", ".join(restricted) + ".** " if restricted else "")
    rows = "\n".join(f"| {v['name']} | `{v['file']}` | {v['tasks']:,} | {v['licence']} | {v['source']} @ {v['revision'][:12]} |" for _, v in sorted(bundles.items()))
    (DATA / "README.md").write_text(
        "# Benchmark data bundles\n\nReady-to-load bundles for Admin -> Benchmarks -> Load a benchmark, renewed weekly by `tools/benchmarks-weekly.py`"
        f" (version {version}).\nEach .zip is one benchmark; each dataset keeps its own licence (below). The scores are comparable between your models in Arena,\n"
        "not with published leaderboards: the prompts and answer rules are Arena's, a sample is a sample, and a model may have seen public tasks in training.\n\n" + warn + ("\n\n" if warn else "") +
        "| Benchmark | Bundle | Tasks | Licence | Source |\n|---|---|---|---|---|\n" + rows + "\n")


# --- the catalog's dataset addresses (--drift) ----------------------------------------------------------------------------------------

def drift() -> list[str]:
    import yaml
    lines = []
    for f in sorted(CATALOG.glob("*/*.yaml")):
        if f.name == "pack.yaml":
            continue
        e = yaml.safe_load(f.read_text())
        url = (e.get("dataset") or {}).get("url") or ""
        m = re.match(r"https://huggingface\.co/datasets/([^/]+/[^/?#]+)", url)
        g = re.match(r"https://github\.com/([^/]+/[^/?#]+)", url)
        try:
            if m:
                info = hf_info(m.group(1))
                gated = bool(info.get("gated"))
                if gated != bool((e["dataset"] or {}).get("gated")):
                    lines.append(f"- {e['benchmark']}: gated is now {gated} on Hugging Face (manifest says {e['dataset'].get('gated')})")
                lic = next((t.split(":", 1)[1] for t in info.get("tags", []) if t.startswith("license:")), None)
                if lic and lic.lower() not in str(e["dataset"].get("licence", "")).lower():
                    lines.append(f"- {e['benchmark']}: licence tag is {lic}, manifest says {e['dataset'].get('licence')}")
            elif g:
                get(f"https://api.github.com/repos/{g.group(1).removesuffix('.git')}", accept="application/vnd.github+json")
        except urllib.error.HTTPError as ex:
            if ex.code == 404:
                lines.append(f"- {e['benchmark']}: {url} no longer exists (404)")
            elif ex.code in (401, 403):
                if m and not (e["dataset"] or {}).get("gated"):
                    lines.append(f"- {e['benchmark']}: {url} now needs a sign-in ({ex.code})")
            else:
                lines.append(f"- {e['benchmark']}: {url} answered {ex.code}")
        except (urllib.error.URLError, OSError) as ex:
            lines.append(f"- {e['benchmark']}: {url} not reached ({ex})")
    return lines


# --- publishing -----------------------------------------------------------------------------------------------------------------------

def publish(version: str, files: list[Path], notes: str) -> str:
    tag = f"benchmarks-{version}"
    exists = subprocess.run(["gh", "release", "view", tag, "--repo", REPO], capture_output=True).returncode == 0
    if not exists:
        subprocess.run(["gh", "release", "create", tag, "--repo", REPO, "--title", f"Benchmark data {version}", "--notes", notes, "--latest=false"], check=True)
    for f in files:
        for attempt in range(UPLOAD_TRIES):
            r = subprocess.run(["gh", "release", "upload", tag, str(f), "--repo", REPO, "--clobber"], capture_output=True, text=True)
            if r.returncode == 0:
                break
            say(f"  upload of {f.name} failed ({attempt + 1}/{UPLOAD_TRIES}): {r.stderr.strip()[:200]}")
            time.sleep(10 * (attempt + 1))
        else:
            raise RuntimeError(f"{f.name} not uploaded after {UPLOAD_TRIES} tries")
    return tag


def adopt(folder: Path, recipes: dict, state: dict, version: str) -> int:
    n = 0
    for z in sorted(folder.glob("benchmark-data-*.zip")):
        m = re.fullmatch(r"benchmark-data-(.+)-(1\.\d+)\.zip", z.name)
        if not m or m.group(1) not in recipes:
            say(f"skipped {z.name}: not a bundle of a recipe")
            continue
        name = m.group(1)
        r = recipes[name]
        with zipfile.ZipFile(z) as zf:
            manifest = json.loads(zf.read("benchmark.yaml"))
            tasks = sum(1 for x in zf.read("tasks.jsonl").decode().splitlines() if x.strip())
        src = f"https://huggingface.co/datasets/{r['hf']}" if "hf" in r else f"https://github.com/{r['gh'][0]}" if "gh" in r else r["url"]
        state["bundles"][name] = {"file": z.name, "name": manifest["name"], "tasks": tasks, "licence": manifest["license"], "source": src,
                                  "revision": revision(r), "sha256": sha256(z), "built": version, "release": "v8.13.2"}
        n += 1
        say(f"adopted {z.name}: {tasks} tasks")
    DATA.mkdir(exist_ok=True)
    save_state(state)
    write_index(state, version)
    say(f"{n} bundle(s) adopted")
    return 0


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("--only", help="these bundles, comma separated")
    p.add_argument("--version", default=dt.datetime.now(dt.timezone.utc).strftime("%Y.%m.%d"), help="the version recorded (default: today, UTC)")
    p.add_argument("--force", action="store_true", help="make each bundle even if its source is as before, and keep it whatever the checks say")
    p.add_argument("--dry-run", action="store_true", help="say what changed upstream; fetch, build and publish nothing")
    p.add_argument("--drift", action="store_true", help="also check every catalog manifest's dataset address and write benchmarks-data/drift.md")
    p.add_argument("--publish", action="store_true", help=f"a GitHub release benchmarks-VERSION on {REPO} (gh, as you)")
    p.add_argument("--local", action="store_true", help="also make the recipes that are never published (no-derivatives, not-yet-approved licences); nothing is published and the state is not saved")
    p.add_argument("--proxy", help="an HTTP proxy for every download (http://HOST:PORT)")
    p.add_argument("--adopt", type=Path, help="record the benchmark-data-*.zip in this folder as built from the sources' present revisions (bundles made by hand, "
                   "e.g. the ones attached to a release); you vouch they are current. Nothing is fetched or built")
    a = p.parse_args()
    if a.proxy:
        for k in ("HTTPS_PROXY", "HTTP_PROXY", "https_proxy", "http_proxy"):
            os.environ[k] = a.proxy
    recipes = load_recipes()
    names = [n.strip() for n in a.only.split(",")] if a.only else list(recipes)
    unknown = [n for n in names if n not in recipes]
    if unknown:
        p.error(f"no recipe {', '.join(unknown)}; known: {', '.join(recipes)}")
    if not re.fullmatch(r"\d{4}\.\d{2}\.\d{2}", a.version) and not a.force:
        p.error("--version is a date, YYYY.MM.DD (--force for another)")
    state = load_state()
    if a.adopt:
        return adopt(a.adopt, recipes, state, a.version)
    WORK.mkdir(exist_ok=True)
    DATA.mkdir(exist_ok=True)
    out = WORK / "out" / a.version
    out.mkdir(parents=True, exist_ok=True)
    say(f"Benchmark data {a.version}{' (dry run)' if a.dry_run else ''}: {len(names)} recipe(s)")
    built: list[str] = []
    kept_out: list[str] = []
    failed: list[str] = []
    pb = None
    for name in names:
        r = recipes[name]
        if r.get("publish") is False and not a.local:
            say(f"\n== {name}: not published (its licence forbids redistributing a derivative); make it yourself with tools/public-benchmarks.py")
            continue
        old = state["bundles"].get(name)
        say(f"\n== {name}: now {old['file'] if old else 'none'}")
        try:
            rev = revision(r)
        except Exception as e:  # noqa: BLE001 - one source down must not stop the others
            failed.append(f"{name}: revision not read ({e})")
            say("  ", failed[-1])
            continue
        if old and old.get("revision") == rev and not a.force:
            say(f"  source unchanged ({rev[:12]})")
            continue
        say(f"  source is {rev[:12]} (was {old['revision'][:12] if old else 'none'})")
        if a.dry_run:
            built.append(name)
            continue
        try:
            if "hf" in r:
                ensure_pyarrow()
            pb = pb or converter()
            src = WORK / "src" / name
            if src.exists():
                shutil.rmtree(src)
            size = fetch(name, r, rev, src)
            say(f"  fetched {size / 1e6:.1f} MB")
            bundle, n, manifest = make(pb, name, r, src, out)
        except (Exception, SystemExit) as e:  # noqa: BLE001 - the converter exits with a message on bad input
            failed.append(f"{name}: {e}")
            say("  failed:", e)
            continue
        why = check_bundle(bundle, old.get("tasks") if old else None)
        if why and not a.force:
            kept_out.append(f"{name}: {why}")
            say("  kept out:", why)
            bundle.unlink(missing_ok=True)
            continue
        src_label = (f"https://huggingface.co/datasets/{r['hf']}" if "hf" in r else f"https://github.com/{r['gh'][0]}" if "gh" in r else r["url"])
        state["bundles"][name] = {"file": bundle.name, "name": manifest["name"], "tasks": n, "licence": manifest["license"], "source": src_label,
                                  "revision": rev, "sha256": sha256(bundle), "built": a.version, "release": f"benchmarks-{a.version}"}
        shutil.rmtree(src, ignore_errors=True)
        built.append(name)
        say(f"  built {bundle.name}: {n} tasks")
    if a.dry_run:
        say(f"\nWould renew: {', '.join(built) or 'nothing'}")
    elif not a.local:
        save_state(state)
        write_index(state, a.version)
    drift_lines: list[str] = []
    if a.drift:
        say("\n== drift: the catalog's dataset addresses")
        drift_lines = drift()
        (DATA / "drift.md").write_text("# Catalog drift\n\n" + ("\n".join(drift_lines) if drift_lines else "Nothing: every address answers and matches.") + "\n")
        say("\n".join(drift_lines) or "  nothing")
    if a.local and a.publish:
        p.error("--local makes bundles for you, it never publishes")
    if a.publish and built and not a.dry_run:
        notes = (f"Benchmark data bundles renewed {a.version}: {', '.join(built)}. Ready-to-load for Admin -> Benchmarks -> Load a benchmark. "
                 "Each dataset keeps its own licence (README.md); SHA256SUMS lists the checksums; index.json lists every bundle and where it is.")
        files = [out / state["bundles"][n]["file"] for n in built] + [DATA / "index.json", DATA / "SHA256SUMS", DATA / "README.md"]
        tag = publish(a.version, files, notes)
        say(f"\nPublished {tag}: {len(built)} bundle(s)")
    elif a.publish and not built:
        say("\nNothing changed: nothing published")
    say(f"\nBuilt {len(built)}; kept out {len(kept_out)}; failed {len(failed)}")
    for line in kept_out + failed:
        say("  -", line)
    # A failed source is reported (non-zero) so the timer's unit shows it; a bundle kept out by a check is a finding, not a failure.
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
