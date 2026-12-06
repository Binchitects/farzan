#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The rust, golang and virtualization knowledge packs: openly licensed documentation fetched and written as the work
directory of core-intel's `rust`, `golang` and `virtualization` packs.

    python3 tools/dev-docs-packs.py --fetch RAW [--pack rust|golang|virtualization|all]   # the sources, sparse and shallow
    python3 tools/dev-docs-packs.py --from RAW --out OUT --pack rust                       # OUT/index.json and a page per entry
    core-intel pack build --source rust --work-dir OUT --out packs/rust-1.0.kpack --version 1.0

What is taken, and under which licence (each page names its source; the pack's licence line lists them all):

- rust (MIT OR Apache-2.0; the Rust Project): the Book, the Reference, Rust by Example, the Cargo Book, the Rustonomicon, the
  Edition Guide, the Async Book, the rustc book (with its lint listing), the Unstable Book, the Style Guide and Clippy's book,
  and the standard library (std, core and alloc) and the error index as rustdoc renders them, from the rust-docs component.
- golang (BSD-3-Clause; the Go Authors, the text of go.dev also CC-BY-4.0): the language specification and the memory
  model, Effective Go, the module reference, the guides and release notes of go.dev/doc, the Tour of Go, the `go` command's
  documentation, and the doc comments of every exported name of the standard library.
- virtualization: Docker's documentation and CLI reference (Apache-2.0), the Compose Specification (Apache-2.0), Moby's docs,
  Podman, Buildah and Skopeo's manual pages (Apache-2.0), Kubernetes (CC-BY-4.0), kind (Apache-2.0), K3s (CC-BY-4.0),
  containerd and the OCI image, runtime and distribution specifications (Apache-2.0), Microsoft's Hyper-V documentation
  (CC-BY-4.0), govmomi's and pyvmomi's (Apache-2.0: VMware's open API clients; VMware's product documentation is proprietary and
  not taken) and libvirt's documentation (LGPL-2.1-or-later; the text only).
  Left out because of their licences: QEMU's docs (GPL-2.0), the VirtualBox manual (GPL-3.0), Proxmox's (AGPL-3.0), Vagrant's
  (BUSL-1.1).

Names are symbols: Rust paths ("std::vec::Vec", "Vec::push", "E0382"), Go's ("net/http.Client", "http.Client.Do", "go build"),
commands ("docker run", "podman-run", "kubectl", "govc vm.create"), Dockerfile instructions ("FROM"). Each source is a facet a
search can be kept to. The provenance is each source's commit (or archive's SHA-256). Python standard library, and PyYAML for
Docker's CLI data (system python3-yaml).
"""
from __future__ import annotations

import argparse
import hashlib
import html
import html.parser
import json
import re
import shutil
import subprocess
import sys
import tarfile
from pathlib import Path

RUST_DOCS_URL = "https://static.rust-lang.org/dist/channel-rust-stable.toml"

# name -> (checkout directory, URL, branch, sparse paths) for what is fetched with git.
GIT = {
    "rust": [
        ("rust-book", "https://github.com/rust-lang/book", "main", ["src", "listings"]),
        ("rust-reference", "https://github.com/rust-lang/reference", "master", ["src"]),
        ("rust-by-example", "https://github.com/rust-lang/rust-by-example", "master", ["src"]),
        ("cargo", "https://github.com/rust-lang/cargo", "master", ["src/doc/src"]),
        ("nomicon", "https://github.com/rust-lang/nomicon", "master", ["src"]),
        ("edition-guide", "https://github.com/rust-lang/edition-guide", "master", ["src"]),
        ("async-book", "https://github.com/rust-lang/async-book", "master", ["src", "examples"]),
        ("clippy", "https://github.com/rust-lang/rust-clippy", "main", ["book/src"]),
        ("rust", "https://github.com/rust-lang/rust", "main", ["src/doc/rustc/src", "src/doc/unstable-book/src", "src/doc/style-guide/src"]),
    ],
    "golang": [
        ("go-website", "https://github.com/golang/website", "master", ["_content/doc", "_content/ref", "_content/tour"]),
        ("golang-go", "https://github.com/golang/go", None, ["doc", "src"]),
    ],
    "virtualization": [
        ("docker-docs", "https://github.com/docker/docs", "main", ["content", "data/cli", "_vendor"]),
        ("compose-spec", "https://github.com/compose-spec/compose-spec", "main", ["."]),
        ("moby", "https://github.com/moby/moby", "master", ["docs"]),
        ("podman", "https://github.com/containers/podman", "main", ["docs/source"]),
        ("buildah", "https://github.com/containers/buildah", "main", ["docs"]),
        ("skopeo", "https://github.com/containers/skopeo", "main", ["docs"]),
        ("k8s-website", "https://github.com/kubernetes/website", "main", ["content/en/docs"]),
        ("kind", "https://github.com/kubernetes-sigs/kind", "main", ["site/content"]),
        ("k3s-docs", "https://github.com/k3s-io/docs", "main", ["docs"]),
        ("containerd", "https://github.com/containerd/containerd", "main", ["docs"]),
        ("image-spec", "https://github.com/opencontainers/image-spec", "main", ["."]),
        ("runtime-spec", "https://github.com/opencontainers/runtime-spec", "main", ["."]),
        ("distribution-spec", "https://github.com/opencontainers/distribution-spec", "main", ["."]),
        ("virt-docs", "https://github.com/MicrosoftDocs/Virtualization-Documentation", "main", ["virtualization"]),
        ("windowsserverdocs", "https://github.com/MicrosoftDocs/windowsserverdocs", "main", ["WindowsServerDocs/virtualization"]),
        ("govmomi", "https://github.com/vmware/govmomi", "main", ["docs", "govc"]),
        ("pyvmomi", "https://github.com/vmware/pyvmomi", "master", ["docs"]),
        ("libvirt", "https://github.com/libvirt/libvirt", "master", ["docs"]),
    ],
}
PACKS = ("rust", "golang", "virtualization")


def say(*parts: object) -> None:
    print(*parts, flush=True)


def git(*args: str, cwd: Path | None = None) -> str:
    return subprocess.run(["git", *args], cwd=cwd, check=True, text=True, capture_output=True).stdout.strip()


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


# ---------------------------------------------------------------------------------------------------------- fetching

def go_version() -> str:
    """The newest stable Go release (go.dev/dl's own list)."""
    import urllib.request
    with urllib.request.urlopen(urllib.request.Request("https://go.dev/dl/?mode=json", headers={"User-Agent": "arena-packs"}), timeout=60) as r:
        return next(x["version"] for x in json.load(r) if x["stable"])


def fetch_git(raw: Path, name: str, url: str, branch: str | None, paths: list[str]) -> None:
    """A shallow sparse checkout, renewed to the branch's tip (Go's to the newest release's tag) when there is one."""
    dest = raw / name
    ref = branch or go_version()
    sparse = [p for p in paths if p != "."]
    if (dest / ".git").is_dir():
        git("sparse-checkout", "set", *sparse, cwd=dest) if sparse else git("sparse-checkout", "disable", cwd=dest)
        if branch:
            git("fetch", "-q", "--depth", "1", "origin", branch, cwd=dest)
        else:
            git("fetch", "-q", "--depth", "1", "origin", "tag", ref, cwd=dest)
        git("checkout", "-q", "FETCH_HEAD", cwd=dest)
        say(f"  {name}: renewed to {git('rev-parse', '--short=12', 'HEAD', cwd=dest)}")
        return
    shutil.rmtree(dest, ignore_errors=True)
    git("clone", "-q", "--depth", "1", "--filter=blob:none", "--sparse", "-b", ref, url, str(dest))
    git("sparse-checkout", "set", *sparse, cwd=dest) if sparse else git("sparse-checkout", "disable", cwd=dest)
    say(f"  {name}: {git('rev-parse', '--short=12', 'HEAD', cwd=dest)}")


def fetch_rust_docs(raw: Path) -> None:
    """The rust-docs component of the stable toolchain: std, core and alloc as rustdoc renders them."""
    import urllib.request
    tmp = raw / "tarballs"
    tmp.mkdir(parents=True, exist_ok=True)
    with urllib.request.urlopen(urllib.request.Request(RUST_DOCS_URL, headers={"User-Agent": "arena-packs"}), timeout=60) as r:
        manifest = r.read().decode()
    block = manifest.split("[pkg.rust-docs.target.x86_64-unknown-linux-gnu]", 1)[1]
    url = re.search(r'^xz_url = "([^"]+)"', block, re.M).group(1)
    want = re.search(r'^xz_hash = "([^"]+)"', block, re.M).group(1)
    archive = tmp / "rust-docs.tar.xz"
    if not archive.exists() or sha256(archive) != want:
        subprocess.run(["curl", "-fsSL", "--retry", "3", "-o", str(archive), url], check=True)
    if sha256(archive) != want:
        raise SystemExit(f"{url}: checksum differs from the manifest's")
    dest = raw / "rust-docs"
    shutil.rmtree(dest, ignore_errors=True)
    with tarfile.open(archive) as t:
        members = [m for m in t.getmembers() if "/share/doc/rust/html/" in m.name and
                   re.search(r"/html/(std|core|alloc|error_codes)/", m.name) and m.name.endswith(".html")]
        for m in members:
            m.name = m.name.split("/share/doc/rust/html/", 1)[1]
        t.extractall(dest, members=members, filter="data")
    (dest / "SHA256").write_text(want + "\n")
    say(f"  rust-docs: {len(members)} pages, {want[:12]}")


def fetch(pack: str, raw: Path) -> None:
    raw.mkdir(parents=True, exist_ok=True)
    for name, url, branch, paths in GIT[pack]:
        fetch_git(raw, name, url, branch, paths)
    if pack == "rust":
        fetch_rust_docs(raw)


# ----------------------------------------------------------------------------------------------------------- reading

class Page:
    def __init__(self, path: str, title: str, url: str, body: str, symbols: list[dict] | None = None):
        self.path, self.title, self.url, self.body, self.symbols = path, title, url, body.strip() + "\n", symbols or []


def read(path: Path) -> str:
    return path.read_bytes().decode("utf-8", "replace").replace("\r\n", "\n").replace("\r", "\n")


def slug(rel: str) -> str:
    return re.sub(r"[^A-Za-z0-9._/-]+", "-", rel).strip("-")


FRONT = re.compile(r"\A---\n(.*?)\n---\n", re.S)


def front_matter(text: str) -> tuple[dict[str, str], str]:
    """A Markdown file's front matter as flat key: value pairs (title, description), and the text after it."""
    m = FRONT.match(text)
    if not m:
        return {}, text
    out: dict[str, str] = {}
    for line in m.group(1).split("\n"):
        k = re.match(r"^(title|linkTitle|description|summary|name|weight):\s*(.*)$", line)
        if k:
            out[k.group(1)] = k.group(2).strip().strip("'\"")
    return out, text[m.end():]


def toml_title(text: str) -> tuple[str, str]:
    m = re.match(r"\A\+\+\+\n(.*?)\n\+\+\+\n", text, re.S)
    if not m:
        return "", text
    t = re.search(r'^title\s*=\s*["\'](.*)["\']', m.group(1), re.M)
    return (t.group(1) if t else ""), text[m.end():]


def first_heading(text: str, fallback: str) -> str:
    m = re.search(r"^#{1,6}\s+(.+?)\s*#*\s*$", text, re.M)
    return clean_inline(m.group(1)) if m else fallback


def clean_inline(s: str) -> str:
    s = re.sub(r"\{#[^}]*\}", "", s)
    s = re.sub(r"\[([^\]]*)\]\([^)]*\)", r"\1", s)
    return re.sub(r"[`*_]", "", s).strip()


MISSING_INCLUDES: list[str] = []


def include_directive(base: Path, text: str, root: Path) -> str:
    """mdBook's {{#include file:lines}} and {{#rustdoc_include ...}}: the listing, when it is in the checkout; else dropped."""
    def sub(m: re.Match) -> str:
        spec = m.group(2).strip()
        name, _, rest = spec.partition(":")
        f = (base / name).resolve()
        try:
            f.relative_to(root.resolve())
        except ValueError:
            MISSING_INCLUDES.append(f"{base}: {name} (outside the checkout)")
            return ""
        if not f.is_file():
            MISSING_INCLUDES.append(f"{base}: {name}")
            return ""
        body = read(f).split("\n")
        if rest:
            parts = rest.split(":")
            if len(parts) == 2 and all(p.isdigit() or p == "" for p in parts):
                a = int(parts[0]) if parts[0] else 1
                b = int(parts[1]) if parts[1] else len(body)
                body = body[a - 1:b]
            elif len(parts) == 1 and parts[0].isdigit():
                body = body[int(parts[0]) - 1:]
            elif len(parts) == 1:
                tag = parts[0]
                inside, cut = False, []
                for ln in body:
                    if re.search(rf"ANCHOR:\s*{re.escape(tag)}\s*$", ln):
                        inside = True
                    elif re.search(rf"ANCHOR_END:\s*{re.escape(tag)}\s*$", ln):
                        inside = False
                    elif inside:
                        cut.append(ln)
                body = cut
        body = [ln for ln in body if not re.search(r"ANCHOR(_END)?:", ln)]
        return "\n".join(body).rstrip() + "\n"
    return re.sub(r"\{\{#(rustdoc_include|include|playground)\s+([^}]*)\}\}", lambda m: sub(m) if m.group(1) != "playground" else sub(m), text)


def hugo_clean(text: str) -> str:
    """Hugo's shortcodes and Go-template actions: their text parameters kept, the rest dropped; Markdown anchors' ids."""
    text = re.sub(r"\{\{[<%]\s*(?:glossary_tooltip|glossary-tooltip)[^>%]*?text=\"([^\"]*)\"[^>%]*[>%]\}\}", r"\1", text)
    text = re.sub(r"\{\{[<%]\s*(?:feature-state|api-reference)[^>%]*?(?:state|text)=\"([^\"]*)\"[^>%]*[>%]\}\}", r"\1", text)
    text = re.sub(r"\{\{[<%]\s*(?:note|caution|warning|alert|tip|important)[^>%]*[>%]\}\}\s*", "\n> ", text)
    text = re.sub(r"\{\{[<%]\s*/\s*(?:note|caution|warning|alert|tip|important)[^>%]*[>%]\}\}", "\n", text)
    text = re.sub(r"\{\{[<%].*?[>%]\}\}", "", text, flags=re.S)  # a shortcode; a bare {{ }} is the page's own text (Go templates, CI expressions)
    text = re.sub(r"\s*\{#[\w.-]+\}\s*$", "", text, flags=re.M)
    return re.sub(r"<!--.*?-->\n?", "", text, flags=re.S)


def md_page(rel: str, root: Path, facet: str, url: str, text: str, title: str = "", cleaner=hugo_clean) -> Page | None:
    fm, text = front_matter(text)
    t, text = toml_title(text)
    text = cleaner(text)
    if len(text.strip()) < 40:
        return None
    title = fm.get("title") or t or title or first_heading(text, Path(rel).stem)
    desc = fm.get("description") or fm.get("summary") or ""
    text = text.lstrip()
    if re.match(r"#{1,6}\s", text):
        text = re.sub(r"\A#{1,6}\s+.*\n+", "", text, count=1)
    body = f"# {clean_inline(title)}\n\n" + (f"{desc}\n\n" if desc and desc not in text else "") + text
    return Page(f"{facet}/{slug(re.sub(r'[.](md|rst)$', '', rel))}.md", f"{clean_inline(title)}", url, body)


def md_tree(root: Path, sub: str, facet: str, base_url, *, strip_ext: str = ".md", skip=(), cleaner=hugo_clean, include_root: Path | None = None) -> list[Page]:
    """Every Markdown file under root/sub a page: facet/relative path; base_url(rel) its link."""
    out: list[Page] = []
    top = root / sub
    if not top.is_dir():
        return out
    for f in sorted(top.rglob("*")):
        if not f.is_file() or not f.name.endswith((".md", ".md.in")) or f.name.startswith(".") or any(s in f.relative_to(top).parts for s in skip):
            continue
        if f.name == "SUMMARY.md":
            continue
        rel = f.relative_to(top).as_posix()
        text = read(f)
        if include_root is not None:
            text = include_directive(f.parent, text, include_root)
        if rel.endswith(".md.in"):
            rel = rel[:-3]
        pg = md_page(re.sub(r"\.md$", "", rel) + ".md", root, facet, base_url(rel), text, cleaner=cleaner)
        if pg:
            out.append(pg)
    return out


# ------------------------------------------------------------------------------------------------------- HTML to text

class HtmlText(html.parser.HTMLParser):
    """The main content of a rustdoc, go.dev or Hyper-V page as Markdown: headings, paragraphs, lists, code, tables, links' text."""
    SKIP = {"script", "style", "nav", "button", "rustdoc-toolbar", "svg", "head", "noscript", "form", "footer"}

    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.out: list[str] = []
        self.skip = 0
        self.pre = 0
        self.list_depth = 0
        self.ol: list[int] = []
        self.skip_class = 0
        self.stack: list[tuple[str, bool]] = []
        self.cell = False

    def _emit(self, s: str) -> None:
        self.out.append(s)

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        cls = a.get("class") or ""
        hide = tag in self.SKIP or "hideme" in cls.split() or {"rustdoc-breadcrumbs", "sub-heading", "main-heading"} & set(cls.split()) or "anchor" in cls.split() or "doc-anchor" in cls.split() or "sidebar" in cls or "src" == cls or a.get("aria-hidden") == "true" and tag != "span"
        if tag in ("br", "hr", "img", "input", "meta", "link", "wbr"):
            if tag == "br" and not self.skip:
                self._emit("\n")
            return
        self.stack.append((tag, hide))
        if hide:
            self.skip += 1
            return
        if self.skip:
            return
        if re.fullmatch(r"h[1-6]", tag):
            self._emit("\n\n" + "#" * int(tag[1]) + " ")
        elif tag == "p":
            self._emit("\n\n")
        elif tag == "pre":
            self.pre += 1
            self._emit("\n\n```\n")
        elif tag == "code" and not self.pre:
            self._emit("`")
        elif tag in ("ul", "ol"):
            self.list_depth += 1
            self.ol.append(0 if tag == "ul" else 1)
            self._emit("\n")
        elif tag == "li":
            n = self.ol[-1] if self.ol else 0
            self._emit("\n" + "  " * max(self.list_depth - 1, 0) + (f"{n}. " if n else "- "))
            if self.ol and n:
                self.ol[-1] += 1
        elif tag in ("tr",):
            self._emit("\n| ")
        elif tag in ("td", "th"):
            pass
        elif tag in ("blockquote",):
            self._emit("\n\n> ")
        elif tag in ("div", "section", "details", "dt", "dd", "table") and ("docblock" in cls or "example-wrap" in cls or tag in ("dt", "dd", "table")):
            self._emit("\n\n")
        elif tag == "strong" or tag == "b":
            self._emit("**")
        elif tag == "em" or tag == "i":
            self._emit("*")

    def handle_endtag(self, tag):
        if tag in ("br", "hr", "img", "input", "meta", "link", "wbr"):
            return
        # close the nearest matching open tag
        for i in range(len(self.stack) - 1, -1, -1):
            if self.stack[i][0] == tag:
                hide = self.stack[i][1]
                del self.stack[i:]
                break
        else:
            return
        if hide:
            self.skip -= 1
            return
        if self.skip:
            return
        if re.fullmatch(r"h[1-6]", tag):
            self._emit("\n\n")
        elif tag == "pre":
            self.pre -= 1
            self._emit("\n```\n\n")
        elif tag == "code" and not self.pre:
            self._emit("`")
        elif tag in ("ul", "ol"):
            self.list_depth = max(self.list_depth - 1, 0)
            if self.ol:
                self.ol.pop()
            self._emit("\n")
        elif tag in ("td", "th"):
            self._emit(" | ")
        elif tag == "strong" or tag == "b":
            self._emit("**")
        elif tag == "em" or tag == "i":
            self._emit("*")
        elif tag in ("p", "table", "dt", "dd"):
            self._emit("\n")

    def handle_data(self, data):
        if self.skip:
            return
        if self.pre:
            self._emit(data)
        else:
            self._emit(re.sub(r"\s+", " ", data))
            # a headline's own text carries no "§" of rustdoc's anchor


def html_md(markup: str) -> str:
    p = HtmlText()
    p.feed(markup)
    p.close()
    text = "".join(p.out).replace(" ", " ").replace("§", "")
    text = re.sub(r"[ \t]+\n", "\n", text)
    text = re.sub(r"\n{3,}", "\n\n", text)
    return text.strip()


def main_html(markup: str) -> str:
    """The <main> (or <article>, or <body>) of a page."""
    for tag in ("main", "article", "body"):
        m = re.search(rf"<{tag}\b[^>]*>(.*)</{tag}>", markup, re.S)
        if m:
            return m.group(1)
    return markup


# ------------------------------------------------------------------------------------------------------------- rust

RUST_BOOKS = [
    # (checkout, subdir, facet, link base)
    ("rust-book", "src", "book", "https://doc.rust-lang.org/book/"),
    ("rust-reference", "src", "reference", "https://doc.rust-lang.org/reference/"),
    ("rust-by-example", "src", "rust-by-example", "https://doc.rust-lang.org/rust-by-example/"),
    ("cargo", "src/doc/src", "cargo", "https://doc.rust-lang.org/cargo/"),
    ("nomicon", "src", "nomicon", "https://doc.rust-lang.org/nomicon/"),
    ("edition-guide", "src", "edition-guide", "https://doc.rust-lang.org/edition-guide/"),
    ("async-book", "src", "async-book", "https://rust-lang.github.io/async-book/"),
    ("clippy", "book/src", "clippy", "https://doc.rust-lang.org/clippy/"),
    ("rust", "src/doc/rustc/src", "rustc", "https://doc.rust-lang.org/rustc/"),
    ("rust", "src/doc/unstable-book/src", "unstable-book", "https://doc.rust-lang.org/unstable-book/"),
    ("rust", "src/doc/style-guide/src", "style-guide", "https://doc.rust-lang.org/style-guide/"),
]

RUSTDOC_KIND = {"struct": "struct", "enum": "enum", "trait": "trait", "fn": "function", "macro": "macro", "type": "type", "constant": "const",
                "primitive": "primitive", "union": "union", "static": "static", "keyword": "keyword", "attr": "attribute", "derive": "derive"}


def rust_pages(raw: Path) -> list[Page]:
    pages: list[Page] = []
    for checkout, sub, facet, base in RUST_BOOKS:
        root = raw / checkout
        if not (root / sub).is_dir():
            continue
        def url(rel: str, base=base) -> str:
            rel = re.sub(r"(^|/)(index|README)\.md$", r"\1", rel) if rel.endswith(("index.md", "README.md")) else re.sub(r"\.md$", ".html", rel)
            return base + rel
        pages += md_tree(root, sub, facet, url, include_root=root, skip=("theme",))
        # the error codes the rustc book lists are in the error index below; the lints' listing is its own pages
    pages += rustdoc_pages(raw / "rust-docs")
    for p in pages:
        if p.path.startswith("rustc/lints/listing/"):
            for m in re.finditer(r"^##\s+([a-z0-9_]+)\s*$", p.body, re.M):
                p.symbols.append({"name": m.group(1), "kind": "lint", "namespace": "rustc", "signature": f"rustc lint {m.group(1)}"})
        if p.path.startswith("reference/"):
            pass
    return pages


def rustdoc_pages(root: Path) -> list[Page]:
    out: list[Page] = []
    if not root.is_dir():
        return out
    files = sorted(root.rglob("*.html"))
    in_std = {f.relative_to(root).as_posix()[4:] for f in files if f.relative_to(root).as_posix().startswith("std/")}
    aliases: dict[str, list[dict]] = {}
    for f in files:
        rel = f.relative_to(root).as_posix()
        crate0, _, rest0 = rel.partition("/")
        if crate0 in ("core", "alloc") and rest0 in in_std and not rest0.endswith("index.html"):
            # std re-exports it: the page is std's, and core's or alloc's path an alias of its symbols
            name0 = f.name[:-5]
            kw, _, item0 = name0.partition(".")
            if kw in RUSTDOC_KIND and item0:
                full0 = "::".join([crate0, *rest0.split("/")[:-1], item0])
                aliases.setdefault("std/" + rest0, []).append({"name": full0, "kind": RUSTDOC_KIND[kw], "namespace": crate0, "signature": f"{RUSTDOC_KIND[kw]} {full0}"})
    for f in files:
        rel = f.relative_to(root).as_posix()
        if rel.split("/", 1)[0] in ("core", "alloc") and rel.split("/", 1)[1] in in_std and not rel.endswith("index.html"):
            continue
        if rel.endswith(("/all.html", "/sidebar-items.js")) or "/implementors/" in rel:
            continue
        if re.match(r"(std|core)/(arch/.+/|core_arch/|core_simd/|stdarch/)", rel):  # the processors' intrinsics: tens of thousands of one-line pages
            continue
        markup = read(f)
        head = re.search(r"<h1[^>]*>(.*?)</h1>", markup, re.S)
        if rel.startswith("error_codes/"):
            code = f.stem
            if not re.fullmatch(r"E\d{4}", code):
                continue
            body = html_md(main_html(markup))
            out.append(Page(f"errors/{code}.md", f"Error code {code}", f"https://doc.rust-lang.org/error_codes/{code}.html", f"# Error code {code}\n\n{body}",
                            [{"name": code, "kind": "error", "namespace": "rustc", "signature": f"rustc error {code}"}]))
            continue
        crate = rel.split("/", 1)[0]
        name = f.name[:-5]
        kind_word, _, item = name.partition(".")
        mod_path = "::".join([crate, *rel.split("/")[1:-1]])
        if name == "index":
            kind, full, title_kind = "module", mod_path, "Module"
            short = mod_path.split("::")[-1]
        elif kind_word in RUSTDOC_KIND and item:
            kind = RUSTDOC_KIND[kind_word]
            full, short = f"{mod_path}::{item}", item
            title_kind = kind_word.capitalize()
        else:
            continue
        body = html_md(main_html(markup))
        if len(body) < 40:
            continue
        since = re.search(r'title="Stable since Rust version ([\d.]+)"', markup)
        if since:
            body = f"Stable since Rust {since.group(1)}.\n\n" + body
        # impl blocks for traits repeat on every type; keep the page to 400 KB
        body = body[:400_000]
        title = f"{title_kind} {full}" if kind != "module" else f"Module {full}"
        symbols = [{"name": full, "kind": kind, "namespace": crate, "signature": f"{kind} {full}"}]
        if kind != "module" and short != full:
            symbols.append({"name": short, "kind": kind, "namespace": crate, "signature": f"{kind} {full}"})
        for mm in sorted(set(re.findall(r'id="(?:method|tymethod|associatedconstant|variant|structfield)\.([A-Za-z_][A-Za-z0-9_]*)"', markup))):
            symbols.append({"name": f"{short}::{mm}", "kind": "member", "namespace": crate, "signature": f"{full}::{mm}"})
            symbols.append({"name": f"{full}::{mm}", "kind": "member", "namespace": crate, "signature": f"{full}::{mm}"})
        symbols += aliases.get(rel, [])
        out.append(Page(f"{crate}/{slug(rel[len(crate) + 1:-5])}.md", title, f"https://doc.rust-lang.org/{rel}", f"# {title}\n\n{body}", symbols))
    return out


# ------------------------------------------------------------------------------------------------------------ golang

GO_TITLE = re.compile(r"\A\s*<!--\s*(\{.*?\})\s*-->\s*", re.S)


def go_clean(text: str) -> str:
    """go.dev's source pages: the JSON header gone, template actions gone, their snippets' names kept out."""
    text = GO_TITLE.sub("", text)
    text = re.sub(r"\{\{(?:\s*(?:code|play|raw|image|link|newsletter|toc)\b[^}]*|-?\s*/\*.*?\*/\s*-?|[^}]*)\}\}", "", text, flags=re.S)
    return text


def go_header(text: str) -> dict:
    m = GO_TITLE.match(text)
    if not m:
        return {}
    try:
        return json.loads(m.group(1))
    except ValueError:
        return {}


def go_html_or_md(path: Path, facet: str, rel: str, url: str) -> Page | None:
    text = read(path)
    head = go_header(text)
    text = go_clean(text)
    title = head.get("Title") or head.get("title") or ""
    if path.suffix == ".html" or re.match(r"\s*<(div|p|h\d|ul|section)\b", text):
        body = html_md(text)
        title = title or first_heading(body, path.stem)
        body = re.sub(r"\A#\s+.*\n+", "", body)
    else:
        title = title or first_heading(text, path.stem)
        body = re.sub(r"\A\s*#\s+.*\n+", "", text)
    if len(body.strip()) < 40:
        return None
    return Page(f"{facet}/{slug(rel)}.md", title, url, f"# {title}\n\n{body}")


GO_DOC_URL = {"effective_go": "https://go.dev/doc/effective_go", "go_spec": "https://go.dev/ref/spec", "go_mem": "https://go.dev/ref/mem"}


def tour_pages(root: Path) -> list[Page]:
    out: list[Page] = []
    for f in sorted(root.glob("*.article")):
        lines, body = read(f).split("\n"), []
        title = lines[0].strip() if lines else f.stem
        first = next((i for i, ln in enumerate(lines) if ln.startswith("* ")), len(lines))
        lines = [lines[1]] + lines[first:] if len(lines) > 1 and first > 1 else lines[first:]  # the subtitle; the authors' lines are left out
        for ln in lines:
            if re.match(r"^(\.(play|code|image|iframe|link)\b|Author:|[A-Z][a-z]+ [A-Z][a-z]+\s*$|http|.*@)", ln) and not ln.startswith("* "):
                continue
            ln = re.sub(r"^\* (.*)$", r"\n## \1", ln)
            body.append(ln)
        text = "\n".join(body).strip()
        if len(text) > 40:
            out.append(Page(f"tour/{f.stem}.md", f"A Tour of Go: {title}", f"https://go.dev/tour/{f.stem}", f"# A Tour of Go: {title}\n\n{text}"))
    return out


GO_DECL = re.compile(r"^(func|type|var|const)\s+(?:\(\s*\w+\s+\*?([A-Z]\w*)(?:\[[^\]]*\])?\s*\)\s*)?([A-Z]\w*)", re.M)


LIST_ITEM = re.compile(r"^[ \t]+(?:[-*+•]|\d+\.)\s+")


def go_doc_text(block: list[str]) -> str:
    """A doc comment's lines as Markdown: the // gone, godoc's "# Heading" kept, a tab-indented run code, an indented "- " a list item."""
    out: list[str] = []
    code = False
    in_list = False
    for raw in block:
        ln = re.sub(r"^// ?", "", raw.rstrip())
        if in_list and ln.startswith(" ") and ln.strip() and not LIST_ITEM.match(ln):
            out.append("  " + ln.strip())  # a list item's next line
            continue
        in_list = bool(LIST_ITEM.match(ln)) or (in_list and bool(ln.strip()))
        is_code = bool(ln) and ln[0] in " \t" and not LIST_ITEM.match(ln)
        if is_code and not code:
            out.append("```go")
        if code and not is_code and ln:
            blanks = 0
            while out and out[-1] == "":
                out.pop()
                blanks += 1
            out += ["```"] + [""] * max(blanks, 1)
        if is_code:
            out.append(re.sub(r"^(?:\t| {1,8})", "", ln))
        elif LIST_ITEM.match(ln):
            out.append("- " + LIST_ITEM.sub("", ln))
        else:
            out.append(ln)  # a blank line between two runs of code stays in the fence; the fence ends before the next prose line
        code = is_code or (code and not ln)
    if code:
        while out and out[-1] == "":
            out.pop()
        out.append("```")
    return "\n".join(out).strip()


GROUP_SPEC = re.compile(r"^\t([A-Z]\w*)(?:\s*,\s*[A-Za-z]\w*)*\s*(.*)$")


def go_group(kind: str, body: list[str], group_doc: str) -> list[tuple[str, str | None, str, str, str]]:
    """The exported members of a `const (`, `var (` or `type (` group: each with its own comment, else the group's."""
    out, doc = [], []
    for ln in body:
        if ln.startswith("\t//"):
            doc.append(ln.strip())
            continue
        m = GROUP_SPEC.match(ln)
        if m:
            sig = f"{kind} {ln.strip()}"
            trailing = re.search(r"//\s*(.*)$", ln)
            own = go_doc_text(doc) if doc else (trailing.group(1) if trailing else "")
            text = f"{own}\n\n{group_doc}".strip() if group_doc and own else (own or group_doc)  # the group's comment is each member's context
            out.append((kind, None, m.group(1), text, re.sub(r"\s*//.*$", "", sig)))
        if not ln.startswith("\t//") and (ln.strip() or not doc):
            doc = [] if ln.strip() else doc
    return out


def go_package(pkgdir: Path, importpath: str) -> Page | None:
    files = sorted(f for f in pkgdir.glob("*.go") if not f.name.endswith("_test.go") and not re.search(r"_(windows|plan9|js|wasip1|wasm|darwin|freebsd|netbsd|openbsd|solaris|aix|dragonfly|illumos|ios|android)(_\w+)?\.go$", f.name))
    if not files:
        return None
    pkg_doc, decls, seen_syms = "", [], set()
    pkg_name = importpath.rsplit("/", 1)[-1]
    for f in files:
        lines = read(f).split("\n")
        i = 0
        while i < len(lines):
            ln = lines[i]
            if ln.startswith("//") and not ln.startswith("//go:") and not ln.startswith("//line"):
                j = i
                while j < len(lines) and lines[j].startswith("//"):
                    j += 1
                block = lines[i:j]
                nxt = lines[j] if j < len(lines) else ""
                if re.match(r"^package\s+\w+", nxt):
                    if not re.search(r"^//\s*(Copyright|Code generated|Package \w+ \(generated)", block[0]) and (f.name == "doc.go" or len(go_doc_text(block)) > len(pkg_doc)):
                        if not block[0].startswith("// Copyright") and "go:build" not in block[0]:
                            pkg_doc = go_doc_text(block)
                    pm = re.match(r"^package\s+(\w+)", nxt)
                    if pm and pm.group(1) != "main":
                        pkg_name = pm.group(1)
                bm = re.match(r"^(const|var|type)\s*\(\s*$", nxt) if nxt else None
                if bm:
                    # a group's own comment documents its members that have none of their own
                    end = j + 1
                    while end < len(lines) and not lines[end].startswith(")"):
                        end += 1
                    group_doc = go_doc_text(block)
                    decls += go_group(bm.group(1), lines[j + 1:end], group_doc)
                    i = end + 1
                    continue
                m = GO_DECL.match(nxt) if nxt else None
                if m:
                    kind, recv, name = m.groups()
                    sig = re.sub(r"\s*\{(?:\s.*\})?\s*$", "", nxt) if kind == "func" else nxt.rstrip(" {")
                    decls.append((kind, recv, name, go_doc_text(block), sig))
                i = j
                continue
            bm = re.match(r"^(const|var|type)\s*\(\s*$", ln)
            if bm:
                end = i + 1
                while end < len(lines) and not lines[end].startswith(")"):
                    end += 1
                decls += go_group(bm.group(1), lines[i + 1:end], "")
                i = end + 1
                continue
            i += 1
    if not pkg_doc and not decls:
        return None
    title = f"Package {importpath}"
    parts = [f"# {title}\n", f"import \"{importpath}\"\n"]
    if pkg_doc:
        parts.append(pkg_doc + "\n")
    symbols = [{"name": importpath, "kind": "package", "namespace": importpath, "signature": f"package {importpath}"}]
    if pkg_name != importpath:
        symbols.append({"name": f"{pkg_name}", "kind": "package", "namespace": importpath, "signature": f"package {importpath}"})
    for kind, recv, name, doc, sig in decls:
        full = f"{recv}.{name}" if recv else name
        parts.append(f"## {full}\n\n`{sig.strip()}`\n\n{doc}\n")
        if (importpath, full) in seen_syms:
            continue
        seen_syms.add((importpath, full))
        k = {"func": "method" if recv else "function", "type": "type", "var": "var", "const": "const"}[kind]
        for n in (f"{importpath}.{full}", f"{pkg_name}.{full}"):
            symbols.append({"name": n, "kind": k, "namespace": importpath, "signature": sig.strip()})
    return Page(f"std/{importpath}.md", title, f"https://pkg.go.dev/{importpath}", "\n".join(parts), symbols)


def go_pages(raw: Path) -> list[Page]:
    pages: list[Page] = []
    site = raw / "go-website" / "_content"
    goroot = raw / "golang-go"
    for f in sorted((site / "doc").rglob("*")):
        if f.suffix not in (".md", ".html") or f.name == "default.tmpl" or "/devel/" in f.as_posix() and False:
            continue
        rel = f.relative_to(site / "doc").with_suffix("").as_posix()
        if rel in ("conduct", "contrib", "copyright", "gccgo_contribute", "go-logo", "install-source") or rel.startswith(("codewalk", "database/")):
            continue
        base = f"https://go.dev/doc/{rel}"
        pg = go_html_or_md(f, "doc", rel, base)
        if pg:
            pages.append(pg)
    for f in sorted((site / "ref").glob("*.md")):
        if f.name == "index.md":
            continue
        pg = go_html_or_md(f, "ref", f.stem, f"https://go.dev/ref/{f.stem}")
        if pg:
            pages.append(pg)
    pages += tour_pages(site / "tour")
    for name, facet, rel, title in (("go_spec.html", "ref", "spec", "The Go Programming Language Specification"),
                                    ("go_mem.html", "ref", "mem", "The Go Memory Model")):
        f = goroot / "doc" / name
        if f.is_file():
            body = html_md(go_clean(read(f)))
            body = re.sub(r"\A#\s+.*\n+", "", body)
            pages = [p for p in pages if p.path != f"ref/{rel}.md"]
            pages.append(Page(f"ref/{rel}.md", title, f"https://go.dev/ref/{rel}", f"# {title}\n\n{body}"))
    # the standard library's packages, from their doc comments
    src = goroot / "src"
    if src.is_dir():
        for d in sorted(src.rglob("*")):
            if not d.is_dir():
                continue
            rel = d.relative_to(src).as_posix()
            parts = rel.split("/")
            if any(p in ("internal", "vendor", "testdata", "cmd", "builtin") for p in parts) or parts[0] in ("cmd", "internal", "vendor") or "testdata" in parts:
                continue
            pg = go_package(d, rel)
            if pg:
                pages.append(pg)
        b = src / "builtin" / "builtin.go"
        if b.is_file():
            pg = go_package(src / "builtin", "builtin")
            if pg:
                pages.append(pg)
        # the go command's own documentation, a comment of cmd/go/alldocs.go
        alld = src / "cmd" / "go" / "alldocs.go"
        if alld.is_file():
            pages += go_command_pages(read(alld))
    return pages


def go_command_pages(text: str) -> list[Page]:
    """`go help`'s text, alldocs.go's package comment: a "# Title" heading per command or topic, a command's usage line its name."""
    block = []
    for ln in text.split("\n"):
        if ln.startswith("package main"):
            break
        if ln.startswith("//"):
            block.append(ln)
    out: list[Page] = []
    sections = re.split(r"^//\s?# (.+)$", "\n".join(block), flags=re.M)
    for i in range(1, len(sections), 2):
        heading, lines = sections[i].strip(), [ln for ln in sections[i + 1].split("\n") if ln.startswith("//")]
        body = go_doc_text(lines)
        usage = re.search(r"Usage:\s*\n+```go\n(go [\w-]+)", body)
        name = usage.group(1) if usage else None
        title = f"{name}: {heading}" if name else f"go command: {heading}"
        symbols = [{"name": name, "kind": "command", "namespace": "cmd/go", "signature": heading}] if name else []
        if name:
            symbols.append({"name": name.replace("go ", "go-", 1), "kind": "command", "namespace": "cmd/go", "signature": heading})
        out.append(Page(f"cmd-go/{slug((name or heading).lower().replace(' ', '-'))}.md", title,
                        "https://pkg.go.dev/cmd/go#hdr-" + heading.replace(" ", "_"), f"# {title}\n\n{body}", symbols))
    return out


# ---------------------------------------------------------------------------------------------------- virtualization

def man_clean(text: str, options: Path | None) -> str:
    """Podman's manual pages: @@option NAME is the shared option's text; ####> comments and <<a|b>> alternatives resolved."""
    def opt(m: re.Match) -> str:
        if options is None:
            return ""
        f = options / (m.group(1) + ".md")
        if not f.is_file():
            return ""
        body = "\n".join(ln for ln in read(f).split("\n") if not ln.startswith("####>"))
        return body
    text = re.sub(r"^@@option\s+(\S+)\s*$", opt, text, flags=re.M)
    text = "\n".join(ln for ln in text.split("\n") if not ln.startswith("####>"))
    text = re.sub(r"<<([^<>|]*)\|([^<>]*)>>", r"\1", text)
    return text


COMMAND_TITLE = re.compile(r"^(docker|podman|buildah|skopeo|kubectl|kind|k3s|govc|virsh|ctr|crictl|nerdctl|compose)(\s+[a-z][\w.-]*)*$")


def command_symbols(pg: Page) -> None:
    """A manual page: its title is the NAME line ("podman-run - Run a command in a new container"), its names symbols."""
    m = re.search(r"^## NAME\s*\n+([^\n]+?)\s+-\s+([^\n]+)", pg.body, re.M)
    if m:
        pg.title = f"{m.group(1).replace(chr(92), '')} - {m.group(2)}".strip()
        pg.body = re.sub(r"\A# [^\n]*\n+(% [^\n]*\n+)?", f"# {pg.title}\n\n", pg.body).replace("\\-", "-")
    t = pg.title.strip("` ")
    if COMMAND_TITLE.match(t):
        pg.symbols.append({"name": t, "kind": "command", "namespace": t.split()[0], "signature": t})
    m = re.match(r"^(podman|buildah|skopeo)-([\w-]+?)(?:\.\d+)?(?:\s|$)", Path(pg.path).name.replace(".md", ""))
    if m:
        pg.symbols.append({"name": f"{m.group(1)}-{m.group(2)}", "kind": "command", "namespace": m.group(1), "signature": f"{m.group(1)} {m.group(2).replace('-', ' ')}"})
        pg.symbols.append({"name": f"{m.group(1)} {m.group(2).replace('-', ' ')}", "kind": "command", "namespace": m.group(1), "signature": f"{m.group(1)}-{m.group(2)}"})


def docker_cli_pages(root: Path) -> list[Page]:
    """Docker's CLI reference from the data files the site generates it from (docker, buildx and compose)."""
    try:
        import yaml
    except ImportError:
        raise SystemExit("PyYAML is needed for Docker's CLI data: install python3-yaml")
    out: list[Page] = []
    dirs = [root / "data" / "cli" / "engine", root / "data" / "cli" / "buildx"]
    dirs += sorted((root / "_vendor" / "github.com" / "docker" / "compose" / "docs" / "reference").glob("*")) if (root / "_vendor" / "github.com" / "docker" / "compose" / "docs" / "reference").is_dir() else []
    for d in dirs:
        files = [d] if d.is_file() else sorted(d.glob("*.yaml"))
        for f in files:
            try:
                data = yaml.safe_load(read(f))
            except yaml.YAMLError:
                continue
            if not isinstance(data, dict) or data.get("hidden") or not data.get("command"):
                continue
            cmd = str(data["command"])
            parts = [f"# {cmd}\n", str(data.get("short") or "") + "\n"]
            if data.get("usage"):
                parts.append(f"```\n{data['usage']}\n```\n")
            if data.get("aliases") and data["aliases"] != cmd:
                parts.append(f"Aliases: {data['aliases']}\n")
            if data.get("long"):
                parts.append(str(data["long"]) + "\n")
            opts = data.get("options") or []
            if opts:
                parts.append("## Options\n")
                for o in opts:
                    if o.get("hidden"):
                        continue
                    name = f"`--{o['option']}`" + (f", `-{o['shorthand']}`" if o.get("shorthand") else "")
                    dv = f" (default `{o['default_value']}`)" if o.get("default_value") not in (None, "", "false") else ""
                    parts.append(f"- {name} {o.get('value_type') or ''}{dv}: {str(o.get('description') or '').strip()}")
                parts.append("")
            if data.get("examples"):
                parts.append("## Examples\n\n" + str(data["examples"]) + "\n")
            rel = cmd.replace(" ", "/")
            pg = Page(f"docker/cli/{slug(cmd.replace(' ', '-'))}.md", cmd, "https://docs.docker.com/reference/cli/" + rel + "/", "\n".join(parts))
            pg.symbols.append({"name": cmd, "kind": "command", "namespace": cmd.split()[0], "signature": str(data.get("usage") or cmd)})
            for al in str(data.get("aliases") or "").split(","):
                al = al.strip()
                if al and al != cmd:
                    pg.symbols.append({"name": al, "kind": "command", "namespace": cmd.split()[0], "signature": str(data.get("usage") or cmd)})
            out.append(pg)
    return out


def rst_clean(text: str) -> str:
    """libvirt's reStructuredText: its underlined titles as Markdown headings; directives left as text."""
    lines = text.split("\n")
    out, i = [], 0
    marks = {"=": 1, "-": 2, "~": 3, "^": 4, "+": 3, "*": 2, "#": 1}
    while i < len(lines):
        if i + 1 < len(lines) and lines[i].strip() and re.fullmatch(r"([=\-~^+*#])\1{2,}", lines[i + 1].strip()) and len(lines[i + 1].strip()) >= len(lines[i].strip()) - 1:
            out.append("#" * marks[lines[i + 1].strip()[0]] + " " + lines[i].strip())
            i += 2
            continue
        if re.fullmatch(r"([=\-~^+*#])\1{3,}", lines[i].strip()) and i + 2 < len(lines) and re.fullmatch(r"([=\-~^+*#])\1{3,}", lines[i + 2].strip()):
            out.append("# " + lines[i + 1].strip())
            i += 3
            continue
        out.append(lines[i])
        i += 1
    text = "\n".join(out)
    text = re.sub(r"^\.\. (?:contents|toctree|only|include|raw)::.*(?:\n[ \t]+.*)*", "", text, flags=re.M)
    return re.sub(r":(?:ref|doc|js:func|since):`([^`<]*?)(?:\s*<[^>]*>)?`", r"\1", text)


def virt_pages(raw: Path) -> list[Page]:
    pages: list[Page] = []
    dd = raw / "docker-docs"
    if (dd / "content").is_dir():
        def durl(rel: str) -> str:
            return "https://docs.docker.com/" + re.sub(r"(^|/)(_index|index)\.md$", r"\1", rel).removesuffix(".md").rstrip("/") + "/"
        for sub in ("manuals/engine", "manuals/compose", "manuals/build", "manuals/desktop", "manuals/docker-hub", "get-docker"):
            def u(rel: str, sub=sub) -> str:
                return durl(f"{sub}/{rel}" if sub != "get-docker" else f"get-docker/{rel}")
            ps = md_tree(dd / "content", sub, f"docker/{sub.split('/')[-1]}", u)
            pages += ps
        for sub, facet in (("reference/compose-file", "compose-file"), ("reference/dockerfile.md", None)):
            pass
        for f in sorted((dd / "content" / "reference").glob("*.md")):
            pg = md_page(f.name, dd, "docker/reference", durl("reference/" + f.name), read(f))
            if pg:
                pages.append(pg)
        pages += md_tree(dd / "content" / "reference", "compose-file", "docker/compose-file", lambda r: durl("reference/compose-file/" + r))
        pages += docker_cli_pages(dd)
        # Dockerfile instructions are symbols of the Dockerfile reference
        for p in pages:
            if p.path.endswith("reference/dockerfile.md") or p.path.startswith("docker/reference/dockerfile"):
                for m in re.finditer(r"^##\s+([A-Z]{3,})\b", p.body, re.M):
                    p.symbols.append({"name": m.group(1), "kind": "instruction", "namespace": "Dockerfile", "signature": f"Dockerfile {m.group(1)}"})
                    p.symbols.append({"name": f"Dockerfile {m.group(1)}", "kind": "instruction", "namespace": "Dockerfile", "signature": f"Dockerfile {m.group(1)}"})
    cs = raw / "compose-spec"
    for f in sorted(cs.glob("*.md")):
        if f.name in ("CONTRIBUTING.md", "README.md", "SECURITY.md", "CODE_OF_CONDUCT.md", "MAINTAINERS.md", "GOVERNANCE.md"):
            continue
        pg = md_page(f.name, cs, "compose-spec", f"https://github.com/compose-spec/compose-spec/blob/main/{f.name}", read(f))
        if pg:
            pages.append(pg)
    pages += md_tree(raw / "moby", "docs", "moby", lambda r: f"https://github.com/moby/moby/blob/master/docs/{r}")
    pod = raw / "podman" / "docs" / "source"
    if pod.is_dir():
        opts = pod / "markdown" / "options"
        pods = md_tree(pod, "markdown", "podman", lambda r: "https://docs.podman.io/en/latest/markdown/" + re.sub(r"\.md$", ".html", r), skip=("options",),
                       cleaner=lambda t: hugo_clean(man_clean(t, opts)))
        for p in pods:
            command_symbols(p)
        pages += pods
    for name in ("buildah", "skopeo"):
        for p in md_tree(raw / name, "docs", name, lambda r, n=name: f"https://github.com/containers/{n}/blob/main/docs/{r}"):
            command_symbols(p)
            pages.append(p)
    k8s = raw / "k8s-website" / "content" / "en" / "docs"
    if k8s.is_dir():
        for p in md_tree(k8s, "", "kubernetes", lambda r: "https://kubernetes.io/docs/" + re.sub(r"(^|/)_index\.md$", r"\1", r).removesuffix(".md").rstrip("/") + "/",
                         skip=("_includes",)):
            pages.append(p)
            m = re.search(r"^kind:\s*\"?(\w+)\"?", "", re.M)
        # kinds named in the front matter's api_metadata are symbols (Pod, Deployment)
        for f in sorted(k8s.rglob("*.md")):
            pass
    pages += md_tree(raw / "kind", "site/content/docs", "kind", lambda r: "https://kind.sigs.k8s.io/docs/" + re.sub(r"(^|/)_index\.md$", r"\1", r).removesuffix(".md").rstrip("/") + "/")
    pages += md_tree(raw / "k3s-docs", "docs", "k3s", lambda r: "https://docs.k3s.io/" + re.sub(r"(^|/)(index|_index)\.md$", r"\1", r).removesuffix(".md"))
    pages += md_tree(raw / "containerd", "docs", "containerd", lambda r: f"https://github.com/containerd/containerd/blob/main/docs/{r}")
    for name in ("image-spec", "runtime-spec", "distribution-spec"):
        root = raw / name
        top = [f for f in sorted(root.glob("*.md")) if f.name not in ("CONTRIBUTING.md", "README.md", "RELEASES.md", "MAINTAINERS.md", "SECURITY.md", "code-of-conduct.md", "GOVERNANCE.md")]
        for f in top:
            pg = md_page(f.name, root, f"oci/{name}", f"https://github.com/opencontainers/{name}/blob/main/{f.name}", read(f))
            if pg:
                pages.append(pg)
        pages += md_tree(root, "schema", f"oci/{name}", lambda r, n=name: f"https://github.com/opencontainers/{n}/blob/main/schema/{r}") if (root / "schema").is_dir() else []
        # the specs' longer texts live in a folder of their own
        for sub in ("specs-go",):
            pass
    ms = raw / "virt-docs" / "virtualization"
    if ms.is_dir():
        pages += md_tree(raw / "virt-docs", "virtualization", "hyper-v", lambda r: "https://learn.microsoft.com/en-us/virtualization/" + re.sub(r"(^|/)index\.md$", r"\1", r).removesuffix(".md"),
                         skip=("includes", "media"))
    ws = raw / "windowsserverdocs" / "WindowsServerDocs" / "virtualization"
    if ws.is_dir():
        pages += md_tree(raw / "windowsserverdocs" / "WindowsServerDocs", "virtualization", "hyper-v-server", lambda r: "https://learn.microsoft.com/en-us/windows-server/virtualization/" + re.sub(r"(^|/)index\.md$", r"\1", r).removesuffix(".md"),
                         skip=("includes", "media"))
    gv = raw / "govmomi"
    for sub in ("docs", "govc"):
        for p in md_tree(gv, sub, "vmware/govmomi", lambda r, s=sub: f"https://github.com/vmware/govmomi/blob/main/{s}/{r}"):
            pages.append(p)
            for m in re.finditer(r"^##\s+(`?)(govc\s+)?([a-z][\w.-]*\.[\w.-]+)\1\s*$", p.body, re.M):
                n = f"govc {m.group(3)}"
                p.symbols.append({"name": n, "kind": "command", "namespace": "govc", "signature": n})
    if (gv / "README.md").is_file():
        pg = md_page("README.md", gv, "vmware/govmomi", "https://github.com/vmware/govmomi#readme", read(gv / "README.md"), title="govmomi")
        if pg:
            pages.append(pg)
    pv = raw / "pyvmomi" / "README.rst"
    if pv.is_file():
        pg = md_page("README.rst", raw / "pyvmomi", "vmware/pyvmomi", "https://github.com/vmware/pyvmomi#readme", read(pv), title="pyvmomi", cleaner=rst_clean)
        if pg:
            pages.append(pg)
    pages += md_tree(raw / "pyvmomi", "docs", "vmware/pyvmomi", lambda r: f"https://github.com/vmware/pyvmomi/blob/master/docs/{r}")
    lv = raw / "libvirt" / "docs"
    if lv.is_dir():
        for f in sorted(lv.rglob("*.rst")):
            rel = f.relative_to(lv).as_posix()
            if any(x in rel for x in ("news", "hacking", "submitting", "ci-", "coding-style", "styleguide", "manpages/", "kbase/internals/", "docs.rst", "index.rst")) and "kbase" not in rel and "formatdomain" not in rel:
                continue
            pg = md_page(rel, lv, "libvirt", "https://libvirt.org/" + re.sub(r"\.rst$", ".html", rel), read(f), cleaner=rst_clean)
            if pg:
                pages.append(pg)
    return pages


# ------------------------------------------------------------------------------------------------------------- writing

def provenance(pack: str, raw: Path) -> str:
    parts = []
    for name, *_ in GIT[pack]:
        d = raw / name
        if (d / ".git").is_dir():
            parts.append(f"{name}={git('rev-parse', '--short=12', 'HEAD', cwd=d)}")
    if pack == "rust" and (raw / "rust-docs" / "SHA256").is_file():
        parts.append("rust-docs=" + read(raw / "rust-docs" / "SHA256").strip()[:12])
    if not parts and (raw / "PROVENANCE").is_file():  # a fixture's, or sources not fetched with git
        parts.append(read(raw / "PROVENANCE").strip())
    return ",".join(parts)


FACET_ORDER = {
    "rust": ["book", "reference", "rust-by-example", "cargo", "nomicon", "edition-guide", "async-book", "rustc", "unstable-book", "style-guide",
             "clippy", "std", "core", "alloc", "errors"],
    "golang": ["ref", "doc", "tour", "std", "cmd-go"],
    "virtualization": ["docker", "compose-spec", "moby", "podman", "buildah", "skopeo", "kubernetes", "kind", "k3s", "containerd", "oci", "hyper-v",
                       "hyper-v-server", "vmware", "libvirt"],
}


def write(pack: str, raw: Path, out: Path) -> dict:
    pages = {"rust": rust_pages, "golang": go_pages, "virtualization": virt_pages}[pack](raw)
    seen: dict[str, Page] = {}
    for p in pages:
        if p.path in seen:  # the same path from two sources: the longer one
            if len(p.body) <= len(seen[p.path].body):
                continue
        seen[p.path] = p
    # a page of a title and a line or two (a section's index of links) says nothing a search could use
    pages = sorted((p for p in seen.values() if p.symbols or len(re.sub(r"\A# .*\n+", "", p.body)) >= 120), key=lambda p: p.path)
    shutil.rmtree(out, ignore_errors=True)
    docs = []
    for p in pages:
        f = out / p.path
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(p.body, encoding="utf-8")
        docs.append({"path": p.path, "title": p.title, "url": p.url, "symbols": p.symbols})
    index = {"provenance": provenance(pack, raw), "docs": docs}
    (out / "index.json").write_text(json.dumps(index, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    return index


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--fetch", metavar="RAW", help="fetch the sources into RAW")
    ap.add_argument("--from", dest="src", metavar="RAW", help="the fetched sources")
    ap.add_argument("--out", help="the work directory to write")
    ap.add_argument("--pack", default="all", choices=[*PACKS, "all"])
    a = ap.parse_args()
    packs = PACKS if a.pack == "all" else (a.pack,)
    if a.fetch:
        for p in packs:
            say(f"fetching {p}")
            fetch(p, Path(a.fetch))
    if a.src:
        if not a.out:
            ap.error("--from needs --out")
        for p in packs:
            if len(packs) > 1:
                dest = Path(a.out) / p
            else:
                dest = Path(a.out)
            idx = write(p, Path(a.src), dest)
            say(f"{p}: {len(idx['docs'])} pages, {sum(len(d['symbols']) for d in idx['docs'])} symbols, {idx['provenance'][:80]}")
            if MISSING_INCLUDES:
                say(f"  {len(MISSING_INCLUDES)} included listings not in the checkouts (left out of their pages), e.g. {MISSING_INCLUDES[0]}")
                MISSING_INCLUDES.clear()
    return 0


if __name__ == "__main__":
    sys.exit(main())
