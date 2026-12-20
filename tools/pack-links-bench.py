#!/usr/bin/env python3
# SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-Farzan-Commercial
# Copyright (C) 2026 Binchitects
"""Does a pack's link table (doc_links) find the pages plain search leaves out? Retrieval only: no answering model.

    python3 tools/pack-links-bench.py PACK.kpack --set grc|security [--questions N] [--seed S] [--json OUT]
    python3 tools/pack-links-bench.py PACK.kpack --set grc --embed-url http://localhost:8081   # questions as text

Each question is made from the pack's own pages, so the expected pages are the ones the upstream project publishes:

  grc       seed = a NIST SP 800-53 base control; expected = the controls its own "Related controls" line names.
  security  seed = a CWE page;                    expected = the CAPEC patterns its own text names.

Arms (all rank pages, never chunks; the rule that supplied context must ADD, not displace, is why arm B only appends):

  A  plain search: the pack's nearest chunks by the binary vectors (Hamming, the coarse pass docs_search starts with),
     the first K distinct pages. Without --embed-url the query vector is the seed page's own first chunk (no embedder
     needed; an upper bound for "a question that is about this page"). With --embed-url it is the embedded question.
  B  A, then the pages that LINK TO the seed (doc_links, linked_from), strongest first, up to L more.
  C  A, then the pages the seed links to AND those that link to it (links_to + linked_from), up to L more.

Held-out rule: expected pages come from the seed's OWN text, and the table is built from every page's text, so the
seed's own outgoing links (arm C's links_to) read the same words the expected list was cut from. They are reported,
labelled "circular", and not to be quoted; arm B's linked_from is the held-out measure (the seed's text is not the
source of what other pages say about it).

Reports page recall of the expected set, the pages returned, and how often a link page was already in A (so it adds
nothing). Needs Python 3.14 (compression.zstd); no pip packages.
"""
import argparse, collections, json, random, re, sqlite3, statistics, struct, sys, urllib.request
from compression import zstd


def open_pack(path):
    return sqlite3.connect(f"file:{path}?mode=ro", uri=True)


def load_bin(c):
    """chunk id -> 768-bit int (the pack's vec_bin, sign bits, LSB first inside each byte)."""
    vec = {}
    for ch, size, valid, rowids in c.execute("select chunk_id, size, validity, rowids from vec_bin_chunks"):
        blob = c.execute("select vectors from vec_bin_vector_chunks00 where rowid=?", (ch,)).fetchone()[0]
        rid = struct.unpack("<%dq" % size, rowids)
        for off in range(size):
            if valid[off // 8] >> (off % 8) & 1:
                vec[rid[off]] = int.from_bytes(blob[off * 96:(off + 1) * 96], "little")
    return vec


def embed_bits(url, text):
    req = urllib.request.Request(url.rstrip("/") + "/v1/embeddings", json.dumps({"input": text, "model": "nomic-embed-text"}).encode(),
                                 {"Content-Type": "application/json"})
    v = json.load(urllib.request.urlopen(req, timeout=60))["data"][0]["embedding"]
    out = 0
    for i, x in enumerate(v):
        if x > 0:
            out |= 1 << (i & 7) << (8 * (i >> 3))
    return out


def seeds_grc(docs, path2id):
    out = {}
    for i, (p, t) in docs.items():
        if not p.startswith("nist80053/") or re.search(r"-\d+\.\d+\.md$", p):
            continue
        m = re.search(r"(?im)^.*related controls?:?\**\s*(.+)$", t)
        if not m:
            continue
        ids = dict.fromkeys(re.findall(r"\b([A-Z]{2}-\d+)(?!\.)\b", m.group(1)))
        gt = {path2id.get("nist80053/%s/%s.md" % (x.split("-")[0].lower(), x.lower())) for x in ids}
        gt.discard(None); gt.discard(i)
        if gt:
            out[i] = gt
    return out


def seeds_security(docs, path2id):
    capec = {}
    for p, i in path2id.items():
        m = re.match(r"capec/CAPEC-(\d+)\.md$", p, re.I)
        if m:
            capec[m.group(1)] = i
    out = {}
    for i, (p, t) in docs.items():
        if not re.match(r"cwe/(?:[^/]+/)?CWE-\d+\.md$", p, re.I):
            continue
        gt = {capec[n] for n in re.findall(r"CAPEC-(\d+)", t) if n in capec}
        if gt:
            out[i] = gt
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("pack"); ap.add_argument("--set", required=True, choices=["grc", "security"])
    ap.add_argument("--questions", type=int, default=60); ap.add_argument("--seed", type=int, default=20261218)
    ap.add_argument("--k", type=int, default=10, help="pages arm A returns"); ap.add_argument("--links", type=int, default=10, help="link pages arms B and C add")
    ap.add_argument("--embed-url"); ap.add_argument("--json")
    a = ap.parse_args()
    c = open_pack(a.pack)
    if not c.execute("select 1 from sqlite_master where name='doc_links'").fetchone():
        sys.exit("this pack has no doc_links: run `core-intel pack links PACK --out NEW` first")
    docs = {i: (p, zstd.decompress(b).decode()) for i, p, b in c.execute("select id, path, content from docs")}
    titles = {i: t for i, t in c.execute("select id, title from docs")}
    path2id = {p: i for i, (p, _) in docs.items()}
    chdoc = {i: d for i, d in c.execute("select id, doc_id from chunks")}
    first = {}
    for ch, d in sorted(chdoc.items()):
        first.setdefault(d, ch)
    seeds = (seeds_grc if a.set == "grc" else seeds_security)(docs, path2id)
    rnd = random.Random(a.seed)
    chosen = rnd.sample(sorted(seeds), min(a.questions, len(seeds)))
    vec = load_bin(c)
    ids = sorted(vec)
    res = collections.defaultdict(list)
    for d in chosen:
        gt = seeds[d]
        q = embed_bits(a.embed_url, "Which pages are related to: " + titles[d]) if a.embed_url else vec[first[d]]
        near = sorted((bin(q ^ vec[i]).count("1"), i) for i in ids)
        A = []
        for _, i in near:
            p = chdoc[i]
            if p != d and p not in A:
                A.append(p)
            if len(A) == a.k:
                break
        frm = [r[0] for r in c.execute("select src from doc_links where dst=? order by kind='link' desc, n desc limit ?", (d, a.links * 3))]
        to = [r[0] for r in c.execute("select dst from doc_links where src=? order by kind='link' desc, n desc limit ?", (d, a.links * 3))]

        def extend(base, more):
            out = list(base)
            added = 0
            for x in more:
                if x not in out and x != d and added < a.links:
                    out.append(x); added += 1
            return out

        B = extend(A, frm)
        C = extend(A, [x for pair in zip(frm + [None] * 99, to + [None] * 99) for x in pair if x is not None])
        for name, pages in (("A plain", A), ("B +linked_from (held out)", B), ("C +both (circular)", C)):
            res[name + " recall"].append(len(gt & set(pages)) / len(gt))
            res[name + " pages"].append(len(pages))
        res["B pages added that A already had"].append(len(set(frm[:a.links]) & set(A)))
    print(f"{a.set}: {len(chosen)} seeds of {len(seeds)}, pack {a.pack}, arm A = {'embedded question' if a.embed_url else 'seed page vector'}, K={a.k}, L={a.links}")
    for k, v in res.items():
        print(f"  {k:45s} {statistics.mean(v):.3f}")
    if a.json:
        json.dump({"set": a.set, "seeds": len(chosen), "means": {k: statistics.mean(v) for k, v in res.items()}}, open(a.json, "w"), indent=1)


if __name__ == "__main__":
    main()
