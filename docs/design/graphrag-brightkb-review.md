# Review: GraphRAG Zero and BrightKB, for richer packs and bases

Written 2026-12-18 for v8.11. Reading only: the sources below, the installed packs (opened read-only) and the pack code.
Nothing was downloaded, installed or embedded; no model was run (the GPU was full and the embedder was down).

## 1. What the two names are

| Name | What it is | Source |
|---|---|---|
| **GraphRAG Zero** | A Microsoft Research retrieval technique, "lightweight GraphRAG": a graph built from the geometry of text embeddings, **no LLM calls at index time**, and none at query time before the answer is written. Offered in Foundry IQ (Azure AI Search) and GitHub Next's Repo Mind Light. | [MSR story](https://www.microsoft.com/en-us/research/story/the-evolution-of-graphrag-advancing-systems-and-evaluation-together/), [summary](https://nowucca.com/research/graphrag-zero/), [Repo Mind Light](https://githubnext.com/projects/repo-mind-light/) |
| **BrightKB** | **Not Microsoft's and not a method.** A free local program plus downloadable knowledge modules (`.ikm`, about 1 GB each: food and nutrition, alternative medicine) by Mike Adams (BrightLearn.ai). A fact graph extracted ahead of time, "no language model at runtime", a browser UI and a local HTTP port. | [brightkb.com](https://brightkb.com/) |

Ambiguity, stated plainly: "BrightKB" does not appear in Microsoft's or any research source. The closest candidates, if
something else was meant: the **BRIGHT benchmark** ([arXiv 2407.12883](https://arxiv.org/abs/2407.12883), ICLR 2025;
1,384 reasoning-intensive retrieval queries, best retriever about 18 nDCG@10), **LazyGraphRAG**
([MSR](https://www.microsoft.com/en-us/research/blog/lazygraphrag/)) and the original open
[microsoft/graphrag](https://github.com/microsoft/graphrag) (MIT). This review covers GraphRAG Zero and the BrightKB
product, and uses LazyGraphRAG and the original GraphRAG as the reference points. **Please confirm that BrightKB is the
product at brightkb.com.**

## 2. What each does

### GraphRAG Zero
- **Index:** no LLM. Chunks are embedded, a graph is derived from embedding similarity, and clusters of it are what a
  query reaches. No entity or relationship descriptions are written, so nothing a person can read as "a graph"
  (the nowucca summary says so too). Repo Mind Light runs it "without cluster summarization".
- **Query:** embed the question, pick the most relevant clusters and chunks inside a budget (50 chunks in the study),
  hand them to the model. Context preparation 0.93 s average. Optional "reasoning extensions" add model calls for broader
  coverage.
- **Numbers (Microsoft's own, 200 synthetic questions, half multi-hop, half global, podcasts and news):** global
  assertion coverage 53.4% (vector RAG) to 57.4%. Higher cluster recall and topical fidelity, **lower chunk precision**.
  Microsoft says these are not measurements of the hosted service. No independent evaluation, no comparison with
  LazyGraphRAG, no dollar or token cost, no mention of local models.
- **Licence:** the implementation is **proprietary** (Repo Mind Light's page); only a Docker image is public, its
  source is private. Nothing to adopt as code. The idea (embedding kNN graph, clusters) is plain and re-implementable.
- **Reference points:** original GraphRAG (MIT) has an LLM extract entities, relations and community reports at index
  time: the expensive way, strong on global questions. LazyGraphRAG: indexing cost equal to vector RAG and 0.1% of full
  GraphRAG, query-time LLM work; Microsoft's posts disagree on whether it is released or internal.

### BrightKB
- A fact lookup product. Modules are prebuilt by the vendor ("three years of cleaning and mining", extraction method
  not stated, whether an LLM was used not stated). Each fact is said to carry its source. No fact counts, schema,
  retrieval method, accuracy figures or independent review on the page.
- Licence: "open source" is claimed, **no licence named, no repository linked**. Size claims conflict (130-200 MB per
  module against 1.0-1.3 GB downloads). Health content with no stated medical review.
- Offline and CPU only, which fits us. But it is a product to run, not code or data we can fold into packs, and the
  data's terms are unknown.

## 3. Mapping to Core Intel

Packs today: `docs`, `chunks` (heading trail), `api_symbols`, FTS5, 96-byte binary + 768-byte int8 vectors; searched
by `docs_lookup` / `docs_find` / `docs_search` / `docs_get`. All plain searches return fragments; "what are all the X
across the corpus" questions are answered by none of them.

| Idea | Build time (weekly build) | Query time | Pack size | Fit |
|---|---|---|---|---|
| **Link table from the pages' own references** (control ids, CWE/CAPEC ids, RFC numbers, cross-refs, symbols named in other pages): `doc_links(from, to, kind)` | regex/parse pass in each pack's fetcher; seconds; no model | new `docs_related(path)`; `docs_get` can show "linked from" | about 0.5-3% | **high** |
| **Embedding kNN graph + clusters (the GraphRAG Zero idea)** from the vectors a pack already holds | kNN over 96-byte vectors, label propagation; needs C/Rust (below) | cluster expansion for broad questions | `chunk_edges` K=8: about 8 B/edge, grc 340 KB of 10 MB | medium |
| **Cluster titles/summaries by a local LLM** (original GraphRAG's community reports) | one LLM call per cluster, only for changed clusters | `docs_overview(topic)` for sensemaking | small | medium-low, last |
| Entity/relation extraction by LLM per chunk (original GraphRAG) | LLM call per chunk: 1.04 M chunks over the estate; at a few seconds each on one GPU, weeks | graph queries | large | **skip** |
| BrightKB modules | not buildable, not ours | separate service | 1 GB each | **skip** (see risks) |

Scopes: a pack is one source inside a scope (kind "Pack", no narrowing). Pack content is public and has no
per-user filtering, so link and cluster tables need no access logic. Edges must stay **inside a pack** (and inside a
facet where facets exist), never across packs, so a scope that lacks pack B can never see a link into B. Private
repositories and wikis are different: a graph over them must follow the ACL rules of
[core-intel-graph.md](core-intel-graph.md) and is out of scope for the first step.

Symbol graph: the code symbol graph is exact, from parsers, inside repositories. The pack link table is the same kind
of thing for prose (exact, cited, from the source's own references), and should share the "evidence + how sure"
vocabulary (strong/likely/weak). Embedding-derived edges are "weak" by that vocabulary and must be labelled so.

Weekly build: link extraction adds seconds; kNN adds minutes per large pack once implemented in compiled code (below);
the embedding cache already removes the embedding cost. Incremental rebuilds keep working if edges are recomputed only
for documents whose `content_sha` changed and their neighbours; kNN edges of unchanged chunks may drift, so recompute
clusters on every build and keep the table small.

## 4. Measured here

Read-only, on the installed `grc-1.0.kpack` (1,437 pages, 5,346 chunks, 10.4 MB), stdlib Python, no model, scripts in
the session scratchpad (`exp1.py`, `exp2.py`).

**A. Embedding graph from the vectors already in the pack** (Hamming kNN, K=8, then label propagation):

| | |
|---|---|
| kNN over 5,346 chunks, pure Python | 5.2 s (5.5 M pairs/s) |
| edges | 42,768; 18% inside the same page, **94% inside the same framework** |
| clusters | 266 (largest 155 chunks), 1 singleton, **framework purity 95%** |

The graph is real and cheap here. **Pure Python does not scale**: n² pairs at 1 M chunks is about two days. The estate is
1.04 M chunks over 9 packs (the largest 530 k); brute force in compiled code (popcount over 96 B, about 1 G pairs/s per
core) is about 5 minutes for 100 k, about 2.5 hours for the 530 k pack on one core, minutes on many cores or a GPU;
or search within facet blocks. This must be measured before it is promised.

**B. Does it find what plain search cannot?** Ground truth: the 287 NIST 800-53 base controls whose page lists "Related
controls" (mean 9.0). Seed: a control's own page; 60 sampled. Recall of the listed related controls:

| method | recall | pages returned |
|---|---|---|
| vector nearest neighbours, top 10 pages | **0.18** | 10 |
| embedding kNN graph, 2 hops | 0.25 | 26 |
| **pages that name the control id (reverse mention)** | **0.67** | 17 |

Reading: for a corpus that cites itself (standards, CWE/CAPEC, RFCs, API references), **the exact link table beats the
embedding graph by 2.7x at fewer pages**, and both beat plain search. Caveat, and it is a big one: this ground truth is
the pages' own text, so reverse mention partly reads the same lists backwards; the figure shows the links exist and are
cheap to get, not that answers improve. The embedding graph's 0.25 is its value on a corpus where the vectors are all
there is.

**C. Not measured** (needs a model or the embedder, and the GPU was full): query embedding, whether cluster expansion
helps an answering model, global/sensemaking answer quality, any LLM-built summary. Proposed below.

## 5. Proposed benchmark (needs a yes to run the model parts)

Packs: `grc` (self-citing, small), `security` (CWE/CAPEC, 45 MB), `qa` or `forensics` (loose prose, tool docs). Questions:
the packs' existing check questions (the 120-question generated set and the 10-task-family set of
[pack-measurements.md](../measurements/pack-measurements.md)) as the **do-no-harm control**, plus 30 new
global questions per pack written from the pack's structure (for example "which controls across families
protect audit records", "which weaknesses lead to injection and what mitigations repeat"), with the expected pages
listed so scoring is by assertion coverage, not by a judge model.

Arms: A current `docs_search`; B + link table (`docs_related`); C + kNN-cluster expansion; D + local-LLM cluster
titles (original-GraphRAG style, small). Model: the local model already used in those measurements, no cloud calls.
Metrics: page recall and assertion coverage on the global set; no change in top-1/top-3 and no broken answers on the
control set; extra tokens in the prompt; latency; build time and pack size. Rule from the measurements above:
supplied context must **add, not displace**: arms are judged by "fixed vs broken", never by raw score alone.
Cost to run: arms A-C need only the embedder (minutes); D needs one LLM call per cluster (grc 266, security
a few thousand: under an hour on the local model). Any pip install (numpy), compiled kNN tool or large index run: asked first.

## 6. Recommendation

| Item | Decision | Why |
|---|---|---|
| GraphRAG Zero as a product or code | **Skip** | proprietary, Azure-oriented, own numbers only |
| GraphRAG Zero's *idea* (embedding kNN graph, clusters, no LLM at index) | **Adapt, second** | fits the airgapped, local-only rule; modest measured gain; build in compiled code |
| Exact link tables from each pack's own references | **Adopt, first** | cheapest, exact, citable, 0.67 vs 0.18 recall on the test above |
| LLM cluster summaries (original GraphRAG style) | **Adapt, last and only if B/C show the gap** | cost per cluster is small, value unproven |
| Per-chunk LLM entity extraction | **Skip** | 1 M chunks; weeks of GPU for packs that already have symbols |
| BrightKB | **Skip** | a product, unknown licence, unverified quality; not a method for our packs; health content without review. Keep only as a reference for the "every fact cites its source" idea, which our packs already do |

## 7. Cost table

| Approach | Index LLM calls | Indexing cost | Query cost | Local model | Offline |
|---|---|---|---|---|---|
| Today | 0 | embeddings only (about 55 chunks/s) | one embed + 88-460 ms search | yes | yes |
| Link table | 0 | seconds per pack | one indexed read | yes | yes |
| kNN graph + clusters | 0 | minutes with compiled code (to measure) | cluster lookup, ms | yes | yes |
| Cluster summaries | one per cluster (thousands) | under an hour per pack on a local model (estimate) | read a summary | yes | yes |
| Original GraphRAG | one or more per chunk (about 1 M) | weeks on one GPU (estimate) | LLM map-reduce, slow | yes, heavy | yes |
| LazyGraphRAG | 0 | like vector RAG | LLM work per query (Microsoft: far cheaper than GraphRAG global) | not stated | n/a, not released as code |
| GraphRAG Zero | 0 | not published | 0.93 s context prep | not stated | proprietary |
| BrightKB | not stated | vendor built | local lookup | no model | yes |

Estimates marked are not measured here.

## 8. Risks

- Embedding clusters are dominated by topic, so on mixed packs (`web`, `dotnet`) they follow the pack's own
  structure and add little; on prose packs they may merge unlike things. Benchmark before shipping.
- Extra context can displace what the model already knows (measured repeatedly: 3 broken answers, out-of-domain
  1 of 20). New tools must stay out of the default path until "fixed vs broken" is clean; `docs_related` is pulled by the
  model or by the harness for graph-shaped questions only.
- Models do not call tools they are only offered (8 of 20): link data helps most when injected for sensemaking questions.
- A graph can pull across scopes if edges cross packs; keep them inside a pack.
- Pack size and weekly time grow; the 80%-of-pages guard and held files stay as they are.
- Incremental rebuild skips unchanged documents, so a changed link extractor needs a full rebuild (same trap as
  the signature fixes).
- BrightKB: unknown licence, health claims without review; do not ship or recommend it inside the product.
- Microsoft's evidence is its own, synthetic and not independently reproduced.

## 9. Work list for 8.11 (nothing started)

1. Benchmark harness: the global question sets (30 per pack for grc, security, one prose pack), scored by assertion
   coverage, with the existing check questions as the control. Needs a yes for the model runs.
2. `doc_links` table in the pack schema (additive, schema version bump with upgrade test; no backward compatibility
   needed): extractors for grc, security (CWE/CAPEC/ATT&CK ids), commoncriteria, iso (replaces/amendments), law
   (citations), forensics, RFC mentions.
3. `docs_related(path|symbol, depth)` and "linked from" in `docs_get`, with how-sure labels; tool description with the
   measured when-to-use, not a default.
4. Compiled kNN/cluster step in the weekly build (Rust or C#, a decision: not Python), `chunk_edges` and `clusters`
   tables, facet-bounded; measure time on the 530 k pack.
5. `docs_overview(topic)` returning clusters with representative titles (no LLM yet).
6. Optional: local-LLM cluster titles/summaries for changed clusters, only if item 1's arm D shows a gain.
7. Docs, What's new tour, changelog, tests (link extractors per pack, scope isolation, upgrade of an old pack).

Left out of 8.11: private-source graphs (belongs to core-intel-graph.md), BrightKB, any cloud service.
