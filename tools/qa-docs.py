#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""The qa knowledge pack: software quality assurance and testing, security testing included, from openly licensed
sources, written as the work directory of core-intel's `qa` pack.

    python3 tools/qa-docs.py --fetch RAW               # the sources: git (sparse, shallow), NIST's PDFs, Wikipedia, ISO Open Data
    python3 tools/qa-docs.py --from RAW --out OUT      # OUT/index.json and a page per entry
    core-intel pack build --source qa --work-dir OUT --out packs/qa-1.0.kpack --version 1.0

What is taken, by area (a page's path is area/tool/..., its title names the tool, its release and the area, and every
page ends with its source and licence):

- unit: pytest (MIT), Jest (MIT), Vitest (MIT), JUnit (EPL-2.0), TestNG's and Mockito's doc comments (Apache-2.0, MIT),
  xUnit.net (Apache-2.0), NUnit (MIT), GoogleTest (BSD-3-Clause).
- functional: Playwright (Apache-2.0), Cypress (MIT), Selenium (Apache-2.0), the W3C WebDriver specification (W3C
  Software and Document License), Appium (Apache-2.0), REST Assured's README and changelog (Apache-2.0).
- performance: Apache JMeter (Apache-2.0), Locust (MIT).
- accessibility: WCAG with its Understanding and Techniques documents (W3C Document License: whole documents, their words
  unchanged, only turned into text), axe-core's rules and documentation (MPL-2.0).
- security (testing your own software): OWASP MASTG, MASVS and MASWE (CC-BY-SA-4.0; the crackme and demo apps are not
  taken), ZAP (MIT), Trivy (Apache-2.0), AFL++ (AGPL-3.0-or-later), libFuzzer (Apache-2.0 WITH LLVM-exception), Google's
  fuzzing guides and OSS-Fuzz (Apache-2.0), NIST SP 800-115, 800-218, 800-218A and IR 8397 (US government works).
- practice: NIST SP 800-142 and 500-235, and Wikipedia's articles on test design, levels, types and management
  (CC-BY-SA-4.0).
- standards: the testing standards of ISO's catalogue, from ISO Open Data (ODC-By 1.0): never their texts.

Not repeated, since other packs hold them: OWASP's WSTG, ASVS, Cheat Sheets and Top 10s, CWE and CAPEC (security);
unittest and doctest (python); Go's testing and fuzzing (golang); Rust's (rust). Not taken for their terms: ISTQB's
syllabi and glossary, OSSTMM, PTES, k6's and Gatling's documentation. Standard library only, git, curl and pdftotext.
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
import time
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from pathlib import Path

HERE = Path(__file__).resolve().parent
UA = {"User-Agent": "arena-packs"}


def _load(name: str, file: str):
    spec = importlib.util.spec_from_file_location(name, HERE / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


dev = _load("dev_docs_packs", "dev-docs-packs.py")  # fetch_git, Markdown cleaning and HTML to text
iso = _load("iso_catalog", "iso-catalog.py")        # ISO Open Data's files and their reading
Page, read, say, slug = dev.Page, dev.read, dev.say, dev.slug

# checkout -> (repository, release tags' pattern or None for the default branch, sparse folders).
# A tool with releases is read at its newest one, so a page can name the release it documents.
GIT: dict[str, tuple[str, str | None, list[str]]] = {
    "pytest": ("pytest-dev/pytest", r"(\d+\.\d+\.\d+)", ["doc/en"]),
    "jest": ("jestjs/jest", r"v(\d+\.\d+\.\d+)", ["docs"]),
    "vitest": ("vitest-dev/vitest", r"v(\d+\.\d+\.\d+)", ["docs"]),
    "junit": ("junit-team/junit-framework", r"r(\d+\.\d+\.\d+)", ["documentation"]),
    "testng": ("testng-team/testng", r"v?(\d+\.\d+\.\d+)", ["testng-core-api/src/main/java", "testng-asserts/src/main/java"]),
    "mockito": ("mockito/mockito", r"v(\d+\.\d+\.\d+)", ["mockito-core/src/main/java/org/mockito", "src/main/java/org/mockito"]),
    "xunit": ("xunit/xunit.net", None, ["site"]),
    "nunit": ("nunit/docs", None, ["docs/articles"]),
    "googletest": ("google/googletest", r"v(\d+\.\d+\.\d+)", ["docs"]),
    "playwright": ("microsoft/playwright", r"v(\d+\.\d+\.\d+)", ["docs/src"]),
    "cypress": ("cypress-io/cypress-documentation", None, ["docs"]),
    "selenium": ("SeleniumHQ/seleniumhq.github.io", None, ["website_and_docs/content/documentation", "examples"]),
    "webdriver": ("w3c/webdriver", None, []),
    "appium": ("appium/appium", r"appium@(\d+\.\d+\.\d+)", ["packages/appium/docs/en"]),
    "rest-assured": ("rest-assured/rest-assured", r"rest-assured-(\d+\.\d+\.\d+)", []),
    "jmeter": ("apache/jmeter", r"rel/v(\d+\.\d+(?:\.\d+)?)", ["xdocs/usermanual"]),
    "locust": ("locustio/locust", r"(\d+\.\d+\.\d+)", ["docs"]),
    "wcag": ("w3c/wcag", None, ["guidelines", "understanding", "techniques"]),
    "axe-core": ("dequelabs/axe-core", r"v(\d+\.\d+\.\d+)", ["lib/rules", "lib/checks", "doc"]),
    "mastg": ("OWASP/mastg", None, ["knowledge", "tests", "tests-beta", "techniques", "best-practices", "tools", "Document"]),
    "masvs": ("OWASP/masvs", r"v(\d+\.\d+\.\d+)", ["controls", "Document"]),
    "maswe": ("OWASP/maswe", None, ["weaknesses"]),
    "zap": ("zaproxy/zaproxy-website", None, ["site/content/docs"]),
    "trivy": ("aquasecurity/trivy", r"v(\d+\.\d+\.\d+)", ["docs"]),
    "aflplusplus": ("AFLplusplus/AFLplusplus", r"v(\d+\.\d+c)", ["docs"]),
    "google-fuzzing": ("google/fuzzing", None, ["docs", "tutorial"]),
    "oss-fuzz": ("google/oss-fuzz", None, ["docs"]),
}

LIBFUZZER = "https://raw.githubusercontent.com/llvm/llvm-project/{ref}/llvm/docs/LibFuzzer.md"

# file -> (number, URL, area, title)
NIST = {
    "sp800-115.pdf": ("SP 800-115", "https://nvlpubs.nist.gov/nistpubs/Legacy/SP/nistspecialpublication800-115.pdf", "security",
                      "Technical Guide to Information Security Testing and Assessment"),
    "sp800-218.pdf": ("SP 800-218", "https://nvlpubs.nist.gov/nistpubs/SpecialPublications/NIST.SP.800-218.pdf", "security",
                      "Secure Software Development Framework (SSDF) Version 1.1"),
    "sp800-218a.pdf": ("SP 800-218A", "https://nvlpubs.nist.gov/nistpubs/SpecialPublications/NIST.SP.800-218A.pdf", "security",
                       "Secure Software Development Practices for Generative AI and Dual-Use Foundation Models"),
    "ir8397.pdf": ("IR 8397", "https://nvlpubs.nist.gov/nistpubs/ir/2021/NIST.IR.8397.pdf", "security",
                   "Guidelines on Minimum Standards for Developer Verification of Software"),
    "sp800-142.pdf": ("SP 800-142", "https://nvlpubs.nist.gov/nistpubs/Legacy/SP/nistspecialpublication800-142.pdf", "practice",
                      "Practical Combinatorial Testing"),
    "sp500-235.pdf": ("SP 500-235", "https://nvlpubs.nist.gov/nistpubs/Legacy/SP/nistspecialpublication500-235.pdf", "practice",
                      "Structured Testing: A Testing Methodology Using the Cyclomatic Complexity Metric"),
}

WIKIPEDIA = [
    "Software testing", "Boundary-value analysis", "Equivalence partitioning", "Decision table", "All-pairs testing",
    "Cause–effect graph", "Black-box testing", "White-box testing", "Gray-box testing", "Test case", "Test plan",
    "Test strategy", "Test design", "Test management", "Unit testing", "Integration testing", "System testing",
    "Acceptance testing", "Regression testing", "Smoke testing (software)", "Exploratory testing", "Session-based testing",
    "Mutation testing", "Code coverage", "Modified condition/decision coverage", "Cyclomatic complexity",
    "Test-driven development", "Behavior-driven development", "Acceptance test-driven development", "Test automation",
    "Continuous integration", "Continuous testing", "Mock object", "Test double", "Test stub", "Test fixture",
    "Test oracle", "Test harness", "Property testing", "Metamorphic testing", "Fuzzing",
    "Model-based testing", "Software performance testing", "Load testing", "Stress testing (software)", "Soak testing",
    "Scalability testing", "Usability testing", "Compatibility testing", "A/B testing", "Software verification and validation",
    "Software bug", "Bug tracking system", "Data-driven testing", "Keyword-driven testing", "Risk-based testing",
    "API testing", "Chaos engineering", "Security testing", "Penetration test", "Static program analysis",
    "Dynamic program analysis", "Orthogonal array testing", "Software reliability testing",
]
WIKIPEDIA_API = "https://en.wikipedia.org/w/api.php"

# The testing and software-quality standards of ISO's catalogue, by their undated numbers.
ISO_NUMBERS = re.compile(
    r"^ISO(?:/IEC)?(?:/IEEE)?(?:[/ ](?:TR|TS|Guide))? (29119(?:-\d+)?|20246|25010|25019|25023|25040|25051|25062|30130|30103|20741|"
    r"29147|30111|40500|12207|90003|18045|23643|5055|25059|24772(?:-\d+)?)$")


# ---------------------------------------------------------------------------------------------------------- fetching

def newest_tag(repo: str, pattern: str) -> str:
    """The newest release tag of a repository: the highest version among the tags the pattern matches whole."""
    out = dev.git("ls-remote", "--tags", "--refs", f"https://github.com/{repo}")
    found = []
    for line in out.splitlines():
        tag = line.split("refs/tags/", 1)[-1]
        m = re.fullmatch(pattern, tag)
        if m:
            found.append((tuple(int(x) for x in re.findall(r"\d+", m.group(1))), tag))
    if not found:
        raise SystemExit(f"{repo}: no release tag like {pattern}")
    return max(found)[1]


def again(what: str, fn, attempts: int = 5):
    """A network step tried again after a pause; the last error is raised."""
    for attempt in range(attempts):
        try:
            return fn()
        except Exception:  # noqa: BLE001 (a network's errors)
            if attempt == attempts - 1:
                raise
            say(f"  {what}: failed, trying again")
            time.sleep(15 * (attempt + 1))


def get(url: str, timeout: int = 120) -> bytes:
    def once() -> bytes:
        with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=timeout) as r:
            return r.read()
    return again(url, once)


def download(url: str, dest: Path) -> None:
    part = dest.with_name(dest.name + ".part")
    subprocess.run(["curl", "-fsSL", "--retry", "5", "--retry-all-errors", "-A", UA["User-Agent"], "-o", str(part), url], check=True)
    part.replace(dest)


def fetch_wikipedia(dest: Path) -> None:
    """Each article as plain text with its sections, and the revision it is (the API's own, one article a request)."""
    dest.mkdir(parents=True, exist_ok=True)
    got = 0
    for title in WIKIPEDIA:
        query = {"action": "query", "format": "json", "formatversion": "2", "prop": "extracts|revisions", "explaintext": "1",
                 "exsectionformat": "wiki", "rvprop": "ids|timestamp", "redirects": "1", "titles": title}
        page = json.loads(get(f"{WIKIPEDIA_API}?{urllib.parse.urlencode(query)}"))["query"]["pages"][0]
        if page.get("missing") or not page.get("extract"):
            say(f"  wikipedia: no article {title!r}")
            continue
        rev = page["revisions"][0]
        record = {"title": page["title"], "revision": rev["revid"], "date": rev["timestamp"][:10], "text": page["extract"]}
        (dest / f"{slug(page['title'].replace('/', '-'))}.json").write_text(json.dumps(record, ensure_ascii=False), encoding="utf-8")
        got += 1
        time.sleep(2)
    say(f"  wikipedia: {got} articles")


def fetch(raw: Path, only: set[str] | None = None) -> None:
    raw.mkdir(parents=True, exist_ok=True)
    want = lambda name: only is None or name in only
    refs = json.loads((raw / "refs.json").read_text()) if (raw / "refs.json").is_file() else {}

    def keep() -> None:
        (raw / "refs.json").write_text(json.dumps(refs, indent=1))

    for name, (repo, pattern, sparse) in GIT.items():
        if not want(name):
            continue
        url = f"https://github.com/{repo}"

        def checkout() -> str:
            branch = (newest_tag(repo, pattern) if pattern else
                      dev.git("ls-remote", "--symref", url, "HEAD").split("refs/heads/", 1)[1].split()[0])
            dev.fetch_git(raw, name, url, branch, sparse or ["_none_"])
            return branch

        branch = again(name, checkout)
        if pattern:
            refs[name] = {"tag": branch, "version": re.fullmatch(pattern, branch).group(1)}
            keep()
    if want("libfuzzer"):
        (raw / "libfuzzer").mkdir(exist_ok=True)
        tag = again("llvm's tags", lambda: newest_tag("llvm/llvm-project", r"llvmorg-(\d+\.\d+\.\d+)"))
        download(LIBFUZZER.format(ref=tag), raw / "libfuzzer" / "LibFuzzer.md")
        refs["libfuzzer"] = {"tag": tag, "version": tag.removeprefix("llvmorg-")}
        keep()
    if want("nist"):
        (raw / "nist").mkdir(exist_ok=True)
        for file, (_, url, _, _) in NIST.items():
            download(url, raw / "nist" / file)
        say(f"  nist: {len(NIST)} publications")
    if want("wikipedia"):
        fetch_wikipedia(raw / "wikipedia")
    if want("iso"):
        (raw / "iso").mkdir(exist_ok=True)
        for file, url in iso.SOURCES.items():
            if file.startswith("iso_deliverables"):
                download(url, raw / "iso" / file)
        say("  iso: the deliverables' open data")


# ------------------------------------------------------------------------------------------------------------- pages

AREAS = {"unit": "unit testing", "functional": "functional testing", "performance": "performance testing",
         "accessibility": "accessibility testing", "security": "security testing", "practice": "testing practice",
         "standards": "testing standards"}

# tool -> (area, name, licence)
TOOLS = {
    "pytest": ("unit", "pytest", "MIT"),
    "jest": ("unit", "Jest", "MIT"),
    "vitest": ("unit", "Vitest", "MIT"),
    "junit": ("unit", "JUnit", "EPL-2.0"),
    "testng": ("unit", "TestNG", "Apache-2.0"),
    "mockito": ("unit", "Mockito", "MIT"),
    "xunit": ("unit", "xUnit.net", "Apache-2.0"),
    "nunit": ("unit", "NUnit", "MIT"),
    "googletest": ("unit", "GoogleTest", "BSD-3-Clause"),
    "playwright": ("functional", "Playwright", "Apache-2.0"),
    "cypress": ("functional", "Cypress", "MIT"),
    "selenium": ("functional", "Selenium", "Apache-2.0"),
    "webdriver": ("functional", "W3C WebDriver", "W3C Software and Document License, © W3C"),
    "appium": ("functional", "Appium", "Apache-2.0"),
    "rest-assured": ("functional", "REST Assured", "Apache-2.0"),
    "jmeter": ("performance", "Apache JMeter", "Apache-2.0"),
    "locust": ("performance", "Locust", "MIT"),
    "wcag": ("accessibility", "WCAG 2.2", "W3C Document License, Copyright © World Wide Web Consortium; the document's words are unchanged"),
    "axe-core": ("accessibility", "axe-core", "MPL-2.0"),
    "mastg": ("security", "OWASP MASTG", "CC-BY-SA-4.0, © OWASP Foundation"),
    "masvs": ("security", "OWASP MASVS", "CC-BY-SA-4.0, © OWASP Foundation"),
    "maswe": ("security", "OWASP MASWE", "CC-BY-SA-4.0, © OWASP Foundation"),
    "zap": ("security", "ZAP", "MIT"),
    "trivy": ("security", "Trivy", "Apache-2.0"),
    "aflplusplus": ("security", "AFL++", "AGPL-3.0-or-later, © the AFL++ project"),
    "libfuzzer": ("security", "libFuzzer", "Apache-2.0 WITH LLVM-exception"),
    "google-fuzzing": ("security", "Google fuzzing guides", "Apache-2.0"),
    "oss-fuzz": ("security", "OSS-Fuzz", "Apache-2.0"),
}


class Writer:
    """The pages of the pack: each headed by its subject, tool, release and area, so every passage of it says them."""

    def __init__(self, refs: dict):
        self.refs = refs
        self.pages: dict[str, Page] = {}

    def version(self, tool: str) -> str:
        return self.refs.get(tool, {}).get("version", "")

    def add(self, tool: str, rel: str, title: str, url: str, body: str, symbols=(), *, area: str = "", label: str = "", licence: str = "") -> None:
        a, name, lic = TOOLS.get(tool, (area, label, licence))
        area, label, licence = area or a, label or name, licence or lic
        title = " ".join(dev.clean_inline(title).split()) or Path(rel).stem
        body = body.strip()
        body = re.sub(r"\A#(?!#)[ \t]+[^\n]*\n*", "", body)
        if len(body) < 80 and not symbols:
            return
        if has_level_one(body):
            body = shift_headings(body, 1)
        release = f"{label} {self.version(tool)}".strip()
        names = f"{title} ({release}, {AREAS[area]})"
        full = f"# {names}\n\n{body}\n\n---\n\nSource: {release}, {url} ({licence}).\n"
        stem = slug(re.sub(r"[.](mdx?|rst|html|adoc|xml)$", "", rel)).lower() or "index"
        path, n = f"{area}/{tool}/{stem}.md", 2
        while path in self.pages:
            path, n = f"{area}/{tool}/{stem}-{n}.md", n + 1
        self.pages[path] = Page(path, names, url, full, [sym(*s) for s in symbols])


def sym(name: str, kind: str, namespace: str) -> dict:
    return {"name": name, "kind": kind, "namespace": namespace, "signature": f"{kind} {name}"}


def outside_fences(text: str, fn) -> str:
    """fn applied to every line that is not inside a code fence; a line fn gives None is dropped."""
    fence, out = "", []
    for line in text.split("\n"):
        m = re.match(r"\s*(`{3,}|~{3,})", line)
        if fence:
            out.append(line)
            if m and m.group(1)[0] == fence[0] and len(m.group(1)) >= len(fence):
                fence = ""
            continue
        if m:
            fence = m.group(1)
            out.append(line)
            continue
        line = fn(line)
        if line is not None:
            out.append(line)
    return "\n".join(out)


def has_level_one(text: str) -> bool:
    found: list[str] = []

    def look(line: str) -> str:
        if re.match(r"#[ \t]+\S", line):
            found.append(line)
        return line

    outside_fences(text, look)
    return bool(found)


def shift_headings(text: str, by: int) -> str:
    return outside_fences(text, lambda ln: re.sub(r"^(#{1,6})(?=[ \t])", lambda m: "#" * min(len(m.group(1)) + by, 6), ln))


def strip_tags(text: str) -> str:
    """A component's tag (or an img, iframe or video) written over one or several lines, outside code: gone. The tag ends at the
    first ">" outside quotes and braces, and is taken only when nothing but another tag follows it on that line."""
    lines, out, fence, i = text.split("\n"), [], "", 0
    while i < len(lines):
        ln = lines[i]
        m = re.match(r"\s*(`{3,}|~{3,})", ln)
        if fence or m:
            if not fence:
                fence = m.group(1)
            elif m and m.group(1)[0] == fence[0] and len(m.group(1)) >= len(fence):
                fence = ""
            out.append(ln)
            i += 1
            continue
        if re.match(r"\s*(?:[-*]\s+)?<(?:[A-Z][A-Za-z0-9.]+|img|iframe|video)(?=[\s/>]|$)", ln):
            depth, quote, end = 0, "", None
            for j in range(i, min(i + 60, len(lines))):
                for k, c in enumerate(lines[j]):
                    if quote:
                        quote = "" if c == quote else quote
                    elif c in "\"'`":
                        quote = c
                    elif c in "{}":
                        depth += 1 if c == "{" else -1
                    elif c == ">" and depth <= 0:
                        end = (j, k)
                        break
                if end:
                    break
            if end:
                rest = lines[end[0]][end[1] + 1:].strip()
                if not rest or rest.startswith("<"):
                    i = end[0] + 1
                    continue
        out.append(ln)
        i += 1
    return "\n".join(out)


def mdx_clean(text: str) -> str:
    """MDX, VitePress, Docusaurus and mkdocs Markdown: imports, components' tags and container fences gone, their text kept."""
    def line(ln: str) -> str | None:
        if re.match(r"(import|export)\s.+(from\s+['\"]|['\"]\s*;?$)", ln) or re.match(r"\s*(\{/\*.*\*/\})\s*$", ln):
            return None
        m = re.match(r"\s*(?::::+|!!!|\?\?\?\+?)\s*([A-Za-z-]*)\s*(.*)$", ln)
        if m:
            word = (m.group(2).strip("\"'[] ") or m.group(1)).strip()
            return f"\n> {word[:1].upper()}{word[1:]}:" if word else ""
        if re.match(r"\s*</?[A-Za-z][\w.-]*(\s[^<>]*)?/?>\s*$", ln):
            return None
        ln = re.sub(r"</?(?:br|a|span|sup|sub|kbd|img|div|p|details|summary|Badge|VPBadge|Icon|Box|CourseLink)\b[^<>`]*/?>", "", ln)
        return re.sub(r"\s*\{#[\w.:-]+\}\s*$", "", ln)
    text = re.sub(r"<!--.*?-->\n?", "", text, flags=re.S)
    text = outside_fences(strip_tags(text), line)
    return re.sub(r"^<(script|style)\b.*?^</\1>\n?", "", text, flags=re.S | re.M)


def myst_clean(text: str) -> str:
    """LLVM's MyST Markdown: directive fences as code fences or notes, roles as their text, targets gone."""
    text = re.sub(r"^```+\{(?:contents|toctree|index)\}.*?^```+[ \t]*\n", "", text, flags=re.S | re.M)
    text = re.sub(r"^(```+|~~~+|:::+)\{(?:code-block|code|sourcecode)\}[ \t]*([\w+-]*)", lambda m: "```" + m.group(2), text, flags=re.M)
    text = re.sub(r"^(?:```+|:::+)\{(note|warning|tip|important)\}[ \t]*\n(.*?)^(?:```+|:::+)[ \t]*$", lambda m: f"> {m.group(1).capitalize()}: " + m.group(2).strip(), text, flags=re.S | re.M)
    text = re.sub(r"\{[\w:+-]+\}`~?([^`<]*?)(?:\s*<[^>]*>)?`", r"`\1`", text)
    return mdx_clean(re.sub(r"^\([\w.-]+\)=[ \t]*\n", "", text, flags=re.M))


def md_files(root: Path, suffixes=(".md", ".mdx"), skip=()) -> list[tuple[str, Path]]:
    if not root.is_dir():
        return []
    out = []
    for f in sorted(root.rglob("*")):
        rel = f.relative_to(root).as_posix()
        if (f.is_file() and not f.is_symlink() and f.name.endswith(suffixes) and not (f.name.startswith(".") or (f.name.startswith("_") and not f.name.startswith("_index")))
                and not any(s in rel.split("/") for s in skip)):
            out.append((rel, f))
    return out


def routed(base: str, rel: str, fm: dict, url) -> str:
    """Where a site serves a page its front matter routes: a permalink or a slug from "/" is the whole path, a slug or an id
    its last part."""
    whole = fm.get("permalink") or (fm.get("slug") if str(fm.get("slug", "")).startswith("/") else "")
    if whole:
        return base + str(whole).strip("\"' ").lstrip("/")
    last = str(fm.get("slug") or fm.get("id") or "").strip("\"' ")
    return base + rel.rpartition("/")[0] + ("/" if "/" in rel else "") + last if last else url(rel)


def md_source(w: Writer, tool: str, root: Path, url, *, skip=(), cleaner=mdx_clean, symbols=None, prefix: str = "", route: str = "") -> None:
    for rel, f in md_files(root, skip=skip):
        raw = read(f)
        fm, text = dev.front_matter(raw)
        head = raw[:len(raw) - len(text)]  # the front matter itself: where the site routes the page
        fm |= {k: v.strip().strip("\"'") for k, v in re.findall(r"^(slug|id|permalink):[ \t]*(\S.*)$", head, re.M)}
        toml, text = dev.toml_title(text)
        text = cleaner(text).strip()
        if text.startswith("This page has moved"):
            continue
        title = fm.get("title") or toml or dev.first_heading(text, Path(rel).stem.replace("-", " ").replace("_", " "))
        if title.startswith(("{", "|", ">")):
            title = Path(rel).stem.replace("-", " ")
        address = routed(route, rel, fm, url) if route else url(rel)
        w.add(tool, prefix + rel, title, address, text, symbols(rel, title, text) if symbols else ())


def snippets(checkout: Path):
    """mkdocs' --8<-- "file" lines as the file, when it is in the checkout; Liquid's raw markers gone."""
    def clean(text: str) -> str:
        def put(m: re.Match) -> str:
            f = (checkout / m.group(2)).resolve()
            return read(f) if f.is_relative_to(checkout.resolve()) and f.is_file() else ""
        text = re.sub(r"^([ \t]*)--8<--[ \t]+\"([^\"\n]+)\"[ \t]*$", put, text, flags=re.M)
        return mdx_clean(re.sub(r"\{%-?\s*(?:end)?raw\s*-?%\}", "", text))
    return clean


def stem_url(base: str, ext: str = ""):
    def url(rel: str) -> str:
        r = re.sub(r"\.(mdx?|rst|adoc|xml)$", "", rel)
        r = re.sub(r"(^|/)(index|_index|README)$", r"\1", r)
        return base + r + (ext if r and not r.endswith("/") else "")
    return url


def rst_includes(text: str, folder: Path, root: Path, depth: int = 0) -> str:
    """reStructuredText's include and literalinclude: the file, when it is in the checkout."""
    def sub(m: re.Match) -> str:
        indent, kind, name, options = m.group(1), m.group(2), m.group(3).strip(), m.group(4) or ""
        f = (folder / name.lstrip("/")).resolve()
        if name.startswith("/") or not f.is_file():
            f = next((p for p in (root / "doc" / "en" / name.lstrip("/"), root / "docs" / name.lstrip("/"), root / name.lstrip("/")) if p.is_file()), f).resolve()
        if not f.is_relative_to(root.resolve()) or not f.is_file() or depth > 3:
            return ""
        body = read(f)
        lines = re.search(r":lines:\s*(\d+)-(\d+)", options)
        if lines:
            body = "\n".join(body.split("\n")[int(lines.group(1)) - 1:int(lines.group(2))])
        if kind == "include":
            return rst_includes(body, f.parent, root, depth + 1)
        return "\n".join(indent + ln for ln in ["::", "", *("    " + x for x in body.rstrip().split("\n"))])
    return re.sub(r"^([ \t]*)\.\. (include|literalinclude)::[ \t]*(\S+)[ \t]*$((?:\n[ \t]+:[\w-]+:.*)*)", sub, text, flags=re.M)


def rst_text(text: str) -> str:
    """reStructuredText as Markdown enough to chunk: titles headings, literal and code blocks fenced, directives' markers gone."""
    lines = dev.rst_clean(text).split("\n")
    out: list[str] = []
    i = 0
    while i < len(lines):
        ln = lines[i]
        code = re.match(r"^([ \t]*)\.\. (?:code-block|code|sourcecode)::[ \t]*([\w+-]*)", ln)
        literal = not ln.lstrip().startswith("..") and ln.rstrip().endswith("::")
        if code or literal:
            indent = len(code.group(1)) if code else len(ln) - len(ln.lstrip())
            if literal and not code and ln.strip() != "::":
                out.append(ln.rstrip()[:-1])
            j = i + 1
            while j < len(lines) and (not lines[j].strip() or (code and re.match(r"^[ \t]+:[\w-]+:", lines[j]))):
                j += 1
            block = []
            while j < len(lines) and (not lines[j].strip() or len(lines[j]) - len(lines[j].lstrip()) > indent):
                block.append(lines[j])
                j += 1
            while block and not block[-1].strip():
                block.pop()
            if block:
                cut = min(len(b) - len(b.lstrip()) for b in block if b.strip())
                out += ["", "```" + (code.group(2) if code else ""), *(b[cut:] for b in block), "```", ""]
            i = max(j, i + 1)
            continue
        directive = re.match(r"^[ \t]*\.\. ([\w:-]+)::[ \t]*(.*)$", ln)
        if directive:
            name, arg = directive.group(1), directive.group(2).strip()
            if name.split(":")[-1] in ("function", "class", "method", "fixture", "autofunction", "autoclass", "automethod", "decorator", "hook", "confval", "attribute"):
                out.append(f"\n**{arg}**\n")
            elif name in ("note", "warning", "tip", "important", "versionadded", "versionchanged", "deprecated"):
                out.append(f"\n> {name}: {arg}")
        elif not re.match(r"^[ \t]*\.\.( |$)", ln) and not re.match(r"^[ \t]+:[\w-]+:([ \t]|$)", ln):
            ln = re.sub(r":[\w:+-]+:`~?([^`<]*?)(?:\s*<[^>]*>)?`", r"`\1`", ln)
            out.append(re.sub(r"`([^`<]+?)\s*<([^>]+)>`__?", r"\1 (\2)", ln))
        i += 1
    return re.sub(r"\n{3,}", "\n\n", "\n".join(out)).strip()


def rst_source(w: Writer, tool: str, root: Path, checkout: Path, url, *, skip=(), symbols=None) -> None:
    for rel, f in md_files(root, (".rst",), skip):
        raw = rst_includes(read(f), f.parent, checkout)
        text = rst_text(raw)
        title = dev.first_heading(text, Path(rel).stem)
        w.add(tool, rel, title, url(rel), text, symbols(rel, raw) if symbols else ())


def pytest_symbols(rel: str, raw: str) -> list[tuple[str, str, str]]:
    out = {}
    for kind, name in re.findall(r"^[ \t]*\.\. (?:py:)?(function|class|method|fixture|autofunction|autoclass|confval|hook|decorator)::[ \t]*([\w.]+)", raw, re.M):
        out[name] = (name, kind.removeprefix("auto"), "pytest")
    return list(out.values())


def api_heading_symbols(namespace: str):
    """A JavaScript API page's headings: `test.each(table)(name, fn)` names test.each, `.toBe(value)` names toBe."""
    def symbols(rel: str, title: str, text: str) -> list[tuple[str, str, str]]:
        names = set(re.findall(r"^#{2,4}[ \t]+`?((?:(?:test|it|describe|expect|jest|vi|vitest|bench)(?:\.\w+)*)|(?:before|after)(?:Each|All))\s*[(<`]", text, re.M))
        names |= set(re.findall(r"^#{2,4}[ \t]+`?\.?(to[A-Z]\w+)\s*[(<`]", text, re.M))
        return [(n, "function", namespace) for n in sorted(names)]
    return symbols


def playwright_source(w: Writer, root: Path) -> None:
    """docs/src: the guides (each language's variant its own page) and the API's class pages."""
    languages = {"js": "JavaScript", "python": "Python", "java": "Java", "csharp": ".NET"}
    for rel, f in md_files(root, (".md",)):
        fm, text = dev.front_matter(read(f))
        text = mdx_clean(text)
        text = outside_fences(text, lambda ln: None if re.match(r"\s*\* (since|alias)\b", ln) else re.sub(r"^\* langs:", "Languages:", ln))
        symbols = []
        name = Path(rel).stem
        title = fm.get("title") or dev.first_heading(text, name)
        url = "https://playwright.dev/docs/" + name
        if name.startswith("class-"):
            title = next(iter(re.findall(r"^#[ \t]+class:[ \t]*(\w+)", text, re.M)), name.removeprefix("class-"))
            url = f"https://playwright.dev/docs/api/{name}"
            symbols = [(title, "class", "playwright")]
            for member in sorted(set(re.findall(r"^##[ \t]+(?:optional )?(?:async )?(?:method|property|event):[ \t]*([\w.]+)", text, re.M))):
                symbols.append((member, "member", "playwright"))
        else:
            m = re.match(r"(.+)-(js|python|java|csharp)$", name)
            if m:
                url = "https://playwright.dev/docs/" + m.group(1)
                title = f"{title}, {languages[m.group(2)]}"
        w.add("playwright", rel, title, url, text, symbols)


def cypress_symbols(rel: str, title: str, text: str) -> list[tuple[str, str, str]]:
    m = re.match(r"api/commands/([\w-]+)\.mdx?$", rel)
    return [(f"cy.{m.group(1)}", "command", "cypress")] if m else []


def selenium_source(w: Writer, checkout: Path) -> None:
    """The documentation's English pages, with the code each shows from examples/ put in."""
    root = checkout / "website_and_docs" / "content" / "documentation"

    def codeblock(m: re.Match) -> str:
        path = re.search(r'path="([^"#]+)(?:#L(\d+)(?:-L?(\d+))?)?"', m.group(0))
        if not path:
            return ""
        f = (checkout / path.group(1).lstrip("/")).resolve()
        if not f.is_relative_to(checkout.resolve()) or not f.is_file():
            return ""
        lines = read(f).split("\n")
        if path.group(2):
            a = int(path.group(2))
            lines = lines[a - 1:int(path.group(3) or a)]
        lang = {".java": "java", ".py": "python", ".cs": "csharp", ".rb": "ruby", ".js": "javascript", ".kt": "kotlin"}.get(f.suffix, "")
        return f"\n```{lang}\n" + "\n".join(lines).rstrip() + "\n```\n"

    for rel, f in md_files(root, (".en.md",)):
        fm, text = dev.front_matter(read(f))
        text = mdx_clean(dev.hugo_clean(re.sub(r"\{\{<\s*gh-codeblock[^>]*>\}\}", codeblock, text)))
        page = rel.removesuffix(".en.md")
        title = fm.get("title") or fm.get("linkTitle") or page.rsplit("/", 1)[-1]
        page = page.removesuffix("_index").rstrip("/")
        w.add("selenium", page or "index", title, "https://www.selenium.dev/documentation/" + page, text)


def adoc_text(text: str, base: Path, checkout: Path) -> str:
    """AsciiDoc as Markdown enough to chunk: titles, source blocks, and the tagged code it includes from the checkout."""
    def include(m: re.Match) -> str:
        target = re.sub(r"\{\w+\}|\w+\$", "", m.group(1)).lstrip("/")
        found = (base / target).resolve()
        if not found.is_file():
            hits = sorted(p for p in checkout.rglob(Path(target).name) if p.as_posix().endswith("/" + target))
            found = hits[0].resolve() if hits else found
        if not found.is_file() or not found.is_relative_to(checkout.resolve()):
            return ""
        body = read(found).split("\n")
        tag = re.search(r"tags?=([\w;]+)", m.group(2))
        if tag:
            keep, inside = [], False
            for ln in body:
                if re.search(rf"\btag::({tag.group(1).replace(';', '|')})\[\]", ln):
                    inside = True
                elif re.search(rf"\bend::({tag.group(1).replace(';', '|')})\[\]", ln):
                    inside = False
                elif inside:
                    keep.append(ln)
            body = keep
        return "\n".join(ln for ln in body if not re.search(r"\b(tag|end)::\w+\[\]", ln))

    text = re.sub(r"^include::([^\[\n]+)\[([^\]\n]*)\]", include, text, flags=re.M)
    out, fence, pending = [], False, ""
    for ln in text.split("\n"):
        if re.match(r"^(----|\.\.\.\.)\s*$", ln):
            out.append("```" + ("" if fence else pending))
            fence, pending = not fence, ""
            continue
        if fence:
            out.append(ln)
            continue
        source = re.match(r"^\[source(?:%[\w%]+)?(?:,\s*([\w+-]+))?", ln)
        if source:
            pending = source.group(1) or ""
            continue
        if re.match(r"^(\[[^\]]*\]|//.*|:[\w!-]+:.*|\|===|====|ifdef::.*|ifndef::.*|endif::.*)\s*$", ln):
            continue
        head = re.match(r"^(={1,6})\s+(.*)$", ln)
        if head:
            ln = "#" * len(head.group(1)) + " " + head.group(2)
        ln = re.sub(r"(?:xref|link):[^\[\s]+\[([^\]]*)\]", r"\1", ln)
        ln = re.sub(r"<<[^,>]+,\s*([^>]+)>>", r"\1", ln)
        ln = re.sub(r"(https?://[^\[\s]+)\[([^\]]+)\]", r"\2 (\1)", ln)
        out.append(re.sub(r"\{([\w-]+)\}", r"\1", ln))
    return "\n".join(out)


def junit_source(w: Writer, checkout: Path) -> None:
    docs = checkout / "documentation"
    for f in sorted(docs.rglob("*.adoc")):
        rel = f.relative_to(docs).as_posix()
        if "partials/" in rel or ("release-notes" in rel and not re.search(r"release-notes[-/](index|6)", rel)) or f.name == "nav.adoc":
            continue
        text = adoc_text(read(f), f.parent, checkout)
        title = dev.first_heading(text, f.stem.replace("-", " "))
        where = r"`(@[A-Z]\w+)`" if f.stem == "annotations" else r"^#{1,6}[^\n]*?(@[A-Z]\w+)"  # the page listing them, else a heading
        symbols = [(a, "annotation", "junit") for a in sorted(set(re.findall(where, text, re.M)))]
        rel = re.sub(r"^(src/docs/asciidoc|modules/ROOT/pages)/", "", rel)
        w.add("junit", rel, title, f"https://docs.junit.org/current/{rel.removesuffix('.adoc')}.html", text, symbols)


def javadoc_source(w: Writer, java, tool: str, root: Path, url: str, package_prefix: str) -> None:
    """The doc comments of a library's public types and their members, as java-docs reads them."""
    for f in sorted(root.rglob("*.java")) if root.is_dir() else []:
        rel = f.relative_to(root).as_posix()
        package = rel.rsplit("/", 1)[0].replace("/", ".")
        if f.name == "package-info.java" or "/internal/" in f"/{rel}" or not package.startswith(package_prefix):
            continue
        for t in java.parse_java(read(f)):
            body, _ = java.split_tags(t.doc)
            members = [m for m in t.members if m.doc.strip()]
            if len(body) + sum(len(m.doc) for m in members) < 200:
                continue
            lines = [f"`{t.signature}` in `{package}`.", "", java.demote(java.to_markdown(body, t.markdown), 2), "", java.tags_markdown(t)]
            symbols = [(f"{package}.{t.name}", t.kind, package), (t.name, t.kind, package)]
            for m in members:
                text, _ = java.split_tags(m.doc)
                lines += ["", f"## {t.name}.{m.name}", "", f"`{m.signature}`", "", java.demote(java.to_markdown(text, m.markdown), 3), "", java.tags_markdown(m)]
                symbols.append((f"{t.name}.{m.name}", m.kind, package))
            w.add(tool, rel.removesuffix(".java"), f"{t.name} ({package})", url, re.sub(r"\n{3,}", "\n\n", "\n".join(lines)),
                  list(dict.fromkeys(symbols)))


def jmeter_source(w: Writer, root: Path) -> None:
    """The user manual's XML: sections and subsections headings, its text and examples."""
    def text_of(node: ET.Element, level: int) -> str:
        tag = node.tag
        inner = (node.text or "") + "".join(text_of(c, level + (1 if c.tag == "subsection" else 0)) + (c.tail or "") for c in node)
        if tag in ("section", "subsection", "component"):
            return f"\n\n{'#' * min(level + 1, 5)} {node.get('name', '')}\n\n{inner}\n"
        if tag in ("source", "pre"):
            return f"\n\n```\n{''.join(node.itertext()).strip()}\n```\n\n"
        if tag == "property":
            return f"\n- {node.get('name', '')}: {' '.join(inner.split())}"
        if tag == "li":
            return f"\n- {' '.join(inner.split())}"
        if tag == "tr":
            return "\n| " + inner
        if tag in ("td", "th"):
            return " ".join(inner.split()) + " | "
        if tag in ("p", "note", "description", "properties", "ul", "ol", "table", "example"):
            return f"\n\n{inner}\n\n"
        if tag in ("figure", "images", "image", "links", "complement", "head"):
            return ""
        return inner

    entities = {"nbsp": " ", "copy": "©", "vellip": "...", "rarr": "->", "mdash": "-", "ndash": "-", "hellip": "..."}
    for f in sorted(root.glob("*.xml")):
        raw = read(f)
        declared = {n: html.unescape(v) for n, _, v in re.findall(r"<!ENTITY\s+([\w.-]+)\s+([\"'])(.*?)\2\s*>", raw)}
        known = {**entities, **declared}
        raw = re.sub(r"<!DOCTYPE[^>\[]*(\[.*?\])?\s*>", "", raw, count=1, flags=re.S)
        raw = re.sub(r"&([\w.-]+);", lambda m: m.group(0) if m.group(1) in ("amp", "lt", "gt", "quot", "apos") else html.escape(known.get(m.group(1), "")), raw)
        try:
            doc = ET.fromstring(raw.strip())
        except ET.ParseError as e:
            say(f"  jmeter: {f.name} left out ({e})")
            continue
        body_node = doc.find("body")
        if body_node is None:
            continue
        body = "".join(text_of(c, 1) for c in body_node)
        body = outside_fences(re.sub(r"\n[ \t]+", "\n", body), lambda ln: re.sub(r"[ \t]{2,}", " ", ln))
        title = (doc.findtext("properties/title") or f.stem).replace("User's Manual:", "").strip()
        symbols = [(n, "component", "jmeter") for n in dict.fromkeys(c.get("name") for c in doc.iter("component")) if n]
        w.add("jmeter", f.stem, title, f"https://jmeter.apache.org/usermanual/{f.stem}.html", re.sub(r"\n{3,}", "\n\n", body), symbols)


def plain(markup: str) -> str:
    return " ".join(html.unescape(re.sub(r"<[^>]+>", "", markup)).split())


def html_title(markup: str, fallback: str) -> str:
    for tag in ("h1", "title"):
        m = re.search(rf"<{tag}\b[^>]*>(.*?)</{tag}>", markup, re.S)
        if m and plain(m.group(1)):
            return plain(m.group(1))
    return fallback


def wcag_numbers(guidelines: Path) -> dict[str, str]:
    """A success criterion's number, by its file's name: the order the guidelines include principles, guidelines and criteria in."""
    index = guidelines / "index.html"
    numbers: dict[str, str] = {}
    if not index.is_file():
        return numbers

    def expand(text: str, depth: int = 0) -> str:
        def sub(m: re.Match) -> str:
            f = (guidelines / m.group(2)).resolve()
            if m.group(2).startswith("sc/") or depth > 3 or not f.is_relative_to(guidelines.resolve()) or not f.is_file():
                return m.group(0)
            return expand(read(f), depth + 1)
        return re.sub(r"<(section|div)\b[^>]*data-include=\"([\w./-]+\.html)\"[^>]*>\s*</\1>", sub, text)

    principle = guideline = criterion = 0
    for m in re.finditer(r'<section\b[^>]*class="[^"]*\b(principle|guideline)\b|data-include="(sc/[\w./-]+\.html)"', expand(read(index))):
        if m.group(1) == "principle":
            principle, guideline = principle + 1, 0
        elif m.group(1) == "guideline":
            guideline, criterion = guideline + 1, 0
        else:
            criterion += 1
            numbers[Path(m.group(2)).stem] = f"{principle}.{guideline}.{criterion}"
    return numbers


def wcag_markup(markup: str, url: str) -> str:
    """The published page's build tags: the generated list of associated techniques is not in the sources' words, so the page
    says where it is; figures' includes and other tags go."""
    markup = markup.replace('{% include "understanding/techniques.html" %}',
                            f'<p>[Not copied here: the list of associated techniques, on the published page, {url}]</p>')
    return re.sub(r"\{%.*?%\}", "", markup.replace("{{ trUrl }}", "https://www.w3.org/TR/WCAG22/"), flags=re.S)


def wcag_source(w: Writer, root: Path) -> None:
    """The guidelines' success criteria, and each Understanding and Techniques document whole, their words unchanged."""
    numbers = wcag_numbers(root / "guidelines")
    for f in sorted((root / "guidelines" / "sc").rglob("*.html")):
        stem = f.stem
        if stem not in numbers:
            continue
        markup = read(f)
        head = re.search(r"<h4\b[^>]*>(.*?)</h4>", markup, re.S)
        name = plain(head.group(1)) if head else stem.replace("-", " ")
        level = re.search(r'class="conformance-level">\s*(A{1,3})\s*<', markup)
        body = re.sub(r"\A#+[ \t]+[^\n]*\n+", "", dev.html_md(markup))
        number = numbers[stem]
        w.add("wcag", f"sc/{stem}", f"Success Criterion {number} {name}" + (f" (Level {level.group(1)})" if level else ""),
              f"https://www.w3.org/TR/WCAG22/#{stem}", body, [(f"SC {number}", "criterion", "wcag"), (name, "criterion", "wcag")])
    for folder, base in (("understanding", "https://www.w3.org/WAI/WCAG22/Understanding/"), ("techniques", "https://www.w3.org/WAI/WCAG22/Techniques/")):
        for f in sorted((root / folder).rglob("*.html")):
            rel = f.relative_to(root / folder).as_posix()
            if f.stem in ("index", "changelog") or "template" in f.stem or any(p in rel for p in ("working-examples", "img/", "assets/")):
                continue
            markup = wcag_markup(read(f), base + f.stem)
            body = dev.html_md(dev.main_html(markup))
            if len(body) < 200:
                continue
            title = html_title(markup, f.stem.replace("-", " "))
            symbols = []
            if folder == "techniques" and re.fullmatch(r"(ARIA|C|F|FLASH|G|H|PDF|SCR|SL|SM|SVR|T)\d+", f.stem):
                title = f"Technique {f.stem}: {title}"
                symbols = [(f.stem, "technique", "wcag")]
                url = base + rel.removesuffix(".html")
            else:
                number = numbers.get(f.stem)
                kind = "Understanding" if folder == "understanding" else "Techniques"
                title = f"{kind}: {number + ' ' if number else ''}{title.removeprefix('Understanding ')}"
                url = base + f.stem
            w.add("wcag", f"{folder}/{rel}", title, url, body, symbols)


def axe_source(w: Writer, root: Path) -> None:
    checks = {}
    for f in sorted((root / "lib" / "checks").rglob("*.json")):
        data = json.loads(read(f))
        checks[data.get("id", f.stem)] = data.get("metadata", {}).get("messages", {})
    version = ".".join(w.version("axe-core").split(".")[:2])
    for f in sorted((root / "lib" / "rules").glob("*.json")):
        data = json.loads(read(f))
        rule, meta = data["id"], data.get("metadata", {})
        tags = data.get("tags", [])
        criteria = [f"{t[4]}.{t[5]}.{t[6:]}" for t in tags if re.fullmatch(r"wcag\d{3,4}", t)]
        lines = [f"axe-core rule `{rule}`: {meta.get('description', '')}.", "", f"Help: {meta.get('help', '')}.", ""]
        if criteria:
            lines.append("WCAG success criteria: " + ", ".join(criteria) + ".")
        lines += [f"Tags: {', '.join(tags)}.", ""]
        for key in ("any", "all", "none"):
            for check in data.get(key, []):
                check = check if isinstance(check, str) else check.get("id")
                messages = checks.get(check, {})
                said = {k: v if isinstance(v, str) else (v or {}).get("default", "") for k, v in messages.items() if k in ("pass", "fail")}
                if any(said.values()):
                    lines.append(f"- check `{check}`: passes: \"{said.get('pass', '')}\"; fails: \"{said.get('fail', '')}\".")
        w.add("axe-core", f"rules/{rule}", f"Rule {rule}: {meta.get('help', rule)}", f"https://dequeuniversity.com/rules/axe/{version}/{rule}",
              "\n".join(lines), [(rule, "rule", "axe-core")])
    md_source(w, "axe-core", root / "doc", lambda r: f"https://github.com/dequelabs/axe-core/blob/develop/doc/{r}", prefix="doc/")


def webdriver_source(w: Writer, checkout: Path) -> None:
    """The specification, a page per top-level section."""
    index = checkout / "index.html"
    if not index.is_file():
        return
    parts = re.split(r"(?=<section\b[^>]*>\s*<h2\b)", dev.main_html(read(index)))
    for part in parts[1:]:
        head = re.search(r"<h2\b[^>]*>(.*?)</h2>", part, re.S)
        title = plain(head.group(1))
        body = re.sub(r"\A#+[ \t]+[^\n]*\n+", "", dev.html_md(part))
        anchor = slug(title).lower()
        w.add("webdriver", anchor, f"WebDriver specification: {title}", f"https://www.w3.org/TR/webdriver2/#{anchor}", body)


def mas_source(w: Writer, raw: Path) -> None:
    """MASTG, MASVS and MASWE: each test, technique, knowledge article and weakness, by its identifier."""
    def source(tool: str, folder: str, base: str) -> None:
        for rel, f in md_files(raw / tool / folder, (".md",)):
            fm, text = dev.front_matter(read(f))
            text = mdx_clean(re.sub(r"\{\{\s*[\w./-]+\s*\}\}", "", text))
            stem = Path(rel).stem
            title = fm.get("title") or dev.first_heading(text, stem.replace("-", " "))
            symbols = []
            if re.fullmatch(r"MAS(TG|VS|WE)-.+", stem):
                title = title if title.startswith(stem) else f"{stem}: {title}"
                symbols = [(stem, "id", tool)]
            w.add(tool, f"{folder}/{rel}", title, f"{base}{folder}/{rel}", text, symbols)

    for folder in ("knowledge", "tests", "tests-beta", "techniques", "best-practices", "tools", "Document"):
        source("mastg", folder, "https://github.com/OWASP/mastg/blob/master/")
    for folder in ("controls", "Document"):
        source("masvs", folder, "https://github.com/OWASP/masvs/blob/master/")
    source("maswe", "weaknesses", "https://github.com/OWASP/maswe/blob/main/")


NIST_HEADING = re.compile(r"^(?:(Appendix\s+[A-Z])\b[—–:.\s-]*([A-Z].{2,80})?|(\d{1,2}(?:\.\d{1,2}){0,3})\.?[ \t]+([A-Z][^.]{2,90}))$")


def joined_numbers(lines: list[str]) -> list[str]:
    """pdftotext gives some headings' numbers a line of their own ("1.1", a blank, "Authority"): one line again."""
    out, i = [], 0
    while i < len(lines):
        number = lines[i].strip()
        if re.fullmatch(r"\d{1,2}\.|\d{1,2}(\.\d{1,2}){1,3}\.?", number):
            j = i + 1
            while j < len(lines) and not lines[j].strip():
                j += 1
            title = lines[j].strip() if j < len(lines) else ""
            if re.fullmatch(r"[A-Z][^.]{2,70}", title):
                out.append(f"{number} {title}")
                i = j + 1
                continue
        out.append(lines[i])
        i += 1
    return out


def nist_markdown(text: str) -> str:
    """pdftotext's pages as Markdown: running heads, page numbers and the contents' leader lines gone, numbered headings kept."""
    pages = [p.split("\n") for p in text.split("\f")]
    counts: dict[str, int] = {}
    for p in pages:
        for ln in {x.strip() for x in p if x.strip()}:
            counts[ln] = counts.get(ln, 0) + 1
    running = {ln for ln, n in counts.items() if n >= max(4, len(pages) // 4)}
    out = []
    for p in pages:
        for ln in joined_numbers(p):
            s = ln.strip()
            if s in running or re.fullmatch(r"([ivxl]+|\d{1,3}|[A-Z]-\d{1,3}|\d{1,2}-\d{1,3})", s) or re.search(r"(\.\s?){5,}", s):
                continue
            if s.startswith("This publication is available free of charge"):
                continue
            m = NIST_HEADING.match(s)
            if m and not s.endswith((",", ";", ":")) and not (m.group(3) and "." not in m.group(3) and len(m.group(4)) > 60):  # a list's item
                level = 2 if m.group(1) else min(m.group(3).count(".") + 2, 5)
                out += ["", f"{'#' * level} {s}", ""]
                continue
            out.append(re.sub(r"^#+(?=\s)", "", s).strip())  # a table's "# Tests" is no heading
    return re.sub(r"\n{3,}", "\n\n", "\n".join(out)).strip()


def pdf_text(path: Path) -> str:
    """A PDF's text by pdftotext; a fixture's file, text already, as it is."""
    if path.read_bytes()[:4] != b"%PDF":
        return read(path)
    return subprocess.run(["pdftotext", "-enc", "UTF-8", str(path), "-"], check=True, capture_output=True).stdout.decode("utf-8", "replace")


def nist_source(w: Writer, root: Path) -> None:
    for file, (number, url, area, title) in NIST.items():
        if (root / file).is_file():
            w.add("nist", number, f"NIST {number}: {title}", url, nist_markdown(pdf_text(root / file)),
                  [(f"NIST {number}", "publication", "nist"), (number, "publication", "nist")], area=area, label=f"NIST {number}",
                  licence="a work of the United States government, not subject to copyright in the United States")


def wikipedia_source(w: Writer, root: Path) -> None:
    for f in sorted(root.glob("*.json")):
        a = json.loads(read(f))
        text = re.sub(r"^(={2,6})[ \t]*(.*?)[ \t]*\1[ \t]*$", lambda m: "#" * len(m.group(1)) + " " + m.group(2), a["text"], flags=re.M)
        text = re.split(r"^## (?:See also|References|External links|Further reading|Notes|Bibliography|Sources|Citations)\s*$", text, flags=re.M)[0]
        text = re.sub(r"\n\s*\{\\(?:display|text)style[^\n]*", "", text)
        url = "https://en.wikipedia.org/w/index.php?" + urllib.parse.urlencode({"title": a["title"].replace(" ", "_"), "oldid": a["revision"]})
        w.add("wikipedia", f.stem, a["title"], url, text, [(a["title"], "article", "wikipedia")], area="practice",
              label=f"Wikipedia, {a['date']}", licence="CC-BY-SA-4.0, by Wikipedia's contributors, listed in the article's history")


def iso_source(w: Writer, root: Path) -> None:
    """The testing standards in ISO's catalogue: each number's editions with their status, dates and abstract; no texts."""
    data = root / "iso_deliverables_metadata.jsonl"
    if not data.is_file():
        return
    found: dict[str, list[dict]] = {}
    with data.open(encoding="utf-8") as lines:
        for line in lines:
            d = json.loads(line)
            base = iso.base(d.get("reference") or "").split(":")[0]
            if ISO_NUMBERS.match(base):
                found.setdefault(base, []).append(d)
    note = ("The standard's text is ISO's (with IEC and IEEE for the joint ones) and is sold, not open: "
            "it is not in this pack. This page is ISO's catalogue entry only.")
    for base, editions in sorted(found.items()):
        editions = [d for d in editions if iso.status(d.get("currentStage") or 0) != "cancelled"]
        if not editions:
            continue
        editions.sort(key=lambda d: (str(d.get("publicationDate") or ""), d.get("reference") or ""), reverse=True)
        head = next((d for d in editions if iso.status(d.get("currentStage") or 0) == "current"), editions[0])
        lines = [note, ""]
        for d in editions:
            state = iso.status(d.get("currentStage") or 0)
            lines += [f"## {d['reference']}", "", iso.lang(d.get("title")), "",
                      f"Status: {iso.STATUS_NAMES[state]}" + (f"; published {d['publicationDate']}" if d.get("publicationDate") else "") + "."]
            if d is head and (abstract := iso.text(iso.lang(d.get("scope")))):
                lines += ["", abstract]
            lines += ["", f"https://www.iso.org/standard/{d['id']}.html", ""]
        symbols = [(base, "standard", "iso")] + [(d["reference"], "standard", "iso") for d in editions if d["reference"] != base]
        w.add("iso", base.replace("/", "-"), f"{base}: {iso.lang(head.get('title'))}", f"https://www.iso.org/standard/{head['id']}.html", "\n".join(lines),
              list(dict.fromkeys(symbols)), area="standards", label="ISO catalogue",
              licence="ISO Open Data, © ISO, under the Open Data Commons Attribution License v1.0")


def license_source(w: Writer, raw: Path) -> None:
    """Each repository's licence and notice files, as pages: what its pages are shared under travels with them."""
    for tool in [*GIT]:
        files = sorted(f for f in (raw / tool).glob("*") if f.is_file() and not f.is_symlink()
                       and re.match(r"(?i)(licen[cs]|copying|notice)", f.name) and "3rd-party" not in f.name.lower())
        if not files:
            continue
        label = TOOLS[tool][1]
        text = "\n\n".join(f"## {f.name}\n\n```\n{read(f).strip()}\n```" for f in files)
        url = f"https://github.com/{GIT[tool][0]}"
        w.pages[f"licenses/{tool}.md"] = Page(f"licenses/{tool}.md", f"Licence of {label}", url, f"# Licence of {label}\n\n{text}")


def pages(raw: Path) -> list[Page]:
    refs = json.loads(read(raw / "refs.json")) if (raw / "refs.json").is_file() else {}
    w = Writer(refs)
    java = _load("java_docs", "java-docs.py")
    gh = "https://github.com/"

    rst_source(w, "pytest", raw / "pytest" / "doc" / "en", raw / "pytest", stem_url("https://docs.pytest.org/en/stable/", ".html"),
               skip=("announce", "_templates", "_static", "changelog.rst", "sponsor.rst", "contact.rst", "tidelift.rst", "talks.rst", "license.rst", "history.rst", "plugin_list.rst"),
               symbols=pytest_symbols)
    md_source(w, "jest", raw / "jest" / "docs", stem_url("https://jestjs.io/docs/"), symbols=api_heading_symbols("jest"), route="https://jestjs.io/docs/")
    md_source(w, "vitest", raw / "vitest" / "docs", stem_url("https://vitest.dev/"), skip=("node_modules", ".vitepress", "public", "blog", "team"),
              symbols=api_heading_symbols("vitest"))
    junit_source(w, raw / "junit")
    for module in ("testng-core-api", "testng-asserts"):
        javadoc_source(w, java, "testng", raw / "testng" / module / "src" / "main" / "java", "https://testng.org/", "org.testng")
    for root in (raw / "mockito" / "mockito-core" / "src" / "main" / "java", raw / "mockito" / "src" / "main" / "java"):
        javadoc_source(w, java, "mockito", root, "https://javadoc.io/doc/org.mockito/mockito-core/latest/", "org.mockito")
    md_source(w, "xunit", raw / "xunit" / "site", stem_url("https://xunit.net/"), skip=("_site", "_layouts", "_includes", "releases"))
    md_source(w, "nunit", raw / "nunit" / "docs" / "articles", stem_url("https://docs.nunit.org/articles/", ".html"),
              skip=("developer-info", "Developer-Info", "community-info", "images"))
    md_source(w, "googletest", raw / "googletest" / "docs", stem_url("https://google.github.io/googletest/", ".html"),
              cleaner=lambda t: mdx_clean(re.sub(r"\{%.*?%\}", "", t)),
              symbols=lambda rel, title, text: [(n, "macro", "googletest") for n in sorted(set(re.findall(r"\b((?:EXPECT|ASSERT)_[A-Z_]+[A-Z]|TEST_[FP]|MOCK_METHOD|INSTANTIATE_TEST_SUITE_P)\b", text)))] if "reference/" in rel else [])
    playwright_source(w, raw / "playwright" / "docs" / "src")
    md_source(w, "cypress", raw / "cypress" / "docs", stem_url("https://docs.cypress.io/"), skip=("partials", "changelog.mdx", "changelog.md", "AGENTS.md", "CLAUDE.md"), symbols=cypress_symbols, route="https://docs.cypress.io/")
    selenium_source(w, raw / "selenium")
    webdriver_source(w, raw / "webdriver")
    md_source(w, "appium", raw / "appium" / "packages" / "appium" / "docs" / "en", stem_url("https://appium.io/docs/en/latest/"), skip=("blog", "assets"))
    ra = raw / "rest-assured"
    if (ra / "README.md").is_file():
        w.add("rest-assured", "readme", "REST Assured: testing REST services in Java", gh + "rest-assured/rest-assured#readme", mdx_clean(read(ra / "README.md")),
              [("REST Assured", "library", "rest-assured")])
    if (ra / "changelog.txt").is_file():
        w.add("rest-assured", "changelog", "REST Assured changelog", gh + "rest-assured/rest-assured/blob/master/changelog.txt", read(ra / "changelog.txt")[:60_000])
    jmeter_source(w, raw / "jmeter" / "xdocs" / "usermanual")
    rst_source(w, "locust", raw / "locust" / "docs", raw / "locust", stem_url("https://docs.locust.io/en/stable/", ".html"),
               skip=("changelog.rst", "history.rst", "_build"))
    md_source(w, "locust", raw / "locust" / "docs", stem_url("https://docs.locust.io/en/stable/", ".html"), skip=("_build",))
    wcag_source(w, raw / "wcag")
    axe_source(w, raw / "axe-core")
    mas_source(w, raw)
    md_source(w, "zap", raw / "zap" / "site" / "content" / "docs", stem_url("https://www.zaproxy.org/docs/"), cleaner=lambda t: mdx_clean(dev.hugo_clean(t)))
    md_source(w, "trivy", raw / "trivy" / "docs", stem_url("https://trivy.dev/docs/latest/", "/"), skip=("community", "overrides", "imgs"),
              cleaner=snippets(raw / "trivy"))
    md_source(w, "aflplusplus", raw / "aflplusplus" / "docs", lambda r: f"{gh}AFLplusplus/AFLplusplus/blob/stable/docs/{r}", skip=("resources",))
    lf = raw / "libfuzzer" / "LibFuzzer.md"
    if lf.is_file():
        w.add("libfuzzer", "libfuzzer", "libFuzzer: a library for coverage-guided fuzz testing", "https://llvm.org/docs/LibFuzzer.html", myst_clean(read(lf)),
              [("libFuzzer", "library", "llvm"), ("LLVMFuzzerTestOneInput", "function", "llvm")])
    md_source(w, "google-fuzzing", raw / "google-fuzzing" / "docs", lambda r: f"{gh}google/fuzzing/blob/master/docs/{r}")
    md_source(w, "google-fuzzing", raw / "google-fuzzing" / "tutorial", lambda r: f"{gh}google/fuzzing/blob/master/tutorial/{r}", prefix="tutorial/")
    md_source(w, "oss-fuzz", raw / "oss-fuzz" / "docs", stem_url("https://google.github.io/oss-fuzz/", "/"), route="https://google.github.io/oss-fuzz/",
              cleaner=lambda t: mdx_clean(re.sub(r"\{%.*?%\}|\{:[^}]*\}", "", t)), skip=("_includes", "_layouts", "_sass", "vendor", "README.md", "AI patches (beta).md"))
    nist_source(w, raw / "nist")
    wikipedia_source(w, raw / "wikipedia")
    iso_source(w, raw / "iso")
    license_source(w, raw)
    return sorted(w.pages.values(), key=lambda p: p.path)


# ------------------------------------------------------------------------------------------------------------- writing

def provenance(raw: Path, all_pages: list[Page]) -> str:
    """Each checkout's release tag or commit, and what changes in the sources that have neither: NIST's files, the articles'
    revisions, and the standards' pages (not ISO's whole catalogue, which changes every day)."""
    refs = json.loads(read(raw / "refs.json")) if (raw / "refs.json").is_file() else {}
    parts = []
    for name in [*GIT, "libfuzzer"]:
        if name in refs:
            parts.append(f"{name}={refs[name]['tag']}")
        elif (raw / name / ".git").is_dir():
            parts.append(f"{name}={dev.git('rev-parse', '--short=12', 'HEAD', cwd=raw / name)}")

    def digest(items) -> str:
        return hashlib.sha256("\n".join(items).encode()).hexdigest()[:12]

    nist = sorted((raw / "nist").glob("*.pdf"))
    if nist:
        parts.append("nist=" + digest(dev.sha256(f) for f in nist))
    articles = sorted((raw / "wikipedia").glob("*.json"))
    if articles:
        parts.append("wikipedia=" + digest(str(json.loads(read(f))["revision"]) for f in articles))
    standards = [p.body for p in all_pages if p.path.startswith("standards/")]
    if standards:
        parts.append("iso=" + digest(standards))
    if (raw / "PROVENANCE").is_file():  # a fixture's
        parts.append(read(raw / "PROVENANCE").strip())
    return ",".join(parts)


def write(raw: Path, out: Path) -> dict:
    all_pages = pages(raw)
    shutil.rmtree(out, ignore_errors=True)
    out.mkdir(parents=True, exist_ok=True)
    docs = []
    for p in all_pages:
        f = out / p.path
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(p.body, encoding="utf-8")
        docs.append({"path": p.path, "title": p.title, "url": p.url, "symbols": p.symbols})
    index = {"provenance": provenance(raw, all_pages), "docs": docs}
    (out / "index.json").write_text(json.dumps(index, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    return index


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--fetch", metavar="RAW", help="fetch the sources into RAW")
    ap.add_argument("--only", help="with --fetch: these sources only, comma separated")
    ap.add_argument("--from", dest="src", metavar="RAW", help="the fetched sources")
    ap.add_argument("--out", help="the work directory to write")
    a = ap.parse_args()
    if a.fetch:
        fetch(Path(a.fetch), set(a.only.split(",")) if a.only else None)
    if a.src:
        if not a.out:
            ap.error("--from needs --out")
        index = write(Path(a.src), Path(a.out))
        say(f"qa: {len(index['docs'])} pages, {sum(len(d['symbols']) for d in index['docs'])} symbols")
        counts: dict[str, int] = {}
        for d in index["docs"]:
            tool = d["path"].rsplit("/", 1)[0] if d["path"].count("/") < 2 else "/".join(d["path"].split("/")[:2])
            counts[tool] = counts.get(tool, 0) + 1
        say("  " + ", ".join(f"{k}={v}" for k, v in sorted(counts.items())))
    return 0


if __name__ == "__main__":
    sys.exit(main())
