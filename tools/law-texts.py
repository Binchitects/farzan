#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Copyright law of the world, from official and openly licensed sources, as the work directory of core-intel's `law` pack.

    python3 tools/law-texts.py --fetch DIR            # the sources, into DIR
    python3 tools/law-texts.py --from DIR --out OUT   # OUT/index.json and a page per article, section, case or licence
    core-intel pack build --source law --work-dir OUT --out packs/law-1.0.kpack --version 1.0

What is taken, each under terms that allow its redistribution (each page names its source and licence):
the EU's copyright acts, the treaties its Official Journal publishes (TRIPS, WCT, WPPT, Marrakesh) and Court of Justice
judgments (publications.europa.eu); the US Copyright Act (17 U.S.C.), 37 CFR, the Copyright Office's Compendium and
circulars, and leading opinions (case.law, supremecourt.gov); the copyright statutes of the United Kingdom, Canada,
Australia, Ireland, Japan, Germany, Spain and Switzerland from their official portals; SPDX's and Creative Commons'
licence texts. The Berne, Rome, Beijing and Universal Copyright Conventions are summaries written here, with links:
their English texts are published on terms that do not allow this pack to hold them.

Left out because their terms or sites refuse it: WIPO Lex (no bulk acquisition or redistribution), the UK's Find Case
Law (computational analysis needs a licence), Germany's English translations (private use only), UNESCO's texts, and the
portals of Singapore, France and New Zealand (they refuse scripts or ask a bot check).

Court opinions and judgments never change, so a file already fetched is not fetched again; statutes, rules and licence
lists are. Needs git and pdftotext (poppler). Standard library only.
"""

from __future__ import annotations

import argparse
import datetime as dt
import fcntl
import hashlib
import html
import http.cookiejar
import importlib.util
import json
import re
import shutil
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import zipfile
import xml.etree.ElementTree as ET
from pathlib import Path

_spec = importlib.util.spec_from_file_location("law_sources", Path(__file__).resolve().parent / "law_sources.py")
S = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(S)

AGENT = "arena-packs (knowledge pack builder)"
CELLAR = "https://publications.europa.eu/resource/celex/"
SPARQL = "https://publications.europa.eu/webapi/rdf/sparql"
FEDLEX_SPARQL = "https://fedlex.data.admin.ch/sparqlendpoint"
AU_API = "https://api.prod.legislation.gov.au/v1/"
CH_ACT = "https://fedlex.data.admin.ch/eli/cc/1993/1798_1798_1798"


def say(*parts: object) -> None:
    print(*parts, flush=True)


# ------------------------------------------------------------------ fetching

class Fetch:
    """The sources into a folder, each file whole or not at all, with the day each was retrieved (manifest.json)."""

    def __init__(self, root: Path):
        self.root = root
        root.mkdir(parents=True, exist_ok=True)
        self.manifest_file = root / "manifest.json"
        self.manifest = json.loads(self.manifest_file.read_text()) if self.manifest_file.exists() else {}
        self.missed: list[str] = []
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))

    def read(self, url: str, headers: dict | None = None, data: bytes | None = None, tries: int = 4) -> bytes:
        req = urllib.request.Request(url, data=data, headers={"User-Agent": AGENT, **(headers or {})})
        for attempt in range(1, tries + 1):
            try:
                with self.opener.open(req, timeout=180) as r:
                    return r.read()
            except urllib.error.HTTPError as e:
                if e.code < 500 and e.code != 429 or attempt == tries:
                    raise RuntimeError(f"{url}: HTTP {e.code}") from e
            except (OSError, TimeoutError) as e:
                if attempt == tries:
                    raise RuntimeError(f"{url}: {e}") from e
            time.sleep(5 * attempt)
        raise RuntimeError(url)

    def save(self, name: str, url: str, headers: dict | None = None, keep: bool = False, must: str = "", pause: float = 0.3,
             check=None, **info) -> Path:
        """URL as DIR/name. keep: a file already there stays (it never changes upstream). must: a word the file holds.
        check: a test of the bytes of its own."""
        path = self.root / name
        if keep and path.exists() and name in self.manifest:
            return path
        body = self.read(url, headers)
        time.sleep(pause)
        if must:
            seen = pdf_text_of(body) if path.suffix == ".pdf" else html.unescape(body.decode("utf-8", "replace"))
            if " ".join(must.split()).lower() not in " ".join(seen.split()).lower():
                raise RuntimeError(f"{url}: does not hold {must!r}: not the document expected")
        if check and not check(body):
            raise RuntimeError(f"{url}: not the document expected")
        self.put(name, body, url, **info)
        return path

    def put(self, name: str, body: bytes, url: str, **info) -> None:
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        part = path.with_name(path.name + ".part")
        part.write_bytes(body)
        part.replace(path)
        # Read again under a lock: two runs of different groups may share the folder.
        with open(self.root / ".manifest.lock", "w") as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            if self.manifest_file.exists():
                self.manifest.update(json.loads(self.manifest_file.read_text()))
            self.manifest[name] = {"url": url, "retrieved": dt.datetime.now(dt.timezone.utc).date().isoformat(), **info}
            part = self.manifest_file.with_name(".manifest.part")
            part.write_text(json.dumps(self.manifest, indent=1, ensure_ascii=False) + "\n")
            part.replace(self.manifest_file)

    def optional(self, what: str, fn) -> None:
        """One case or circular of a long list: a failure is named and counted, not the whole run's."""
        try:
            fn()
        except RuntimeError as e:
            self.missed.append(f"{what}: {e}")
            say(f"  missed {what}: {e}")

    def sparql(self, endpoint: str, query: str) -> list[dict]:
        got = self.read(endpoint, {"Accept": "application/sparql-results+json", "Content-Type": "application/x-www-form-urlencoded"},
                        urllib.parse.urlencode({"query": query}).encode())
        return [{k: v["value"] for k, v in row.items()} for row in json.loads(got)["results"]["bindings"]]


def pdf_text_of(body: bytes) -> str:
    got = subprocess.run(["pdftotext", "-enc", "UTF-8", "-", "-"], input=body, capture_output=True)
    return got.stdout.decode("utf-8", "replace") if got.returncode == 0 else ""


def celex_of_case(number: str, kind: str = "CJ") -> str:
    """"C-5/08" -> "62008CJ0005"."""
    n, year = number[2:].split("/")
    return f"6{2000 + int(year)}{kind}{int(n):04d}"


def names_the_case(body: bytes, word: str) -> bool:
    """A case.law file whose case's own name holds the word."""
    d = json.loads(body)
    return word.lower() in f"{d.get('name', '')} {d.get('name_abbreviation', '')}".lower()


XHTML = {"Accept": "application/xhtml+xml, text/html;q=0.9", "Accept-Language": "eng"}


def consolidated(f: Fetch, celexes: list[str]) -> dict[str, str]:
    """Each act's newest consolidated version's CELEX number (0..., dated), or the act's own when it has none. One query:
    the endpoint scans every number for it."""
    bases = "|".join(c[1:] for c in celexes)
    rows = f.sparql(SPARQL, "PREFIX cdm: <http://publications.europa.eu/ontology/cdm#> SELECT DISTINCT ?c WHERE { ?w cdm:resource_legal_id_celex ?x . "
                            f'BIND(STR(?x) AS ?c) FILTER(REGEX(?c, "^0({bases})-")) }}')
    return {c: max((r["c"] for r in rows if r["c"].startswith(f"0{c[1:]}-")), default=c) for c in celexes}


def fetch_eu(f: Fetch) -> None:
    newest = consolidated(f, [c for c, v in S.EU_ACTS.items() if v[3]])
    for celex, (short, *_) in S.EU_ACTS.items():
        use = newest.get(celex, celex)
        try:
            f.save(f"eu/acts/{celex}.html", CELLAR + urllib.parse.quote(use), XHTML, must="Article 1", version=use)
        except RuntimeError as e:
            # A consolidation without an English XHTML yet: the act as adopted, and said so.
            say(f"  {short}: {e}; taking the act as adopted")
            f.save(f"eu/acts/{celex}.html", CELLAR + celex, XHTML, must="Article 1", version=celex)
    for celex in S.EU_TREATIES:
        f.save(f"eu/treaties/{re.sub(r'[()]', '_', celex)}.html", CELLAR + urllib.parse.quote(celex), XHTML, keep=True, must="Article 1", version=celex)
    for number, name, word, *kind in S.CJEU:
        # CJ: a judgment; CO: an order.
        celex = celex_of_case(number, *kind)
        f.optional(number, lambda: f.save(f"eu/cases/{celex}.html", CELLAR + celex, XHTML, keep=True, must=word, number=number, title=name))


def fetch_us(f: Fetch) -> None:
    page = f.read("https://uscode.house.gov/download.html").decode("utf-8", "replace")
    found = re.search(r"releasepoints/us/pl/(\d+)/([0-9a-z]+)/xml_usc17@[0-9a-z-]+\.zip", page)
    if not found:
        raise RuntimeError("uscode.house.gov's download page names no release point of title 17")
    f.save("us/usc17.zip", "https://uscode.house.gov/download/" + found.group(0), version=f"Pub. L. {found.group(1)}-{found.group(2)}")
    f.save("us/cfr37.xml", "https://www.govinfo.gov/bulkdata/ECFR/title-37/ECFR-title37.xml", must="Copyright Office")
    f.save("us/compendium.pdf", "https://www.copyright.gov/comp3/docs/compendium.pdf", must="Compendium")
    index = f.read("https://www.copyright.gov/circs/").decode("utf-8", "replace")
    names = sorted(set(re.findall(r'href="(?:https://www\.copyright\.gov)?(?:/circs/)?(circ\d+[a-z]?\.pdf)"', index)))
    if len(names) < 30:
        raise RuntimeError(f"copyright.gov's circulars page lists {len(names)} circulars: its shape changed")
    for n in names:
        f.optional(n, lambda: f.save(f"us/circulars/{n}", "https://www.copyright.gov/circs/" + n))
    for reporter, volume, page_no, word in S.CAP:
        name = f"us/cases/{reporter}-{volume}-{page_no}.json"
        url = f"https://static.case.law/{reporter}/{volume}/cases/{page_no:04d}-01.json"
        f.optional(name, lambda: f.save(name, url, keep=True, check=lambda b: names_the_case(b, word)))
    for docket, url, short, date, word in S.SCOTUS:
        f.optional(short, lambda: f.save(f"us/slip/{docket}.pdf", url, keep=True, must=word, title=short, date=date, docket=docket))


def fetch_uk(f: Fetch) -> None:
    for path, (short, title) in S.UK.items():
        # robots.txt asks for 5 seconds between requests.
        f.save(f"uk/{path.replace('/', '-')}.xml", f"https://www.legislation.gov.uk/{path}/data.xml", pause=5, must="Legislation")


def fetch_ca(f: Fetch) -> None:
    f.save("ca/C-42.xml", "https://laws-lois.justice.gc.ca/eng/XML/C-42.xml", must="Copyright Act")


def fetch_au(f: Fetch) -> None:
    v = json.loads(f.read(AU_API + "Versions/Find(titleId='C1968A00063',asAtSpecification='Latest')"))
    listed = json.loads(f.read(AU_API + "Documents?" + urllib.parse.urlencode(
        {"$filter": "titleid eq 'C1968A00063' and type eq 'Primary' and format eq 'Word'", "$orderby": "start desc", "$top": "40"})))["value"]
    # The newest compilation's volumes, each in its latest rectification.
    newest: dict[int, dict] = {}
    for d in listed:
        if d["start"][:10] == v["start"][:10] and d["rectificationVersionNumber"] >= newest.get(d["volumeNumber"], d)["rectificationVersionNumber"]:
            newest[d["volumeNumber"]] = d
    docs = list(newest.values())
    if not docs:
        raise RuntimeError("legislation.gov.au lists no Word file of the newest compilation")
    for d in sorted(docs, key=lambda d: d["volumeNumber"]):
        url = (AU_API + f"Documents(titleid='C1968A00063',start={d['start']},retrospectivestart={d['retrospectiveStart']},"
               f"rectificationversionnumber={d['rectificationVersionNumber']},type='Primary',uniqueTypeNumber={d['uniqueTypeNumber']},"
               f"volumeNumber={d['volumeNumber']},format='Word')")
        f.save(f"au/copyright-act-{d['volumeNumber']}.docx", url, version=f"compilation {v['compilationNumber']}, {v['start'][:10]}")


def fetch_ie(f: Fetch) -> None:
    f.save("ie/2000-act-28.xml", "https://www.irishstatutebook.ie/eli/2000/act/28/enacted/en/xml", must="COPYRIGHT AND RELATED RIGHTS")


def fetch_jp(f: Fetch) -> None:
    # The translation's pages open only after the home page (a session, no login and no bot check).
    f.read("https://www.japaneselawtranslation.go.jp/")
    f.save("jp/translation.html", "https://www.japaneselawtranslation.go.jp/en/laws/view/4207/en", must="Copyright Act")
    f.save("jp/ja.json", "https://laws.e-gov.go.jp/api/2/law_data/345AC0000000048", must="345AC0000000048")


def fetch_de(f: Fetch) -> None:
    f.save("de/urhg.zip", "https://www.gesetze-im-internet.de/urhg/xml.zip")


def fetch_es(f: Fetch) -> None:
    f.save("es/lpi.xml", "https://www.boe.es/datosabiertos/api/legislacion-consolidada/id/BOE-A-1996-8930", {"Accept": "application/xml"},
           must="BOE-A-1996-8930")


def fetch_ch(f: Fetch) -> None:
    rows = f.sparql(FEDLEX_SPARQL, "PREFIX jolux: <http://data.legilux.public.lu/resource/ontology/jolux#> SELECT ?date ?url WHERE { "
                    f"?c jolux:isMemberOf <{CH_ACT}> ; jolux:dateApplicability ?date ; jolux:isRealizedBy ?e . "
                    "?e jolux:language <http://publications.europa.eu/resource/authority/language/ENG> ; jolux:isEmbodiedBy ?m . "
                    '?m jolux:isExemplifiedBy ?url . FILTER(CONTAINS(STR(?url), "/xml/")) } ORDER BY DESC(?date) LIMIT 1')
    if not rows:
        raise RuntimeError("fedlex lists no English XML of the Copyright Act")
    f.save("ch/urg.xml", rows[0]["url"], must="akomaNtoso", version=rows[0]["date"])


def fetch_licences(f: Fetch) -> None:
    repo = f.root / "licences" / "spdx"
    if (repo / ".git").exists():
        subprocess.run(["git", "-C", str(repo), "fetch", "--quiet", "--depth", "1", "origin", "main"], check=True)
        subprocess.run(["git", "-C", str(repo), "checkout", "--quiet", "--force", "FETCH_HEAD"], check=True)
    else:
        shutil.rmtree(repo, ignore_errors=True)
        repo.parent.mkdir(parents=True, exist_ok=True)
        subprocess.run(["git", "clone", "--quiet", "--depth", "1", "--filter=blob:none", "--sparse",
                        "https://github.com/spdx/license-list-data", str(repo)], check=True)
        subprocess.run(["git", "-C", str(repo), "sparse-checkout", "set", "text"], check=True)
    f.save("licences/spdx-licenses.json", "https://raw.githubusercontent.com/spdx/license-list-data/main/json/licenses.json", must="licenseListVersion")
    for c in S.CC_LICENCES:
        f.save(f"licences/cc-{c.replace('/', '-')}.txt", f"https://creativecommons.org/licenses/{c}/legalcode.txt", must="Creative Commons")
    f.save("licences/cc0.txt", "https://creativecommons.org/publicdomain/zero/1.0/legalcode.txt", must="CC0")
    f.save("licences/cc-faq.html", "https://creativecommons.org/faq/", must="Frequently Asked Questions")


GROUPS = {"eu": fetch_eu, "us": fetch_us, "uk": fetch_uk, "ca": fetch_ca, "au": fetch_au, "ie": fetch_ie, "jp": fetch_jp,
          "de": fetch_de, "es": fetch_es, "ch": fetch_ch, "licences": fetch_licences}


def fetch(root: Path, only: list[str] | None = None) -> None:
    """Every source. A statute that cannot be fetched fails the run (the pack must not lose a country quietly)."""
    f = Fetch(root)
    failed = []
    for name, fn in GROUPS.items():
        if only and name not in only:
            continue
        say(f"fetching {name} ...")
        try:
            fn(f)
        except (RuntimeError, subprocess.CalledProcessError, OSError, KeyError, ValueError) as e:
            failed.append(f"{name}: {e}")
            say(f"  FAILED {name}: {e}")
    if f.missed:
        say(f"{len(f.missed)} file(s) of the case and circular lists missed")
    if failed:
        raise SystemExit("law-texts: " + "; ".join(failed))


# ------------------------------------------------------------------ writing the pages

NOTICE = "Legal information, not legal advice"
JURISDICTIONS = {"intl": "International", "us": "United States", "eu": "European Union", "uk": "United Kingdom", "ca": "Canada",
                 "au": "Australia", "ie": "Ireland", "jp": "Japan", "de": "Germany", "es": "Spain", "ch": "Switzerland", "licences": "Licences"}


def squash(text: str) -> str:
    return " ".join(text.replace("\xa0", " ").split())


def slug(text: str) -> str:
    return re.sub(r"[^a-z0-9]+", "-", text.lower()).strip("-")[:80] or "page"


def safe_lines(body: str) -> str:
    """A source's own line is never a heading or a code fence of the page."""
    return "\n".join(re.sub(r"^(\s*)(#|```|~~~)", r"\1\\\2", x) for x in body.split("\n"))


def sym(name: str, kind: str, namespace: str, signature: str) -> dict:
    return {"name": name, "kind": kind, "namespace": namespace, "signature": signature[:300]}


class Writer:
    """A page per provision, case or licence. Every passage's heading trail names the jurisdiction, the provision, the version
    and the day retrieved, and says it is not advice: the chunker carries it with each passage."""

    def __init__(self, src: Path, out: Path):
        self.src, self.out = src, out
        self.manifest = json.loads((src / "manifest.json").read_text())
        self.docs: list[dict] = []
        self.paths: set[str] = set()
        self.symbols: set[str] = set()
        self.hashes: dict[str, "hashlib._Hash"] = {}

    def info(self, name: str) -> dict:
        return self.manifest[name]

    def has(self, name: str) -> bool:
        return name in self.manifest and (self.src / name).exists()

    def page(self, folder: str, key: str, title: str, url: str, version: str, retrieved: str, licence: str, body: str,
             symbols: list[dict] = (), instrument: str = "", provision: str = "") -> None:
        body = safe_lines(re.sub(r"\n{3,}", "\n\n", body).strip())
        if not body:
            return
        path = f"{folder}/{slug(key)}.md"
        n = 2
        while path in self.paths:
            path = f"{folder}/{slug(key)}-{n}.md"
            n += 1
        self.paths.add(path)
        group = folder.split("/")[0]
        where = JURISDICTIONS[group]
        title = squash(title)
        tags = f"Jurisdiction: {where}." + (f" Instrument: {instrument}." if instrument else "") + (f" Provision: {provision}." if provision else "")
        text = (f"# {title}\n\n## {where} · {version} · retrieved {retrieved} · {NOTICE}\n\n{body}\n\n"
                f"{tags} Version: {version}. Retrieved: {retrieved}. Source: {url} ({licence}).\n")
        (self.out / path).parent.mkdir(parents=True, exist_ok=True)
        (self.out / path).write_text(text, encoding="utf-8")
        # The provenance is of the words, not of the day they were fetched: an unchanged law keeps its pack.
        self.hashes.setdefault(group, hashlib.sha256()).update(f"{title}\n{version}\n{body}\n".encode())
        kept = []
        for s in symbols:
            # One page answers a citation: the first that claims it.
            if s["name"] not in self.symbols:
                self.symbols.add(s["name"])
                kept.append(s)
        self.docs.append({"path": path, "title": title, "url": url, "symbols": kept})

    def finish(self) -> dict:
        provenance = ",".join(f"{g}={h.hexdigest()[:10]}" for g, h in sorted(self.hashes.items()))
        index = {"provenance": provenance, "docs": self.docs}
        (self.out / "index.json").write_text(json.dumps(index, ensure_ascii=False), encoding="utf-8")
        return index


def html_lines(page: str) -> list[str]:
    """An HTML document's text, a line per block; a table's row on one line."""
    page = re.sub(r"(?is)<(script|style|head)[^>]*>.*?</\1>", " ", page)
    # A table of one numbered point reads as "(1) text".
    page = re.sub(r"(?is)<td[^>]*>(.*?)</td>", lambda m: re.sub(r"(?i)</?(p|div)\b[^>]*>", " ", m.group(1)) + " ", page)
    page = re.sub(r"(?i)<(?:br|/p|/div|/li|/tr|/table|/dt|/dd|/h[1-6])\b[^>]*>", "\n", page)
    out = html.unescape(re.sub(r"<[^>]+>", "", page))
    return join_markers([x for x in (squash(x) for x in out.split("\n")) if x and not x.startswith(("▼", "►", "◄"))])


def join_markers(lines: list[str]) -> list[str]:
    """A point's mark on a line of its own ("(a)", "1.") goes with its words."""
    out: list[str] = []
    mark = ""
    for x in lines:
        if re.fullmatch(r"\(?[0-9a-z]{1,4}\)|\d{1,3}\.|—|•", x):
            mark = f"{mark} {x}".strip()
            continue
        # A footnote's number left before a heading is not the heading's mark.
        out.append(x if re.match(r"(Article|ANNEX|SECTION|PART)\b", x) else f"{mark} {x}".strip())
        mark = ""
    return out + ([mark] if mark else [])


def pdf_file_text(path: Path, layout: bool = False) -> str:
    got = subprocess.run(["pdftotext", *(["-layout"] if layout else []), "-enc", "UTF-8", str(path), "-"], capture_output=True)
    return got.stdout.decode("utf-8", "replace") if got.returncode == 0 else ""


def paragraphs(lines: list[str]) -> str:
    return "\n\n".join(lines)


# ---- European Union ----

EU_LICENCE = "© European Union, Decision 2011/833/EU"
ARTICLE = re.compile(r"^Article\s+(\d+[a-z]?)$")


def eu_articles(lines: list[str]) -> tuple[list[str], list[tuple[str, str, list[str]]], list[str]]:
    """(preamble, [(number, title, lines)], annexes) of an act or treaty."""
    preamble: list[str] = []
    articles: list[tuple[str, str, list[str]]] = []
    annex: list[str] = []
    i = 0
    while i < len(lines):
        m = ARTICLE.match(lines[i])
        if m and not annex:
            title = ""
            nxt = lines[i + 1] if i + 1 < len(lines) else ""
            if nxt and len(nxt) < 160 and not re.match(r"^[\d(“\"]", nxt) and not nxt.endswith((".", ":", ";", "—")):
                title, i = nxt, i + 1
            articles.append((m.group(1), title, []))
        elif articles and re.match(r"^ANNEX( [IVX\d]+)?$", lines[i]):
            annex.append(lines[i])
        elif annex:
            annex.append(lines[i])
        elif articles:
            # A part's or section's heading stands between articles, not in one.
            if not re.match(r"^(PART|SECTION|CHAPTER|TITLE)\s+([IVXL]+|\d+)\b", lines[i]):
                articles[-1][2].append(lines[i])
        else:
            preamble.append(lines[i])
        i += 1
    return preamble, articles, annex


def eu(w: Writer) -> None:
    for celex, (short, citation, aliases, _) in S.EU_ACTS.items():
        name = f"eu/acts/{celex}.html"
        if not w.has(name):
            raise SystemExit(f"law-texts: {name} was not fetched")
        info = w.info(name)
        used = info["version"]
        version = f"consolidated text of {used[-8:-4]}-{used[-4:-2]}-{used[-2:]}" if used.startswith("0") else "text as adopted, as published in the Official Journal"
        url = f"https://eur-lex.europa.eu/legal-content/EN/TXT/?uri=CELEX:{used}"
        preamble, articles, annex = eu_articles(html_lines((w.src / name).read_text(encoding="utf-8", errors="replace")))
        if len(articles) < 8:
            raise SystemExit(f"law-texts: {short} gave {len(articles)} articles: its shape changed")
        number = citation.split()[-1].removesuffix("/EC").removesuffix("/EU").removesuffix("/EEC")
        for n, title, lines in articles:
            names = [f"{a} art.{n}" for a in aliases] + [f"{citation} art.{n}", f"{number} art.{n}"]
            w.page("eu/acts", f"{short.split(' (')[0]} art {n}", f"EU {short} ({citation}) art. {n}" + (f" — {title}" if title else ""),
                   url, version, info["retrieved"], EU_LICENCE, paragraphs(lines),
                   [sym(x, "article", citation, f"{short} art. {n} {title}") for x in names], instrument=f"{short}, {citation}", provision=f"Article {n}")
        if sum(len(x) for x in preamble) > 1500:
            w.page("eu/acts", f"{short.split(' (')[0]} recitals", f"EU {short} ({citation}) — recitals", url, version, info["retrieved"], EU_LICENCE,
                   paragraphs(preamble), [sym(f"{aliases[0]} recitals", "recitals", citation, f"{short}: recitals")], instrument=f"{short}, {citation}")
        if annex:
            w.page("eu/acts", f"{short.split(' (')[0]} annex", f"EU {short} ({citation}) — annex", url, version, info["retrieved"], EU_LICENCE,
                   paragraphs(annex), instrument=f"{short}, {citation}")


def treaties(w: Writer) -> None:
    for celex, (short, long, least) in S.EU_TREATIES.items():
        name = f"eu/treaties/{re.sub(r'[()]', '_', celex)}.html"
        info = w.info(name)
        url = f"https://eur-lex.europa.eu/legal-content/EN/TXT/?uri=CELEX:{celex}"
        _, articles, _ = eu_articles(html_lines((w.src / name).read_text(encoding="utf-8", errors="replace")))
        # The Official Journal prints the agreed statements and annexes after the last article.
        numbers = [n for n, _, _ in articles]
        if len(set(numbers)) < least:
            raise SystemExit(f"law-texts: {short} gave {len(set(numbers))} articles of {least}")
        for n, title, lines in articles:
            w.page("intl/treaties", f"{short} art {n}", f"{short} art. {n}" + (f" — {title}" if title else "") + f" ({long})", url,
                   "text published in the Official Journal of the EU", info["retrieved"], EU_LICENCE, paragraphs(lines),
                   [sym(f"{short} art.{n}", "article", short, f"{short} art. {n} {title}")], instrument=long, provision=f"Article {n}")


DAY = r"\d{1,2} (?:January|February|March|April|May|June|July|August|September|October|November|December) \d{4}"


def judgment_date(lines: list[str]) -> str:
    """The date at a judgment's head: the first line that is a day, perhaps with a footnote's mark."""
    return next((m.group(1) for x in lines if (m := re.match(rf"({DAY})\s*(?:\([^()]{{0,4}}\)?)?$", x))), "")


def cjeu(w: Writer) -> None:
    for number, short, word, *kind in S.CJEU:
        celex = celex_of_case(number, *kind)
        name = f"eu/cases/{celex}.html"
        if not w.has(name):
            continue
        info = w.info(name)
        lines = html_lines((w.src / name).read_text(encoding="utf-8", errors="replace"))
        date = judgment_date(lines)
        if not date:
            raise SystemExit(f"law-texts: {number}'s text gives no date")
        what = "order" if kind else "judgment"
        w.page("eu/cases", f"{number} {short}", f"CJEU {number} {short} — Court of Justice {what}" + (f" of {date}" if date else ""),
               f"https://eur-lex.europa.eu/legal-content/EN/TXT/?uri=CELEX:{celex}", f"{what}" + (f" of {date}" if date else ""),
               info["retrieved"], "Court of Justice of the European Union, reproduction authorised", paragraphs(lines),
               [sym(x, "case", "CJEU", f"{number} {short}") for x in (number, f"Case {number}", short)], instrument=f"Case {number}")


# ---- United States ----

PD = "US government work, public domain"


def local(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def uslm_text(el: ET.Element) -> list[str]:
    """A USLM element's lines: each numbered level on its own line; its notes and source credit left out."""
    lines: list[str] = []
    buffer: list[str] = []

    def flush() -> None:
        if squash("".join(buffer)):
            lines.append(squash("".join(buffer)))
        buffer.clear()

    def walk(e: ET.Element) -> None:
        tag = local(e.tag)
        if tag in ("notes", "note", "sourceCredit", "toc"):
            return
        block = tag in ("subsection", "paragraph", "subparagraph", "clause", "subclause", "item", "chapeau", "content", "continuation", "p", "layout", "row")
        if block and tag not in ("chapeau", "content"):
            flush()
        buffer.append(e.text or "")
        for child in e:
            walk(child)
            buffer.append(child.tail or "")
        if tag == "num":
            buffer.append(" ")
        if block:
            flush()

    for child in el:
        if local(child.tag) not in ("num", "heading"):
            walk(child)
            buffer.append(child.tail or "")
    flush()
    return lines


def us_code(w: Writer) -> None:
    info = w.info("us/usc17.zip")
    with zipfile.ZipFile(w.src / "us/usc17.zip") as z:
        root = ET.fromstring(z.read("usc17.xml"))
    version = f"current through {info['version']}"
    count = 0
    for el in root.iter():
        ident = el.get("identifier", "")
        m = re.fullmatch(r"/us/usc/t17/s([0-9A-Za-z]+)", ident)
        if local(el.tag) != "section" or not m:
            continue
        n = m.group(1)
        heading = next((squash("".join(c.itertext())) for c in el if local(c.tag) == "heading"), "")
        count += 1
        w.page("us/code", f"17 usc {n}", f"US Copyright Act, 17 U.S.C. § {n} — {heading}",
               f"https://uscode.house.gov/view.xhtml?req=granuleid:USC-prelim-title17-section{n}&num=0&edition=prelim",
               version, info["retrieved"], PD, paragraphs(uslm_text(el)),
               [sym(x, "section", "17 U.S.C.", f"17 U.S.C. § {n} {heading}") for x in (f"17 U.S.C. § {n}", f"17 U.S.C. {n}", f"17 USC {n}", f"17 USC § {n}")],
               instrument="Copyright Act, Title 17 U.S.C.", provision=f"§ {n}")
    if count < 150:
        raise SystemExit(f"law-texts: title 17 gave {count} sections: its shape changed")


def us_cfr(w: Writer) -> None:
    info = w.info("us/cfr37.xml")
    root = ET.parse(w.src / "us/cfr37.xml").getroot()
    count = 0
    for el in root.iter():
        if el.get("TYPE") != "SECTION":
            continue
        n = el.get("N", "").replace("§", "").strip()
        m = re.fullmatch(r"(\d{3})\.\S+", n)
        # Chapters II and III of title 37: the Copyright Office and the Copyright Royalty Judges.
        if not m or not 200 <= int(m.group(1)) <= 399:
            continue
        head = next((squash("".join(c.itertext())) for c in el if c.tag == "HEAD"), n)
        title = re.sub(r"^§+\s*[\d.a-zA-Z-]+\s*", "", head)
        lines = [squash("".join(c.itertext())) for c in el if c.tag not in ("HEAD", "CITA", "EDNOTE", "SOURCE")]
        count += 1
        w.page("us/cfr", f"37 cfr {n}", f"US Copyright regulations, 37 CFR § {n} — {title}", f"https://www.ecfr.gov/current/title-37/section-{n}",
               "eCFR, as in force when retrieved", info["retrieved"], PD, paragraphs([x for x in lines if x]),
               [sym(x, "section", "37 CFR", f"37 CFR § {n} {title}") for x in (f"37 CFR § {n}", f"37 CFR {n}", f"37 C.F.R. § {n}")],
               instrument="Code of Federal Regulations, Title 37", provision=f"§ {n}")
    if count < 100:
        raise SystemExit(f"law-texts: 37 CFR gave {count} copyright sections: its shape changed")


COMP_HEAD = re.compile(r"^\s{0,24}(\d{3,4}(?:\.\d+)*(?:\([A-Za-z0-9]+\))*)\s{2,}(\S.{2,140}?)\s*$")
COMP_NOISE = re.compile(r"CO\s?MPEN\s?DIU|^\s*Chapter \d+ : \d+|^\s*\d{2}/\d{2}/\d{4}\s*$")


def us_compendium(w: Writer) -> None:
    info = w.info("us/compendium.pdf")
    raw = pdf_file_text(w.src / "us/compendium.pdf", layout=True)
    chapter = 0
    parts: list[tuple[str, str, list[str]]] = []
    for page in raw.split("\f"):
        found = re.search(r"Chapter (\d+) : \d+", page)
        if found:
            chapter = int(found.group(1))
        if re.search(r"\.{8,}", page) or not chapter:
            continue  # a table of contents
        for line in page.split("\n"):
            if COMP_NOISE.search(line):
                continue
            m = COMP_HEAD.match(line)
            if m and chapter <= int(re.match(r"\d+", m.group(1)).group()) < chapter + 100:
                parts.append((m.group(1), m.group(2), []))
            elif parts and line.strip():
                parts[-1][2].append(line.strip())
    if len(parts) < 800:
        raise SystemExit(f"law-texts: the Compendium gave {len(parts)} sections: its shape changed")
    for n, title, lines in parts:
        w.page("us/compendium", f"compendium {n}", f"US Copyright Office Compendium (3rd ed.) § {n} — {title}",
               "https://www.copyright.gov/comp3/", "Third Edition, as published when retrieved", info["retrieved"], PD, " ".join(lines),
               [sym(f"Compendium § {n}", "section", "Compendium", f"Compendium § {n} {title}")],
               instrument="Compendium of U.S. Copyright Office Practices", provision=f"§ {n}")


def us_circulars(w: Writer) -> None:
    for name in sorted(n for n in w.manifest if n.startswith("us/circulars/")):
        info = w.info(name)
        raw = pdf_file_text(w.src / name)
        lines = [squash(x) for x in raw.split("\n")]
        lines = [x for x in lines if x]
        if len(lines) < 5:
            continue
        number = Path(name).stem.removeprefix("circ").upper()
        revised = re.search(r"(?:REV|Reviewed|Revised)[ :]+(\d{2}/\d{4})", raw, re.I)
        title = next((x for x in lines[:12] if 8 < len(x) < 110 and not re.match(r"(?i)circul|w w w|copyright\.gov|u\.s\. copyright office|\d+$", x)), "")
        w.page("us/circulars", f"circular {number}", f"US Copyright Office Circular {number} — {title}", info["url"],
               f"revised {revised.group(1)}" if revised else "as published when retrieved", info["retrieved"], PD, paragraphs(lines),
               [sym(f"Circular {number}", "circular", "US Copyright Office", title)], instrument=f"Circular {number}")


# A treaty's abbreviation may carry a footnote's number ("FTA15"); a date may run onto a line of its own, or after "and".
TREATY_LINE = re.compile(r"^(Berne|Bilateral|UCC|Phonograms|WTO|WCT|WPPT|SAT|BAC|VIP|FTA|TPA|CTPA|NAFTA|USMCA|Unclear|None|PD)(?=\b|\d)|"
                         r"^(?:[A-Z][a-z]{2,4}\.? \d{1,2}, \d{4})|^\d{4}|^and .*\d{4}")


WRAPS = re.compile(r"(,|\b(of|the|and|Arab|African|New|Dominican|Democratic|People’s|Republic of|Saint|San|Sao|Sierra|Papua|Equatorial|Marshall|Solomon|Independent))$")


def membership_blocks(text: str) -> dict[str, list[str]]:
    """Circular 38A's list: each country's name (which may wrap), then its treaties and their dates, one to a line."""
    out: dict[str, list[str]] = {}
    name: list[str] = []
    entries: list[str] = []

    def close() -> None:
        country = re.sub(r"(?<=\D)\d{1,2}$", "", " ".join(name)).strip()
        if country and entries and not country.startswith(("Agreements", "Convention", "Member")):
            out.setdefault(country, []).extend(entries)

    for x in (squash(y) for y in text.split("\n")):
        if not x or x.startswith("International Copyright Relations"):
            continue
        if TREATY_LINE.match(x):
            if name:
                # A footnote's number stands glued to the year it follows.
                x = re.sub(r"^([A-Z]{3,})\d{1,2}\b", r"\1", x)
                entries.append(re.sub(r"\b((?:19|20|18)\d{2})\d{1,2}\b", r"\1", x))
        elif re.fullmatch(r"[A-Z(][A-Za-zÀ-ÿ’'.,() \-]{1,60}?\d{0,2}", x):
            if entries:
                close()
                name, entries = [], []
            # A line goes on from the one before only where a name can break; else it starts a name of its own.
            if name and not (x.startswith("(") or WRAPS.search(name[-1])):
                name = []
            name.append(re.sub(r"\d+$", "", x).strip())
        else:
            close()
            name, entries = [], []
    close()
    return out


def membership(w: Writer) -> None:
    name = "us/circulars/circ38a.pdf"
    if not w.has(name):
        raise SystemExit("law-texts: Circular 38A (who is party to which copyright treaty) was not fetched")
    info = w.info(name)
    blocks = membership_blocks(pdf_file_text(w.src / name))
    if len(blocks) < 150:
        raise SystemExit(f"law-texts: Circular 38A gave {len(blocks)} countries: its shape changed")
    # The circular's own table of totals: a page that lost a line would read as "not a party".
    table = pdf_file_text(w.src / name, layout=True)
    for treaty in ("Berne", "WTO", "WCT", "WPPT", "Phonograms", "SAT"):
        total = re.search(rf"(?m)^\s*{treaty}(?: \(various texts\))?\s{{3,}}(\d+)\s*$", table)
        held = sum(any(x.startswith(treaty) for x in v) for v in blocks.values())
        if total and held < int(total.group(1)) - 1:
            raise SystemExit(f"law-texts: Circular 38A counts {total.group(1)} parties to {treaty}, the pages hold {held}: its shape changed")
    for country, lines in sorted(blocks.items()):
        country = {"Naoero": "Naoero (Nauru)"}.get(country, country)
        profile = (f"Copyright treaty relations of {country}, as the US Copyright Office's Circular 38A lists them (the dates are when each "
                   f"became effective; \"Berne\" is the Berne Convention, \"UCC\" the Universal Copyright Convention, \"WTO\" membership brings TRIPS):")
        w.page("intl/membership", f"membership {country}", f"{country} — copyright treaty membership (Berne, UCC, WTO/TRIPS, WCT, WPPT, Marrakesh)",
               info["url"], "Circular 38A as published when retrieved", info["retrieved"], PD, profile + "\n\n" + "\n".join(f"- {x}" for x in lines),
               [sym(f"{country} copyright treaties", "membership", "Circular 38A", f"Copyright treaties of {country}")], instrument="Circular 38A")


def case_symbols(short: str, cites: list[str]) -> list[dict]:
    return [sym(x, "case", "US", short) for x in [short, *cites] if x]


def us_cases(w: Writer) -> None:
    for reporter, volume, first, _ in S.CAP:
        name = f"us/cases/{reporter}-{volume}-{first}.json"
        if not w.has(name):
            continue
        info = w.info(name)
        d = json.loads((w.src / name).read_text(encoding="utf-8"))
        short, date = squash(d["name_abbreviation"]), d["decision_date"]
        cites = [c["cite"] for c in d.get("citations", []) if c.get("type") == "official"] or [c["cite"] for c in d.get("citations", [])][:1]
        court = d.get("court", {}).get("name", "")
        body = []
        for o in d.get("casebody", {}).get("opinions", []):
            body.append(f"{o.get('type', 'opinion').replace('-', ' ').capitalize()} opinion" + (f" ({squash(o['author'])})" if o.get("author") else "") + ":")
            body.append(re.sub(r"\n+", "\n\n", o.get("text", "")))
        w.page("us/cases", f"{short} {volume} {reporter} {first}", f"{short}, {cites[0] if cites else ''} ({court}, {date})",
               f"https://static.case.law/{reporter}/{volume}/cases/{first:04d}-01.json", f"decided {date}", info["retrieved"],
               "Caselaw Access Project, CC0", "\n\n".join(body), case_symbols(short, cites), instrument=cites[0] if cites else short)
    for name in sorted(n for n in w.manifest if n.startswith("us/slip/")):
        info = w.info(name)
        lines = [x.rstrip() for x in pdf_file_text(w.src / name).replace("\f", "\n").split("\n")]
        text = "\n".join(x for x in lines if not re.match(r"^\s*(\d+|Cite as: .*|\(Slip Opinion\).*)\s*$", x))
        text = re.sub(r"(\w)-\n(\w)", r"\1\2", text)
        body = "\n\n".join(squash(p) for p in re.split(r"\n\s*\n", text) if squash(p))
        short = info["title"]
        w.page("us/cases", f"{short} {info['docket']}", f"{short}, No. {info['docket']} (Supreme Court of the United States, {info['date']})",
               info["url"], f"slip opinion, decided {info['date']}", info["retrieved"], PD, body,
               case_symbols(short, [f"No. {info['docket']}"]), instrument=f"No. {info['docket']}")


# ---- National statutes ----

def numbered(w: Writer, folder: str, short: str, title_of: str, n: str, heading: str, url: str, version: str, retrieved: str, licence: str,
             lines: list[str], names: list[str], mark: str = "s.", instrument: str = "") -> None:
    w.page(folder, f"{short} {mark} {n}", f"{title_of} {mark}{'' if mark.endswith('.') else ' '}{n}" + (f" — {heading}" if heading else ""),
           url, version, retrieved, licence, paragraphs(lines), [sym(x, "section", instrument, f"{title_of} {mark}{n} {heading}") for x in names],
           instrument=instrument, provision=f"{mark} {n}")


def xml_lines(el: ET.Element, blocks: tuple, skip: tuple, marks: tuple) -> list[str]:
    """An XML provision's lines: each block on its own, a mark (a number or label) before its words."""
    lines: list[str] = []
    buffer: list[str] = []

    def flush() -> None:
        text = squash("".join(buffer))
        if not re.fullmatch(r"\(?[0-9A-Za-z]{0,6}\)?\.?", text):
            lines.append(text)
            buffer.clear()

    def walk(e: ET.Element) -> None:
        tag = local(e.tag)
        if tag in skip:
            return
        if tag in blocks:
            flush()
        buffer.append(e.text or "")
        for child in e:
            walk(child)
            buffer.append(child.tail or "")
        if tag in marks:
            buffer.append(" ")
        if tag in blocks:
            flush()

    walk(el)
    if squash("".join(buffer)):
        lines.append(squash("".join(buffer)))
    return lines


UK_LICENCE = "Crown copyright, Open Government Licence v3.0"
UK_UNITS = {"section": "s.", "regulation": "reg.", "article": "art."}


def uk(w: Writer) -> None:
    for path, (short, title) in S.UK.items():
        name = f"uk/{path.replace('/', '-')}.xml"
        info = w.info(name)
        root = ET.parse(w.src / name).getroot()
        valid = next((e.text for e in root.iter() if local(e.tag) == "valid"), "") or ""
        version = "revised text" + (f" as at {valid}" if valid else " when retrieved")
        parents = {c: p for p in root.iter() for c in p}
        count = 0
        for el in root.iter():
            ident = el.get("id", "")
            m = re.fullmatch(r"(section|regulation|article)-([0-9A-Z]+)|schedule-?([0-9A-Z]*)-paragraph-([0-9A-Z]+)", ident)
            if local(el.tag) != "P1" or not m:
                continue
            # A provision an amending one quotes belongs to the Act it amends.
            up, quoted = el, False
            group_title = ""
            while up in parents:
                up = parents[up]
                if local(up.tag) in ("BlockAmendment", "BlockExtract"):
                    quoted = True
                if local(up.tag) == "P1group" and not group_title:
                    group_title = next((squash("".join(c.itertext())) for c in up if local(c.tag) == "Title"), "")
            if quoted:
                continue
            for sub in el.iter():
                if local(sub.tag) in ("P2", "P3", "P4", "P5"):
                    for number in (c for c in sub if local(c.tag) == "Pnumber"):
                        label = f"({squash(''.join(number.itertext())).strip('()')})"
                        for child in list(number):
                            number.remove(child)
                        number.text = label
            # The provision's own number is in the title.
            for number in (c for c in el if local(c.tag) == "Pnumber"):
                for child in list(number):
                    number.remove(child)
                number.text = ""
            lines = xml_lines(el, ("P2", "P3", "P4", "P5", "Text", "ListItem", "tr"), ("CommentaryRef", "FootnoteRef"), ("Pnumber",))
            lines = [x for x in lines if x]
            # A repealed provision is dots.
            if not re.search(r"[A-Za-z]{3}", " ".join(lines)):
                continue
            count += 1
            if m.group(1):
                n, mark = m.group(2), UK_UNITS[m.group(1)]
                names = [f"{short} {mark}{n}", f"UK {short} {mark}{n}", f"{short} {m.group(1)} {n}"]
            else:
                schedule = m.group(3) or ""
                n, mark = m.group(4), f"Sch.{schedule} para".replace("Sch. ", "Sch. ")
                names = [f"{short} Sch.{schedule} para {n}"]
            numbered(w, "uk", short, f"UK {title}" if short != "CDPA" else "UK CDPA 1988 (Copyright, Designs and Patents Act)", n,
                     group_title.rstrip("."), f"https://www.legislation.gov.uk/{path}/" + ident.replace("-", "/"), version, info["retrieved"],
                     UK_LICENCE, lines, names, mark=mark, instrument=title)
        if path == "ukpga/1988/48" and (count < 300 or "UK CDPA s.30" not in w.symbols):
            raise SystemExit(f"law-texts: the CDPA gave {count} provisions: its shape changed")


def canada(w: Writer) -> None:
    name = "ca/C-42.xml"
    info = w.info(name)
    root = ET.parse(w.src / name).getroot()
    dates = [v for k, v in root.attrib.items() if k.endswith("current-date") or k.endswith("lastAmendedDate")]
    version = f"consolidation, last amended {max(dates)}" if dates else "consolidation when retrieved"
    body = next(e for e in root.iter() if local(e.tag) == "Body")
    count = 0
    for el in body.iter():
        if local(el.tag) != "Section":
            continue
        n = next((squash("".join(c.itertext())) for c in el if local(c.tag) == "Label"), "")
        heading = next((squash("".join(c.itertext())) for c in el if local(c.tag) == "MarginalNote"), "")
        if not n:
            continue
        lines = xml_lines(el, ("Subsection", "Paragraph", "Subparagraph", "Clause", "Text", "Definition"),
                          ("MarginalNote", "HistoricalNote", "FootnoteRef"), ("Label",))
        if lines:
            lines[0] = re.sub(r"^" + re.escape(n) + r"(?=\s|$)\s*", "", lines[0])
        lines = [x for x in lines if x]
        count += 1
        numbered(w, "ca", "Canada Copyright Act", "Canada Copyright Act (R.S.C. 1985, c. C-42)", n, heading,
                 f"https://laws-lois.justice.gc.ca/eng/acts/C-42/section-{n}.html", version, info["retrieved"],
                 "Reproduction of Federal Law Order; not an official version", lines,
                 [f"Canada Copyright Act s.{n}", f"R.S.C. 1985 c. C-42 s.{n}"], instrument="Copyright Act, R.S.C. 1985, c. C-42")
    if count < 150:
        raise SystemExit(f"law-texts: Canada's Act gave {count} sections: its shape changed")


def docx_paragraphs(path: Path) -> list[tuple[str, str]]:
    """(style, text) of each paragraph."""
    ns = "{http://schemas.openxmlformats.org/wordprocessingml/2006/main}"
    with zipfile.ZipFile(path) as z:
        root = ET.fromstring(z.read("word/document.xml"))
    out = []
    for p in root.iter(ns + "p"):
        style = next((s.get(ns + "val", "") for s in p.iter(ns + "pStyle")), "")
        text = "".join((t.text or "") if t.tag == ns + "t" else " " for t in p.iter() if t.tag in (ns + "t", ns + "tab", ns + "br"))
        out.append((style, squash(text)))
    return out


def australia(w: Writer) -> None:
    names = sorted(n for n in w.manifest if n.startswith("au/") and n.endswith(".docx"))
    count = 0
    for name in names:
        info = w.info(name)
        current: tuple[str, str] | None = None
        lines: list[str] = []

        def close() -> None:
            nonlocal count, current
            if current:
                count += 1
                numbered(w, "au", "Australia Copyright Act 1968", "Australia Copyright Act 1968 (Cth)", current[0], current[1],
                         "https://www.legislation.gov.au/C1968A00063/latest/text", info["version"], info["retrieved"],
                         "Federal Register of Legislation, CC BY 4.0", lines,
                         [f"Australia Copyright Act s.{current[0]}", f"Copyright Act 1968 s.{current[0]}"], instrument="Copyright Act 1968 (Cth)")
            current = None

        for style, text in docx_paragraphs(w.src / name):
            if style.startswith(("ENote", "ENotes")):
                break  # the endnotes: the history of amendments
            if style == "ActHead5":
                close()
                m = re.match(r"(\d+[A-Z]*)\s+(.*)", text)
                if m:
                    current, lines = (m.group(1), m.group(2)), []
            elif style.startswith("ActHead"):
                close()
            elif current and text and not style.startswith(("TOC", "Header", "Footer")):
                lines.append(text)
        close()
    if count < 400:
        raise SystemExit(f"law-texts: Australia's Act gave {count} sections: its shape changed")


def ireland(w: Writer) -> None:
    name = "ie/2000-act-28.xml"
    info = w.info(name)
    raw = (w.src / name).read_text(encoding="utf-8", errors="replace")
    count = 0
    for m in re.finditer(r"(?s)<sect id=\"SEC(\w+)\">(.*?)</sect>", raw):
        inner = m.group(2)
        title = re.search(r"(?s)<title>(.*?)</title>", inner)
        number = re.search(r"<number>\s*(\w+)\s*</number>", inner)
        if not number:
            continue
        n = number.group(1)
        text = inner[number.end():]
        for entity, char in (("<emdash/>", "—"), ("<endash/>", "–"), ("<odq/>", "“"), ("<cdq/>", "”"), ("<osq/>", "‘"), ("<csq/>", "’"), ("<euro/>", "€")):
            text = text.replace(entity, char)
        count += 1
        numbered(w, "ie", "Ireland CRRA 2000", "Ireland Copyright and Related Rights Act 2000", n,
                 squash(html.unescape(re.sub(r"<[^>]+>", "", title.group(1)))).rstrip(".") if title else "",
                 f"https://www.irishstatutebook.ie/eli/2000/act/28/section/{n}/enacted/en/html",
                 "as enacted in 2000, later amendments not included", info["retrieved"], "Oireachtas (Open Data) PSI Licence, CC BY 4.0",
                 html_lines(text), [f"Ireland CRRA s.{n}", f"CRRA 2000 s.{n}"], instrument="Copyright and Related Rights Act 2000")
    if count < 300:
        raise SystemExit(f"law-texts: Ireland's Act gave {count} sections: its shape changed")


def japan(w: Writer) -> None:
    name = "jp/translation.html"
    info = w.info(name)
    raw = (w.src / name).read_text(encoding="utf-8", errors="replace")
    last = re.search(r"Last Version\s*[：:]\s*(?:<[^>]+>\s*)*([^<\n]+)", raw)
    version = f"unofficial English translation, as amended up to {squash(last.group(1))}" if last else "unofficial English translation"
    start = raw.find('class="MainProvision')
    end = raw.find('class="SupplProvision', start)
    main_part = raw[start:end if end > start else len(raw)]
    pieces = re.split(r'(?=<div class="(?:Article|Section|Chapter|Subsection) anchor)', main_part)
    count = 0
    for piece in pieces:
        if not piece.startswith('<div class="Article anchor'):
            continue
        number = re.search(r'class="ArticleTitle">\s*Article\s+([\d\-]+)', piece)
        if not number:
            continue
        n = number.group(1)
        caption = re.search(r'(?s)class="ArticleCaption">(.*?)</div>', piece)
        heading = squash(html.unescape(re.sub(r"<[^>]+>", "", caption.group(1)))).strip("()") if caption else ""
        body = re.sub(r'(?s)<div class="ArticleCaption">.*?</div>', "", piece)
        body = re.sub(r'(<span class="(?:ArticleTitle|ParagraphNum|ItemTitle|Subitem\dTitle)">[^<]*</span>)', r"\1 ", body)
        count += 1
        numbered(w, "jp", "Japan Copyright Act", "Japan Copyright Act (Act No. 48 of 1970)", n, heading,
                 "https://www.japaneselawtranslation.go.jp/en/laws/view/4207", version, info["retrieved"],
                 "Japanese Law Translation, Ministry of Justice of Japan, Public Data License 1.0", html_lines(body),
                 [f"Japan Copyright Act art.{n}", f"Japanese Copyright Act art.{n}"], mark="art.", instrument="Copyright Act, Act No. 48 of 1970")
    if count < 150:
        raise SystemExit(f"law-texts: Japan's translation gave {count} articles: its shape changed")
    japanese(w)


def japanese(w: Writer) -> None:
    """The official text, from e-Gov: the translation lags it."""
    name = "jp/ja.json"
    info = w.info(name)
    d = json.loads((w.src / name).read_text(encoding="utf-8"))
    version = f"official Japanese text in force from {d['revision_info'].get('amendment_enforcement_date', '')}"

    def text(node) -> str:
        return node if isinstance(node, str) else "".join(text(c) for c in node.get("children", []))

    def lines(node, out: list[str]) -> None:
        if isinstance(node, str):
            return
        if node["tag"] in ("Paragraph", "Item", "Subitem1", "Subitem2"):
            head = "".join(text(c) for c in node.get("children", []) if isinstance(c, dict) and c["tag"].endswith(("Num", "Title")))
            body = "".join(text(c) for c in node.get("children", []) if isinstance(c, dict) and c["tag"].endswith("Sentence"))
            out.append(f"{head} {body}".strip())
        for c in node.get("children", []):
            if not (isinstance(c, dict) and c["tag"].endswith("Sentence")):
                lines(c, out)

    def walk(node):
        if isinstance(node, str) or node["tag"] == "SupplProvision":
            return
        if node["tag"] == "Article":
            yield node
            return
        for c in node.get("children", []):
            yield from walk(c)

    count = 0
    for article in walk(d["law_full_text"]):
        n = article["attr"].get("Num", "").replace("_", "-")
        caption = next((text(c) for c in article.get("children", []) if isinstance(c, dict) and c["tag"] == "ArticleCaption"), "")
        body: list[str] = []
        lines(article, body)
        count += 1
        numbered(w, "jp", "Japan Chosakukenho", "Japan 著作権法 (Copyright Act, Japanese official text)", n, caption.strip("（）"),
                 "https://laws.e-gov.go.jp/law/345AC0000000048", version, info["retrieved"], "e-Gov Laws, Public Data License 1.0", body,
                 [f"著作権法 第{n}条"], mark="art.", instrument="著作権法 (昭和四十五年法律第四十八号)")
    if count < 150:
        raise SystemExit(f"law-texts: e-Gov's Act gave {count} articles: its shape changed")


def germany(w: Writer) -> None:
    name = "de/urhg.zip"
    info = w.info(name)
    with zipfile.ZipFile(w.src / name) as z:
        root = ET.fromstring(z.read(next(n for n in z.namelist() if n.endswith(".xml"))))
    built = root.get("builddate", "")[:8]
    version = f"German official text as published {built[:4]}-{built[4:6]}-{built[6:]}" if built else "German official text"
    count = 0
    for norm in root.iter("norm"):
        enbez = norm.findtext("metadaten/enbez") or ""
        m = re.fullmatch(r"§ (\d+[a-z]?)", enbez)
        content = norm.find("textdaten/text/Content")
        if not m or content is None:
            continue
        n = m.group(1)
        title = squash("".join(norm.find("metadaten/titel").itertext())) if norm.find("metadaten/titel") is not None else ""
        count += 1
        numbered(w, "de", "UrhG", "Germany Urheberrechtsgesetz (UrhG, German Copyright Act)", n, title,
                 f"https://www.gesetze-im-internet.de/urhg/__{n}.html", version, info["retrieved"], "official work, UrhG § 5",
                 xml_lines(content, ("P", "DT", "row"), ("FnR", "Footnote"), ("DT",)),
                 [f"UrhG § {n}", f"§ {n} UrhG"], mark="§", instrument="Urheberrechtsgesetz")
    if count < 150:
        raise SystemExit(f"law-texts: the UrhG gave {count} sections: its shape changed")


def spain(w: Writer) -> None:
    name = "es/lpi.xml"
    info = w.info(name)
    root = ET.parse(w.src / name).getroot()
    count = 0
    for block in root.iter("bloque"):
        if block.get("tipo") != "precepto":
            continue
        m = re.match(r"Artículo\s+(\d+(?:\s+(?:bis|ter|quater))?)", block.get("titulo", ""))
        versions = block.findall("version")
        if not m or not versions:
            continue
        n = m.group(1)
        latest = max(versions, key=lambda v: v.get("fecha_vigencia") or v.get("fecha_publicacion") or "")
        since = latest.get("fecha_vigencia") or latest.get("fecha_publicacion") or ""
        paras = [squash("".join(p.itertext())) for p in latest.findall("p")]
        heading = ""
        if paras and paras[0].startswith("Artículo"):
            heading = paras.pop(0).split(".", 1)[-1].strip().rstrip(".")
        count += 1
        numbered(w, "es", "TRLPI", "Spain Ley de Propiedad Intelectual (RDL 1/1996, Copyright Act)", n, heading,
                 f"https://www.boe.es/buscar/act.php?id=BOE-A-1996-8930#a{n.replace(' ', '')}",
                 f"consolidated Spanish text, in force since {since[:4]}-{since[4:6]}-{since[6:]}", info["retrieved"],
                 "Agencia Estatal Boletín Oficial del Estado, reuse authorised", [x for x in paras if x],
                 [f"TRLPI art.{n}", f"LPI art.{n}"], mark="art.", instrument="Real Decreto Legislativo 1/1996")
    if count < 150:
        raise SystemExit(f"law-texts: Spain's Act gave {count} articles: its shape changed")


def switzerland(w: Writer) -> None:
    name = "ch/urg.xml"
    info = w.info(name)
    root = ET.parse(w.src / name).getroot()
    count = 0
    for el in root.iter():
        m = re.fullmatch(r"art_([0-9a-z_]+)", el.get("eId", ""))
        if local(el.tag) != "article" or not m:
            continue
        n = m.group(1).replace("_", "")
        heading = next((squash("".join(c.itertext())) for c in el if local(c.tag) == "heading"), "")
        lines = xml_lines(el, ("paragraph", "item", "p"), ("authorialNote", "heading"), ("num",))
        lines = [x for x in lines if not re.match(r"Art\.\s*\d+\w?$", x)]
        if lines:
            lines[0] = re.sub(r"^Art\.\s*\d+\s?[a-z]*\s+", "", lines[0])
        count += 1
        numbered(w, "ch", "Switzerland CopA", "Switzerland Copyright Act (CopA, SR 231.1)", n, heading,
                 f"https://www.fedlex.admin.ch/eli/cc/1993/1798_1798_1798/en#art_{m.group(1)}",
                 f"English translation (no legal force) of the text applicable from {info['version']}", info["retrieved"],
                 "Fedlex; official texts are not protected, CopA art. 5", lines,
                 [f"CopA art.{n}", f"URG art.{n}"], mark="art.", instrument="Copyright Act, SR 231.1")
    if count < 80:
        raise SystemExit(f"law-texts: Switzerland's Act gave {count} articles: its shape changed")


# ---- Licences ----

def licences(w: Writer) -> None:
    info = w.info("licences/spdx-licenses.json")
    listed = json.loads((w.src / "licences/spdx-licenses.json").read_text(encoding="utf-8"))
    count = 0
    for x in sorted(listed["licenses"], key=lambda x: x["licenseId"]):
        ident = x["licenseId"]
        file = w.src / "licences/spdx/text" / f"{ident}.txt"
        if x.get("isDeprecatedLicenseId") or not file.is_file():
            continue
        approved = ("OSI approved" if x.get("isOsiApproved") else "not OSI approved") + (", FSF libre" if x.get("isFsfLibre") else "")
        count += 1
        w.page("licences/spdx", ident, f"Licence {ident} — {x['name']} (SPDX)", f"https://spdx.org/licenses/{ident}.html",
               f"SPDX License List {listed.get('licenseListVersion', '')}", info["retrieved"], "SPDX list CC0; the text its author's",
               f"SPDX identifier: {ident}. {approved}.\n\n" + file.read_text(encoding="utf-8", errors="replace"),
               [sym(ident, "licence", "SPDX", x["name"])], instrument=ident)
    if count < 500:
        raise SystemExit(f"law-texts: SPDX gave {count} licences: its shape changed")
    for c in S.CC_LICENCES + ["zero/1.0"]:
        name = "licences/cc0.txt" if c == "zero/1.0" else f"licences/cc-{c.replace('/', '-')}.txt"
        info = w.info(name)
        label = "CC0 1.0" if c == "zero/1.0" else f"CC {c.split('/')[0].upper()} {c.split('/')[1]}"
        w.page("licences/cc", label, f"Creative Commons {label} — legal code", f"https://creativecommons.org/{'publicdomain' if c == 'zero/1.0' else 'licenses'}/{c}/legalcode",
               label, info["retrieved"], "Creative Commons legal code, CC0", (w.src / name).read_text(encoding="utf-8", errors="replace"),
               [sym(f"{label} legal code", "licence", "Creative Commons", label)], instrument=label)
    info = w.info("licences/cc-faq.html")
    raw = (w.src / "licences/cc-faq.html").read_text(encoding="utf-8", errors="replace")
    questions = re.split(r"(?=<h3 id=)", raw)
    for q in questions[1:]:
        m = re.match(r'(?s)<h3 id="([^"]+)"[^>]*>(.*?)</h3>(.*)', q)
        if not m:
            continue
        title = squash(html.unescape(re.sub(r"<[^>]+>", "", m.group(2))))
        body = re.split(r"(?i)<h2\b|<footer\b|</main>|</article>", m.group(3))[0]
        w.page("licences/cc-faq", m.group(1), f"Creative Commons FAQ — {title}", f"https://creativecommons.org/faq/#{m.group(1)}",
               "FAQ when retrieved", info["retrieved"], "Creative Commons, CC BY 4.0", paragraphs(html_lines(body)), instrument="CC FAQ")


# ---- International summaries (written here) and what the pack holds ----

SUMMARIES = [
    ("Berne Convention", "Berne Convention for the Protection of Literary and Artistic Works (1886, Paris Act 1971)",
     "https://www.wipo.int/en/web/treaties/ip/berne/", [
         ("art.2", "Protected works", "Protects literary and artistic works in every form of expression. Article 2(4) leaves each country to decide the protection of official legislative, administrative and legal texts."),
         ("art.5", "National treatment and no formalities", "Authors enjoy in each country of the Union the rights it gives its own nationals, and the minimum rights of the Convention. Enjoyment and exercise of the rights may not depend on any formality, and are independent of protection in the country of origin."),
         ("art.6bis", "Moral rights", "Independently of the economic rights, the author may claim authorship and object to distortion or other derogatory treatment of the work that would prejudice the author's honour or reputation."),
         ("art.7", "Term of protection", "The general minimum term is the author's life and fifty years after death. Shorter minimums apply to some categories (for photographs and applied art, at least twenty-five years from making). Countries may give longer terms."),
         ("art.9", "Reproduction and the three-step test", "Authors have the exclusive right of reproduction. Article 9(2) lets national law permit reproduction subject to three conditions, the 'three-step test': (1) only in certain special cases, (2) the reproduction must not conflict with a normal exploitation of the work, and (3) it must not unreasonably prejudice the legitimate interests of the author. The same test is stated for all exclusive rights in TRIPS art. 13, WCT art. 10, WPPT art. 16(2) and EU InfoSoc art. 5(5)."),
         ("art.10", "Quotations and teaching", "Quotation from a work already lawfully made available is permitted if compatible with fair practice and to the extent justified by the purpose; the source and author's name are to be mentioned. National law may permit illustration for teaching."),
     ]),
    ("Rome Convention", "Rome Convention for the Protection of Performers, Producers of Phonograms and Broadcasting Organisations (1961)",
     "https://www.wipo.int/en/web/treaties/ip/rome/", [
         ("overview", "Related rights", "Gives minimum protection to performers, phonogram producers and broadcasting organisations on the basis of national treatment. The minimum term is twenty years from the end of the year of fixation, performance or broadcast. National law may allow exceptions such as private use, short excerpts for reporting current events, and teaching or research."),
     ]),
    ("Beijing Treaty", "Beijing Treaty on Audiovisual Performances (2012)", "https://www.wipo.int/en/web/treaties/ip/beijing/", [
        ("overview", "Performers in audiovisual works", "Gives performers moral rights and economic rights (fixation, reproduction, distribution, rental, making available, broadcasting and communication to the public) in their audiovisual performances. It lets national law provide that these rights pass to the producer once the performer consents to fixation. The term is at least fifty years from fixation."),
    ]),
    ("Universal Copyright Convention", "Universal Copyright Convention (Geneva 1952, revised at Paris 1971)",
     "https://www.wipo.int/wipolex/en/treaties/details/205", [
         ("overview", "A lower-formality alternative to Berne", "Administered by UNESCO. National treatment among contracting states. A state requiring formalities treats them as met for foreign works whose copies bear the symbol ©, the owner's name and the year of first publication. The general minimum term is the author's life and twenty-five years. Between Berne countries, the Berne Convention prevails."),
     ]),
]


def summaries(w: Writer) -> None:
    today = max(x["retrieved"] for x in w.manifest.values())
    for short, long, url, parts in SUMMARIES:
        for ref, heading, text in parts:
            mark = "" if ref == "overview" else f" {ref.replace('art.', 'art. ')}"
            w.page("intl/summaries", f"{short} {ref}", f"{short}{mark} — {heading} (summary, not the treaty's text)", url,
                   "summary written for this pack", today, "written for this pack; the official text is at the link",
                   f"Summary of the {long}. It is not the treaty's text; read that at {url}.\n\n{text}",
                   [sym(short if ref == "overview" else f"{short.split()[0]} {ref}", "summary", short, heading)], instrument=long,
                   provision="" if ref == "overview" else ref)
    w.page("intl/summaries", "coverage", "Which countries' copyright laws this pack holds, and where to find the others",
           "https://www.wipo.int/wipolex/en/main/legislation", "as built", today, "written for this pack",
           "This pack holds copyright law of the United States, the European Union, the United Kingdom, Canada, Australia, Ireland (as enacted), "
           "Japan, Germany (in German), Spain (in Spanish) and Switzerland, international treaties, and which treaties each country is party to.\n\n"
           "For any other country, WIPO Lex (https://www.wipo.int/wipolex/en/main/legislation) lists its intellectual property laws; its terms do "
           "not allow them to be copied into this pack.",
           [sym("copyright laws by country", "list", "law", "Which countries' laws are here and where the others are")])


STEPS = (summaries, treaties, membership, eu, cjeu, us_code, us_cfr, us_compendium, us_circulars, us_cases, uk, canada, australia, ireland,
         japan, germany, spain, switzerland, licences)


def write(src: Path, out: Path) -> dict:
    if out.exists() and any(out.iterdir()):
        raise SystemExit(f"law-texts: {out} is not empty")
    out.mkdir(parents=True, exist_ok=True)
    w = Writer(src, out)
    for step in STEPS:
        before = len(w.docs)
        step(w)
        say(f"  {step.__name__}: {len(w.docs) - before} pages")
    index = w.finish()
    say(f"{len(index['docs'])} pages in {out}")
    return index


def main() -> None:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("--fetch", type=Path, help="fetch the sources into DIR")
    p.add_argument("--only", help="with --fetch: these groups, comma separated (" + ",".join(GROUPS) + ")")
    p.add_argument("--from", dest="src", type=Path, help="the folder --fetch wrote")
    p.add_argument("--out", type=Path, help="the work directory to write")
    a = p.parse_args()
    if a.fetch:
        fetch(a.fetch, a.only.split(",") if a.only else None)
    elif a.src and a.out:
        write(a.src, a.out)
    else:
        p.error("--fetch DIR, or --from DIR --out OUT")


if __name__ == "__main__":
    main()
