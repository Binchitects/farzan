# Pipelines

A pipeline reads a stream of log lines or tasks, decides something about each, and reports. Use it for audit logs, a
forensics file, alerts or a queue of tickets. **Admin → Pipelines** (permission **Tools**).

## What a pipeline does

1. **Reads** one event a line: a JSON object, a CSV row (uploaded files with a header), syslog (RFC 3164 or 5424),
   auditd records, or plain text. Time, host and user are picked out when the line has them. Keys and passwords are
   masked before anything is stored.
2. **Rules** run first: a text or a pattern on the line, the message, the host or the user. A rule flags an event, or
   only counts it (no model is asked). Patterns run without back-tracking.
3. **Questions** are answered by the decision model through [triage](triage.md): a cache of answers for events of the
   same shape, a classifier it teaches, and Laya for the rest.
4. An event is **flagged** by a rule or by an answer you chose, **unsure** when an answer is below the sureness asked
   (0.85), else only counted. The text is kept for flagged, unsure and 0.1% of the rest, for the days you set.

Answering an unsure event teaches the pipeline, so it asks less.

## Sending events

**Upload** a file of up to 2 GiB on the pipeline's page. Or have a system push, with the pipeline's token:

```bash
curl -H "X-Pipeline-Token: $TOKEN" --data-binary @events.log https://DOMAIN/api/pipelines/ID/events
```

A call is at most 16 MiB; send `Content-Type: text/csv` for rows under a header line. `202` says how many were queued;
`429` says the queue is full (200,000 events by default): send again after `Retry-After`.

## Flagged events start a workflow

Make a workflow with the trigger **A pipeline flags events**, then choose it in the pipeline's settings. It runs with up
to 50 flagged events as its input, at most 6 times an hour; `{{input.text}}` is the events, one a line. It runs as you,
so it must be your own workflow.

## Reports

Every so many hours (24), or when you press **Write a report**. The code counts: events, tags, rules, hosts, users,
message shapes and those new since the period before. The model then writes findings from the figures and up to 50
flagged events. It has no tools, because a log line is text an attacker can write, and a finding is shown only when
every event it names is one it was given. Reports can be mailed, or posted to an allowed webhook.

A scheduled report covers events whose own time falls in the period. For an uploaded file of old logs, choose
**Everything** before writing one.

## Skills and notes

A pipeline's settings take **skills**: instructions for reading this kind of log, which its report is written with.

**Notes** are what the pipeline remembers: what is normal here, what to watch for. Write them on its page, or as the
"why" when you answer an unsure event. They are shared by those who manage pipelines, and its reports are written
knowing them, along with its maker's memories. A log line never becomes a note by itself. The decision model (Laya)
reads neither: it learns from your answers, and the rules are how you tell it what must never be missed.

## Example: checking a server's sign-in log

1. **New pipeline** with the question `severity` (one of `routine, suspicious, serious`: "How serious is this for
   security?"), flagging on `serious`.
2. Add rules for what must never be missed, whatever the model says: flag the pattern `/etc/shadow`, flag the pattern
   `useradd|usermod .*sudo`, flag `Accepted .* for root`; only count lines containing `CRON`.
3. Open it and **Upload** `auth.log`.
4. When nothing is waiting, choose **Everything** and **Write a report**: what was flagged, by host and user, and the
   model's findings with the event ids behind each.

## Speed

Measured on this stack's host (2026-12-20, 100,000 syslog lines, the decision model stubbed, so this is the pipeline's
own work): an upload queued about 50,000 to 60,000 events a second; rules, decision and counting read them at about
14,000 to 21,000 a second. The model's rate comes on top: see [triage](triage.md#what-is-measured). To measure:

```bash
tools/dn test tests/Llm.Tests --filter Pipeline_load -e PIPELINE_LOAD=100000 --logger "console;verbosity=detailed"
```

## Limits

- Laya on a CPU reads about 3 events a second ([measured](triage.md#what-is-measured)). Logs that repeat are answered
  from the cache and are fast; a stream where every event differs is slow until the classifier has learnt it.
- No syslog port, folder watching or message broker: senders push over HTTP.
- Binary formats (Windows EVTX, pcap) are not read: export them to JSON first.
- Counts are kept as long as the pipeline is; in one batch, only the 200 commonest hosts, users and messages are
  counted by name, the rest as `(other)`.
