# Company knowledge retrieval: measured (8.13, 2026-12-23)

Measured first, then changed. `evals/run_knowledge_retrieval.sh` indexes `docs/` (86 files, 2,952 passages; not
`measurements/`, not `plan.md`) with the real chunker, the stack's embedder (nomic-embed-text f16, on a GPU container of
its own) and the real `KnowledgeStore` on pgvector 0.8.7 / Postgres 16, then asks 740 questions of each way.
`evals/make_knowledge_questions.py` makes them from the files themselves: **sentence** (a section's first sentence, names
taken out; 343) and **heading** (its heading as a question; 397). The answer is the section the question was cut from.
Split by hash: dev 451 (to choose on), test 289. Scored on what the tool returns (`KnowledgeSearch.Best`: at most two
passages per document, 12 in all): section recall at 3, 6 and 12, mean reciprocal rank (MRR), document recall at 6.

## Results (test split, n=289)

| Way | section@3 | section@6 | section@12 | MRR | doc@6 | median |
|---|---|---|---|---|---|---|
| vector (the baseline, until 8.13) | 0.851 | 0.893 | 0.917 | 0.785 | 0.934 | 74 ms |
| words only (BM25 over Postgres full-text) | 0.931 | 0.952 | 0.965 | 0.890 | 0.976 | 74 ms |
| **hybrid (fused by rank, words weight 1): the default** | 0.924 | 0.965 | 0.969 | 0.857 | 0.979 | 194 ms |
| hybrid, words weight 2 | 0.934 | 0.965 | 0.969 | 0.869 | 0.979 | 161 ms |
| hybrid + reranker (bge-reranker-v2-m3 Q8_0, top 20) | 0.958 | 0.983 | 0.983 | 0.906 | 0.993 | 903 ms |
| vector + reranker | 0.920 | 0.934 | 0.938 | 0.878 | 0.955 | 836 ms |

Dev agrees (hybrid section@6 0.951 against vector 0.867; hybrid + reranker 0.969). The first words arm, Postgres's
`ts_rank_cd`, scored 0.59 at 6 on dev: without a word's rarity it was worse than vector, and fused it hurt the top ranks.
BM25 computed in SQL (k1 1.2, b 0.75, a word's weight from how many passages hold it) is what is shipped. Postgres has
no BM25 of its own.

## Read this before trusting the numbers

- **The questions quote the corpus.** A sentence question is the document's own sentence, so word matching finds it
  trivially (words only: 1.000 on dev sentences). Real questions paraphrase; the gain of words over meaning here is an
  upper bound. The heading kind is fairer (words 0.896, vector 0.835, hybrid 0.918 at 6 on dev).
- Weight 2 scored about the same on dev (+0.002 at 6); weight 1 is kept on purpose, because the set favours words.
- The corpus is 3 k passages. Latency at a million passages is not measured: the words query counts each question word's
  passages (GIN index), up to 24 words.
- The reranker is off until `Knowledge:RerankUrl` is set; it adds about 0.7 s a search.
- Ground truth is one section per question; a neighbouring section that answers equally well counts as a miss.

## Run it again

```bash
python3 evals/make_knowledge_questions.py docs evals/knowledge-questions.json
KNOWLEDGE_EVAL_EMBED_IP=<embedder ip> KNOWLEDGE_EVAL_RERANK_IP=<reranker ip> \
  evals/run_knowledge_retrieval.sh vector,words,hybrid,hybrid+rerank evals/knowledge-retrieval-results.json
python3 evals/show_knowledge_results.py
```

Raw results: `evals/knowledge-retrieval-results.search.json` (vector, words, hybrid arms),
`evals/knowledge-retrieval-results.rerank.json` (reranker arms).
