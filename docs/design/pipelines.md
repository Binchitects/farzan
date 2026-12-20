# Decision pipelines (v8.11)

Asked 2026-12-20: a high-volume decision pipeline, as workflows and automations, that takes huge and live streams of
logs and tasks (audit, forensics), analyzes them and reports. 8.11.0 is held until this is in it.

## What a pipeline is

| Stage | What it does | Built on |
|---|---|---|
| Source | Events pushed as NDJSON with the pipeline's token, or a log file uploaded | new |
| Read | One event per line: JSON lines, CSV, syslog, auditd `key=value`, plain text. Time, host, user and message picked out; secrets scrubbed | new, `LogScrubbing` |
| Rules | Exact and pattern rules that always flag or always drop. No model | new |
| Decide | The questions of the pipeline (kind, severity, needs a person) | [triage](../triage.md): fingerprint, cache, fast classifier, Laya |
| Act | Count and tag everything; keep flagged events; start a workflow for them, at most N an hour | Studio workflows |
| Review | Unsure events wait for a person, whose answer teaches the classifier | triage feedback |
| Report | Every hour, day or on demand, and when a file is done | schedules, delivery (mail, chat room, webhook) |

A workflow gets one new trigger, **pipeline**: it starts with a group of flagged events as its input, so what follows
(ask a model, open an issue, mail, wait for approval) is what workflows already do.

## The report

Code counts, the model writes. Counts by tag, host, user and hour, what is new against the last period, and the
flagged events come from the database. The chat model gets those figures and a bounded sample, and every finding names
the event ids it rests on; an id that does not exist removes the finding. It reads the events with **no tools**: a log
line is text an attacker can write.

## What is kept

A table per pipeline would not survive the volume, so:

- every event adds to a counter (pipeline, hour, fingerprint, tags);
- the text is kept for flagged and unsure events and a sample of the rest, for the pipeline's retention time;
- the queue is a Postgres table read with `FOR UPDATE SKIP LOCKED`, in batches. A restart loses nothing; a full queue
  answers 429 so the sender waits. A forensics upload is never dropped.

## What it can carry

Measured for triage (8.9, [triage.md](../triage.md#what-is-measured)): 43,000 to 57,000 events a second from the cache
over HTTP, about 39,000 from the classifier, and about **3 a second** from Laya on the CPU. Logs that repeat are fast;
a stream of all-different events is as slow as Laya until the classifier has learnt it. The whole pipeline, with the
queue and the counters, is measured with the model stubbed: see [pipelines.md](../pipelines.md#speed).

## Status

Built 2026-12-20, not yet released; how it works as built: [pipelines.md](../pipelines.md). Differences from the
design: reports are mailed or posted to a webhook (a chat room through the workflow trigger), and a file's end starts no
report by itself. Counts are kept as long as the pipeline is.

## Order

1. Store and queue, push and upload, the readers, rules, triage, counters. Admin → Pipelines: create, feed, watch.
2. The report, its schedule and delivery, the events behind each figure.
3. The workflow trigger and the review queue.
4. Load test on this host and its figures; a forensics example (an upload checked with rules, then a report).

## Left out of 8.11

- A syslog port, folder tailing, Kafka: senders push over HTTP.
- Binary formats (Windows EVTX, pcap): they need a parser package, a download to approve. Export to JSON first.
- Loading the forensics pack's Sigma rules as pipeline rules: their licence (DRL 1.1) asks that a match names the
  rule's author, so it is its own piece of work.
- GPU batching for Laya.
