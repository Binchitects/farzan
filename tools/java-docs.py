#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The java knowledge pack: Java SE 8 to the newest release, from openly licensed sources, written as the work directory
of core-intel's `java` pack.

    python3 tools/java-docs.py --fetch RAW                 # the JDKs' src.zip, the man pages and Maven's site
    python3 tools/java-docs.py --from RAW --out OUT        # OUT/index.json and a page per entry
    core-intel pack build --source java --work-dir OUT --out packs/java-1.0.kpack --version 1.0

What is taken, and under which licence:

- The API documentation: the doc comments of every public and protected name of the exported packages, read from the
  src.zip of the Eclipse Temurin builds of each long-term release since 8 and of the newest release (GPL-2.0-only WITH
  Classpath-exception-2.0). No code is run and no method body is kept. A page per type, from the newest release that has
  it; every member says the release it came in (@since), the releases here that have it, and whether it is deprecated or gone.
- releases/: what each release since 8 added to the language (javax.lang.model.SourceVersion's own words and javac's list of
  language features) and to the API (the @since tags), and what is gone.
- tools/: the manual pages of java, javac, jshell, jlink and the other commands, from openjdk/jdk (GPL-2.0-only).
- maven/: Maven's guides and references, from apache/maven-site (Apache-2.0).

Not taken: Oracle's documentation, the Java Language and Virtual Machine Specifications (Oracle's redistribution policy
forbids it), the JEP texts (openjdk.org's terms forbid fetching them by program), and Gradle's manual (CC BY-NC-SA).

Names are symbols: "java.util.stream.Stream", "Stream", "Stream.toList", "java.lang.Thread.ofVirtual", "javac".
Python standard library only.
"""
from __future__ import annotations

import argparse
import hashlib
import html
import importlib.util
import json
import re
import shutil
import subprocess
import sys
import tarfile
import urllib.request
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
_spec = importlib.util.spec_from_file_location("dev_docs_packs", HERE / "dev-docs-packs.py")
_dev = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_dev)
html_md = _dev.html_md  # the one HTML-to-Markdown reader of the packs

API = "https://api.adoptium.net/v3"
UA = {"User-Agent": "arena-packs"}
MAVEN_REPO = "https://github.com/apache/maven-site"
JDK_REPO = "https://github.com/openjdk/jdk"
OLD_PACKAGES = ("java.", "javax.", "org.ietf.jgss", "org.w3c.", "org.xml.sax", "org.omg.")  # Java 8 has no modules


def say(*parts: object) -> None:
    print(*parts, flush=True)


# ---------------------------------------------------------------------------------------------------------- fetching

def get(url: str):
    return urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=120)


def wanted_releases() -> list[int]:
    """The long-term releases since 8 and the newest release, as Adoptium lists them."""
    with get(f"{API}/info/available_releases") as r:
        info = json.load(r)
    return sorted({v for v in info["available_lts_releases"] if v >= 8} | {info["most_recent_feature_release"]})


def fetch_jdk(raw: Path, version: int) -> None:
    """The src.zip of a release's newest Temurin build, kept until a newer build is out. The build is only read, never run."""
    with get(f"{API}/assets/latest/{version}/hotspot?os=linux&architecture=x64&image_type=jdk") as r:
        asset = json.load(r)[0]
    out = raw / "jdk" / str(version)
    marker = out / "RELEASE"
    if marker.is_file() and marker.read_text().strip() == asset["release_name"] and (out / "src.zip").is_file():
        say(f"  jdk {version}: {asset['release_name']} (as before)")
        return
    out.mkdir(parents=True, exist_ok=True)
    package = asset["binary"]["package"]
    archive = out / "jdk.tar.gz"
    digest = hashlib.sha256()
    with get(package["link"]) as r, archive.open("wb") as f:
        while block := r.read(1 << 20):
            f.write(block)
            digest.update(block)
    if digest.hexdigest() != package["checksum"]:
        archive.unlink()
        raise RuntimeError(f"jdk {version}: the download's SHA-256 is not the published one")
    with tarfile.open(archive) as tar:
        member = next(m for m in tar if m.isfile() and (m.name.endswith("/lib/src.zip") or (m.name.count("/") == 1 and m.name.endswith("/src.zip"))))
        (out / "src.zip.new").write_bytes(tar.extractfile(member).read())
    (out / "src.zip.new").replace(out / "src.zip")
    marker.write_text(asset["release_name"] + "\n")
    archive.unlink()
    say(f"  jdk {version}: {asset['release_name']}")


def git(*args: str, cwd: Path | None = None) -> str:
    return subprocess.run(["git", *args], cwd=cwd, check=True, text=True, capture_output=True).stdout.strip()


def fetch_sparse(dest: Path, url: str, ref: str, paths: list[str]) -> None:
    shutil.rmtree(dest, ignore_errors=True)
    git("-c", "advice.detachedHead=false", "clone", "-q", "--depth", "1", "--filter=blob:none", "--sparse", "-b", ref, url, str(dest))
    git("sparse-checkout", "set", "--no-cone", *paths, cwd=dest)
    say(f"  {dest.name}: {git('rev-parse', '--short=12', 'HEAD', cwd=dest)} ({ref})")


def fetch(raw: Path) -> None:
    raw.mkdir(parents=True, exist_ok=True)
    versions = wanted_releases()
    for v in versions:
        fetch_jdk(raw, v)
    for old in (raw / "jdk").iterdir():  # a release no longer wanted (the newest of last time)
        if old.name.isdigit() and int(old.name) not in versions:
            shutil.rmtree(old)
    fetch_sparse(raw / "jdk-man", JDK_REPO, f"jdk-{versions[-1]}-ga", ["/src/*/share/man/", "/LICENSE"])
    fetch_sparse(raw / "maven-site", MAVEN_REPO, "master", ["/content/markdown/"])


# ------------------------------------------------------------------------------------------------------ reading Java

TOKEN = re.compile(r'''
    (?P<doc>/\*\*(?!/).*?\*/)
  | (?P<block>/\*.*?\*/)
  | (?P<md>///[^\n]*(?:\n[ \t]*///[^\n]*)*)
  | (?P<line>//[^\n]*)
  | (?P<text>"""(?:\\.|[^\\])*?""")
  | (?P<str>"(?:\\.|[^"\\\n])*")
  | (?P<char>'(?:\\.|[^'\\\n])*')
  | (?P<word>@?[A-Za-z_$][\w$]*(?:\s*\.\s*[A-Za-z_$][\w$]*)*)
  | (?P<punct>[{}()\[\];,=<>])
''', re.S | re.X)

TYPE_WORDS = ("class", "interface", "enum", "record", "@interface")
MODIFIERS = {"public", "protected", "private", "static", "final", "abstract", "native", "synchronized", "transient", "volatile", "strictfp", "default", "sealed", "non"}


class Token:
    __slots__ = ("kind", "text", "start", "end")

    def __init__(self, kind: str, text: str, start: int, end: int):
        self.kind, self.text, self.start, self.end = kind, text, start, end


def tokens(source: str) -> list[Token]:
    out = []
    for m in TOKEN.finditer(source):
        kind = m.lastgroup
        if kind in ("block", "line", "text", "str", "char"):
            continue
        out.append(Token(kind, m.group(), m.start(), m.end()))
    return out


class Member:
    def __init__(self, name: str, kind: str, signature: str, doc: str, markdown: bool, params: str = "", annotations: str = ""):
        self.name, self.kind, self.signature, self.doc, self.markdown, self.params = name, kind, signature, doc, markdown, params
        self.annotations = annotations

    @property
    def key(self) -> str:
        return f"{self.name}({self.params})" if self.kind in ("method", "constructor") else self.name


class Type(Member):
    def __init__(self, name: str, kind: str, signature: str, doc: str, markdown: bool, annotations: str = ""):
        super().__init__(name, kind, signature, doc, markdown, annotations=annotations)
        self.members: list[Member] = []
        self.nested: list[Type] = []


def comment_text(token: Token) -> tuple[str, bool]:
    if token.kind == "md":
        return "\n".join(re.sub(r"^[ \t]*/// ?", "", line) for line in token.text.split("\n")), True
    body = token.text[3:-2]
    return "\n".join(re.sub(r"^[ \t]*\*(?!/) ?", "", line) for line in body.split("\n")).strip("\n"), False


def match_close(toks: list[Token], i: int) -> int:
    """The index of the bracket closing toks[i]."""
    opening = toks[i].text
    closing = {"{": "}", "(": ")", "[": "]"}[opening]
    depth = 0
    while i < len(toks):
        if toks[i].text == opening:
            depth += 1
        elif toks[i].text == closing:
            depth -= 1
            if depth == 0:
                return i
        i += 1
    return len(toks) - 1


def strip_annotations(text: str) -> str:
    out, i = [], 0
    for m in re.finditer(r"@(?!interface\b)[\w$.]+", text):
        if m.start() < i:
            continue
        out.append(text[i:m.start()])
        i = m.end()
        rest = text[i:].lstrip()
        if rest.startswith("("):
            depth, j = 0, text.index("(", i)
            while j < len(text):
                depth += {"(": 1, ")": -1}.get(text[j], 0)
                j += 1
                if depth == 0:
                    break
            i = j
    out.append(text[i:])
    return "".join(out)


def clean_signature(text: str) -> str:
    text = re.sub(r"/\*.*?\*/|//[^\n]*", " ", text, flags=re.S)
    return re.sub(r"\(\s+", "(", re.sub(r"\s+", " ", strip_annotations(text))).strip()


def split_top(text: str) -> list[str]:
    parts, depth, cur = [], 0, ""
    for c in text:
        if c in "<([":
            depth += 1
        elif c in ">)]":
            depth -= 1
        if c == "," and depth == 0:
            parts.append(cur)
            cur = ""
        else:
            cur += c
    return [p.strip() for p in [*parts, cur] if p.strip()]


def param_types(params: str) -> str:
    """The parameters' types without generics or names: what tells overloads apart in every release."""
    types = []
    for p in split_top(params):
        while "<" in p:
            shorter = re.sub(r"<[^<>]*>", "", p)
            if shorter == p:
                break
            p = shorter
        words = [w for w in p.split() if w != "final"]
        if len(words) > 1:
            words = words[:-1]
        types.append("".join(words).split(".")[-1] if "..." not in "".join(words) else "".join(words).replace("...", "").split(".")[-1] + "...")
    return ", ".join(types)


def parse_body(source: str, toks: list[Token], i: int, end: int, owner: Type | None, found: list[Type]) -> None:
    """The declarations between toks[i] and toks[end]: of a file (owner None) or of a type's body."""
    doc: Token | None = None
    if owner is not None and owner.kind == "enum":
        i, doc = parse_constants(source, toks, i, end, owner), None
    while i < end:
        t = toks[i]
        if t.kind in ("doc", "md"):
            doc = t
            i += 1
            continue
        # one declaration: up to ';' or a body, skipping what is in parentheses and an initializer
        start, j, header_end, words, params, initializer = i, i, None, [], None, False
        while j < end:
            x = toks[j]
            if x.text == "(":
                close = match_close(toks, j)
                annotation = j > start and toks[j - 1].kind == "word" and toks[j - 1].text.startswith("@")
                if params is None and not annotation and not initializer:
                    params = (j, close)
                j = close + 1
                continue
            if x.text == "{":
                close = match_close(toks, j)
                if initializer:
                    j = close + 1
                    continue
                header_end = j
                break
            if x.text == ";":
                header_end = j
                break
            if x.text == "=" or (x.text == "default" and params is not None):
                initializer = True
            if x.kind == "word" and not initializer:
                words.append((j, x.text))
            j += 1
        if header_end is None:
            return
        body_end = match_close(toks, header_end) if toks[header_end].text == "{" else header_end
        comment, markdown = comment_text(doc) if doc else ("", False)
        doc = None
        raw = source[toks[start].start:toks[header_end].start]
        annotations = " ".join(re.findall(r"@(?:Deprecated|[\w.]*PreviewFeature)(?:\([^()]*\))?", raw))
        names = [w for _, w in words if not (w.startswith("@") and w != "@interface")]
        plain = [w for w in names if w not in MODIFIERS]
        private = "private" in names
        visible = "public" in names or "protected" in names or (owner is not None and owner.kind in ("interface", "annotation") and not private)
        type_word = next((w for w in plain[:1] if w in TYPE_WORDS), None)
        if type_word == "record" and (len(plain) < 2 or toks[header_end].text != "{"):
            type_word = None  # a method or field named "record"
        if not names or names[0] in ("package", "import") or names[0] == "module":
            pass
        elif type_word:
            name = plain[1]
            kind = "annotation" if type_word == "@interface" else type_word
            nested = Type(name, kind, clean_signature(raw), comment, markdown, annotations)
            if visible:
                (owner.nested if owner is not None else found).append(nested)
                parse_body(source, toks, header_end + 1, body_end, nested, found)
        elif owner is not None and visible:
            signature = clean_signature(raw)
            if params is not None and not (initializer and params is None):
                name_index = params[0] - 1
                name = toks[name_index].text.split(".")[-1].strip()
                inner = strip_annotations(source[toks[params[0]].end:toks[params[1]].start])
                inner = re.sub(r"/\*.*?\*/|//[^\n]*", " ", inner, flags=re.S)
                kind = "constructor" if name == owner.name else "method"
                owner.members.append(Member(name, kind, signature, comment, markdown, param_types(inner), annotations))
            elif owner.kind == "record" and toks[header_end].text == "{" and names[-1] == owner.name:
                owner.members.append(Member(owner.name, "constructor", signature, comment, markdown, "compact", annotations))
            elif plain and toks[header_end].text == ";":
                declaration = split_top(signature.split("=")[0])
                kind = "constant" if "static" in names and "final" in names or owner.kind == "interface" else "field"
                first = declaration[0].split()
                for n in [first[-1], *declaration[1:]]:
                    n = n.split()[-1].rstrip("[]")
                    owner.members.append(Member(n, kind, signature.split("=")[0].strip(), comment, markdown, annotations=annotations))
        i = body_end + 1
        if initializer and toks[header_end].text == "{":
            i = header_end + 1


def parse_constants(source: str, toks: list[Token], i: int, end: int, owner: Type) -> int:
    doc: Token | None = None
    expecting = True
    annotations = ""
    while i < end:
        t = toks[i]
        if t.kind in ("doc", "md"):
            doc = t
        elif t.text == ";":
            return i + 1
        elif t.text == ",":
            expecting = True
        elif t.text in ("(", "{"):
            i = match_close(toks, i)
        elif t.kind == "word" and t.text.startswith("@"):
            annotations += " " + t.text
            if i + 1 < end and toks[i + 1].text == "(":
                close = match_close(toks, i + 1)
                annotations += source[toks[i + 1].start:toks[close].end]
                i = close
        elif t.kind == "word" and expecting:
            comment, markdown = comment_text(doc) if doc else ("", False)
            owner.members.append(Member(t.text, "constant", t.text, comment, markdown, annotations=annotations.strip()))
            doc, expecting, annotations = None, False, ""
        i += 1
    return i


def parse_java(source: str) -> list[Type]:
    toks = tokens(source)
    found: list[Type] = []
    parse_body(source, toks, 0, len(toks), None, found)
    return found


def flatten(types: list[Type], prefix: str) -> dict[str, Type]:
    out = {}
    for t in types:
        full = f"{prefix}.{t.name}"
        out[full] = t
        out.update(flatten(t.nested, full))
    return out


class Release:
    """One JDK's public API: every exported type by its full name, with its module, package and file."""

    def __init__(self, version: int, root: Path):
        self.version = version
        self.types: dict[str, tuple[str, str, Type]] = {}
        self.packages: dict[str, tuple[str, str, bool]] = {}
        zipped = root / "src.zip"
        if zipped.is_file():
            archive = zipfile.ZipFile(zipped)
            names = archive.namelist()
            read = lambda n: archive.read(n).decode("utf-8", "replace").replace("\r\n", "\n")  # noqa: E731
        else:  # a fixture's, or a src.zip unpacked
            base = root / "src"
            names = sorted(str(p.relative_to(base)) for p in base.rglob("*.java"))
            read = lambda n: (base / n).read_text(encoding="utf-8")  # noqa: E731
        exports: dict[str, set[str]] = {}
        for n in names:
            if n.endswith("/module-info.java"):
                module = n.split("/")[0]
                if module.startswith(("java.", "jdk.")):
                    text = re.sub(r"/\*.*?\*/|//[^\n]*", " ", read(n), flags=re.S)
                    exports[module] = {m.group(1) for m in re.finditer(r"\bexports\s+([\w.]+)\s*;", text)}
        for n in sorted(names):
            if not n.endswith(".java") or n.endswith("module-info.java"):
                continue
            parts = n.split("/")
            if exports:
                module, parts = parts[0], parts[1:]
                package = ".".join(parts[:-1])
                if package not in exports.get(module, ()):
                    continue
            else:
                module, package = "", ".".join(parts[:-1])
                if not (package + ".").startswith(OLD_PACKAGES):
                    continue
            if parts[-1] == "package-info.java":
                docs = [t for t in tokens(read(n)) if t.kind in ("doc", "md")]
                if docs:
                    comment, markdown = comment_text(docs[-1])
                    self.packages[package] = (module, comment, markdown)
                continue
            for full, t in flatten(parse_java(read(n)), package).items():
                self.types[full] = (module, package, t)


# ------------------------------------------------------------------------------------------------- the doc comments

BLOCK_TAG = re.compile(r"^[ \t]*@(param|return|returns|throws|exception|since|deprecated|see|apiNote|implSpec|implNote|author|version|serial\w*|spec|jls|jvms|hidden|uses|provides|revised|moduleGraph|toolGuide|sealedGraph)\b[ \t]*", re.M)


def split_tags(doc: str) -> tuple[str, list[tuple[str, str]]]:
    pre = [(m.start(), m.end()) for m in re.finditer(r"<pre>.*?</pre>|^```.*?^```|\{@snippet.*?\n\s*\}", doc, re.S | re.M)]
    marks = [m for m in BLOCK_TAG.finditer(doc) if not any(a <= m.start() < b for a, b in pre)]
    if not marks:
        return doc.strip(), []
    tags = [(m.group(1), doc[m.end():marks[k + 1].start() if k + 1 < len(marks) else len(doc)].strip()) for k, m in enumerate(marks)]
    return doc[:marks[0].start()].strip(), tags


def link_text(target: str) -> str:
    target = target.strip()
    return target.lstrip("#").replace("#", ".")


def inline_tags(text: str, markdown: bool) -> str:
    """{@code}, {@link}, {@snippet} and the others, as HTML (or Markdown in a /// comment)."""
    out, i = [], 0
    pre_spans = [(m.start(), m.end()) for m in re.finditer(r"<pre\b.*?</pre>", text, re.S)]
    while True:
        j = text.find("{@", i)
        if j < 0:
            out.append(text[i:])
            return "".join(out)
        depth, k = 0, j
        while k < len(text):
            depth += {"{": 1, "}": -1}.get(text[k], 0)
            if depth == 0:
                break
            k += 1
        out.append(text[i:j])
        i = k + 1
        m = re.match(r"\{@(\w+)\s?(.*)\}\Z", text[j:k + 1], re.S)
        if not m:
            continue
        tag, body = m.group(1), m.group(2)
        in_pre = any(a <= j < b for a, b in pre_spans)

        def code(s: str) -> str:
            if markdown:
                return f"`{s}`"
            return html.escape(s, quote=False) if in_pre else f"<code>{html.escape(s, quote=False)}</code>"

        if tag == "code":
            out.append(code(body))
        elif tag == "literal":
            out.append(body if markdown else html.escape(body, quote=False))
        elif tag in ("link", "linkplain", "value"):
            ref = re.match(r"\s*((?:[^\s(]|\([^)]*\))+)\s*(.*)\Z", body, re.S)
            if ref:
                label = " ".join(re.sub(r"\{@\w+\s+([^{}]*)\}", r"\1", ref.group(2)).split()) or link_text(ref.group(1))
                out.append(code(label) if tag != "linkplain" else html.escape(label, quote=False))
        elif tag == "snippet":
            _, sep, content = body.partition(":\n")
            if sep:
                content = re.sub(r"[ \t]*//\s*@(?:highlight|link|replace|start|end)\b[^\n]*", "", content)
                content = "\n".join(line.rstrip() for line in content.rstrip().split("\n"))
                content = re.sub(r"(?m)^" + re.escape(re.match(r"[ \t]*", content).group()), "", content)
                out.append(f"\n```java\n{content}\n```\n" if markdown else f"<pre>{html.escape(content, quote=False)}</pre>")
        elif tag == "return":
            out.append(f"Returns {inline_tags(body, markdown)}.")
        elif tag in ("index", "systemProperty", "spec"):
            out.append(code(body.split()[0]) if body.split() else "")
        elif tag == "summary":
            out.append(inline_tags(body, markdown))


def to_markdown(text: str, markdown: bool) -> str:
    if not text.strip():
        return ""
    text = inline_tags(text, markdown)
    if markdown:
        md = re.sub(r"\[([^\]\[]+)\]\[[^\]\[]*\]", r"\1", text)
        md = re.sub(r"(?<![\]\w`])\[([\w.#(), ]+)\](?![\[(:])", lambda m: f"`{link_text(m.group(1))}`", md)
    else:
        md = html_md(text)
    return re.sub(r"\n{3,}", "\n\n", md).strip()


def demote(md: str, level: int) -> str:
    """A comment's own headings put under `level`, leaving code fences as they are."""
    fenced, out = False, []
    for line in md.split("\n"):
        if line.lstrip().startswith(("```", "~~~")):
            fenced = not fenced
        elif not fenced:
            m = re.match(r"(#{1,6})[ \t]+(.*)", line)
            if m:
                line = f"{'#' * max(level, min(len(m.group(1)), 6))} {m.group(2)}"
        out.append(line)
    return "\n".join(out)


def first_sentence(member: Member) -> str:
    body, tags = split_tags(member.doc)
    if not body:
        body = next((f"Returns {t}" for tag, t in tags if tag in ("return", "returns")), "")
    md = to_markdown(body, member.markdown)
    md = " ".join(md.split("\n\n")[0].split())
    m = re.match(r"(.+?\.)(?=\s+[A-Z]|\s*$)", md)
    return (m.group(1) if m else md)[:240]


def release_number(since: str) -> str:
    m = re.search(r"\d+(?:\.\d+)*", since)
    if not m:
        return ""
    parts = m.group().split(".")
    if parts[0] == "1" and len(parts) > 1:
        return str(int(parts[1])) if int(parts[1]) >= 5 else f"1.{parts[1]}"
    return parts[0]


def since_of(member: Member) -> str:
    for tag, text in split_tags(member.doc)[1]:
        if tag == "since":
            return release_number(text)
    return ""


def order(release: str) -> float:
    return float(release) if release.startswith("1.") else float(int(release) + 1)


def deprecation(member: Member) -> str:
    note = next((t for tag, t in split_tags(member.doc)[1] if tag == "deprecated"), None)
    annotated = re.search(r"@Deprecated\b(?:\(([^)]*)\))?", member.annotations)
    if note is None and not annotated:
        return ""
    args = (annotated.group(1) or "") if annotated else ""
    since = re.search(r'since\s*=\s*"([^"]+)"', args)
    text = "Deprecated" + (f" since Java {release_number(since.group(1))}" if since else "")
    if "forRemoval=true" in args.replace(" ", ""):
        text += ", to be removed"
    note = " ".join(to_markdown(note or "", member.markdown).split())
    return f"{text}. {note}".strip() if note else text + "."


def version_line(member: Member, since: str, present: list[int], releases: list[int]) -> str:
    parts = [f"Java: since {since}" if since else "Java: since 8 or earlier" if 8 in present else f"Java: first seen in {present[0]}"]
    newest = releases[-1]
    if newest not in present:
        parts.append(f"gone by Java {next(v for v in releases if v > present[-1])} (last here in {present[-1]})")
    parts.append("in " + ", ".join(str(v) for v in present))
    line = " · ".join(parts) + "."
    if "PreviewFeature" in member.annotations:
        line += f" Preview API in Java {present[-1]}."
    return line


def tags_markdown(member: Member) -> str:
    _, tags = split_tags(member.doc)
    out = []
    for title, names in (("API note", ("apiNote",)), ("Implementation requirements", ("implSpec",)), ("Implementation note", ("implNote",))):
        for tag, text in tags:
            if tag in names:
                out.append(f"**{title}:** {demote(to_markdown(text, member.markdown), 4)}")
    params = []
    for tag, text in tags:
        if tag == "param" and text:
            name, _, rest = text.partition(" ") if " " in text.split("\n")[0] else text.partition("\n")
            params.append(f"- `{name.strip()}`: {' '.join(to_markdown(rest, member.markdown).split())}")
    if params:
        out.append("Parameters:\n" + "\n".join(params))
    for tag, text in tags:
        if tag in ("return", "returns"):
            out.append("Returns: " + " ".join(to_markdown(text, member.markdown).split()))
    throws = []
    for tag, text in tags:
        if tag in ("throws", "exception") and text:
            name, *rest = text.split(None, 1)
            throws.append(f"- `{name}`: {' '.join(to_markdown(rest[0] if rest else '', member.markdown).split())}")
    if throws:
        out.append("Throws:\n" + "\n".join(throws))
    return "\n\n".join(out)


def anchor_name(member: Member) -> str:
    return f"{member.name}({'' if member.params == 'compact' else member.params})" if member.kind in ("method", "constructor") else member.name


# ------------------------------------------------------------------------------------------------------------- pages

class Page:
    def __init__(self, path: str, title: str, url: str, body: str, symbols: list[dict] | None = None):
        self.path, self.title, self.url, self.body, self.symbols = path, title, url, body.strip() + "\n", symbols or []


def symbol(name: str, kind: str, namespace: str, signature: str = "") -> dict:
    return {"name": name, "kind": kind, "namespace": namespace, "signature": signature[:400]}


def api_url(version: int, module: str, package: str, name: str) -> str:
    where = f"{package.replace('.', '/')}/{name}.html"
    if version < 11:
        return f"https://docs.oracle.com/javase/{version}/docs/api/{where}"
    return f"https://docs.oracle.com/en/java/javase/{version}/docs/api/{module}/{where}"


class Changes:
    """What each release added and what is gone, gathered while the API pages are written."""

    def __init__(self):
        self.added: dict[str, dict[str, list[str]]] = {}
        self.removed: dict[int, dict[str, list[str]]] = {}

    def add(self, since: str, package: str, line: str) -> None:
        if since and not since.startswith("1.") and int(since) >= 8:
            self.added.setdefault(since, {}).setdefault(package, []).append(line)

    def remove(self, first_without: int, package: str, line: str) -> None:
        self.removed.setdefault(first_without, {}).setdefault(package, []).append(line)


def api_pages(releases: list[Release], changes: Changes) -> list[Page]:
    versions = [r.version for r in releases]
    pages = []
    names = sorted(set().union(*(r.types for r in releases)))
    for full in names:
        present = [r.version for r in releases if full in r.types]
        latest = next(r for r in releases if r.version == present[-1])
        module, package, t = latest.types[full]
        local = full[len(package) + 1:]
        since = since_of(t)
        outer = full.rsplit(".", 1)[0]
        while not since and outer != package and outer in latest.types:
            since = since_of(latest.types[outer][2])
            outer = outer.rsplit(".", 1)[0]
        if not since and "." in package:
            doc = latest.packages.get(package)
            since = since_of(Member("", "", "", doc[1], doc[2])) if doc else ""
        gone = "" if present[-1] == versions[-1] else f", removed after {present[-1]}"
        title = f"{full} (since Java {since or ('8 or earlier' if 8 in present else present[0])}{gone})"
        # The heading is the bare name: every passage under it carries it, and a part of the description may be about
        # something far newer than the type ("Virtual threads" in Thread's).
        lines = [f"# {full}", "", f"{t.kind} in package `{package}`" + (f", module `{module}`" if module else "") + ".",
                 version_line(t, since, present, versions), "", "```java", t.signature, "```"]
        note = deprecation(t)
        if note:
            lines += ["", f"**{note}**"]
        body, _ = split_tags(t.doc)
        lines += ["", demote(to_markdown(body, t.markdown), 2), "", tags_markdown(t)]
        symbols = [symbol(full, t.kind, package, t.signature), symbol(local, t.kind, package, t.signature)]
        sinces = since or ""
        if present[-1] != versions[-1]:
            changes.remove(next(v for v in versions if v > present[-1]), package, f"`{full}` ({t.kind})")
        elif sinces:
            changes.add(sinces, package, f"New {t.kind} `{local}`: {first_sentence(t)}")

        # every member as the newest release that has it declares it
        found: dict[str, tuple[Member, list[int]]] = {}
        for r in releases:
            if full in r.types:
                for m in r.types[full][2].members:
                    if m.params == "compact":
                        continue
                    entry = found.get(m.key)
                    found[m.key] = (m, [*entry[1], r.version] if entry and entry[1][-1] != r.version else entry[1] if entry else [r.version])
        short, removed_members, member_names = [], [], set()
        for key, (m, in_versions) in found.items():
            own = since_of(m)
            # A member without @since came no earlier than its type, but may have come much later (Tree.Kind.LAMBDA_EXPRESSION
            # in a type of Java 6): its release is stated only when that leaves no doubt.
            effective = own or ("8" if since == "8" and in_versions[0] == 8 else "")
            label = anchor_name(m)
            if in_versions[-1] != present[-1]:
                first_without = next(v for v in present if v > in_versions[-1])
                removed_members.append(f"- `{label}`: gone by Java {first_without} (last in {in_versions[-1]}). `{m.signature}`")
                changes.remove(first_without, package, f"`{local}.{label}`")
            elif own and own != since and present[-1] == versions[-1]:
                changes.add(own, package, f"`{local}.{label}`: {first_sentence(m)}")
            if m.name not in member_names and m.kind != "constructor":
                member_names.add(m.name)
                symbols.append(symbol(f"{local}.{m.name}", m.kind, package, m.signature))
                symbols.append(symbol(f"{full}.{m.name}", m.kind, package, m.signature))
            if in_versions[-1] != present[-1]:
                continue
            text, _ = split_tags(m.doc)
            tags = tags_markdown(m)
            note = deprecation(m)
            if not text.strip() and not tags and not note:
                short.append(f"- `{m.signature}`" + (f" (since Java {effective})" if effective else ""))
                continue
            when = f"since Java {effective}" if effective else ""
            line = version_line(m, effective, in_versions, versions)
            if not effective and since:
                line += f" No @since of its own; {local} is since Java {since}."
            lines += ["", f"## {local}.{label}" + (f" — {when}" if when else ""), "",
                      line, "", "```java", m.signature, "```"]
            if note:
                lines += ["", f"**{note}**"]
            lines += ["", demote(to_markdown(text, m.markdown), 3), "", tags]
        if short:
            lines += ["", f"## Other members of {local}", "", *short]
        if removed_members:
            lines += ["", f"## Members of {local} removed in later releases", "", *removed_members]
        pages.append(Page(f"api/{full[:len(package)].replace('.', '/')}/{local}.md", title, api_url(present[-1], module, package, local),
                          "\n".join(lines), symbols))
    for package in sorted(set().union(*(r.packages for r in releases))):
        latest = next(r for r in reversed(releases) if package in r.packages)
        module, doc, markdown = latest.packages[package]
        m = Member(package, "package", "", doc, markdown)
        text = demote(to_markdown(split_tags(doc)[0], markdown), 2)
        if len(text) < 120:
            continue
        since = since_of(m)
        title = f"Package {package}" + (f" (since Java {since})" if since else "")
        pages.append(Page(f"api/{package.replace('.', '/')}/package-summary.md", title, api_url(latest.version, module, package, "package-summary"),
                          f"# Package {package}\n\n" + (f"Java: since {since}.\n\n" if since else "") + text, [symbol(package, "package", package)]))
    return pages


FEATURE_ENTRY = re.compile(r"^\s*([A-Z][A-Z0-9_]+)\(([^()]*(?:\([^()]*\))?[^()]*)\)\s*[,;]", re.M)
LEVEL = re.compile(r"\bJDK(1_)?(\d+)\b")


def javac_source(root: Path, name: str) -> str:
    zipped = root / "src.zip"
    if zipped.is_file():
        with zipfile.ZipFile(zipped) as z:
            member = next((n for n in z.namelist() if n.endswith(f"com/sun/tools/javac/code/{name}")), None)
            return z.read(member).decode("utf-8", "replace") if member else ""
    return next((p.read_text(encoding="utf-8") for p in (root / "src").rglob(name)), "")


def language_features(sources: list[Path]) -> dict[str, list[str]]:
    """javac's own list of language features, each with the first source level that takes it. The newest release that
    lists a feature says its level (an older one gave a preview's); one the newest no longer lists is kept when it is
    old enough to have lost its entry (lambdas), not when it was a preview since withdrawn (string templates)."""
    levels: dict[str, tuple[int, bool]] = {}
    newest: set[str] = set()
    for root in reversed(sources):
        text = javac_source(root, "Source.java")
        start = text.find("enum Feature")
        if start < 0:
            continue
        entries = {}
        for m in FEATURE_ENTRY.finditer(text[start:]):
            level = LEVEL.search(m.group(2).split(",")[0])
            entries[m.group(1)] = None if not level or level.group(1) else int(level.group(2))  # "MIN, JDK8": not new in one
        if root == sources[-1]:
            newest = set(entries)
        for name, n in entries.items():
            if n is not None and name not in levels:
                levels[name] = (n, name in newest)
            elif n is None and name not in levels:
                levels[name] = (0, False)
    preview = javac_source(sources[-1], "Preview.java")
    previews = set(re.findall(r"case ([A-Z][A-Z0-9_]+(?:\s*,\s*[A-Z][A-Z0-9_]+)*)\s*->\s*true", preview))
    previews = {n.strip() for group in previews for n in group.split(",")}
    out: dict[str, list[str]] = {}
    for name, (n, current) in sorted(levels.items()):
        if n >= 7 and (current or n < 16):
            out.setdefault(str(n), []).append(name.lower().replace("_", " ") + (" (preview)" if name in previews else ""))
    return out


def release_pages(releases: list[Release], sources: list[Path], changes: Changes) -> list[Page]:
    newest = releases[-1]
    versions: dict[str, tuple[str, list[str]]] = {}
    model = newest.types.get("javax.lang.model.SourceVersion")
    if model:
        for m in model[2].members:
            number = re.fullmatch(r"RELEASE_(\d+)", m.name)
            if number and int(number.group(1)) >= 8:
                body, tags = split_tags(m.doc)
                body = re.sub(r"The version introduced by the Java.*?Platform, Standard Edition\s+\d+\.", "", body, flags=re.S)
                seen = [" ".join(html.unescape(re.sub(r"<[^>]+>", " ", text)).split()) for tag, text in tags if tag == "see"]
                versions[number.group(1)] = (to_markdown(body, m.markdown), [s for s in seen if s.startswith(("JEP", "JSR"))])
    features = language_features(sources)
    numbers = sorted({*versions, *changes.added, *(v for v in features if int(v) >= 8)}, key=int)
    lts = {"8", "11", "17", "21", "25", "29", "33"}
    pages, overview = [], ["# Java language and API changes by release (Java 8 to now)", "",
                           "Which Java release added which language feature, with the JEP or JSR that specifies it."]
    for n in numbers:
        about, seen = versions.get(n, ("", []))
        name = f"Java {n}" + (" (long-term support)" if n in lts else "")
        language = [about] if about else []
        if features.get(n):
            language.append(f"Language features javac accepts from source level {n}: " + "; ".join(features[n]) + ".")
        if seen:
            language.append("Specified by: " + "; ".join(seen) + ".")
        language_text = "\n\n".join(language) or "No change to the language is recorded for this release."
        overview += ["", f"## Language changes in {name}", "", language_text]
        lines = [f"# What is new in {name}", "", f"## Java {n} language changes", "", language_text]
        for package, added in sorted(changes.added.get(n, {}).items()):
            lines += ["", f"## Java {n} new APIs in {package}", "", *[f"- {a}" for a in added]]
        pages.append(Page(f"releases/java-{n}.md", f"What is new in {name}",
                          f"https://docs.oracle.com/en/java/javase/{n}/" if int(n) >= 11 else f"https://docs.oracle.com/javase/{n}/docs/",
                          "\n".join(lines), [symbol(f"Java {n}", "release", "java", about[:200])]))
    pages.append(Page("releases/index.md", "Java language and API changes by release", "https://openjdk.org/projects/jdk/", "\n".join(overview)))
    for n, packages in sorted(changes.removed.items()):
        title = f"APIs gone by Java {n}"
        lines = [f"# {title}", "", f"Public APIs of the release before that Java {n} (as compared here: {', '.join(str(r.version) for r in releases)}) no longer has."]
        for package, gone in sorted(packages.items()):
            lines += ["", f"## Removed from {package} by Java {n}", "", *[f"- {g}" for g in gone]]
        pages.append(Page(f"releases/removed-by-java-{n}.md", title, "https://openjdk.org/projects/jdk/", "\n".join(lines)))
    return pages


def read(path: Path) -> str:
    return path.read_bytes().decode("utf-8", "replace").replace("\r\n", "\n")


def man_pages(root: Path, version: int) -> list[Page]:
    pages = []
    for path in sorted(root.glob("src/*/share/man/*.md")):
        text = read(path)
        text = re.sub(r"\A---\n.*?\n---\n", "", text, flags=re.S)
        text = re.sub(r"<!--.*?-->|</?div[^>]*>|\{#[\w.-]+\}", "", text, flags=re.S)
        text = re.sub(r"<a\b[^>]*>|</a>", "", text)  # the options' anchors
        text = text.replace("@@VERSION_SHORT@@", str(version)).replace("@@VERSION_SPECIFICATION@@", str(version))
        text = re.sub(r"\\([\[\]<>'\"|$])", r"\1", text)
        name = path.stem
        module = path.parts[-4]
        title = f"{name} command (JDK {version})"
        pages.append(Page(f"tools/{name}.md", title, f"https://docs.oracle.com/en/java/javase/{version}/docs/specs/man/{name}.html",
                          f"# {title}\n\nThe manual page of `{name}` (module `{module}`), as of JDK {version}.\n\n{demote(text.strip(), 2)}",
                          [symbol(name, "command", module)]))
    return pages


MAVEN_SKIP = ("developers/", "docs/", "background/", "archives/", "community", "logo", "release-notes", "whats-new", "project-roles")


def license_pages(root: Path) -> list[Page]:
    """The GNU GPL version 2 and the Classpath Exception as OpenJDK ships them: the pack passes the text on under them."""
    path = root / "LICENSE"
    if not path.is_file():
        return []
    return [Page("licenses/openjdk.md", "OpenJDK's licence: GPL version 2 with the Classpath Exception", f"{JDK_REPO}/blob/master/LICENSE",
                 f"# OpenJDK's licence: GPL version 2 with the Classpath Exception\n\n```text\n{read(path).strip()}\n```")]


def maven_pages(root: Path) -> list[Page]:
    base = root / "content" / "markdown"
    pages = []
    for path in sorted(base.rglob("*.md")):
        rel = str(path.relative_to(base))[:-3]
        if rel.startswith(MAVEN_SKIP):
            continue
        text = read(path)
        header = re.match(r"\A(?:\s*<!--.*?-->)?\s*---\n(.*?)\n---\n", text, re.S)
        title = ""
        if header:
            m = re.search(r"^title:\s*(.+)$", header.group(1), re.M)
            title = m.group(1).strip().strip("'\"") if m else ""
            text = text[header.end():]
        text = re.sub(r"<!--.*?-->", "", text, flags=re.S).strip()
        text = re.sub(r"(?m)^<!--\s*MACRO.*$|^\s*\{:?toc[^}]*\}\s*$", "", text)
        if not title:
            m = re.search(r"(?m)^#{1,2}\s+(.+?)\s*#*$", text)
            title = m.group(1) if m else rel.split("/")[-1].replace("-", " ")
        if len(text) < 200:
            continue
        symbols = []
        if rel == "pom":
            symbols.append(symbol("pom.xml", "file", "maven"))
        elif rel == "settings":
            symbols.append(symbol("settings.xml", "file", "maven"))
        pages.append(Page(f"maven/{rel}.md", f"Maven: {title}", f"https://maven.apache.org/{rel}.html",
                          f"# Maven: {title}\n\n{demote(text, 2)}", symbols))
    return pages


# ------------------------------------------------------------------------------------------------------------ writing

def provenance(raw: Path, versions: list[int]) -> str:
    parts = [read(raw / "jdk" / str(v) / "RELEASE").strip() if (raw / "jdk" / str(v) / "RELEASE").is_file() else f"jdk-{v}" for v in versions]
    for name in ("jdk-man", "maven-site"):
        if (raw / name / ".git").is_dir():
            parts.append(f"{name}={git('rev-parse', '--short=12', 'HEAD', cwd=raw / name)}")
    return ",".join(parts)


def write(raw: Path, out: Path) -> dict:
    versions = sorted(int(p.name) for p in (raw / "jdk").iterdir() if p.name.isdigit())
    if not versions:
        raise SystemExit(f"{raw}/jdk holds no release; run --fetch first")
    sources = [raw / "jdk" / str(v) for v in versions]
    releases = []
    for v, root in zip(versions, sources):
        releases.append(Release(v, root))
        say(f"  jdk {v}: {len(releases[-1].types)} public types")
    changes = Changes()
    pages = api_pages(releases, changes)
    pages += release_pages(releases, sources, changes)
    pages += man_pages(raw / "jdk-man", versions[-1])
    pages += maven_pages(raw / "maven-site")
    pages += license_pages(raw / "jdk-man")
    shutil.rmtree(out, ignore_errors=True)
    docs, seen = [], set()
    for p in sorted(pages, key=lambda p: p.path):
        if p.path.lower() in seen:  # two nested names differing in case only
            p.path = p.path[:-3] + "-2.md"
        seen.add(p.path.lower())
        f = out / p.path
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(re.sub(r"\n{3,}", "\n\n", p.body), encoding="utf-8")
        docs.append({"path": p.path, "title": p.title, "url": p.url, "symbols": p.symbols})
    index = {"provenance": provenance(raw, versions), "docs": docs}
    (out / "index.json").write_text(json.dumps(index, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    return index


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--fetch", metavar="RAW", help="fetch the sources into RAW")
    ap.add_argument("--from", dest="src", metavar="RAW", help="the fetched sources")
    ap.add_argument("--out", help="the work directory to write")
    a = ap.parse_args()
    if a.fetch:
        fetch(Path(a.fetch))
    if a.src:
        if not a.out:
            ap.error("--from needs --out")
        index = write(Path(a.src), Path(a.out))
        say(f"java: {len(index['docs'])} pages, {sum(len(d['symbols']) for d in index['docs'])} symbols, {index['provenance'][:160]}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
