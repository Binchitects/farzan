# Triage at scale

Tagging and sorting a large stream of events (tickets, log lines, alerts, messages) with the Laya decision model, without
asking it about every event. The module is `laya`; the code is `deploy/services/laya/triage.py`, the API of the module
is below and the app passes it on under `/api/admin/triage/*` (Admin permission **Tools**).

## How an event is tagged

| Step | What it does | Cost |
|---|---|---|
| 1. Fingerprint | Times, numbers, ids, addresses and e-mail addresses are replaced by a name: "disk 91% on node-17" and "disk 88% on node-04" are one event | microseconds |
| 2. Decision cache | One answer per fingerprint, however many events carry it (a bounded cache per workflow, 200,000 entries) | a lookup |
| 3. Fast classifier | A Naive Bayes per question that Laya's own sure answers (and people's tags) teach. It answers only when every question is at least `fast_sure` (0.97), has seen `min_train` answers, and has `min_class` examples of at least two classes. A workflow with a **score** question never uses it | tens of microseconds |
| 4. Laya | Reads what nothing cheaper answered, in batches, and teaches the cache and the classifier | hundreds of milliseconds each on a CPU |
| 5. Route | `auto` when every answer's probability reaches `route_at` (0.85), else `review` | |

An audit keeps the classifier honest: 2% of what it would answer (`audit`) is also read by Laya, and their agreement is
reported (the same answer, with Laya itself at `route_at` or surer). When it falls under `agree` (0.97) over 50 audits, the classifier is switched off for ten minutes (it keeps
learning) and Laya answers again.

When Laya cannot read everything now (a request spends at most `TRIAGE_MODEL_ITEMS`, 16, of its reads), the rest are
answered `pending` with route `review` and wait in a bounded queue (`TRIAGE_QUEUE`, 20,000): they are read in the
background, so asking again later is a cache hit. Laya reads 4 events a turn (`TRIAGE_TURN`) and a waiting single
decision (`/v1/decide`) goes first: it answered in 0.2 to 0.8 s while about 500 events were queued. A full queue drops and counts what does not fit (`dropped`).
What is learnt (each workflow, its cache and classifier) is written to the `laya` volume (`DATA_DIR/laya`) every minute
and when the module stops, and read when it starts; the queue is not kept. A file that cannot be read starts that
workflow clean.

## The API (laya module, passed on by the app)

```
PUT  /api/admin/triage/workflows/NAME   {"questions": {...}, "route_at": 0.85, "fast_sure": 0.97, "min_train": 200,
                                         "min_class": 5, "audit": 0.02, "agree": 0.97, "cache": 200000}
POST /api/admin/triage/run              {"workflow": "NAME", "items": [{"id": "e1", "state": "text or JSON"}], "learn": true}
POST /api/admin/triage/evaluate         {"workflow": "NAME", "items": [{"state": "...", "answers": {...}}]}
POST /api/admin/triage/feedback         {"workflow": "NAME", "items": [{"state": "...", "answers": {"team": "billing", "urgent": true}}]}
GET  /api/admin/triage/stats
```

The questions are the ones of `/v1/decide` (`choice` with options, `score` with levels, `noul` yes/no). A result is
`{id, source: cache|fast|model|pending, route: auto|review, answers: {question: {answer, p, ...}}}`, in the order sent.
At most 5,000 events and 16 MiB a call. The same questions again keep what was learnt; changed questions start clean.
**Feedback** (the tags people give to what was in review) makes those events sure answers and teaches the classifier:
this is how a workflow gets faster the longer it runs.

## What is measured

On this stack's host (24 CPU threads, the GPU is busy with the chat models), with the real English Laya checkpoint:

- Laya alone, 8 threads, two questions: about **3 events a second**, whatever the batch (1 to 64). On a GPU the Laya project
  measures 103 to 332 questions a second (a T4): not measured here.
- The cascade in front of it, one core, Laya stubbed (so it measures the cascade): **about 123,000 events a second** from the cache
  (72 fingerprints read for 20,000 templated events), **about 39,000 events a second** from the classifier on unique
  free text (98% answered by it, the rest by Laya).
- Through the module's HTTP, with the real Laya: 2,000 events of 8 templates, the first call 1.3 s (8 reads), then
  **43,000 to 57,000 events a second** from the cache.

So thousands of events a second are met by the cascade, not by the model, and only for streams that repeat (templates)
or that a classifier can learn. Events that are all different and not learnable still need a decision model per event:
that is a GPU's job, not this release's.

Laya zero-shot is often not sure (in the test above 6 of 8 templates went to review at 0.85). The answers improve with
better option descriptions and with people's tags through feedback; the review rate is what to watch in `stats`.

## How right it is

`evaluate` reads events whose tags you already know and reports, per question, how many answers were right, and how many
of those sure enough to act on were right; per source (cache, classifier, Laya), how many would go to review. Nothing is
learnt from them. `tools/triage-eval.py` does it for a set in a file; `evals/triage/support.json` is a small example, 48
support messages written and tagged by hand for this repository (two questions; an example, not a benchmark).

English Laya, zero-shot, on that set:

| `route_at` | Sent to review | Both tags right, of those not sent | `team` right (when sure) | `urgent` right (when sure) |
|---|---|---|---|---|
| 0.85 | 77% | 64% | 83% (100% of 15) | 69% (69% of 35) |
| 0.60 | 27% | 66% | 83% (94% of 36) | 69% (70% of 47) |

The yes/no question is the warning: Laya is as often wrong when it is sure (`urgent`) as when it is not, so a high
`route_at` does not protect it, while the choice question (`team`) does improve with the threshold. **Evaluate each
workflow on your own labelled events before acting on `auto`**, and rewrite or drop a question that does not hold up.

## Not here

- Jev is TypeSafe AI's hosted API (not a model to run here), and nothing called Kerk could be identified; Laya answers
  Jev's wire format (`/v1/systemone`) in its own project. A remote decision provider is not built in.
- A second replica of the module does not share what the first learnt.
