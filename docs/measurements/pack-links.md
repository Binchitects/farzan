# Links between pages (v8.11)

`doc_links` and `docs_related`, design in [graphrag-brightkb-review.md](../design/graphrag-brightkb-review.md).
Measured 2026-12-18 on copies of the installed `grc-1.0` and `security-2026.12.17` packs with `core-intel pack links`;
retrieval only, no answering model, nothing downloaded.

## Cost

| pack | pages | links | linked pages | added size | time |
|---|---|---|---|---|---|
| grc (10 MB) | 1,437 | 3,651 | 865 | +123 KB (1.2%) | 0.4 s |
| security (50 MB) | 2,676 | 8,664 (1,954 `link`, 6,710 `ref`) | 2,531 | +299 KB (0.6%) | 1.2 s |
| iso (500 MB) | 84,151 | 86,542 | 71,313 | +3.2 MB (0.6%) | 7.9 s |
| web (487 MB) | | 85,635 | 22,152 | +2.1 MB (0.4%) | 7.2 s |
| advisories (461 MB) | | 4,196 | 4,211 | +152 KB | 4.7 s |

Debug build, on copies. win32 (the largest, 530 k chunks) is not installed here and is not measured.

## Does it find pages plain search leaves out?

`tools/pack-links-bench.py`. A question is a seed page; the expected pages are the ones its own text names (grc: the
controls its "Related controls" line lists; security: the CAPEC patterns a CWE page names). Arm A is plain search (the
pack's nearest chunks by the binary vectors, 10 pages, query vector = the seed's own first chunk, the best a question
about that page can be); arm B appends up to 10 pages that **link to** the seed. The seed's own outgoing links are
read from the same words the expected list is cut from, so they are circular and not counted; `linked_from` is the
held-out measure.

| set | seeds | A plain (10 pages) | B + linked_from (about 16-20 pages) |
|---|---|---|---|
| grc, NIST 800-53 related controls | 60 of 287 | **0.20** | **0.63** |
| security, CWE to CAPEC | 60 of 335 | **0.02** | **0.86** |

Arm C (also the seed's own links) scored 0.86 on grc and 0.80 on security; the seed's own links are the circular part.
The security figure is high for a reason to keep in mind: CAPEC's "related weaknesses" mirror CWE's "related attack
patterns", so the pages that link to a weakness carry the same curated relation from the other side.

## With the question embedded (2026-12-20)

The same seeds, arm A's query now the embedded text "Which pages are related to: TITLE" (the stack's
nomic-embed-text, `--embed-url`). Arm B still needs the seed page to be known, as `docs_lookup` of the name gives it.

| set | A plain | B + linked_from |
|---|---|---|
| grc | **0.11** | **0.59** |
| security | **0.04** | **0.86** |

## What this does not show

- It does not show that an answer improves. The model arms (answer with plain search, with links, fixed vs broken on the
  packs' check questions) need the chat model's key and are not run.
- The embedded question is one template, not people's phrasing.
- Two packs that cite themselves. A pack of loose prose (qa, forensics) may link little: its links are the Markdown links
  its pages make.
