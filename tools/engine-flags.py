#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Every flag of an inference engine, as JSON, from the engine's own --help.

The model form's Advanced box lists the flags of the model's engine (name, aliases, what it takes, its default, what it
does, its group), searchable. The list is made here, from the help text of the engine release the stack runs, so it is
never older than the engine: run it again after an engine upgrade (docs/development.md#engine-flags).

    tools/engine-flags.py parse KIND HELP_FILE [--version V]   print the catalog of KIND from a help text
    tools/engine-flags.py write                                make src/Llm.Api/Models/engine-flags/*.json from the
                                                                engines' images (docker, with --gpus all where the engine
                                                                loads CUDA to print its help)

KIND is one of llamacpp, vllm, sglang, lmdeploy, strata, freetoken, sdcpp. Two layouts are read: argparse's (vLLM, SGLang,
LMDeploy, Strata, FreeToken) and the C++ servers' (llama.cpp, stable-diffusion.cpp).
"""
from __future__ import annotations

import json
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "src" / "Llm.Api" / "Models" / "engine-flags"

# kind -> (docker image argument in the compose files, the command that prints its help, whether it needs --gpus all)
ENGINES = {
    "llamacpp": ("ghcr.io/ggml-org/llama.cpp:server-cuda-b13024", ["/app/llama-server", "--help"], False, "cpp"),
    "vllm": ("arena-vllm:latest", ["vllm", "serve", "--help=all"], True, "argparse"),
    "sglang": ("arena-sglang:1.0.0", ["python", "-m", "sglang.launch_server", "--help"], False, "argparse"),
    "lmdeploy": ("arena-lmdeploy:0.18.0", ["lmdeploy", "serve", "api_server", "--help"], False, "argparse"),
    "strata": ("ghcr.io/niko1221/strata:0.2.28-cuda13", ["strata", "launch", "--help"], True, "argparse"),
    "freetoken": ("arena-freetoken:latest", ["ft", "serve", "--help"], False, "argparse"),
    "ollama": ("arena-ollama:latest", ["ollama", "serve", "--help"], False, "env"),
    "sdcpp": ("ghcr.io/leejet/stable-diffusion.cpp:arena-dc3c26a20107", ["/sd-server", "-h"], True, "cpp"),
}

NOISE = re.compile(r"^(W|I|E)\d{4} |^\[?\d{4}-\d\d-\d\d|Traceback|^\s+File |^\w*Error:")


def clean(text: str) -> str:
    return " ".join(text.split())


def flag_entry(invocation: str, help_lines: list[str], group: str) -> dict | None:
    """One flag from its invocation text ("--ctx-size N, -c N", "-c, --ctx-size N") and its help lines."""
    names: list[str] = []
    metavar = ""
    choices: list[str] = []
    for part in re.split(r",\s*(?=-)", invocation.strip()):
        tokens = part.split()
        if not tokens or not tokens[0].startswith("-"):
            continue
        names.append(tokens[0])
        rest = " ".join(tokens[1:])
        if rest and not metavar:
            metavar = rest
        # argparse's {a,b}, or the Python list some of vLLM's flags print as their value: ['a', 'b'].
        m = re.search(r"\{([^}]*)\}", part) or re.search(r"\[('[^\]]*')\]", part)
        if m and not choices:
            choices = [c.strip().strip("'") for c in m.group(1).split(",") if c.strip()]
    if not names:
        return None
    # --enable-x, --disable-x written on one line: both are names of one flag (a switch).
    long = [n for n in names if n.startswith("--")]
    name = long[0] if long else names[0]
    text = clean(" ".join(help_lines))
    default = None
    d = re.search(r"\(default:\s*([^)]*)\)", text)
    if d:
        default = d.group(1).strip()
        text = (text[: d.start()] + text[d.end():]).strip()
    env = None
    e = re.search(r"\(env:\s*([A-Z0-9_]+)\)", text)
    if e:
        env = e.group(1)
        text = (text[: e.start()] + text[e.end():]).strip()
    kind = "switch"
    if metavar or choices:
        kind = "choice" if choices else "value"
        low = metavar.lower()
        # Numbers only where the help says so (a metavar of N, INT or <int>, or a type in the text): anything else is text, which the
        # engine checks itself.
        if not choices:
            if re.fullmatch(r"<?(n|num)>?", low):
                kind = "number"  # llama.cpp writes N for whole numbers and fractions alike
            elif re.fullmatch(r"<?int>?", low) or re.search(r"\btype:\s*int\b", " ".join(help_lines).lower()):
                kind = "int"
            elif re.fullmatch(r"<?float>?", low) or re.search(r"\btype:\s*float\b", " ".join(help_lines).lower()):
                kind = "float"
    return {
        "name": name,
        "aliases": [n for n in names if n != name],
        "value": metavar or None,
        "kind": kind,
        "choices": choices,
        "default": default,
        "env": env,
        "group": group,
        "help": text or "(the engine's help says nothing more about it)",
    }


def parse_argparse(text: str) -> list[dict]:
    flags: list[dict] = []
    group = "Options"
    lines = text.splitlines()
    i = 0
    cur: tuple[str, list[str]] | None = None
    gap = re.compile(r"\s{2,}(?=\S)")

    def close() -> None:
        nonlocal cur
        if cur:
            f = flag_entry(cur[0], cur[1], group)
            if f:
                flags.append(f)
        cur = None

    for line in lines:
        if not line.strip() or NOISE.search(line):
            if not line.strip():
                continue
            continue
        h = re.match(r"^(\S[^:]*):\s*$", line)
        if h and not line.startswith("usage") and not line.startswith(" "):
            close()
            group = {"options": "Options", "positional arguments": "Positional"}.get(h.group(1).lower(), h.group(1).strip())
            continue
        m = re.match(r"^  (-\S.*)$", line)
        if m:
            close()
            body = m.group(1)
            parts = gap.split(body, maxsplit=1)
            cur = (parts[0], [parts[1]] if len(parts) > 1 else [])
            continue
        if cur and line.startswith("   "):
            cur[1].append(line.strip())
            continue
        if cur and not line.startswith(" "):
            close()
    close()
    return [f for f in flags if f["name"] not in ("-h", "--help")]


def parse_cpp(text: str) -> list[dict]:
    """llama.cpp's and stable-diffusion.cpp's help: "-c,    --ctx-size N   what it does (default: ...)"."""
    flags: list[dict] = []
    group = "Options"
    cur: tuple[str, list[str]] | None = None
    # Two or more spaces that do not follow a comma end the invocation.
    gap = re.compile(r"(?<![,\s])\s{2,}(?=\S)")

    def close() -> None:
        nonlocal cur
        if cur:
            f = flag_entry(cur[0], cur[1], group)
            if f:
                flags.append(f)
        cur = None

    for line in text.splitlines():
        if not line.strip():
            continue
        h = re.match(r"^-{3,}\s*(.*?)\s*-{3,}$", line)
        if h:
            close()
            group = h.group(1) or group
            continue
        h = re.match(r"^([A-Z][A-Za-z ]+ Options?|[A-Z][A-Za-z ]+ (Parameters|Params)):?\s*$", line)
        if h:
            close()
            group = h.group(1).strip()
            continue
        m = re.match(r"^\s{0,2}(-\S.*)$", line)
        if m and not re.match(r"^\s{3,}", line):
            close()
            parts = gap.split(m.group(1).rstrip(), maxsplit=1)
            cur = (parts[0], [parts[1]] if len(parts) > 1 else [])
            continue
        if cur and re.match(r"^\s{10,}", line):
            cur[1].append(line.strip())
            continue
        if cur and not line.startswith(" "):
            close()
    close()
    return [f for f in flags if f["name"] not in ("-h", "--help")]


def parse_env(text: str) -> list[dict]:
    """Ollama has no flags: its settings are environment variables, listed under "Environment Variables:" of `ollama serve --help`."""
    flags: list[dict] = []
    on = False
    for line in text.splitlines():
        if line.startswith("Environment Variables"):
            on = True
            continue
        m = on and re.match(r"^\s+([A-Z][A-Z0-9_]+)\s{2,}(\S.*)$", line)
        if m:
            help_text = clean(m.group(2))
            d = re.search(r"\(default:?\s*([^)]*)\)", help_text)
            flags.append({"name": m.group(1), "aliases": [], "value": "VALUE", "kind": "value", "choices": [], "default": d.group(1).strip().strip('"') if d else None,
                          "env": m.group(1), "group": "Environment", "help": help_text})
    return flags


def catalog(kind: str, text: str, version: str | None) -> dict:
    layout = ENGINES[kind][3]
    flags = parse_argparse(text) if layout == "argparse" else parse_env(text) if layout == "env" else parse_cpp(text)
    seen: dict[str, dict] = {}
    for f in flags:
        seen.setdefault(f["name"], f)
    return {"kind": kind, "version": version or ENGINES[kind][0], "flags": sorted(seen.values(), key=lambda f: f["name"])}


def run_help(kind: str) -> str:
    image, cmd, gpus, _ = ENGINES[kind]
    entry = cmd[0]
    args = ["docker", "run", "--rm", *(["--gpus", "all"] if gpus else []), "--entrypoint", entry, image, *cmd[1:]]
    out = subprocess.run(args, capture_output=True, text=True, timeout=900)
    return out.stdout + out.stderr


def main(argv: list[str]) -> int:
    if len(argv) >= 3 and argv[0] == "parse":
        version = argv[argv.index("--version") + 1] if "--version" in argv else None
        print(json.dumps(catalog(argv[1], Path(argv[2]).read_text(), version), indent=2, ensure_ascii=False))
        return 0
    if argv[:1] == ["write"]:
        OUT.mkdir(parents=True, exist_ok=True)
        for kind in ENGINES:
            cat = catalog(kind, run_help(kind), None)
            (OUT / f"{kind}.json").write_text(json.dumps(cat, indent=1, ensure_ascii=False) + "\n")
            print(f"{kind}: {len(cat['flags'])} flags ({cat['version']})")
        return 0
    print(__doc__)
    return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
