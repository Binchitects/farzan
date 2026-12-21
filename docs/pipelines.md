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

## Feeds: your own data streams

A pipeline checks events; a **feed** (Admin → Feeds) brings them from your own systems, so nothing has to run `curl` for you. A
feed names the pipelines that run on it (up to 20), and only what is new is handed on. Four kinds:

| Kind | Where the events come from | New events found by |
|---|---|---|
| **Read an address** | A SIEM, log API or file served over HTTP(S), every 10 seconds to a day. The secret goes in a header (`Authorization: Bearer …`), kept encrypted, never shown again. | The field to follow (a time or id; `{cursor}` in the address stands for the last value), or the lines after the last one seen. |
| **Query a database** | A data source you may ask (Workspace → Data), as you: one `SELECT … WHERE id > {cursor} ORDER BY id`, run read only with that source's row and time limits. | The column to follow; its last value is put in the query as a number or a quoted text, never anything else. |
| **Pushed to Arena** | Your system posts to `/api/feeds/ID/events` with the header `X-Feed-Token` (16 MiB a call; `text/csv` for rows under a header), or an automation sends with the step **Send to a data feed**. | Every call is new. |
| **Syslog** | Devices send UDP or TCP syslog to Arena's port (`Feeds:SyslogPort`, off by default; you publish the port on the host). | Only messages from the addresses or networks the feed lists are kept; others are dropped. |

An address feed may read only the hosts an admin listed in Settings → **Hosts feeds may read** (`Feeds:Hosts`, such as
`siem.corp.example.com, *.logs.example.com`), inside your network too; this machine's own address and the link-local
(cloud metadata) addresses never. Redirects are not followed. **Test** shows the first events a read would bring without
sending or moving anything; **Read now** reads at once. A feed that cannot be read says why on its card and is tried again
at its next time. A pipeline that is off or whose queue is full is skipped, and the feed says so.

**Elasticsearch, Prometheus and other APIs.** An address feed may POST a JSON body (`{cursor}` stands for the last value
read), reach into the answer (`hits.hits`, `data.result`) and follow a nested field (`_source.@timestamp`). **Every read
is new** is for metrics, where a query answers the same series each time. The form's **Start from** buttons fill in an
Elasticsearch search and a Prometheus instant query.

## Always on: a workflow on a feed

Make a workflow with the trigger **Always, on a data feed** and choose the feed. It then runs for as long as it is on:
each batch of new events starts a run (`{{input.text}}` the events one a line, `{{input.events}}` a list,
`{{input.feed}}` and `{{input.count}}`), up to **Events a run** (default 100) and **Runs an hour at most** (default 60).
Events beyond that are not run, and the feed's card says so. It runs as its owner, who must be allowed to manage tools.
Use it for work the pipeline's yes-or-no questions do not cover: summarise a hundred metrics lines, open an issue when a
series stays at 0, ask an agent what changed.

## In an automation

The step **Run a pipeline on data** takes events (a list from an earlier step, such as the rows of a data step, or one event
a line; at most 5,000), queues them in the pipeline with a batch of their own, waits (5 to 900 seconds, default 120) for the
pipeline to read them, and gives back `{{id.json.events}}`, `{{id.json.flagged}}` and `{{id.json.unsure}}` (each with the
event's text, host, user and the decision), and `{{id.json.waiting}}`, the events the model had not got to yet. A schedule,
a data step and this step make a check that runs on a table every morning. The step **Send to a data feed** hands events to a
feed that is pushed to, so its pipelines and their reports run on them. Both need the permission to manage tools.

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

## Teaching from examples

**Teach** on a pipeline's page takes a file of log lines whose answers you know (past incidents, ordinary days), and
teaches the decision model from them: this is what raises detection (see [the figures](#how-much-teaching-helps)).

- One file of attacks and one of routine is simplest: choose the answer that holds for every line. A CSV file (with its
  column names on the first line) goes this way.
- Or leave every question at **Not the same for all** and give each line its own:
  `{"line":"…","answers":{"suspicious":true}}`.
- At most 16 MiB and 50,000 lines a file. A line is read, and its secrets masked, as an event of the pipeline is.
- A yes/no and a choice question are taught; a score is not. Changing the questions forgets what was taught.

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

### On audit and forensic logs, with the real model

Measured 2026-12-20: four generated logs of 10,000 events each with 50 planted attacks, the decision model (Laya, CPU,
4 cores as in the stack) asked one yes/no question, nothing learnt beforehand (teaching is measured below). The machine was otherwise in use (load
4 to 6 of 24 cores).

| Log | Rules: events/s | Rules: found | Model: first pass events/s | Model: second pass events/s | Model: found (flagged) | Model: flagged in all | Model: unsure |
|---|---|---|---|---|---|---|---|
| auditd | 4,236 | 50/50 | 675 | 6,225 | 50/50 | 5,638 | 3,784 |
| sshd | 7,269 | 50/50 | 944 | 6,334 | 26/50 (47 with unsure) | 26 | 3,646 |
| Windows security | 7,182 | 50/50 | 3,547 | 6,227 | 25/50 | 1,694 | 4,992 |
| forensic timeline | 7,199 | 50/50 | 40 | 5,331 | 0/50 (25 with unsure) | 33 | 3,893 |

- Events the model has not seen the shape of go at **about 3.6 a second** (96 of them in 27 s). A log's speed depends
  on how many distinct shapes it has (10 to 60 in the first three, over 1,000 in the timeline).
- **Untrained, the model is not a detector for these logs**: it either flags far too much or misses whole kinds of
  attack. Write rules for what must never be missed, and teach it (below).
- "Rules: found" is what rules written for those attacks find. It shows they are applied, not that they would catch
  an attack nobody wrote a rule for.

```bash
tools/dn test tests/Llm.Tests --filter PipelineBenchmarkTests -e PIPELINE_BENCH=10000 -e LAYA_URL=http://127.0.0.1:8000 --logger "console;verbosity=detailed"
```

### How much teaching helps

Same four logs. Each pipeline first read 10,000 events (0.5% planted), then was taught, then was scored on 2,000 new
events it had not read: 80 attacks of the four known kinds, 20 of a fifth kind never taught, 1,900 routine lines. The
reviewer always answered correctly.

**Reviews in the app**, answering kept events newest first. "Flagged" is known attacks flagged; "false" is routine
lines flagged.

| Log | 0 reviews: flagged / false | 100 reviews | 300 reviews | 1,000 reviews (attacks among them) | New kind, 0 → 1,000 (flagged or unsure) |
|---|---|---|---|---|---|
| auditd | 80/80, 963 | 80/80, 126 | 80/80, 53 | 80/80, **0** (5) | 20 → 20 of 20 |
| sshd | 40/80, 0 | 40/80, 0 | 63/80, 0 | **63/80**, 0 (12) | 16 → 15 of 20 |
| Windows security | 40/80, 303 | 40/80, 0 | 40/80, 0 | **40/80**, 0 (4) | 20 → 20 of 20 |
| forensic timeline | 0/80, 4 | 20/80, 4 | 40/80, 3 | **40/80**, 1 (7) | 0 → 0 of 20 |

**Labelled history** given to Laya ([Teach](#teaching-from-examples)):

| Log | 1,000 lines (5 attacks) | 10,000 lines (50 attacks) |
|---|---|---|
| auditd | 80/80, 0 false | 80/80, 0 false |
| sshd | 68/80 (80 with unsure), 0 false | 80/80, 0 false |
| Windows security | 80/80, 0 false | 80/80, 0 false |
| forensic timeline | 80/80, 1 false | 80/80, 0 false |

The fifth kind was flagged or unsure 20 of 20 on every log after labelled history.

- **Reviews quickly remove false alarms**, and do little for attacks Laya confidently passes: those are never kept, so
  nobody is asked about them. A 1,000-review session held only 4 to 12 attacks.
- **Labelled examples of attacks** are what raise detection.
- These figures are generous: each planted attack is one template, so its variants look alike, and the reviewer never
  errs. Real logs will do worse. A larger share of kept passed events (**sample**, 0.1% by default) was not tried.

```bash
tools/dn test tests/Llm.Tests --filter Teaching_laya -e PIPELINE_BENCH=1 -e LAYA_URL=http://127.0.0.1:8000 --logger "console;verbosity=detailed"
```

## Limits

- Laya on a CPU reads about 3 events a second ([measured](triage.md#what-is-measured)). Logs that repeat are answered
  from the cache and are fast; a stream where every event differs is slow until the classifier has learnt it.
- No syslog port, folder watching or message broker: senders push over HTTP.
- Binary formats (Windows EVTX, pcap) are not read: export them to JSON first.
- Counts are kept as long as the pipeline is; in one batch, only the 200 commonest hosts, users and messages are
  counted by name, the rest as `(other)`.
