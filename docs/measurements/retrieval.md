# Core Intel's retrieval on scope-wide questions: measured

The user's complaint (2026-11-30): when a question needs a whole scope's knowledge, `semantic_search`'s answers are not
helpful. Measured first, then improved, keeping only what the numbers showed (2026-12-01).

## The questions

`evals/make_retrieval_questions.py` takes them from three repositories as one product scope, never from whoever writes
the test (evals/README.md): `binchitects/farzan` at 94767a49 (2,563 files indexed), `binchitects/code-arena` at 1700c88
(542) and `binchitects/plugin-framework` at 8249499 (122), cloned from the local checkouts.

* **docs** (27): a section of a repository's documentation that cites at least two of its source files; the question is
  its heading and first sentence with every path and name taken out; the answer, the files it cites.
* **commits** (121): a commit that changed three to eight source files, all still there; the question is its subject,
  file names taken out; the answer, the files it changed.

148 questions, each answered by several files (often across modules), split by a hash of their id: dev 93 (to choose
on), test 55 (read once a way was chosen). evals/retrieval-questions.json.

## How it is measured

`python3 evals/run_retrieval.py run`: the corpus indexed by Core Intel itself (`core-intel index-local`, then `embed` with
the stack's embedding model, nomic-embed-text f16), and each question asked of each way of searching by the same code the
tools run (`core-intel retrieval-eval`). Each answer's first 40 files are graded on their source files only, the same for
every way (docs, the changelog and the plan say a commit's words over again and would crowd out the answer):
recall@10 and @20, nDCG@10, and hit@5. Differences are judged on dev with a paired bootstrap of nDCG@10 (10,000 rounds).

## Results

| Way | dev nDCG@10 | test nDCG@10 | test recall@10 | test recall@20 | test hit@5 | median ms |
|---|---|---|---|---|---|---|
| `semantic_search` before 8.4: symbols by meaning (their doc, signature, scope, path) | 0.358 | 0.377 | 0.412 | 0.474 | 0.691 | 24 |
| `search_code`: the question as an FTS5 query | 0.007 | 0.019 | 0.013 | 0.019 | 0.036 | 0.1 |
| Words: BM25 over the files' paths and contents, any of the question's words | 0.486 | 0.513 | 0.525 | 0.622 | 0.800 | 6 |
| **`semantic_search` from 8.4: words ×3 and symbols ×1, fused by rank** | **0.511** | **0.536** | **0.557** | **0.628** | **0.891** | 34 |

On dev the new `semantic_search` is +0.153 nDCG@10 over the old (95% interval +0.105 to +0.201): on the test split 42%
higher, and a right file among the first five for 89% of questions against 69%. `search_code` cannot answer a sentence (it
wants every word in one file; 137 of 148 questions were not even valid FTS5): the new search is what to call for those.

### Weighed and left out

Each measured beside the chosen way, on the same questions (dev nDCG@10; test in brackets):

| Candidate | dev | Why left out |
|---|---|---|
| Passages: each file's card and symbol-aligned chunks, embedded (3,127 files) | 0.401 alone; +0.003 in the fusion (−0.008 to +0.013) | Adds nothing to the fusion, and costs a vector per chunk to build and keep |
| Fusion with equal weights (symbols, words, passages) | 0.467 (0.514) | The words are the strongest pass: weighed equally they are diluted |
| A reranker over the fused 40 (bge-reranker-v2-m3 Q8_0, on llama.cpp) | 0.469 (0.449) | Worse (−0.045) and 2.8 s a question |
| The first three files' folders lifted | 0.473 (0.513) | Worse |
| What the first three call and are called by (the symbol graph) | 0.493 (0.534) | No better on dev, and 5 times slower |
| A map of the scope: each folder's card by meaning, its files lifted | 0.503 (0.524) | No better (−0.009, −0.023 to +0.005) |
| Names split into words in the full-text index (camelCase, snake_case) | 0.482 | No better (−0.004), and a second copy of every file's words |

Query decomposition (a model splitting a broad question into narrow ones) was not measured: it needs a model call before
every search, and the questions above are answered without one.

## Run it again

```bash
python3 evals/make_retrieval_questions.py ~/measure-sets/core-intel evals/retrieval-questions.json
python3 evals/run_retrieval.py run --compare symbols semantic_search
```

The index is made with this checkout's build mounted over the Core Intel image (CI_DEV, default /var/tmp/ci-dev):
`core-intel index-local --repo 101:binchitects/farzan:/corpus/farzan:main ...`, then `core-intel embed`.
