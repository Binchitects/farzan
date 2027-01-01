#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The web knowledge pack: the openly licensed documentation of the web platform and of the libraries and tools web
applications are most built with, fetched and written as the work directory of core-intel's `web` pack.

    python3 tools/web-docs.py --fetch RAW                 # the sources, sparse and shallow
    python3 tools/web-docs.py --from RAW --out OUT        # OUT/index.json and a page per entry
    core-intel pack build --source web --work-dir OUT --out packs/web-1.0.kpack --version 1.0

SOURCES names each repository, the folders taken and its licence; each source's own licence file is a page of the pack
(licenses/NAME.md), and each page links to its source. A source is a facet a search can be kept to. Not taken: the
documentation of Tailwind CSS (not open), Redis (non-commercial), Prisma, Solid, Socket.IO, i18next, SWC and Sequelize
(no licence); esbuild, Motion and Workbox keep their documentation outside their repositories.

Names are symbols: MDN's titles ("fetch()", "Array.prototype.map()", "<dialog>"), and the code spans that head a section
("useState", "fs.readFile"). The provenance is each source's commit. Python standard library only.
"""
from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path
from typing import NamedTuple


class Source(NamedTuple):
    name: str
    repo: str
    licence: str
    paths: tuple[str, ...]      # folders or files of the repository that are its documentation
    skip: tuple[str, ...] = ()  # path parts (translations, old versions, other frameworks) left out
    site: str = ""              # the published site, when a page's address follows from its path; else GitHub's


def S(name: str, repo: str, licence: str, *paths: str, skip: tuple[str, ...] = (), site: str = "") -> Source:
    return Source(name, repo, licence, paths, skip, site)


SOURCES = [
    S("mdn", "mdn/content", "CC-BY-SA-2.5", "files/en-us/web", "files/en-us/webassembly", "files/en-us/glossary", "files/en-us/learn_web_development"),
    S("react", "reactjs/react.dev", "CC-BY-4.0", "src/content/learn", "src/content/reference", site="https://react.dev"),
    S("nextjs", "vercel/next.js", "MIT", "docs", "errors"),
    S("vue", "vuejs/docs", "CC-BY-4.0", "src/api", "src/guide", "src/style-guide", "src/error-reference", "src/glossary"),
    S("nuxt", "nuxt/nuxt", "MIT", "docs"),
    S("angular", "angular/angular", "MIT", "adev/src/content", skip=("examples",)),
    S("svelte", "sveltejs/svelte", "MIT", "documentation/docs"),
    S("sveltekit", "sveltejs/kit", "MIT", "documentation/docs"),
    S("astro", "withastro/docs", "MIT", "src/content/docs/en"),
    S("react-router", "remix-run/react-router", "MIT", "docs"),
    S("preact", "preactjs/preact-www", "MIT", "content/en/guide"),
    S("typescript", "microsoft/TypeScript-Website", "CC-BY-4.0", "packages/documentation/copy/en", "packages/tsconfig-reference/copy/en",
      "packages/glossary/copy/en"),
    S("nodejs", "nodejs/node", "MIT", "doc/api"),
    S("deno", "denoland/docs", "MIT", "runtime", "lint/rules", "examples", "deploy"),
    S("bun", "oven-sh/bun", "MIT", "docs", skip=("lint",)),
    S("express", "expressjs/expressjs.com", "CC-BY-4.0", "src/content/docs/en", "src/content/api/5x", skip=("3x", "4x")),
    S("fastify", "fastify/fastify", "MIT", "docs"),
    S("nestjs", "nestjs/docs.nestjs.com", "MIT", "content"),
    S("hono", "honojs/website", "MIT", "docs"),
    S("koa", "koajs/koa", "MIT", "docs"),
    S("trpc", "trpc/trpc", "MIT", "www/v11/docs"),
    S("graphql", "graphql/graphql.github.io", "MIT", "src/content/learn", "src/content/faq"),
    S("apollo-client", "apollographql/apollo-client", "MIT", "docs/source"),
    S("drizzle", "drizzle-team/drizzle-orm-docs", "CC-BY-4.0", "src/content/docs", "src/mdx"),
    S("typeorm", "typeorm/typeorm", "MIT", "apps/website/docs"),
    S("mongoose", "Automattic/mongoose", "MIT", "docs", skip=("5.x", "6.x", "7.x")),
    S("redux-toolkit", "reduxjs/redux-toolkit", "MIT", "docs"),
    S("redux", "reduxjs/redux", "MIT", "docs"),
    S("zustand", "pmndrs/zustand", "MIT", "README.md", "docs"),
    S("jotai", "pmndrs/jotai", "MIT", "docs"),
    S("mobx", "mobxjs/mobx", "MIT", "docs"),
    S("tanstack-query", "TanStack/query", "MIT", "docs", skip=("angular", "preact", "solid", "svelte", "vue", "lit")),
    S("tanstack-router", "TanStack/router", "MIT", "docs", skip=("solid", "vue")),
    S("tanstack-table", "TanStack/table", "MIT", "docs", skip=("angular", "preact", "solid", "svelte", "vue", "lit", "qwik", "octane", "alpine", "ember")),
    S("tanstack-form", "TanStack/form", "MIT", "docs", skip=("angular", "preact", "solid", "svelte", "vue", "lit")),
    S("swr", "vercel/swr-site", "Apache-2.0", "content/docs"),
    S("react-hook-form", "react-hook-form/documentation", "MIT", "src/content", skip=("faqs",)),
    S("zod", "colinhacks/zod", "MIT", "packages/docs/content", skip=("blog",)),
    S("mui", "mui/material-ui", "MIT", "docs/data/material", "docs/data/system"),
    S("shadcn", "shadcn-ui/ui", "MIT", "apps/v4/content/docs", skip=("changelog",)),
    S("radix", "radix-ui/website", "MIT", "data/primitives/docs", "data/themes/docs"),
    S("chakra", "chakra-ui/chakra-ui", "MIT", "apps/www/content/docs"),
    S("antd", "ant-design/ant-design", "MIT", "docs/react", "components", skip=("demo", "__tests__")),
    S("bootstrap", "twbs/bootstrap", "MIT", "site/src/content/docs"),
    S("sass", "sass/sass-site", "MIT", "source/documentation"),
    S("postcss", "postcss/postcss", "MIT", "docs", "README.md"),
    S("vite", "vitejs/vite", "MIT", "docs", skip=("blog",)),
    S("webpack", "webpack/webpack.js.org", "CC-BY-4.0", "src/content"),
    S("rollup", "rollup/rollup", "MIT", "docs"),
    S("vitest", "vitest-dev/vitest", "MIT", "docs", skip=("blog",)),
    S("jest", "jestjs/jest", "MIT", "docs"),
    S("playwright", "microsoft/playwright", "Apache-2.0", "docs/src"),
    S("cypress", "cypress-io/cypress-documentation", "MIT", "docs"),
    S("testing-library", "testing-library/testing-library-docs", "MIT", "docs"),
    S("storybook", "storybookjs/storybook", "MIT", "docs", skip=("_snippets",)),
    S("eslint", "eslint/eslint", "MIT", "docs/src", skip=("contribute", "maintain")),
    S("prettier", "prettier/prettier", "MIT", "docs"),
    S("biome", "biomejs/website", "MIT", "src/content/docs",
      skip=("ar", "de", "es", "fr", "hi", "it", "ja", "ko", "pl", "pt-br", "ru", "zh-cn", "zh-tw", "blog")),
    S("npm", "npm/documentation", "CC-BY-4.0", "content/cli/v12"),
    S("pnpm", "pnpm/pnpm.io", "MIT", "docs"),
    S("yarn", "yarnpkg/berry", "BSD-2-Clause", "packages/docusaurus/docs"),
    S("turborepo", "vercel/turborepo", "MIT", "apps/docs/content/docs"),
    S("nx", "nrwl/nx", "MIT", "astro-docs/src/content/docs"),
    S("authjs", "nextauthjs/next-auth", "ISC", "docs/pages"),
    S("better-auth", "better-auth/better-auth", "MIT", "docs/content/docs"),
    S("d3", "d3/d3", "ISC", "docs"),
    S("chartjs", "chartjs/Chart.js", "MIT", "docs"),
    S("threejs", "mrdoob/three.js", "MIT", "docs/pages"),
    S("date-fns", "date-fns/date-fns", "MIT", "pkgs/core/docs", "README.md"),
    S("owasp", "OWASP/CheatSheetSeries", "CC-BY-SA-4.0", "cheatsheets"),
]

DOC_SUFFIXES = (".md", ".mdx", ".mdoc")
SKIP_NAMES = {"summary.md", "contributing.md", "changelog.md", "code_of_conduct.md", "license.md", "_sidebar.md"}
SKIP_PARTS = {"node_modules", "__tests__", "__fixtures__", ".vitepress"}


def say(*parts: object) -> None:
    print(*parts, flush=True)


def git(*args: str, cwd: Path | None = None) -> str:
    return subprocess.run(["git", *args], cwd=cwd, check=True, text=True, capture_output=True).stdout.strip()


# ---------------------------------------------------------------------------------------------------------- fetching

def fetch_source(raw: Path, src: Source) -> None:
    """A shallow checkout of the documentation folders and the root's files (its licence), renewed to the default branch's tip."""
    dest = raw / src.name
    url = f"https://github.com/{src.repo}"
    if not (dest / ".git").is_dir():
        shutil.rmtree(dest, ignore_errors=True)
        git("clone", "-q", "--depth", "1", "--filter=blob:none", "--no-checkout", url, str(dest))
    git("fetch", "-q", "--depth", "1", "--filter=blob:none", "origin", "HEAD", cwd=dest)
    # Cone mode takes the root's files with the folders: a README or licence named in paths is one of those.
    git("sparse-checkout", "set", "--cone", *[p for p in src.paths if not p.endswith(".md")] or ["docs"], cwd=dest)
    git("checkout", "-q", "--force", "--detach", "FETCH_HEAD", cwd=dest)
    say(f"  {src.name}: {git('rev-parse', '--short=12', 'HEAD', cwd=dest)}")


def fetch(raw: Path) -> None:
    raw.mkdir(parents=True, exist_ok=True)
    for src in SOURCES:
        fetch_source(raw, src)


# ----------------------------------------------------------------------------------------------------------- reading

class Page:
    def __init__(self, path: str, title: str, url: str, body: str, symbols: list[dict] | None = None):
        self.path, self.title, self.url, self.body, self.symbols = path, title, url, body.strip() + "\n", symbols or []


def read(path: Path) -> str:
    return path.read_bytes().decode("utf-8", "replace").replace("\r\n", "\n").replace("\r", "\n").lstrip("﻿")


def slug(rel: str) -> str:
    return re.sub(r"[^A-Za-z0-9._/-]+", "-", rel).strip("-")


def front_matter(text: str) -> tuple[dict[str, str], str]:
    """The top-level `key: value` lines of a page's front matter, and the text after it."""
    m = re.match(r"\A---\n(.*?)\n---[ \t]*\n", text, re.S)
    if not m:
        return {}, text
    out: dict[str, str] = {}
    for line in m.group(1).split("\n"):
        k = re.match(r"^(title|description|summary|slug|page-type|nav-title|sidebar_label):\s*(.+)$", line)
        if k and k.group(2).strip() not in (">", "|", ">-", "|-"):
            out[k.group(1)] = k.group(2).strip().strip("'\"")
    return out, text[m.end():]


def plain(s: str) -> str:
    """A heading's or title's text: no anchor ids, links, tags around words, or emphasis marks."""
    s = re.sub(r"\{/\*.*?\*/\}|\{#[^}]*\}|\[#[^\]]*\]\s*$", "", s)
    s = re.sub(r"\[([^\]]*)\]\([^)]*\)", r"\1", s)
    return re.sub(r"[`*]|\\(?=[<>_\[\]()])", "", s).strip()


def outside_fences(text: str, change) -> str:
    """Every line not inside a ``` or ~~~ block passed through change (which may drop it by returning None)."""
    out, fence = [], ""
    for line in text.split("\n"):
        m = re.match(r"^\s*(`{3,}|~{3,})", line)
        if fence:
            out.append(line)
            if m and m.group(1)[0] == fence[0] and len(m.group(1)) >= len(fence) and not line.strip()[len(m.group(1)):].strip():
                fence = ""
            continue
        if m:
            fence = m.group(1)
            out.append(line)
            continue
        kept = change(line)
        if kept is not None:
            out.append(kept)
    return "\n".join(out)


MACRO = re.compile(r"\{\{\s*([A-Za-z_][\w-]*)\s*(?:\((.*?)\))?\s*\}\}", re.S)
MACRO_ARG = re.compile(r'"((?:[^"\\]|\\.)*)"|\'((?:[^\'\\]|\\.)*)\'|([^,\s][^,]*)')
# MDN macros that link a name: their text is the second argument when given, else the first.
MDN_LINKS = {"domxref", "jsxref", "cssxref", "htmlelement", "svgelement", "svgattr", "httpheader", "httpmethod", "httpstatus", "glossary",
             "mathmlelement", "webextapiref", "csssyntaxlink", "htmlattrxref", "cssxrefs", "rfc"}


def mdn_macro(m: re.Match) -> str:
    """A KumaScript macro: a link's words kept, sidebars, compatibility tables and banners dropped."""
    kind = m.group(1).lower()
    args = [next(g for g in a.groups() if g is not None).strip() for a in MACRO_ARG.finditer(m.group(2) or "")]
    if kind not in MDN_LINKS or not args:
        return ""
    if kind == "rfc":
        return f"RFC {args[0]}"
    text = args[1] if len(args) > 1 and args[1] else args[0]
    if kind == "htmlelement" and not (len(args) > 1 and args[1]):
        text = f"<{text}>"
    return f"`{text}`"


def clean(text: str, mdn: bool = False) -> str:
    """Markdown or MDX as text: imports, lines that are only JSX or HTML tags, comments and directive fences dropped."""
    text = re.sub(r"\{/\*(?!\s*[\w.-]+\s*\*/).*?\*/\}\n?", "", text, flags=re.S)
    if mdn:
        text = MACRO.sub(mdn_macro, text)

    def line(ln: str) -> str | None:
        if re.match(r"^(import|export)\s.*(from\s+['\"]|['\"];?$|[{(\[]$|;$)", ln):
            return None
        if re.match(r"^\s*</?[A-Za-z][\w.:-]*(\s[^<>]*)?/?>\s*$", ln):
            return None
        if re.match(r"^\s*:::+\s*[\w-]*\s*$", ln):
            return None
        return re.sub(r"^(\s*:::+)\s*[\w-]+[ \t]+(.+)$", r"\2", ln)

    text = outside_fences(re.sub(r"<!--.*?-->\n?", "", text, flags=re.S), line)
    return re.sub(r"\n{3,}", "\n\n", text)


SPAN_HEADING = re.compile(r"^#{1,4}[ \t]+(?:(?:Class|Event|Method|Static method):\s*)?`([^`]+)`")
# A page titled by an API's own name ("useQuery", "createRouter()") defines it though no heading repeats it.
TITLE_NAME = re.compile(r"^((?:use|create|define)[A-Z]\w*)(?:\(\))?$")
NAME = re.compile(r"^(?:new\s+)?(<[A-Za-z][\w.-]*\s*/?>|[A-Za-z_$@][\w$]*(?:[.#:-][\w$]+)*)(\(.*)?$")
# A heading that is a call with no code span: Vue's "## ref()", Express's "### app.get(name)".
CALL_HEADING = re.compile(r"^#{2,4}[ \t]+((?:[A-Za-z_$][\w$]*\.)*[A-Za-z_$][\w$]+)\(([^()]*)\)[ \t]*(?:\{#[^}]*\})?[ \t]*$")
# Playwright's API pages: "## async method: Page.goto", "## property: Page.clock".
MEMBER_HEADING = re.compile(r"^##[ \t]+(?:async[ \t]+)?(method|property|event):[ \t]+([A-Z]\w*)\.(\w+)")


def heading_symbols(body: str) -> list[dict]:
    """The names that head a page's sections as code spans: `useState(initialState)`, `fs.readFile(path)`, `<Suspense>`."""
    found: dict[str, dict] = {}

    def line(ln: str) -> str:
        m = SPAN_HEADING.match(ln)
        if m and (n := NAME.match(m.group(1).strip())):
            name, call = n.group(1), n.group(2)
            if name.startswith("<"):
                name = name.strip("<>/ ")
                found.setdefault(name, {"name": name, "kind": "component", "namespace": "", "signature": m.group(1)})
            elif len(name) > 1:
                found.setdefault(name, {"name": name, "kind": "function" if call else "api", "namespace": "", "signature": m.group(1) if call else ""})
        elif c := CALL_HEADING.match(ln):
            found.setdefault(c.group(1), {"name": c.group(1), "kind": "function", "namespace": "", "signature": f"{c.group(1)}({c.group(2)})"})
        elif p := MEMBER_HEADING.match(ln):
            kind, owner, member = p.groups()
            for name in (f"{owner}.{member}", f"{owner[0].lower()}{owner[1:]}.{member}"):
                found.setdefault(name, {"name": name, "kind": kind, "namespace": "", "signature": ""})
        return ln

    outside_fences(body, line)
    return list(found.values())


def mdn_symbols(title: str, page_type: str, rel: str) -> list[dict]:
    """MDN's title as the page's name: "fetch()" and "Window: fetch() method" are fetch and Window.fetch."""
    if page_type in ("guide", "landing-page", "") or rel.startswith(("glossary/", "learn_web_development/")):
        return []
    names = []
    m = re.match(r"^([\w.]+): (.+?)(?: (?:static method|instance method|method|property|event|constructor))$", title)
    if m:
        member = m.group(2).removesuffix("()")
        names = [f"{m.group(1)}.{member}", member]
    elif page_type.startswith("html-element") or page_type.startswith("svg-element"):
        names = [re.sub(r"^<([\w-]+).*", r"\1", title), title.split(":")[0]]
    elif " " not in title:
        names = [title.removesuffix("()")]
        if ".prototype." in names[0]:
            names.append(names[0].replace(".prototype.", "."))
    elif page_type.startswith(("css-", "http-")):
        names = [title.split()[0]]
    kind = page_type.rsplit("-", 1)[-1] or "api"
    return [{"name": n, "kind": kind, "namespace": "", "signature": ""} for n in dict.fromkeys(names) if n]


def url_for(src: Source, rel: str, repo_rel: str, commit: str, meta: dict[str, str]) -> str:
    if src.name == "mdn" and meta.get("slug"):
        return "https://developer.mozilla.org/en-US/docs/" + meta["slug"]
    if src.site:
        page = re.sub(r"(^|/)index$", "", re.sub(r"\.(md|mdx|mdoc)$", "", rel))
        return f"{src.site}/{page}".rstrip("/")
    return f"https://github.com/{src.repo}/blob/{commit or 'HEAD'}/{repo_rel}"


def source_files(root: Path, src: Source):
    """Every documentation file of a source, with its path inside the folder it was taken from."""
    for sub in src.paths:
        top = root / sub
        if top.is_file():
            yield top, top.name, sub
            continue
        if not top.is_dir():
            continue
        for f in sorted(top.rglob("*")):
            parts = f.relative_to(top).parts
            if not f.is_file() or f.is_symlink() or f.suffix.lower() not in DOC_SUFFIXES or f.name.lower() in SKIP_NAMES:
                continue
            if re.match(r"(?i)change[-_]?log", f.name):
                continue  # release notes: long lists of fixes that crowd out the documentation
            if f.name.startswith((".", "_")) or SKIP_PARTS & set(parts) or set(src.skip) & set(parts[:-1]):
                continue
            # Ant Design keeps each component's page beside its code: only the English page, not its Chinese twin.
            if re.search(r"\.zh-CN\.mdx?$|\.zh\.mdx?$", f.name):
                continue
            rel = f.relative_to(top).as_posix()
            # Two folders of one source keep their pages apart by the folder's own name.
            yield f, f"{top.name}/{rel}" if len([p for p in src.paths if not p.endswith(".md")]) > 1 else rel, f"{sub}/{rel}"


def pages_of(raw: Path, src: Source, commit: str) -> list[Page]:
    root = raw / src.name
    out: list[Page] = []
    for f, rel, repo_rel in source_files(root, src):
        meta, text = front_matter(read(f))
        # Angular's guides give their title in a header tag, not a heading.
        header = re.match(r'\s*<docs-decorative-header[^>]*\btitle="([^"]+)"[^>]*>', text)
        if header:
            meta.setdefault("title", header.group(1))
            text = text[header.end():]
        text = clean(text, mdn=src.name == "mdn")
        heading = re.search(r"^#[ \t]+(.+?)[ \t]*#*$", outside_fences(text, lambda ln: ln), re.M)
        stem = f.parent.name if f.stem.lower() in ("index", "readme") else f.stem
        title = plain(meta.get("title") or (heading.group(1) if heading else "") or re.sub(r"^\d+[-.]", "", stem))
        text = text.strip()
        if re.match(r"#[ \t]", text):
            text = re.sub(r"\A#[ \t]+.*\n*", "", text)
        desc = meta.get("description") or meta.get("summary") or ""
        symbols = mdn_symbols(title, meta.get("page-type", ""), rel) if src.name == "mdn" else heading_symbols(text)
        if src.name != "mdn" and (t := TITLE_NAME.match(title)) and not any(s["name"] == t.group(1) for s in symbols):
            symbols.append({"name": t.group(1), "kind": "api", "namespace": "", "signature": ""})
        if src.name == "eslint" and "/rules/" in f"/{repo_rel}" and f.stem != "index":
            symbols.append({"name": f.stem, "kind": "rule", "namespace": "eslint", "signature": ""})
        if not symbols and len(text) < 120:
            continue
        body = f"# {title}\n\nSource: {src.name}\n\n" + (f"{desc}\n\n" if desc and desc not in text else "") + text
        for s in symbols:
            s["namespace"] = s["namespace"] or src.name
        # A folder's index page is named by its folder (MDN's every page is one): lookups rank a page whose file is the name asked.
        stem_path = re.sub(r"(?<=.)/index$", "", re.sub(r"[.](md|mdx|mdoc)$", "", rel))
        path = f"{src.name}/{slug(stem_path)}.md"
        out.append(Page(path, title, url_for(src, rel, repo_rel, commit, meta), body, symbols))
    return out


def licence_page(raw: Path, src: Source, commit: str) -> Page:
    """The source's own licence file, as MIT, ISC, BSD and Apache require it to travel with the text."""
    root = raw / src.name
    found = sorted(f for f in root.glob("*") if f.is_file() and re.match(r"(?i)^(licen[cs]e|copying|notice)", f.name)) if root.is_dir() else []
    text = "\n\n".join(f"## {f.name}\n\n```\n{read(f).strip()}\n```" for f in found)
    body = (f"# Licence of the {src.name} documentation\n\nFrom https://github.com/{src.repo} under {src.licence}. "
            f"Farzan Arena's tools/web-docs.py converted its pages to plain Markdown.\n\n{text}")
    return Page(f"licenses/{src.name}.md", f"Licence of the {src.name} documentation", f"https://github.com/{src.repo}", body)


def commit_of(raw: Path, src: Source) -> str:
    d = raw / src.name
    return git("rev-parse", "--short=12", "HEAD", cwd=d) if (d / ".git").is_dir() else ""


def write(raw: Path, out: Path, require_all: bool = True) -> dict:
    pages: dict[str, Page] = {}
    provenance, counts = [], {}
    for src in SOURCES:
        commit = commit_of(raw, src)
        found = pages_of(raw, src, commit)
        counts[src.name] = len(found)
        if not found:
            # A moved folder must stop the build, not quietly drop a library from the pack.
            if require_all:
                raise SystemExit(f"{src.name}: no pages under {', '.join(src.paths)} of {src.repo}: its documentation moved; fix SOURCES")
            continue
        for p in [*found, licence_page(raw, src, commit)]:
            if p.path not in pages or len(p.body) > len(pages[p.path].body):
                pages[p.path] = p
        if commit:
            provenance.append(f"{src.name}={commit}")
    if not provenance and (raw / "PROVENANCE").is_file():  # a fixture's
        provenance.append(read(raw / "PROVENANCE").strip())
    shutil.rmtree(out, ignore_errors=True)
    docs = []
    # MDN first: a name lookup takes its first few matches in the order the pages were written, and the platform's own
    # page of a name ("fetch") must be among them, not crowded out by the libraries that mention it.
    for path in sorted(pages, key=lambda x: (not x.startswith("mdn/"), x)):
        p = pages[path]
        f = out / p.path
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(p.body, encoding="utf-8")
        docs.append({"path": p.path, "title": p.title, "url": p.url, "symbols": p.symbols})
    index = {"provenance": ",".join(provenance), "docs": docs}
    out.mkdir(parents=True, exist_ok=True)
    (out / "index.json").write_text(json.dumps(index, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    index["counts"] = counts
    return index


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--fetch", metavar="RAW", help="fetch the sources into RAW")
    ap.add_argument("--from", dest="src", metavar="RAW", help="the fetched sources")
    ap.add_argument("--out", help="the work directory to write")
    a = ap.parse_args()
    if a.fetch:
        say("fetching web")
        fetch(Path(a.fetch))
    if a.src:
        if not a.out:
            ap.error("--from needs --out")
        index = write(Path(a.src), Path(a.out))
        say("  " + ", ".join(f"{n} {c}" for n, c in index["counts"].items()))
        say(f"web: {len(index['docs'])} pages, {sum(len(d['symbols']) for d in index['docs'])} symbols")
    return 0


if __name__ == "__main__":
    sys.exit(main())
