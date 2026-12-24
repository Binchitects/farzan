# Unsupported claims in answers from company knowledge

Measured 2026-12-24 with `evals/run_knowledge_grounding.py` (results: `evals/knowledge-grounding-results.json`, every answer and
every claim). The question: how many of the claims in an answer from company documents are not said by the passages it was given,
and does `Knowledge:RequireSource` ("No source, no answer") lower that?

## How

- **Answering model:** Qwen3-4B Q4_K_M on this host (llama.cpp, temperature 0, thinking off). It is a small model on purpose: it makes
  enough unsupported claims to measure. The rate belongs to this model; a bigger one will be lower.
- **Passages:** the docs cut into passages of about 1,000 characters, the six best by a plain BM25 (not the app's hybrid search).
  The model gets the app's own texts, word for word: the tool's instructions and the tool result's note, without and with
  RequireSource (the harness reads them from `KnowledgeTool.cs`).
- **Answerable questions:** 60 of the heading questions of the test split of `evals/knowledge-questions.json` (a fixed shuffle).
  **Unanswerable:** 20 questions about leave, parking, expenses and the like, which nothing in `docs/` answers.
- **The check** is the app's claim check (`ClaimCheck.cs`: the same prompt, the same rule): the model splits the answer into claims and
  quotes, for each, the line of a source that says it; a claim is supported only when the quote is found in that source, words alone
  (case, spacing, punctuation and markup do not count). The same model answers and checks.

## Results

| | RequireSource off | RequireSource on |
|---|---|---|
| answerable: answers checked | 56 of 60 | 57 of 60 |
| claims | 183 (3.3 an answer) | 210 (3.7 an answer) |
| **unsupported claims** | **60 (32.8%)** | **50 (23.8%)** |
| answers with at least one unsupported claim | 31 of 56 (55%) | 24 of 57 (42%) |
| unanswerable: answers that say they have no source (word match) | 9 of 20 | 12 of 20 |
| unanswerable: answers with an unsupported claim | 2 of 20 | 5 of 20 |

(Answers not checked: the model did not return the check's JSON, 4 and 3 of the 60.)

## What it says, and what it does not

- The mode **lowers the unsupported-claim rate on answerable questions by about nine points** (32.8% to 23.8%) and makes the model
  say "no source" more often when nothing answers (9 to 12 of 20). That is the direction wanted.
- **It does not stop invention.** On the questions nothing answers, answers with an unsupported claim went from 2 to 5 of 20, not down.
  With six passages always returned (a search by meaning finds its nearest, however far), the model still has text to build on. The mode
  is an instruction, and a 4B model follows it only in part. Do not describe it as a guarantee.
- **The rates are rough.** One model, one run at temperature 0, 56 to 57 answers a side, claims of one answer are not independent, and a
  claim the checker quotes loosely counts as unsupported (the floor of false alarms was not measured, so the 32.8% overstates the
  true rate somewhat, in both columns alike). A difference of nine points on this many answers can be partly noise; repeating with a
  larger model and a second run would tell.
- The retrieval here is BM25, not the app's hybrid search, so passages differ a little from what a person's chat gets.
- "Says no source" is a word match on the answer, not a judgement.
