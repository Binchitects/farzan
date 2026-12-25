# Plan: what is ongoing and next

This file tracks only work that is in progress or planned. What has shipped is
in [CHANGELOG.md](../CHANGELOG.md), one section per release, and in each
release's tag (`git tag -n99 vX.Y.Z`). An item leaves this file when its
release ships.

## Standing rules

- **Releases.** Every release has a theme and two or three headline features
  that can be shown in a minute. Groundwork goes in between, never as a
  release's whole content. The CHANGELOG's Epics section leads with the
  headlines.
- **How a release is made.** As [development.md](development.md#releasing)
  says: every suite green, `./arenactl check compliance` and
  `tools/release-scan.py` pass, the upgrade from the oldest release works,
  the offline bundle is built and checked, then the tag and
  `gh release create` with the changelog, the `.run`, the SBOM and Code
  Arena's packages.
- **Parity tests stay alive.** `functional-test.py`, `acceptance.py` and
  `audit-auth.sh` test the live stack from the outside, and every release
  passes them. A stack must also deploy from zero on empty volumes.
- **Tests per layer.** xUnit, xUnit with Testcontainers, Vitest and
  Playwright with axe. A port is checked by a comparison test: the same input
  to old and new, the same output.
- **Flaky tests.** Find the race between the test and the app and fix its
  cause. No retries, no sleeps. Ten runs in a row and the whole class pass.
- **Compliance.** A new feature brings its controls, tests and live checks.
  A control made weaker is named under Weakened controls in the changelog.
- **One item at a time.** Each item is committed, pushed and deployed live
  before the next. Downloads (images, models, packages, data sets) need a yes,
  with their size said.
- **Settings.** Everything is set in the app, applied at once where its
  service can take it, else saved with the one command to apply it. No Docker
  socket.

## Open from the 2026-11-06 list

Everything on it shipped in v7.8.0 to v7.8.4, except what needs the hardware
below, and VS Code extensions that need their own code (an extension host, in
Next below). The LMDeploy image is in the bundle since v7.8.4, built from
pypi.org through an HTTP proxy (`arenactl --proxy`).

## Needs the production host (3x H200 NVL)

1. Even load on every GPU, on each engine: done when a load test shows each
   GPU within 10% of the others.
2. 15 people each with the full 262K window on Qwen3.8 27B at once, with
   the advisor's numbers checked against the real memory.
3. The 27B's decode speed: at least 200 tok/s for a person on the fixed
   dashboard.
4. FP4 against FP8 on Hopper: `arenactl check fp4-h200` (the RTX 3090
   numbers are in multi-gpu-server.md).
5. Strata and LMDeploy measured beside vLLM and SGLang.

## Needs Windows

Code Arena on a real Windows machine: no console window, the log beside the
program, and Edge or Chrome 109.

## v8.1 (asked 2026-11-13)

1. **Context stretch on every engine**: RoPE scaling (YaRN and the rest) on vLLM, SGLang, LMDeploy and Strata, as
   llama.cpp has it.
2. **Where the time goes**: how long the model took, the tools, and the person, on each message, each session, in
   total, in Accounting and on the dashboards.
3. **Accounting and project metrics live**: both update as requests are booked, not on a refresh.
4. **Goals and tasks from the sessions**: a session sets its project's goals and tasks and keeps them up to date.
5. **Runs until the goal**: in Code Arena and the chat, an answer cut at its longest length is continued by itself,
   until the goal is met, without the person having to ask.
6. **Every kind of model**: a model that does more than chat (pictures from a text encoder's model, and the rest:
   pottokao/Qwen-Image-2.1-Text-Encoder-Heretic-GGUF) is recognised for all it does, after research into the kinds.
7. **The system's token capacity live**: the Stack Performance dashboard shows how many tokens a second the system
   can make now and makes, in numbers that read right, a line per model and per GPU, not one line for all.
8. **A test bench under Models**: a model's capability (what it answers well) and capacity (how much at once) tested.
9. **Chat sync between Code Arena and the Arena that never misses**.
10. **The sign-in's eyes, the logo and the pattern**: better eyes on the sign-in page, the logo more an owl (the eyes in
    the A kept), and the brand's symbol as a pattern everywhere.
11. **Agents and scheduled tasks in Code Arena** (asked 2026-11-13): Arena's agents (Agent Studio) and scheduled tasks
    made, run and followed from Code Arena too, the IDE and the terminal.

12. **Code Arena's UI tidied** (asked 2026-11-13): the chat's header holds only what is used often, the rest in a
    menu or where it belongs; no tool twice in its tools, and those of no use in Code Arena gone; the tools'
    customization simple; every pane resizable.
13. **Checklists in Code Arena** (asked 2026-11-13): made, edited and deleted there too (the terminal and the IDE), and a
    repository's own (.arena/checklists) for everyone who opens it.

Done (v8.1.0): every item above.

## v8.2 (asked 2026-11-26)

Branch `v8.2` from `origin/v8.1`; `origin/v8.1` (then `origin/main` once 8.1.0 is tagged) merged in often. Code Arena's
C# client gets no big features (the Rust one is its own product): every change to `/api/code-arena/*`, the chat sync
and the key routes stays compatible with both. Measured on the live stack (v8.0.0, read-only: Prometheus, the ledger
in Postgres under a read-only transaction, the app's GET exports) on 2026-11-26. The live ledger is small (10,978
requests, the last on 2026-11-13), so speed is also measured on a seeded ledger of a million requests.

Headlines: **dashboards whose numbers are right, per GPU and per model**; **a prompt log that shows the whole run**
(thinking, every tool call with its input and output, the sub-agents) **with reports written on any filtered log**;
**an assistant for running Arena in every admin page**.

### 1. Tests: fewer, faster, covering more

- **Today.** Llm.Tests about 1,780 cases in 1 h 15 min, CodeArena.Tests 779, CodeIntel.Tests 378, tests/deploy 469
  (about 12 min), web Vitest about 1,780 (213 files), Playwright 28 specs. Counted in the code: 1,297 xUnit facts and
  theories in Llm.Tests (494 InlineData rows), 722 in CodeArena.Tests, 261 in CodeIntel.Tests; 176 carry a
  `[Trait("Control", ...)]`, and docs/compliance/controls.yaml names its own list. Line coverage was never measured
  (coverlet is referenced, never collected). Baseline being measured now, one suite at a time: run time, each test's
  time (TRX), line and branch coverage (Cobertura), and coverage by feature (each source folder: Gateway, Chat,
  Projects, Reports, Dashboards, Identity, ...).
- **Fix.** From the baseline: (a) the slowest tests first: what each spends its time on (a container per class, a
  real wait, a model call) and one shared fixture where the classes only read; (b) tests that cover no line no other
  covers (per-test coverage, by running each class with coverage alone and diffing) go, unless they guard a control
  or a reported bug; (c) near-copies (the same flow with other literals) become one theory; (d) tests of private
  shapes (strings in a page, a JSON's spelling) give way to behaviour through the public route. Kept whatever it
  costs: every test with a Control trait or in controls.yaml (`tools/compliance-docs.py` keeps checking), the parity
  scripts, and each flaky test's fix (its cause, ten runs in a row).
- **Proof.** A table in docs/measurements/tests.md, before and after, per suite: cases, wall time, line and branch
  coverage, coverage per feature. Done when the whole set runs in under half its time today with line coverage not
  lower in any feature, and `./arenactl check compliance` passes.

### 2. Dashboards whose numbers are right

- **Today (measured on live Prometheus).**
  - *Capacity (tokens a second)* reads 57.1 at 2026-11-13 11:00: the sum of each model's highest one-minute rate in
    7 days, five models (Qwen3-4B 37.4, Qwen3.8-27B 10.0, Qwen3-VL-8B 9.5, two vLLM test models 0.13 each) of which
    only one was loaded, on one RTX 3090. It is the busiest minute people made, not what the GPU can make, and it adds
    models that never ran together.
  - *Live tokens a second* (`rate((n_busy_slots_per_decode * n_decode_total)[1m:15s])`) is sound, checked
    2026-11-26: the gauge is llama.cpp's lifetime average, so the product is its count of tokens made as they are made;
    over a day it agrees with `tokens_predicted_total` within 0.5–9% (2,728 against 2,713 for the 27B on 2026-11-13). A
    one-minute window with three samples misreads it (9.47 against 13.35 for Qwen3-VL at 07:30): the windows need at
    least four scrapes.
  - *Decode / Prefill speed a request* and *Draft acceptance*: NO DATA over 30 days in the app's own audit (the 5-minute
    ratios are NaN whenever a window had no request; the `>= 0` filter drops them, so the stat is empty).
  - The ledger's decode speed (tokens / (end − first token)) gives 54,000 tok/s for Qwen3-4B and 126,000 for an
    SGLang model: for a non-streamed answer `first_token_at` is written at the end. 99.5% of API requests (5,947 of
    5,953) carry no conversation.
  - Per GPU is impossible: the engines are scraped with `gpus="all"`, one series for every GPU; the per-GPU panels
    join only nvidia-smi.
  - The app's dashboard audit (`audit-dashboards.py 30d`) says 334 queries "ok", 34 NO DATA, 6 errors (Loki: the
    Indexing page asks 1,270 h, past Loki's 30-day limit), 5 with NaN (System's p95 by service: 370 NaN points). It
    checks that a query answers, never that its number is true.
  - Exports take 0.03–1.3 s on live's small data (Hardware 1.3 s, Stack Performance 0.7 s). (A 404 for the GPU
    dashboard's export was the measuring script's mistake: its uid is `gpu-hardware`.)
- **Fix.** Each panel's query rewritten from the engines' own counters (llama.cpp, vLLM, SGLang, LMDeploy, Strata),
  with the unit and the range said in its title; capacity measured, not guessed: the test bench's (v8.1) highest
  decode rate at full batch per model on its GPUs, kept as a gauge (`arena_model_capacity_tokens_per_second`), with
  "making now" beside it for the loaded models only; the engines scraped per placement with `gpu` labels (the app
  knows which GPUs each model holds) so every panel has a GPU and a model variable; the ledger's first token kept
  null for an answer that was not streamed and decode speed read from the engines; the Loki ranges clamped to its
  limit. A second audit, `audit-dashboards.py --truth`, recomputes each number from the raw
  counters and the ledger and fails on a gap over 2%.
- **Proof.** The truth audit run on live (before: the gaps above; after: none over 2%), screenshots of the pages, a
  test per rewritten query against a recorded Prometheus answer, and exports of every dashboard under 2 s on the
  million-request ledger.

### 3. Accounting that adds up

- **Today (live ledger).** Project MDM: its three chats' answers hold 101,438 tokens in their messages; the ledger
  tags 95,560 to the project; one of its chats (7 answers, 21,097 tokens, made 2026-10-26, before it was put in the
  project) counts nothing, and its Code Arena session's 3 answers before 2026-11-07 neither. A request is counted for a
  project only when it carried the project as it was asked: putting a chat in a project, or taking it out, never moves
  its use. (Measured again: moving a chat does move its requests; the 26 October chat's requests were logged before
  requests carried their chat, 810 such on live.) And **Accounting's projects were always "(in no project)"**: on live,
  all 5,435 requests of the last 30 days, while the ledger tags 6 ($0.0108) to MDM. The ledger's reader gives a uuid
  as text, and Accounting took only a Guid object.
- **Fix.** A project's use is its chats' and keys' requests by conversation and key, whenever they were asked (the
  ledger's `project_id` kept only for requests with no conversation); moving a chat moves its numbers; people,
  models, surfaces, time and money all from the same rows; budgets and the live usage stream from the same query.
- **Proof.** Tests that build a ledger by hand (people, chats moved in and out, sub-agents at once, refused, cached,
  keys) and recompute every figure in the test itself; the same check run on live's MDM project.

### 4. Projects

- **Today.** API use is put in a project only by Code Arena's tag (`project:` prefix): a key has no project
  (ApiKey has no project column), so a plain API user's work is never a project's. Goals and tasks: none on live
  (v8.1's goals from sessions are not live yet: measured again after 8.1.0 is deployed). Contribution counts only
  requests and chat messages, and people's time only from chats.
- **Fix.** Sessions: the project page lists its chats, Code Arena sessions and API keys apart, each with its numbers;
  goals: set and closed from sessions (v8.1) and by hand, checked against their tasks; contribution: each person's
  requests, tokens, money, the model's time and their own, goals and tasks done; **forced projects**: an admin puts a
  project on groups or people (every new chat and session of theirs goes in it, Code Arena told so, the person cannot
  leave it); **project keys**: a key made for a project, its use counted there, with its own limits and budget.
- **Proof.** API tests per rule (forced on a group, on a person, a member who leaves the group), a key's use in the
  project's numbers, the Rust and C# Code Arena clients both taking the forced project (compatibility test on the
  routes), an upgrade test for the new columns.

### 5. The prompt log shows the whole run

- **Today (live).** 172 lines; 69 (40%) say only "Called x, y": no arguments, no results. A line keeps the last
  question and the answer's words, cut at 20,000 characters; no system prompt, no thinking, no earlier turns, no tool
  results, no link between a sub-agent and the run that started it. The web chat's questions are read from the chats,
  with their answers' last words only.
- **Fix.** Each line keeps the request whole (messages, tools offered, reasoning, every tool call with its arguments,
  each result as the next request brought it), compressed, under the log's retention; a run's requests linked by
  conversation, parent and sub-agent; the web chat's steps (tool calls, sub-agents) shown the same way. The page shows a
  run as a tree: thinking, output, input, each tool call, each sub-agent, folded and loaded as opened.
- **Proof.** A test per surface (API, web chat, Code Arena, sub-agents) that the stored line holds every part; the page
  opening a 200-step run under 1 s on the seeded log; retention and deletion tests still pass.

### 6. Search and filters everywhere

- **Today.** The prompt log filters by text, person, source, state, tag and time; its text search is `ILIKE '%x%'` with
  no index (29 ms on live's 2,181 messages, a full scan). Accounting, audits, logs, traces and reports each have their own
  few filters, some none.
- **Fix.** One filter bar for every report and log (person, group, project, model, key, surface, state, tag, tool,
  time, text) kept in the address; full-text search with indexes (pg_trgm or tsvector, no download if PostgreSQL's own).
- **Proof.** Vitest for the bar on each page, API tests per filter, every search under 300 ms on the seeded million rows.

### 7. Reports written on a filtered log

- **Today.** The prompt log's Report counts (by model, person, tag, day) and dashboards export; nothing reads the log
  and writes about it.
- **Fix.** On any filtered log (the prompt log included): Summarize or Write a report, with the model the person picks,
  over what that person may read (prompts.review and the rest), map-reduce for long logs, audited (who, which filter,
  which model), as PDF, Excel or Markdown; ready-made asks (the quality of a person's prompts, a project's progress).
- **Proof.** Tests that a person without the right gets nothing past their reach, the audit line, a report on a
  seeded log checked for its counts.

### 8. An assistant for running Arena, in every admin page

- **Fix.** A side panel on every admin page; its tools are the admin API with the signed-in person's own permissions
  (never more), reading freely, and every change shown as what it will do, done only on the person's yes; audited as
  the person, with the assistant named.
- **Proof.** Tests that a person without a right cannot do it through the assistant, that nothing changes without the
  yes, and Playwright on a few pages (find why a dashboard is empty, add a person to a project).

### 9. Presentations worth showing, and the canvas (asked 2026-11-26)

- **Today (the code; live has no deck and one 19-character canvas).** A deck has seven layouts (title, section,
  bullets, two columns, chart, picture, quote), bar and line charts, at most 8 points a slide and 30 slides; one
  built-in design or the company's template; no tables, shapes, timelines, process steps, big numbers, icons, slide
  numbers, footers, transitions or sections. A deck is made only from words in Decks or the chat's deck tool: never
  from a document, a canvas, a file (PDF, Word, Markdown, a .pptx), a report or a dashboard; an existing .pptx can be a
  template but never opened and revised. Nothing checks that the words fit their boxes. The canvas holds a document or
  code, exports Word, and its versions cannot be compared.
- **Fix.** Decks: layouts for agenda, comparison, table, timeline, process, big numbers, cards, picture with text and
  closing, drawn with PowerPoint's own tables and shapes so they stay editable; pie, doughnut, area, stacked and
  scatter charts; several built-in designs (colour, fonts) beside the company's; slide numbers, footers, sections,
  transitions, links; text fitted (a slide that overflows is split or shrunk, measured on the layout's boxes); made
  from words, an outline, a canvas, a file, a report or a dashboard, the model planning the outline first; a .pptx
  opened, read and revised in place (its slides kept, ours changed). Canvas: a slides kind (a deck in the chat, made
  and changed beside it), versions compared, exports as Word, PDF, Markdown and PowerPoint, the model's edit to a
  selection.
- **Proof.** Tests that each layout and chart opens in a .pptx reader with its parts in place (OOXML schema checked,
  text in its boxes), a revised .pptx keeps the slides it was not asked to change, decks made from each source, and
  screenshots of a made deck in each design.

### 10. Fewer, clearer tools (asked 2026-11-26)

- **Today.** Things that do the same job under different names: the chat's Canvas (documents, code) and its Decks tool
  (slides) both write beside the chat; Scheduled tasks and Agent Studio both run work on a schedule (Studio already
  imports a task); Plans (a chat's steps on a board) and a project's goals and tasks track the same work; "studio" names
  three pages (Code Studio, Agent Studio, Media studio); "Tools as code" sits among the tools though it is a way of
  calling them.
- **Fix (chosen by the user 2026-11-26).** Canvas holds documents, code and slides: a slides canvas is a deck, shown in
  Decks too, and the Decks chat tool goes. Scheduled tasks become Automations' schedule trigger, each task moved to a
  workflow by the upgrade, the /tasks page gone (the routes Code Arena calls keep answering). A plan is its project's
  task board; a chat outside a project keeps its plan in the chat. Code Studio is Code, Agent Studio is Automations,
  Media studio is Media; Tools as code moves into the tool-mode setting.
- **Proof.** The upgrade test moves tasks and plans with nothing lost (counts and each field), Code Arena's routes answer
  as before (both clients), Vitest and Playwright on the renamed pages, the manual and help updated.
- **Done.** Canvas holds slides (v8.2's decks commits); the renames and the tool mode (156d1499); tasks into Automations
  (e7d60731, 6d402cc1: a task is the workflow of its id with its runs, chats, webhook and secret; `/api/hooks/<id>`
  and Code Arena's `/scheduled` answer from workflows; a kept schedule saves past the limits; upgrade tests); plans into
  projects (852a5d66: a project chat's plan is its goal and tasks, tasks with a status, owner, dates and waits, a
  board; upgrade test). Left: Playwright on the renamed pages once a v8.2 stack runs.

### Order

1 (the baseline first: it is running), 2, 3, 4, 5, 6, 7, 8, 9, 10; each committed and pushed on v8.2, `origin/v8.1` merged in
between; then every suite, the compliance check, release-scan, the upgrade from 7.x and 8.x, and (when the installer,
compose or the bundle changed) the offline scenarios, before 8.2.0.

## Next (after v8.2.0)

Left of v8.2 (released 2026-11-26), each to do:

- **Item 1.** The 745 tests coverage per test found running only lines others run
  ([coverage-per-test.md](measurements/coverage-per-test.md)): each looked at, cut where no rule of its own is left.
- **Item 8.** Playwright on a v8.2 stack with a real model, and the Automations schedule spec against it.
- Done since 8.2.2: every export under 2 s on a million requests (the ledger's hourly rollup, `$__requests`, and its times' sketch, `$__spread`), the truth audit on live (and the 60 GPU queries it found failing), goals' contribution checked
  by hand on live ([projects.md](measurements/projects.md); no goal on live yet), the prompt log's requests whole in
  the data export, Accounting narrowed by person, group, project, model, source and kind, the usage exports by model,
  source and project.

## v8.3 (asked 2026-11-26)

Branch `v8.3` from `origin/v8.2`; `origin/v8.2` (then `origin/main` once 8.2.0 is tagged) merged in often. The
framework is its own repository, `Binchitects/farzan-arena-plugin-framework` (MIT): the manifest's schema, the host
API's contract, the SDKs (TypeScript for the UI and for plugins' servers on Node 22), the CLI (`arena-plugin`: init,
build, test, package, sign, verify, publish, dev), docs, examples and a conformance suite. Its plan,
`docs/plan.md` there, holds the architecture, the isolation and security models and the API's versioning; this
section is Arena's side of it.

Headlines: **plugins with code, pages and access to Arena, installed like today's**; **a plugin that breaks takes
only itself down** (the chaos plugin crashes, hangs and eats memory while everything else answers, then is turned
off by itself); **grants an admin can read**: what each plugin may reach, for which groups, and everything it did.

### Plugins v2 extended, not replaced

- **Today.** Plugins v2 is declarative: an OpenAPI document or an MCP server (remote, or Python run per call in the
  sandbox), sign-in, writes, settings, skills, assistants, safeguard rules, toolsets, task templates; catalog with
  SHA-256 and a signed index, grants at install and at updates, group settings, pinning, rollback, health, a tool off
  after 25 failures. An install is an `McpServer` row (`Plugin`, `Manifest`, `PluginSettings`, `PluginPermissions`).
  No plugin code runs, and there is no UI, event, hook, job or data API for plugins.
- **Fix.** One manifest (`apiVersion: arena.plugins/v3`, a superset of v2), one installer, one admin page. New tables
  only (not more columns on `mcp_servers`): `plugin_states` (on, off or tripped and why, the signer, a dev install's
  owner), `plugin_publishers`, `plugin_managers`, `plugin_store` (plugin-wide or per person, with quotas),
  `plugin_events` (at-least-once delivery), `plugin_jobs` (claimed as Automations' are), `plugin_package_blobs`.
  Grants stay where v2 kept them (the install's granted permissions: `scope:` and `host:` keys beside v2's);
  enablement per group is Admin → Tools' access for the plugin's tool row, as for any tool. A migration moves every installed v2 plugin
  into them (manifest rewritten with `apiVersion`, grants carried), with an upgrade test from 7.x and 8.x data.

### The runtime: `plugins`, a service with no network

- A new feature `plugins` (deploy/features, its compose profile; on by default) runs `deploy/services/plugins`: a
  supervisor on `node:22-alpine` (already on this machine), `network_mode: none`, a read-only root, no capabilities
  but SETUID, SETGID and KILL, its memory, CPU and process caps, no Docker socket. The app reaches it over a unix
  socket on the `plugins` volume (Kubernetes: TCP with a key, and a NetworkPolicy with no egress).
- One worker process a plugin, its own uid, its own 0700 folder, rlimits (CPU seconds, processes, open files, file
  size, no core), a V8 heap cap and a resident-memory watchdog, a deadline per call, a bounded queue; started again
  with backoff after a crash. Probed 2026-11-26 in `node:22-alpine`: a heap past its cap aborts, a busy loop is
  killed at its CPU limit, `fetch` fails with ENETUNREACH, the worker runs as its own uid.
- The breaker: 5 failures in a row, or half of the last 20 calls in 10 minutes, turns the plugin off, tells its
  admins, audits `plugin.auto_disabled`.

### The host API, and access

- `/api/plugins` (admin) and the runtime's calls into the app reach one dispatcher: the plugin's granted scopes ∩ the
  acting person's permissions and features ∩ the plugin enabled for their groups. Areas in v1: chats, projects,
  models (through the gateway, as the person), knowledge, files, people and groups, settings, storage, `http.fetch`
  (by the app, to granted hosts only), notify, audit. Events and hooks (observe, or modify with its own grant) with
  deadlines; jobs on cron; code-defined tools for models (they ask first when they write); routes under
  `/api/p/{plugin}/...`, each declaring its access as every route does (EndpointAccessTests).
- New permissions: `plugins.grant`, `plugins.enable`, `feature.plugins.develop` (dev installs, one's own only). Plugin
  scopes are their own catalogue, not entries of `Permissions.All`.
- Every install, grant, enable, disable, auto-disable, setting, outward call, write and denial is audited `plugin.*`.

### The UI

- Slots in the web: pages (`/p/{plugin}/{page}`) and their menu items, panels (chat sidebar, project, admin), settings
  screens, chat composer and message actions, Code Studio and Code Arena panels. Each is an iframe served by the app
  under `/plugin-ui/{plugin}/{version}/` with the preview's CSP (an opaque origin, `connect-src 'none'`), reaching
  Arena only through a checked `postMessage` bridge, inside an error boundary with a load deadline, a heartbeat and
  a rate limit.
- Admin → Plugins: what each plugin asks for and was granted (in words), per-group enablement, managers, state and
  the reason it is off, health, its audit, the trusted publisher keys and whether unsigned packages may install.

### Proof

Tests that break a plugin on purpose, one per item: isolation (another plugin's folder, the network, the socket),
timeouts, resource limits (heap, CPU, fork bomb, file size, open files), crash containment (exit, throw, garbage on
its output), automatic disable (and turning it back on), UI error boundaries (throws, never loads, floods the bridge,
tries the top window, cookies and the API). The framework's conformance suite run against Arena. The upgrade from 7.x
and 8.x with installed v2 plugins. The offline scenarios, since compose, the features and the bundle change.

### Order

Done (2026-11-26, on `v8.3`): 1 to 6, and of 7 the migration with its upgrade test, compose, the feature, Helm, the
docs and the compliance control (OPS-03); the framework released as v0.1.0. To do before 8.3.0: the whole Llm.Tests
run, the offline scenarios (compose and the bundle changed), release-scan and image-scan, the upgrade from 7.x and
8.x on a real install, the framework's 0.1.1. Done since (2026-11-27): IDE panels (Code Studio's Code page and each
review), the after_model and before_store hooks and person.created, with the framework's 0.2.0, which runs every
extension point its manifest takes.

1. The framework's contract and CLI (its repository). 2. Its server SDK and harness. 3. The runtime service and its
chaos tests. 4. The registry, the tables and the v2 migration, the host API, tools, routes, events, hooks, jobs,
audit. 5. The UI slots, the bridge, the error boundaries, the admin pages. 6. The UI SDK, `arena-plugin dev` and
`publish`. 7. Compose, the feature, Helm, the offline bundle, docs; every suite, the compliance check, release-scan,
image-scan, the upgrade from 7.x and 8.x, the offline scenarios; then framework 1.0.0 and, after 8.2.0, Arena 8.3.0.

### Engines (asked 2026-11-26, in 8.3.0)

Newest versions of the engines' images, and four engines more: TokenSpeed, FreeToken, Unsloth and Ollama.

- **Where they stand.** vLLM v0.34.0, SGLang v0.5.23, LMDeploy 0.18.0 and Strata 0.2.22 are their latest releases;
  llama.cpp runs the floating `server-cuda` tag (the live stack's copy, from 2026-11-25) and vLLM's PyPI build
  0.31.0. Fix: llama.cpp pinned to a build tag (`server-cuda-b12767`, llamacpp and embed), the PyPI build to v0.34.0;
  the local `server-cuda` tag is never moved (the live stack runs it).
- **The new kinds**, each run by the same supervisor as vLLM (one server a model, on its GPUs), its own feature and
  compose profile (off until asked for), Helm Deployment, launcher (`services/KIND/serve.py`), fake for tests, the
  key by the environment only (IAM-08), readiness on `/health`, its load from `/metrics` where it has one:
  - **TokenSpeed** 0.1.1 (LightSeek, MIT): weighed and left out (2026-11-26). Its image, the latest release, fails as it
    starts: `flashinfer-jit-cache` 0.6.18 against FlashInfer 0.7.1rc2 (and with the version check skipped, the two do
    not fit: a function one asks is not in the other), so it never serves. Its release candidate rc-377b78 (9.1 GB)
    was not tried. Back once a release serves (its launcher and wiring are in git: be23631c).
  - **FreeToken** 0.2.3 (FlashML, Apache-2.0): MoE models with experts in RAM on one GPU, GGUF or snapshots;
    `ft serve`; built from PyPI on CUDA 13 (its kernels compiled in the image, nothing at first use).
  - **Ollama** 0.40.18 (MIT): GGUF files of the library made into its models with no pull; it has no key of its own,
    so its launcher fronts it with one, else it is not a managed engine.
  - **Unsloth** (Apache-2.0, beta): weighed and left out (2026-11-26). Its server is Unsloth Studio, an application with
    its own accounts and passwords and the keys it mints itself (`sk-unsloth-`), which cannot take the engine key; its
    image (10.5 GB) carries JupyterLab (a shell on the GPU host) and a Cloudflare tunnel and checks from the internet
    whether its port answers; and what it serves runs on its prebuilt llama.cpp, which Arena runs already, newer.
    Unsloth's own GGUF files (the library's `unsloth/`) run on llama.cpp, Ollama and FreeToken.
- **Where it stands** (2026-11-26): FreeToken and Ollama done and run for real on the RTX 3090 (SmolLM2-135M from the
  library: the key asked, answers through the launcher; FreeToken's first start compiles its kernels, about 3 minutes);
  llama.cpp pinned to b12767 (1.1.0-dev, every preset key the app writes still a flag; run for real); the vLLM PyPI
  build pinned to 0.34.0 (the same vLLM, torch and GGUF plugin as arena-vllm; not rebuilt here). TokenSpeed left out (above).
- **Proof.** Each launcher's arguments, key and GPUs (test_engine_launchers.py), its kind's settings in the app
  (EngineKindTests, VllmBackendTests, the advisor), the form (engine-fields), parity with Helm, and each engine run
  for real on this machine's GPU with a model of the library. The images scanned, the bundle and offline scenarios
  made again.

## v8.4 (asked 2026-11-30)

Branch `v8.4` from `origin/main` (8.3.0), in its own worktree; pushed after every step, merged into main for 8.4.0.
The user's words: "a huge improvement in farzan graph, … rename it to core-intel and bring company knowledge and data
under it", scopes with their own access ("a scope for some branches of a product … many repositories and documents and
data sources"), a scope set and locked in a session or chat, a semantic_search that answers scope-wide questions, and a
wiki that searches all of Core Intel with filters on scope and source.

Headlines: **Core Intel, one place for the company's code, documents and data**; **scopes**: product v3.3 is these
repositories at these branches, these document spaces and these databases, with its own readers and admins; **a chat
locked to a scope** answers only from it, and says so on the screen.

Decided with the user (2026-11-30): a scope only narrows (a reader sees its sources only where each source already lets
them read: GitLab's rights, a knowledge source's readers, the data permission and connection access), so no control is
weakened; the Rust Code Arena (Binchitects/code-arena) is changed and released with the new names, as no old name stays;
retrieval is measured on our own repositories (farzan, code-arena, farzan-arena-plugin-framework) as one product scope.

### 1. The rename: Farzan Graph is Core Intel, `core-intel` inside

- **Today.** People read "Farzan Graph" (branding.env `CODE_INTEL_NAME`, `Brand.CodeIntel`, docs, the web); inside it
  is `code-intel` (v8.0's rename from Argus): 350 files say `code-intel`, 308 `CodeIntel`, 145 `CODE_INTEL`.
- **Fix.** `CORE_INTEL_NAME=Core Intel`, `Brand.CoreIntel`. Inside: `src/CoreIntel` (namespace `CoreIntel`),
  `src/core-intel-web`, the service, container, profile, feature, image `ghcr.io/binchitects/farzan/core-intel`, data
  folder and volume `core-intel`, `CORE_INTEL_*` environment, `CoreIntel` settings section, `/api/core-intel/*` and the
  host `core-intel`, the MCP server `core-intel`, the chat tool id, permissions `core-intel.*` and
  `settings.core-intel`, metrics `core_intel_*`, Helm values `coreIntel`, `/api/info` `coreIntelUrl`, Code Arena's
  `coreIntelUrl` and `coreIntelTools`, the index's `core_intel_meta`. Released changelog sections keep their names.
- **Upgrade.** As v8.0 did for Argus: the installer renames `.env`'s keys on their lines and keeps a host an older
  install chose (`CODE_INTEL_HOST=argus` stays the host's value), carries the feature, renames the data folder and the
  volume (back on a rollback); the Kubernetes claim and address kept; the app's database renames its stored names in a
  migration with Down (tool id, permissions, access rules, settings, tool history, people's MCP entries); the index
  migration 029 renames its meta table. Upgrade tests from 7.x and 8.3 data; the offline upgrade scenario.

### 2. One model of sources

- **Today.** Repositories and packs live in Core Intel's index (SQLite, the GitLab ACL in SQL); company documents in
  the app's knowledge sources (Confluence, SharePoint, GitLab wikis, folders, websites, uploads: `knowledge_*`, readers
  per document); data in Ask your data's connections. Three lists, three searches, joined only in the wiki's page.
- **Fix.** `core_intel_sources` in the app's database, one row per source with a stable id and a kind: `repo`
  (a GitLab project, the branches and tags it is indexed at), `documents` (a knowledge source, its spaces), `data` (a
  data connection, its schemas), `pack` (an installed knowledge pack). Kept in step with what exists (a repository
  indexed, a source added, a connection made, a pack installed); Admin → Core Intel → Sources lists them all with their
  state. The stores stay where they are; one access check per kind (code: GitLab and the app's rules; documents:
  readers; data: the permission and connection access; packs: everyone); one fusion of their results.

### 3. Scopes, with their own access

- **What a scope is.** A name, a description, and items: a repository at refs (branch, tag, or a glob), a document
  source (all, or some spaces), a data connection (all, or some schemas), a pack. A scope may derive from another
  (`v3.5` from `v3.3`): it takes the parent's items, adds its own, and replaces the refs it names; a derived scope's
  access is its own. Cycles refused.
- **Access.** Each scope has readers and admins: people, app groups, directory (LDAP) and SCIM groups, and the
  company sign-in's (OIDC) groups. Admins with `core-intel.scopes` manage every scope; a scope's admins edit it and
  its access. Reading needs scope read **and** each source's own access (above).
- **Enforced everywhere.** The app resolves a scope for a person (`/api/core-intel/scopes/{id}/resolve` for Core
  Intel, as `/api/authz/code` is asked today) into the index rows (repository at a ref), document sources and
  spaces, data connections and packs; Core Intel narrows the identity's allowed rows to them for all 34 tools (a
  catalog test fails for a tool with no scope decision: the graph tools never show an edge or name outside it), and
  the app narrows knowledge search, data questions, the wiki, chats, agents and `/api/code-arena/*`.
- **Never leaks.** A scope the person cannot read and one that does not exist answer the same ("no such scope"); lists
  show only readable scopes. Audit: `core-intel.scope.*` for every change of a scope and its access, and
  `core-intel.scope.denied` for every refused use.
- **UI.** Admin → Core Intel → Scopes: the list, a scope's items (picked from the sources, refs from the index), its
  parent, its readers and admins, what it resolves to for a person ("what would Ana see?").

### 4. A scope in a chat or session, locked

- Set from the chat (the composer's scope menu, or "/scope v3.5"), a project (its default scope: every chat in it
  starts there), Code Arena (the session's scope, synced with the chat) and an MCP session (the `Core-Intel-Scope`
  header of the client's config, or the `scope_use` tool, which locks it for that session).
- Locked: retrieval, every Core Intel tool, the knowledge and data tools, and citations stay inside it. The model
  cannot leave it: a tool argument naming another scope is refused; only the person can switch, explicitly (the menu
  or `/scope`), to one they may read, and the chat records the switch. The header shows the active scope; each
  answer's citations say their source.
- Resolved on the server from the chat, project or session, never from what a model writes.

### 5. Retrieval that answers scope-wide questions

- **Measure first.** A question set on our own product scope (farzan, code-arena, plugin framework): questions that
  need the whole scope ("how does a chat message reach the model and back", "what does an upgrade touch"), each with
  the files that answer it, taken from the docs' links and from commits (evals/README's rule: never from memory),
  frozen dev/test split. Measure today's `semantic_search` (one vector per public symbol from its signature and doc,
  no bodies) and `search_code`: recall@10 and nDCG of the answer files, and answers judged by a model with the
  references.
- **Candidates**, each kept only if the numbers say so: hybrid lexical (FTS5 BM25) and vector search fused (RRF), a
  reranker; chunks of code that follow symbols and of documents that follow headings; summaries per repository and
  per module built at index time (a map of the scope) searched first; query decomposition for broad questions; graph
  expansion over the symbol graph and repository links. The numbers, before and after, in the changelog and
  docs/measurements/retrieval.md.

### 6. The wiki searches all of Core Intel

- One search over code, documents, data and packs, fused and ranked, with filters on scope (only the readable ones;
  the active one by default) and source (repository, documents, data source, pack; each named source), within the
  person's access; a page per source kind kept.

### Proof

Upgrade tests (7.x and 8.3 to 8.4: every index, pack and setting kept, the old names gone), the installer's upgrade
and rollback, the offline upgrade scenario; a leak test per surface (search, each tool, the wiki, chat, agents, Code
Arena, MCP) where a scope a person cannot read gives the same answer as none; audit rows checked; the retrieval
numbers; every suite, `./arenactl check compliance`, release-scan.

### Order

1. The rename and its upgrade (tests, installer, Helm, Code Arena's repository). 2. The sources' model. 3. Scopes, their
access, the resolve, the audit, the admin UI. 4. Enforcement in Core Intel's tools and in the app. 5. The scope lock in
chats, projects, Code Arena and MCP. 6. The retrieval baseline, then each candidate measured. 7. The wiki. 8. Every
suite, the offline scenarios, the release.

Done (2026-12-01, on `v8.4`): 1 to 7. Code Arena's side is its own branch, `core-intel-names` of Binchitects/code-arena
(the names, `coreIntel.scope`), released with 8.4.0. Measured (docs/measurements/retrieval.md): `semantic_search` from
nDCG@10 0.377 to 0.536 (test split); passages, a reranker, graph neighbours, folder lifts and a folder map left out.

Left for after 8.4.0:
- Retrieval: questions that span repositories (every question of the set answers from one repository), and a scope that
  is a small part of a larger index; query decomposition (a model call before each search) not measured.
- A scope's repository narrowed by folders (only by refs today); Code Arena's `/scope` command (the setting
  `coreIntel.scope` and Core Intel's `scope_use` today); the scope of a synced chat sent by Code Arena on its own.

## v8.5 (asked 2026-12-01)

Branch `v8.5` from `origin/main` (8.4.0, d0a272bd), in `~/arena-v8.5`; pushed after every item (`git push -u origin
v8.5`), origin/main merged in whenever it moves (8.4.x lands there first), merged into main for 8.5.0. A
quality-of-life release: the admin area in four sections, a security section in one place, the prompt log read and
reported on, costs that add up again, runs that reach their answer.

Headlines: **the admin area in four sections, with Security in one place** (every scanner and policy, the
configuration's review, GRC); **reports on any filtered prompt log** (a person's prompting skill, injection attempts,
blocked prompts, tokens, models and cost; one prompt against the whole history); **runs that go on to their final
answer**, their tool calls folded into one line. Costs recalculated over the whole history, network controls, MCP
2026-07-28, labels and watermarks, built-in groups, fonts and safe Python come with them.

Items 3, 4 and 9 are new uses of personal data (a person's prompting judged, their requests judged against their
projects, who exported what): each brings its controls, and **Your account → Your data** says so.

### 1. The admin area in four sections

- **Today.** The Admin tab has People, AI, Core Intel, Governance and System (app/nav.ts); Safeguards sits in AI,
  Prompt log, Feedback and Broadcasts in Governance, Storage in System. Monitoring's tab (Overview, Dashboards, Line,
  Monitoring, Alerts, Logs, Traces, Quality, Accounting) stays as it is.
- **Fix.** Four sections:
  - **Organization**: People, Groups, Access, Sign-in, Broadcasts, Feedback.
  - **Infrastructure**: Models, Tools, Plugins, Storage.
  - **Security and Setup**: Settings, Safeguards, Security (item 2), Audit log, Prompt log.
  - **Core Intel**: Knowledge, Data sources, Packs, Code (Indexing, Scopes and Explore as its tabs).
  Every page has one home (checked against routes.tsx in full, the deployment page included); Compliance becomes
  Security's GRC tab and Indexing, Scopes and Explore become Code's tabs. A merged entry shows for any of its tabs'
  permissions (`anyOf`), each tab keeps its own gate and feature: a person with only `compliance.read`, or an
  install without Code, still reaches GRC, and Scopes stays open without the `core-intel` feature; `/scopes` for a
  scope's own admins (not the app's) stays as it is. Old addresses
  redirect (`/admin/compliance/*` to `/admin/security/grc/*`, `/admin/indexing` to
  `/admin/code`, …), links inside the app, the help, the command palette, the admin assistant's map and the docs
  point at the new ones. No page shown twice.
- **Reuses.** The pages as they are; only the nav, routes and tabs move.
- **Proof.** nav.test.ts: every admin route is in exactly one section, every old address redirects, a person with
  one tab's permission sees the entry and only that tab; Playwright with axe over the four sections.

### 2. Security, in one place

- **Today.** The pieces are spread: safeguards' prompt-injection rules (Admin → Safeguards), SkillSpector's skill
  checks (Settings → Chat), the code scanners and advisories (Admin → Security, `reviews.admin`, only with Code on),
  GRC and compliance (Admin → Compliance), the prompt log (Governance).
- **Fix.** Admin → Security with tabs:
  - **Overview**: one page of the state: scanners installed and their last runs, advisories' age, open findings,
    safeguards' blocks this week, skills held, controls red or amber, and the configuration's review (below).
  - **Scanners and policies**: prompt scanning (the safeguards' injection and jailbreak rules: on, which templates,
    the judging model; a link to Safeguards for the rules themselves), skill scanning (SkillSpector: on, refuse
    unsafe, held skills with Allow), tool and pack scanning (an MCP server's and an API's tool descriptions checked
    for injection when added and when they change; a pack checked when installed), prompt quality (the ready-made
    quality ask on a schedule, item 3), code scanners and advisories (today's settings).
  - **Configuration review**: a check of the settings against good practice, each with why and how to fix it
    (network lists empty, 2FA not required for admins, master key in use, prompt log off, no backup, retention
    forever, TLS checks off on a tool, scanners off, plugins with network, …), each mapped to the controls it
    serves, its result a GRC evidence item.
  - **Code findings** (today's Security page), **GRC** (today's Compliance page), and a link to the Prompt log.
- **Reuses.** v7.4's security page, scanners, advisories and compliance center; the safeguards and SkillSpector as
  they are. Nothing rebuilt, settings moved where people look for them.
- **Proof.** API tests of the configuration review per check (each red on a seeded bad setting, green on fixed);
  the tab shows only what the person may read; the compliance check list gains the review's controls.

### 3. Prompt log analysis and reports

- **Today (v8.2 item 7).** **Write a report** writes on the filtered lines (up to 2,000) with a ready-made ask;
  **Report** counts by model, person, tag and day. No filter by model, project, verdict or key; no tokens or cost
  in the written report; no single prompt read against the rest.
- **Fix.** Filters added: model, project, key, group, verdict (passed, blocked, masked, warned, injection
  suspected), surface, time range, tags, text. A verdict comes from the safeguards' events joined to the line by
  request, chat and message (a message refused before it reached a chat is a line of its own, from its event). The
  counts are of every filtered row, never only the 2,000 lines the model reads. **Analyse** on the filtered set: the counts first, from the rows
  (tokens in, cached and out, models, cost, blocked and injection-flagged prompts, per person and per day), then the
  model's reading (prompting skill and prompt quality with examples, injection attempts and what they tried, topics,
  out-of-plan use, item 4). On one prompt: **Analyse against history** (the person's whole log, or the filtered set):
  is it like their usual, new, a repeat, an escalation. A report exports as PDF, DOCX, XLSX, Markdown and CSV with
  item 9's label and watermark; audited (`prompts.report.written`, with filters, model and counts).
- **Proof.** A seeded log with known counts: the report's numbers equal the test's own; a person without
  `prompts.review` gets nothing; one prompt's analysis sees only what its reader may; the audit line.

### 4. Usage outside the plan

- **Today.** A key may belong to a project (v8.2, `ApiKey.ProjectId`) and a forced project rides on people and
  groups; a person's own key with no project puts nothing anywhere.
- **Fix.** Every request carries a project: a chat's or session's project, its key's project (as today; its owner
  may now set it on their own key), and **per request** the `X-Arena-Project` header or the `metadata.project`
  field (a project the key's owner belongs to; else refused with why). A request with no project is **judged** by
  the model for small steps on its content against the person's projects (their names, descriptions and goals):
  related to one (it is put there, marked inferred), or **not project related**, with a sentence why; API-key
  requests are judged the same way and never marked unrelated by default. Judged in the background, batched, on
  the request's own words as the prompt log keeps them (the summary where there is one); a request whose words are
  not kept (the API prompt log off, a model left out, retention past) is **not judged**, never unrelated.
- Shown and filtered in the prompt log, Usage, Accounting and project pages (project, and how it was set: chat,
  key, header, inferred, none).
- **Proof.** API tests for each source of a project (key, header, metadata, a project the person is not in
  refused), the judging on seeded prompts (related, unrelated, API key with project-like content), an upgrade test
  for any new column.

### 5. Costs recalculated over the whole history

- **Today.** Settings → Prices → **Recalculate past costs** works on a picked range of days, by default only costs
  booked as free; it runs in one request. The user's history has wrong costs (to be measured on live first: which
  rows, by how much, why).
- **Fix.** **Recalculate the whole history** (or a range), from the current prices and settings: a background job
  in batches, resumable (it keeps where it got to; a restart or a stop goes on from there), with its progress; a
  dry run first that shows the old and new totals per model, person and month; then the run; then **the cost report
  before and after** (PDF, XLSX, CSV). Each run audited (`usage.recalculate`, old and new totals, rows changed). The
  cause of the wrong costs fixed where it is.
- **Proof.** Tests on a seeded ledger (prices changed, cached tokens, media, sub-agents), the job stopped and resumed
  giving the same totals. Live is measured read-only now (what is wrong and why); the recalculation runs there after
  the 8.5.0 upgrade, with the totals before and after in the changelog.

### 6. Network access controls

- **Fix.** In Settings → Network access, as a page of Security and Setup:
  - **API keys**: who may make keys (everyone, some groups, admins), from which addresses each key may be used (a
    key's own list, and a default for all), and a key's use from a new address noted.
  - **Blocked addresses**: the block list, plus addresses blocked by themselves (repeated failed sign-ins, the
    rate limit's offenders, safeguard strikes) with when, why and until when, and **Unblock**.
  - **Admin and root addresses**: allowed addresses for admins and the owner (break-glass: the installer's
    `arenactl unblock` and a console sign-in on the host stay); the save is refused when it would lock out the
    person saving or leave no owner able to come in, and a new list must be confirmed from inside it within ten
    minutes or it goes back.
  Every change audited (`network.*`).
- **Proof.** API tests for each list, the auto-block and unblock, the lock-out refusals and the revert, the
  gateway refusing a key outside its addresses, the Traefik authz route.

### 7. MCP 2026-07-28 (read as "MCP 2.0") in Tools

- **Today.** Arena MCP serves Streamable HTTP with protocol 2025-06-18 (and 2025-03-26, 2024-11-05); servers Arena
  connects to are spoken to the same way. No HTTP+SSE transport.
- **Fix.** The newest revision, 2026-07-28 (its changelog read on modelcontextprotocol.io on 2026-12-01; 2025-11-25
  is between), for the endpoints Arena serves (Arena MCP, Core Intel's MCP) and the servers it connects to: no
  initialize handshake and no session (the protocol version, client capabilities and client info in each request's
  `_meta`, server info in each result's), `server/discover`, the `Mcp-Method` and `Mcp-Name` headers (checked:
  HeaderMismatch), `resultType` on every result, `ttlMs` and `cacheScope` on lists, tools listed in a fixed order,
  `subscriptions/listen` for list changes, multi round-trip requests (`input_required`) for a tool that asks the
  person, the renumbered errors (-32020 to -32022). A client is answered in the revision it speaks: 2025-06-18 and
  older stay while Code Arena, Claude Code and Qwen Code still send them (said in docs/mcp.md). **The scope lock
  without a session:** `scope_use` returns a server-minted handle, and the lock is kept on the key or token (and the
  `Core-Intel-Scope` header) rather than on a session, as the revision says state should be.
- **Proof.** Protocol tests per revision for the client and the server, a stateless server behind two replicas,
  and Code Arena, Claude Code and Qwen Code connecting.

### 8. "AI can make mistakes. Double-check answers."

- One component under every model answer: the chat (web and rooms), Code Studio, agents and Agent Studio runs, the
  wiki and Ask your data answers, decks, written reports, the admin assistant, Code Arena's synced chats, and in
  every export of an answer (a footer line). Its words a setting (Settings → Chat), translated.
- **Proof.** Vitest per surface; an export test per format; Playwright on the chat.

### 9. Labels and watermarks on what leaves Arena

- **Fix.** Settings → Exports: a **visible label** (classification such as Internal or Confidential, the owner,
  free words) on each page or sheet, and an **invisible watermark** per export (who, when, an export id, signed with
  the app's key): PDF (metadata and an invisible text layer), DOCX and XLSX (custom properties and a hidden part),
  CSV (a comment line or column, as set), images (metadata and a pixel watermark that survives a re-save), Markdown
  and HTML (a comment). Each export kept in `export_marks` (id, who, what, when, a hash). **Who exported this?**
  (Security → Exports): drop a leaked file, its marks read and checked, the export it came from named.
- **Proof.** A test per format that the mark survives open-and-save (and a JPEG re-save for images) and is found by
  the lookup; a forged mark refused; the audit lines.

### 10. Built-in groups

- **Fix.** Groups that always exist and cannot be removed: **Administrators** (everyone with the admin role),
  **Windows** (people whose account is an Active Directory account: directory sign-in against AD, or company
  sign-in from Entra ID or AD FS),
  **Directory**, **Company sign-in** (OIDC or SAML), **Local accounts**, **API users** (people with a key) and
  **Guests**. Membership of all but Guests follows the person (kept on every sign-in and change); **Guests** is the
  default group for new people unless the admin ticks other default groups. A built-in group starts with no tools,
  models or limits of its own, so nobody's access changes on the upgrade; the admin gives each group what it may do
  (what Guests may do is the user's to decide). The migration makes them and fills
  them for existing people (Guests only for those in no app group), with Down.
- **Proof.** An upgrade test from 8.4 data (people kept, the groups filled, defaults right), API tests per kind of
  sign-in, the delete refused.

### 11. Fonts in the canvas

- **Fix.** The canvas (its HTML, document and chart previews, and the pictures it renders) gets fonts for every
  language Arena speaks, served by the app (never a CDN): Vazirmatn (Persian and Arabic), Noto Sans and Noto Serif
  (Latin, Cyrillic, Greek), Noto Sans Arabic, Hebrew, Devanagari, Thai, Noto Sans SC, TC, JP and KR (subset woff2),
  Inter, JetBrains Mono, plus a few popular OFL families (Roboto, Open Sans, Lato, Source Serif). OFL or Apache only,
  in THIRD-PARTY-NOTICES.md. **The download needs a yes**, with each family's size said first.
- **Proof.** A render test per script (no tofu), the fonts' licences checked by licence-check.

### 12. Python in safe mode

- **Today.** Each run starts afresh, one CPU, no network, a time limit.
- **Fix.** Safe mode on by default: memory and process limits, a read-only root with only the working folder
  writable, no new privileges, a seccomp profile that refuses ptrace, mount and raw sockets, no network unless a tool
  or an admin allows it for that run, output size capped; where it cannot be applied it says so. Measured: tools as
  code (`run_code`, the default for larger models, which calls the chat's tools back), the science lab's checks and
  the quantum lab, the studio's media steps and Ask your data's charts run the same as before.
- **Proof.** Escape tests (network, writing outside, fork bomb, memory hog, reading the host), the lab, studio and
  data suites before and after.

### 13. Tool calls folded in the chat

- **Fix.** Consecutive tool calls show as one line ("Searched code 4 times, ran Python twice, read 3 files"), with
  their state; opened, each call with its arguments and result, as today. The final answer stays first-class; a
  call that failed or asks the person is never hidden. The same in Code Studio, agents and Code Arena's synced chats.
- **Proof.** Vitest of the folding (runs, a failure inside, a question inside, sub-agents), Playwright on a long run.

### 14. Runs that reach their final answer

- **Today.** Tool calls per answer 8 (Settings → Chat), longest answer 15 minutes, and other limits to be listed:
  the gateway's and engine's timeouts, the output's longest, compaction, sub-agents' own caps, Code Arena's and
  Agent Studio's steps.
- **Fix.** Every limit that ends a run listed (in docs/chat.md); the run goes on until the model answers: when a cap
  is reached the model is told and asked to finish, the context is compacted rather than cut, a stream that drops is
  resumed; the guards are against real loops only (the same call with the same arguments repeated, no progress in N
  rounds, the person's credit, a hard ceiling an admin sets), and an answer stopped by one says which and offers
  **Go on**.
- **Proof.** Long multi-tool tasks (40+ tool calls, a sub-agent tree, a compaction in the middle) that end with an
  answer; a loop test that stops; the limits' tests.

### Proof for the release

Every suite, the upgrade tests, the offline upgrade scenario from the 8.4.0 bundle where the installer, compose or
bundle changed, the live upgrade with the bundle, the outside-in suites, `./arenactl check compliance`,
`tools/release-scan.py`.

### Order

The items in their numbers' order, each committed and pushed with its tests; live is shared with other releases, so
it is upgraded once, at the release, with the bundle.

Done (2026-12-02, on `v8.5`): 1 to 10 and 12 to 14. As built, beside the plan above:
- 2: the configuration review is the compliance center's checks (eight new, each evidence in GRC); tool scanning reads
  every MCP server's and API's tool words on demand and in Test; packs keep their SHA-256 check at install (no scan of
  their text). `security.read` is new (the Safety and Compliance officers, the Security reviewer template).
- 4: the key's project existed (v8.2): its owner now moves it; the judge reads the prompt log's line of the same person,
  key and model (first in, first out), a chat's question for a chat.
- 5: the recalculation needs `settings.manage` (it needed `usage.read`); measured on live, read-only: 218 parts of chat
  answers have no cost and October's answers are booked at $0.49 against $0.63 at today's prices; 227 ledger requests
  differ. The run on live waits for the 8.5.0 upgrade.
- 6: a key's own address list and "a key used from a new address" are left: one list for all keys.
- 7: the 2026-07-28 revision (read as MCP 2.0); Core Intel's SDK (2.2.0) speaks it already; Arena's client takes no
  `subscriptions/listen` (it asks for lists again) and gives tools no input (`input_required` fails the call with why).
- 9: no pixel mark in pictures (metadata and the hash only).
- 11: the fonts are in the preview runner (pages, components, pictures and diagrams), by their plain names too; 16
  families (yes given 2026-12-05). Lato has no variable package: left out. Pictures Python draws keep the sandbox
  image's Noto fonts (Vazirmatn not added there). A page with Tailwind gets Tailwind's own font stack unless it names one.
- 12: no network per run (the sandbox has none at all); the shared `/tmp` is not writable by jobs.
- 14: Code Arena's own agent (Binchitects/code-arena) keeps its limits: its repository's work.

### Added to 8.5 (asked 2026-12-06): seven more, all in 8.5.0

The release waits for these; the bundle built before them is dropped. One at a time, each committed and pushed with its
tests (`git push -u origin v8.5`). Order: engines first (they change the images and need measuring on the GPUs), then
safeguards, then the canvas.

15. **Engines to their latest.** llama.cpp (b13004 now), vLLM, SGLang, LMDeploy, Ollama, stable-diffusion.cpp, Strata
    each to the newest release that runs the models Arena offers, so new architectures load. Each bump: release notes
    read for flags that changed, the engine's argument builder and parser tests updated, the model loaded on live
    (read-only measure) before the release. Downloads (images, wheels) are listed with sizes and need a yes.
16. **Every flag of every engine in the model form's Advanced box.** Today llama.cpp's presets, a few vLLM and SGLang
    fields and `engine-options.txt` are known; the Advanced box lists, per engine, every flag its `--help` shows
    (name, type, default, what it does, from the engine's own help text read at build time), searchable, with the
    ones Arena owns (port, host, model path, GPU split) shown but locked. A flag set is saved on the model and
    passed through; a flag the installed engine does not know is refused with why.
17. **Stretch the context on the other engines.** YaRN/RoPE scaling is llama.cpp-only today (`Yarn`, `CanStretch`).
    vLLM (`--rope-scaling`, `--max-model-len`), SGLang (`--json-model-override-args`, `--context-length`) and LMDeploy
    (`--session-len`, `--rope-scaling-factor`) get the same "Stretch" switch and factor in the form, a quality warning
    (long-context quality drops past the trained length), the advisor's memory estimate for the longer KV cache, and
    a measured needle-in-a-haystack check before it is offered.
18. **Looped models and a loop add-on.** Looped language models (Ouro-style: the same layers run several times per
    token) run where the engine supports them; a model with a loop count shows it in the form (**Loops**, default the
    model's own, a smaller number for speed), the profile reader knows the architecture, and the advisor counts
    compute (not memory) of the extra loops. The **loop add-on**: a per-model setting that runs a chosen block of
    layers N extra times (layer repetition) on engines that allow it, off by default, with a quality and speed
    measurement shown beside it. Read as: (a) looped architectures, (b) layer looping as an add-on; to confirm.
19. **Safeguard levels.** Named levels (Strict, Standard, Relaxed, Off, and the admin's own) each set what every rule
    does (block, mask, warn, log, off) and its strictness; a **level per group or role** (Guests strict, Staff
    standard, Safety officers relaxed on their own tests), a person with several groups gets the strictest unless an
    exception is set, a default level for everyone else, API keys take their owner's or their own. Today a rule
    applies to groups or people one rule at a time; levels replace that bookkeeping and show **what a person gets** as
    a table. Audited (`safeguard.level`); moving someone to a lower level needs `settings.safeguards` and says so in
    the audit log.
20. **Canvas templates.** Starter templates for presentations, reports, one-pagers, dashboards and posters (themes,
    layouts, placeholders, fonts, colours); the model fills one in; **save as template** from any canvas, kept per
    person or shared with a group or all (admin sets who may share); a template library page; imported and exported as
    a file.
21. **Canvas shapes, animations and transitions.** A shape library (arrows, callouts, stars, flow-chart and UML
    shapes, icons, charts frames), animations (entrance, emphasis, exit, motion path), slide and page transitions
    (fade, push, zoom, morph between slides), a timeline to order them, played in the preview, and exported to
    PPTX/PDF/HTML/video where the format has them (PPTX animations and transitions as its own XML; the rest as CSS
    or Web Animations in HTML, an MP4 for video).

As built (2026-12-06): 15 llama.cpp b13024, SGLang 1.0.0 (PyPI wheels on `python:3.12-slim`: the pinned outlines-core has no 3.13
wheel), Ollama 0.40.21 (GitHub tarball, sha256) with Strata 0.2.28, stable-diffusion.cpp master-1202; 16 per-engine flag
catalogs from each engine's `--help` (`tools/engine-flags.py`, embedded JSON, validated by `EngineFlags`), the `EngineOptions`
box; 17 Stretch on vLLM, SGLang, LMDeploy and FreeToken (Strata and Ollama take no rope flags), a switch on vLLM's form; 18
read as Strata's `--loop on` (Qwen4 builds), a switch beside Advanced (to confirm: Ouro-style loop counts and layer repetition
need an engine that has them); 19 safeguard levels (Strict, Standard, default, Relaxed, Off; groups, roles, exceptions for
people; the strictest wins; keys take their owner's), the Levels tab and "what each level gets"; 20 starters (built-in
outlines, saved from a deck, shared; used as they are or written for a topic) in place of a file-based template library;
21 shapes (19 kinds), nine entrance animations with PowerPoint's own timing, 15 transitions at three speeds, in the outline
and the PPTX. Not measured: the engines on the GPUs, PowerPoint opening the animation XML (LibreOffice renders it).

Left after these: the release.

## v8.6 (asked 2026-12-07)

Headlines: benchmark any model, one scorecard for how AI is doing in the
company with a report to hand out, and a skill profile for each person. One
item at a time, each committed and pushed with its tests.

1. **Model benchmarks.** A benchmark is a bundle (a zip or a YAML file, or
   part of a plugin): its version and licence, and tasks, each with its prompt
   and scorer: exact, regex, code run in the sandbox, or a judge model. It
   sits beside the model test bench (Admin → Models). A run takes one or more
   models, local or a provider's; it queues, keeps each task as it ends and
   goes on after a restart; it stops at its token or cost limit. It reports
   score, latency, throughput, tokens, cost and each task, and compares models
   and runs over time. A task may be a critical guardrail test. Arena ships
   its own small example bundles; a public benchmark set is taken only after
   its licence is read and the download has a yes.
2. **Scorecard and automatic measurement.** Domains (people, delivery,
   adoption, platform, quality and safety), each with KPIs from general
   practice. A KPI scores 0–100 between a floor and a target; a domain and the
   whole are weighted averages; a critical incident or a failed critical
   guardrail test marks its domain off track whatever the average. Weights,
   floors, targets and thresholds are an admin's to change. Each KPI says
   where its number comes from: measured by Arena (usage, projects, ledger,
   GPUs and storage, incidents, feedback, benchmarks), a weekly pulse a person
   answers, or typed or imported. One with no number is left out and the rest
   re-weighted, never counted as zero or guessed. A week is measured once and
   kept; a typed number is audited. Departments and teams are Arena's groups.
3. **People's skills.** Each person's score, level and skills from their own
   use, by rules an admin can change. Each says what moved it and keeps its
   history. Against gaming: days and distinct work count, not volume, with a
   cap per day; a self-report counts at a discount. Nobody whose processing is
   restricted is scored.
4. **Dashboard.** The score, domains, KPIs, trends, bands, hard gates and
   actions, filtered by week, domain and group.
5. **Export.** A report as slides and a workbook of the same numbers and
   their formulas, with the v8.5 labels and watermarks.
6. **Profile and leaderboard.** A person sees their own score, skills, level,
   history and what would raise them; people join the existing Leaderboard
   page.

Decided 2026-12-07: everyone is ranked, each person's name and score on the
Leaderboard for all (a person whose processing is restricted is not scored or
shown). People are told they are scored: the pages say what is measured and
from what before any score is shown.

Added 2026-12-11, released with it: models' details in the API as other vendors
give them; the zero prompt-cache hits; internal models (the embedder) out of
the API; DeepSeek's inference engine.

## v8.7 (asked 2026-12-12)

Branch `v8.7` (worktree `~/arena-v8.7`). Headlines: **every model in one API**, pictures, sound, music, video and
3D with keys, streamed; **money that adds up**, each charge at its price then, payments entered, a ledger and charts;
**one request log for everything**, with what went in and what came out.

### Baseline (checked 2026-12-12, code and the live ledger, read only)

- **API.** Keys reach chat, image generation, speech and transcription. Not video, music, picture edits, cut-out,
  enlarging or 3D. `/v1/models` gives pricing and streaming for chat models only.
- **3D.** Blender runs scripts the chat model writes; no model makes a 3D asset from a picture or words.
- **Log errors.** (1) All 70 stopped answers since the own gateway are booked with 0 prompt tokens: the prompt is
  never charged. (2) `reasoning_tokens` is never written. (3) Anthropic and Responses calls are booked as `openai`.
  (4) `refusal` is cut at 16 characters (`model_not_allowe`). (5) A failed request loses its deployment. (6) Media is
  booked before its answer is sent: cut-off speech is "done", its duration is the time to the headers, pictures are
  counted as asked rather than as returned, a cancelled call writes no line. (7) The ledger's queue drops the oldest
  line when full, and a failed save drops up to 200. (8) The prompt log has 4 lines "running" since restarts and 5
  "failed" with status 200. (9) 243 done rows of the own gateway have a person but no account: to find out why.
- **Accounting.** No payments exist. Credits are monthly caps, not balances. Recalculation overwrites `cost`; a row
  keeps no unit price.
- **Streaming.** Chat and speech stream. Pictures, transcriptions, music and video give only the end.
- **Prompt log.** API chat requests and the chats' own; no media call writes a line.
- **Plugins.** `models.*` has no media and no streaming; a plugin's log lines are 2,000 in memory.

### 1. One name: the Request log

"Prompt log" becomes **Request log**: every line is one request to a model, the ledger's row and it share an id.
("Activity log" would read as the audit log.) Table, routes, permission, settings, UI and docs renamed in one commit,
stored settings, permissions and records carried by a migration with an upgrade test from 8.6 data.

### 2. Logs that match what happened

Each error above fixed at its cause, and a test for it. A check (`tools/log-audit.py`) sends real requests of every
kind, streamed, stopped, refused, cached and failed, and compares each line with what the engine said.

### 3. Accounting from cost history

- Each row keeps the unit prices it was charged at; older rows keep none (never invented). Recalculation keeps the
  first cost and shows the difference as an adjustment.
- Account entries, append only: payment, adjustment, refund, for a person or a group, with date, method, reference,
  note and who entered it; a mistake is reversed by another entry, never edited. Permission `billing.write`, audited.
- **Prepaid** (chosen 2026-12-12): a person or a group can be set to prepaid; then a request is refused once their
  balance (entries less charges since the account's opening date) is used up, beside the monthly credits. Off by
  default; charges from before the opening date never count.
- Admin → Accounting: balances, the ledger (charges and entries, filtered, exported), charts of charges and payments
  over time. Each person sees their own.

### 4. Media models in the API, streamed

- `/v1/images/generations` and `/v1/images/edits` (change, paint a part, cut out, enlarge), `/v1/audio/speech`,
  `/v1/audio/transcriptions`, `/v1/audio/music`, `/v1/videos` and `/v1/3d/generations` (long ones are jobs: made,
  asked for, fetched).
- Access rules, limits, credit and prices as for chat; `/v1/models` says each one's inputs, outputs, endpoints,
  price per unit and whether it streams.
- `stream: true`: picture progress and partial pictures where the server gives them, transcription text as it is
  heard, sound as it is made, and server-sent progress and log events for jobs. The studio and chat show the same.

### 4b. Live sessions: a model fed as things happen (chosen 2026-12-12)

A session takes input for as long as it is open (log lines, camera or screen frames, microphone audio) and the model
keeps answering: `/v1/streams` (open, with a model and what to watch for), input appended, answers read as
server-sent events (sound is sent as PCM in the same input requests). Audio is transcribed as it comes, frames go to a model that sees, and
each turn reads a bounded window of what came in. Idle and length limits, access rules, credit and the request log
apply as for any request. A page in the chat opens one from a log file or tail, the camera or the microphone.
Cameras, sensors and machines as devices stay in v9.0.

### 5. The request log takes every model

Each media and 3D call, from keys, chat and studio: its words and input files, what it made, under the log's
retention, size caps, the pictures setting, erasure and data export. The page shows and plays them.

### 6. 3D models

A `3d` model kind served by the studio server: picture (or words, drawn first) to GLB, shown in the chat's viewer,
printable through the studio's print path, in the API. TripoSR (quick, coloured) and TripoSG (detailed shape).
Their code is used with skimage's marching cubes and fast-simplification: `diso` (non-commercial) and `pymeshlab`
(GPL) are not taken. Needs a yes (below).

### 7. Plugins

Additive host API v1 methods for the new models (pictures, speech, music, video, 3D, as jobs with progress),
streamed `models.chat`, events for finished media, a plugin's log kept, timed and searchable in Admin → Plugins.
Framework 0.4.0 with its SDK, docs, an example and conformance; `plugins/framework.lock` moved to it.

### Proof

Each item: unit and Testcontainers tests, Playwright where there is a page, and a real run on a test stack beside
live (never the live one). Real media and 3D runs may take the chat model off the GPU for some minutes (agreed
2026-12-12), and it is put back after.
Then every suite, the compliance check, licence check, release scans, the upgrade from 8.6 data and, since images
and the bundle change, the offline scenarios. Release: merge, tag v8.7.0, GitHub release with SBOM.

### Order

1, 2, 3, 4 with 5, 4b, 6, 7. Each committed and pushed; the live host is upgraded only after a separate yes.

### Downloads (approved 2026-12-12)

| What | From | Size | Licence |
|---|---|---|---|
| TripoSR weights | huggingface.co/stabilityai/TripoSR | 1.7 GB | MIT |
| TripoSG weights | huggingface.co/VAST-AI/TripoSG | 8.0 GB | MIT |
| TripoSR and TripoSG code, pinned | github.com/VAST-AI-Research | ~55 MB | MIT |
| DINO ViT-B/16 config (TripoSR reads it) | huggingface.co/facebook/dino-vitb16 | 1 KB | Apache-2.0 |
| pip: trimesh, scikit-image, fast-simplification, jaxtyping, typeguard, opencv-python-headless and their deps | pypi.org | ~100 MB | MIT, BSD, Apache-2.0 |

## v8.9 (asked 2026-12-16)

Decision models at scale: tag, categorise and triage a very large stream of events (thousands to millions of items a
second or a minute) with small decision models (Laya, and the ones the user names: jev, kerk; not yet identified) instead
of a chat model. Today's Laya is one forward pass at a time on the CPU (about 0.6 s: two items a second): the gap to the
goal is the whole release.

1. The decision-model contract: a model that reads many items at once and returns, for each, typed answers with
   probabilities (choice, score, yes/no), whatever it is (Laya, jev, kerk, a plain classifier). One adapter per
   model; the engine, batch size and device are the model's settings.
2. Batching: a micro-batcher in front of every decision model (items wait a few milliseconds, or until a batch is
   full), on the GPU where there is one, many CPU workers where there is not; the throughput measured per model and
   hardware, and shown in Admin (items a second, latency, queue length).
3. Bulk and stream input: NDJSON/CSV/Parquet upload and a streaming endpoint; a queue (the stack's own, durable, with
   back-pressure) that millions of events can be put in; every item keeps its id.
4. Tags: the taxonomy (questions and options per workflow), versioned; results stored as tags with their
   probabilities and the model and taxonomy version; searchable and countable.
5. Triage: thresholds per tag (act above 0.85, otherwise send on): unsure items go to a bigger model or a person's
   queue; their answers can become the next training or calibration set.
6. Measurement: a labelled set per workflow, accuracy and calibration against it, and a load test that states what
   each model does on this host (never a number before it is measured).
7. Packages and images: every package and image scanned for known vulnerabilities and updated (release-scan and
   image-scan), what cannot be updated accepted with a reason and a date.

Done so far: the cascade with batched Laya and its admin API (3, in part), thresholds and people's feedback (5, in part),
evaluation on labelled events (6, without a load test per model or a calibration measure), state kept across restarts,
and the image and package scan (7, in part: the .NET, SGLang and DeepInfer images are not rebuilt yet).
Left: a common contract and other providers (1), GPU batching and throughput in Admin (2), file upload, streaming and a
durable queue (3), a searchable tag store (4), an Admin page.

Open: what jev and kerk are (source, licence), where the events come from, the target rate and the hardware.

## v8.11 (asked 2026-12-18)

Review Microsoft GraphRAG Zero and BrightKB for richer knowledge packs and
knowledge bases. Start with a written review: what each does, what fits Core
Intel (packs, scopes, retrieval), what it costs to index and to query, and
what we would measure it against (the check questions of the packs). Reading
papers and repos is free; any download or index run needs a yes.

**Review written (2026-12-18):** [graphrag-brightkb-review.md](design/graphrag-brightkb-review.md). Outcome:
GraphRAG Zero is Microsoft's proprietary, no-LLM-at-index technique (skip the product, adapt the idea);
BrightKB is a separate local fact-lookup product with unknown licence (skip; the name needs the user's
confirmation, BRIGHT benchmark or LazyGraphRAG may have been meant). Measured on the grc pack: exact link
tables recover 0.67 of curated related controls against 0.18 for vector top 10 and 0.25 for an embedding
graph. Order: 1 benchmark harness, 2 `doc_links` per pack, 3 `docs_related`, 4 compiled kNN/cluster step,
5 `docs_overview`, 6 optional local-LLM cluster summaries.

**Built 2026-12-18 (items 1-3), released in 8.11.0 (2026-12-21) with decision pipelines, Teach, skills and memories in automations and the known benchmarks:** `doc_links` table written on every pack build and by
`core-intel pack links` on an existing pack (additive; pack format version unchanged), `docs_related` tool (43 tools now),
`links` counts in `docs_get`, and the retrieval benchmark `tools/pack-links-bench.py`; measured in
[pack-links.md](measurements/pack-links.md): linked-from pages recall 0.63 (grc) and 0.38 (security) of the expected pages
against 0.20 and 0.05 for plain search, for +1% pack size. Still open: the model arms of the benchmark (need the embedder
and local model), the weekly build with links on the 530 k-chunk packs, items 4-6.

**Left over from 8.11.0 (2026-12-21).** The app's connection pool (Npgsql's default of 100) is as large as Postgres's default
`max_connections` (100): the CI browser run on two cores logged one "too many clients" error, so CI's Postgres has 200. Set
`Maximum Pool Size` in `DatabaseSettings` below the server's limit (and find what held that many at once) before relying on
the default under load. The offline `.run` bundle was not made for 8.11.0 (the disk had 91 GB free; `arenactl bundle` needs 120);
the images were built here, the live host was upgraded from them, and `arenactl publish --release` sends them to ghcr.io (started 2026-12-21;
the big ones take hours; its list is `dist/arena-8.11.0-images.txt`). DeepInfer's image is built by name only and is not in this release's list. The Ollama image was not rebuilt (its pinned 1.7 GB
archive failed its SHA-256 check three times through the proxy and once direct, though GitHub lists the pinned digest): the
8.10.1 image, built from the same unchanged Dockerfile, carries the 8.11.0 tag.

**Known benchmarks (asked 2026-12-20).** Admin → Benchmarks (v8.6) had only two small examples.

- Done: `tools/public-benchmarks.py` turns downloaded HumanEval, MBPP, GSM8K and MMLU files into bundles
  ([benchmarks.md](benchmarks.md#known-public-benchmarks)). The real sets were downloaded on 2026-12-20 (with a
  yes) into `.packwork/benchmarks/` of the main checkout and converted: 164, 427, 1,319 and 570 tasks, each bundle
  under 140 KB. Checked: all 591 code tasks pass with the datasets' own reference solutions, GSM8K's 1,319 reference
  answers pass the grader, Arena's loader reads all four. Not yet run on a model.
- To do: **SWE-bench Verified** as a new kind of benchmark: per task a checkout at the base commit, the model working
  in it with Code Arena's agent loop, the diff graded by the task's tests in its own container, resolved / not
  resolved in the results. Needs: a grader service allowed to run containers (the sandbox has none and no Docker
  socket is mounted today: a security decision), the images (30 GB prebuilt for the 500 tasks by Epoch AI's figure,
  120 GB of Docker disk by the SWE-bench guide), and hours per model. Start with a 25-task sample.
- Done 2026-12-25 (8.13.1): the [benchmark catalog](benchmark-catalog.md), 104 benchmarks with what each needs; IFEval, BigCodeBench,
  LiveCodeBench and Aider polyglot are `needs-harness` there, with the reason (checker packages, sandbox libraries, a stdin runner, Docker toolchains).

**Decision pipelines (asked 2026-12-20; 8.11.0 waits for them).** Huge and live streams of logs and tasks
(audit, forensics) analyzed and reported, as pipelines and as part of automations.
Design: [pipelines.md](design/pipelines.md). Built the same day, not yet released: [pipelines.md](pipelines.md).
Not yet seen in a real browser or run with the real Laya.

## v8.12 (asked 2026-12-21)

Asked: a place to load 3D models; Direct3D-V3 1.1 on the host now; ComfyUI's
functions in Farzan's studio (ComfyUI is GPL-3.0, so not taken: we build our own).

### 1. 3D models are a library like pictures and video (released in 8.12.0)

Done as asked, with these decisions: its own table `models_3d` (not `media_models`: the picture
server's control files and loading do not apply to it); the engine list is what the studio's image
has code for (`triposr`, `triposg`; `direct3d-v3` joins with step 2); a model is an engine plus a
folder under `studio/`; the test runs through the same GPU turn as a job. Jobs name a model by
`model`, not `style`. Section 4's registry by kind starts here: `models_3d` is the first kind, and the
next kind makes it one table with a `Kind` column (one small migration; its form, test, switch and
price code is the same), instead of a second table.

Today TripoSR and TripoSG are fixed paths in `MediaModels.cs`; Admin → Models has
no 3D form. Add **Add a 3D model** (as the picture form): name, engine
(`triposr`, `triposg`, `direct3d-v3`), files in the library, what it needs (GPU
memory, time), a test that makes a small model, and a switch for which one the
chat tool, the studio and `/v1/3d/generations` use. Listed in `/v1/models` with
its price. The studio server loads the chosen one and gives the GPU back after.

### 2. Direct3D-V3 1.1 (DreamTech, MIT code and weights)

Latent-free voxel diffusion, 512 → 1024 → 1536 stages, up to 4 M faces.
- **Own service** `shape3d` with its own image: it needs PyTorch 2.14, CUDA 13,
  FlashAttention and two small CUDA extensions, which must not touch the studio's
  image. The studio server calls it; one job at a time; the chat model leaves
  the GPU for the job (as for pictures).
- **Weights** (library `studio/direct3d-v3`): `wushuang98/Direct3D-V3-1.1`, three
  stages 6.1 GB each in FP32 (18.2 GB, run as BF16); `wushuang98/VecShape`
  (coarse mesh, 17.4 GB); the image encoder
  `facebook/dinov3-vith16plus-pretrain-lvd1689m` (**gated: the person accepts
  Meta's DINOv3 licence on Hugging Face and gives a token**; size to read first).
- **Left out:** Qwen-Image-2.1-Turbo (its normal-map step) has a
  research-only licence, so no commercial use: not taken. The model runs with
  the original picture (`--no-enhance`), or with a normal map made by a model
  with a clean licence if one measures as good (decide by test).
- **Fit on one RTX 3090 (24 GB):** one stage in GPU memory at a time (BF16, about
  3 GB each); 512 and 1024 expected to fit, 1536 only on bigger cards. Measure
  and write the real numbers in the docs and the form.
- **Proof:** the same ten pictures through TripoSR, TripoSG and Direct3D-V3:
  time, GPU memory, a watertight check, and the pictures side by side.

### 3. Our own node-graph studio (first part released in 8.12.1)

Released 2026-12-22 (8.12.1): graph model and runner (typed ports, saved JSON with a version, cycles refused,
run as one media job per node with progress, caching by a hash of settings and inputs, stop and run again,
the request log through the jobs), the nodes for words, gallery, pictures, clip, sound and 3D, the canvas
(pan, zoom, link, copy, undo, panel, previews, cost estimate), the API under `/api/media/graphs`.
Released 2026-12-23 (8.12.2): 25 more node types (words, writing by the chat model, picture tools on the
studio server, drawings, take one, note), seeds, settings on the nodes, templates, quick add, box select,
copy and paste, switching off, folding, minimap, export and import; the gallery and create panel of Media.
Built 2026-12-24 (8.12.6): masks (painted, by words, shapes), change a part, extend, LoRAs, the model's own
settings (steps, guidance, sampler, scheduler, second pass, model, upscaler), describe a picture, compare,
groups, moving and splitting links, several runs in a row, earlier runs, 20 templates.
Still behind ComfyUI: ControlNet (pose, depth, edges; the picture server needs it at its start), reusable
subgraphs, a graph kept inside its picture, regional prompts, video frame tools, and add-on nodes.
Still to do from the list below: reusable subgraphs, sweeps over other settings than the seed, storyboard and
video-making nodes, templates shared by team, runs from keys (`/v1/studio/graphs/{id}/runs`), as an
automation step and as a plugin host call, and the ComfyUI import decision.
The canvas was driven in a real browser against the API of a throwaway server; a run on a real GPU stack is
not yet seen (the picture model did not load beside the chat model on the 24 GB card).

ComfyUI's code is not read for copying or shipped. We build a graph of our own
over what the studio already does.
- **Graph model:** typed nodes and links (picture, mask, text, video, sound,
  mesh), a saved JSON graph with a version, cycles refused, each node with a
  cost estimate and GPU need.
- **Nodes:** picture (make, edit, enlarge, cut out, paint-edit), video (make,
  storyboard), voice, music, 3D (make, simplify, to STL), text (chat model,
  prompt), inputs (upload, gallery), outputs (gallery, download, API).
- **Run:** as a media job with progress per node, caching by node inputs,
  GPU queueing through the existing share, stop and resume; a run is logged in
  the request log like any media call.
- **Editor:** a canvas page in Studio: add, link, group, pan and zoom, copy,
  undo, a node's side panel, run one node or all, preview on each node.
- **Reach:** saved graphs as templates (shared by team), run from the API
  (`/v1/studio/graphs/{id}/runs`), as an automation step and a plugin host call.
- **Checklist** from ComfyUI's feature list, to test against: queue, caching of
  unchanged nodes, batch and seed sweeps, grouping into reusable subgraphs, image
  and video previews. Importing ComfyUI workflow files: decide after a legal look.

### 4. Every kind of model has a place (added 2026-12-21)

Checked in the code: Admin → Models adds only four media kinds (picture, video,
speech, transcription). Cut-outs, voice cloning, music, enlarging, segmentation
and 3D are fixed paths in `MediaModels.cs`, with no form, switch or test. Embeddings
and Laya are fixed too; there is no reranker service and no OCR.

- **One registry by kind** instead of constants: each kind has its form, files,
  needs (GPU memory, time), a test, a switch for the one in use, a price, a line
  in `/v1/models` and a place in the request log. Kinds: 3D, cut-out, segmentation,
  enlarge, voice clone, music, document reading (OCR), reranking, embeddings,
  guard (safety judging), time series, decision models (Laya and later ones).
- **New endpoints** (kept off until a model is set): `/v1/rerank`, `/v1/embeddings`
  for keys, `/v1/moderations`, `/v1/documents/parse` (OCR to Markdown).
- **Models to offer, licence read on the model card** (each download needs a yes):

| Kind | Model | Licence |
|---|---|---|
| 3D | Direct3D-V3 1.1, TRELLIS.2-4B | MIT |
| Document reading | GLM-OCR (its layout part PP-DocLayoutV3 is Apache), LightOnOCR-2-1B, PaddleOCR-VL | MIT + Apache, Apache, Apache |
| Transcription | Qwen3-ASR-1.7B (lists Persian), Omnilingual ASR | Apache-2.0 |
| Reranking, embeddings | Qwen3-Reranker-0.6B, Qwen3-Embedding-0.6B | Apache-2.0 |
| Segmentation | SAM 2.1 | Apache-2.0 |
| Guard | gpt-oss-safeguard-20b (needs the harmony format) | Apache-2.0 |
| Time series | Chronos-2, TimesFM 2.5 200M | Apache-2.0 |
| Structure of molecules | Boltz-2 (later, with the science lab) | MIT |

- **Not taken:** SAM 3 (gated, terms unread), Hunyuan3D 2.1 (custom community
  licence), jina-embeddings-v4 and ColQwen (research licence), Llama Guard
  (user cap), Qwen-Image-2.1-Turbo (research only), and anything whose licence
  was not read on its card. Chronos-3 and newer OCR versions: read the card first.
- **Proof:** for each added kind, a test set with a measured result (OCR on
  sample pages, reranker on the pack check questions, Persian transcription
  error rate), with the number written in the docs.

### Order

1 (the 3D form and library, built as the registry for every kind, then the other
kinds in section 4), 2 (Direct3D-V3, after the downloads are approved),
3 in steps: model and runner, nodes for pictures, editor, other kinds, API and
automations. Each step is released as soon as it is ready; the What's new tour
and the compliance controls are updated with it.

### Needs a yes before it is done

Direct3D-V3-1.1 weights (18.2 GB), VecShape (17.4 GB), the DINOv3 encoder (size
to read, gated), and the build of the `shape3d` image (PyTorch cu130 wheels,
FlashAttention source build; sizes to list first). About 40 GB in all; 162 GB is
free on this host.

## v8.13 (asked 2026-12-23)

Asked: "what can be done for 8.13", include the Basalt engine beside the other engines, research what teams need from an intelligence and knowledge management system. Research: 5 team lenses, repo inventory, Basalt identity check, verified in a second pass. Rankings are judgement from vendor material (only need 1 has independent surveys: Atlassian DX 2025, Stack Overflow 2024).

**Headline: "Trusted answers"** (A, B, D, E) plus the Basalt engine.

### What teams need (ranked)
1. Permission-aware, cited answers across scattered sources.
2. Freshness, owners, review dates; stale or conflicting content flagged.
3. Audit trail of retrieval and answers, retention, legal hold.
4. Incident and postmortem memory, runbooks, alert context.
5. Expert finder ("who knows X").
6. Decision log (ADR, RFC, meeting decisions) linked to sources.
7. Questionnaire, RFP and DDQ answers from an approved answer bank.
8. Scheduled briefs and roll-ups.

### Gaps in Arena today (from docs; re-check against code when each item starts)
No per-document owner/last-verified/review-by. No claim-vs-passage check, no "no source, no answer". No expert finder (PeopleSkills is usage only). No decision register. Chat retrieval is vector-only (no BM25, no reranker), no company-knowledge eval set, `doc_links` only for packs. GitHub, Gitea, Jira, Notion, WebDAV, S3, folder, website and feeds use admin-chosen groups, not source ACLs. No Slack/Teams/email/Drive/ticket connectors. No knowledge-gap loop. No incident type, no questionnaire workbench.

### Items
- **D Retrieval quality (first).** Hybrid BM25 (Postgres FTS) + vector, reranker, `doc_links` for company documents, eval set; baseline recall@k first, measured in `docs/measurements/`. Reranker weights not chosen: Apache/MIT only, needs a yes with size.
- **A Trust layer.** Owner, last-verified, review-by per document; age and status in citations; setting "answer only from verified/recent"; nightly stale and duplicate report; GRC control and test.
- **B Grounded answers.** Claim-to-passage check (reuse the v7.4 grounded review), "no source, no answer" mode, sources panel with the document version. Measure unsupported-claim rate before and after (needs D).
- **C Expert finder and decision log.** `find_expert` tool, Wiki People tab (authors, code owners, assignees, opt-out, GDPR control). Decisions page, `log_decision`/`find_decisions`, drafted from meetings and rooms, human confirms.
- **E Knowledge-gap report.** Unanswered questions, low-rated answers by source, never-retrieved documents, "ask the owner" route, triage with Laya.
- **I Basalt engine (experimental).** See below.
- **G Source ACL mirroring** for GitHub/Gitea, Jira, Notion, plus "why can/can't I see this". Tests against fakes; live checks only with access from the user.
- **F Incident memory.** Postmortem type, similar-incident lookup, drafted postmortem for sign-off.
- **H Questionnaire workbench (stretch).** CAIQ/SIG/custom sheets answered from `controls.yaml` and policies, evidence links, human approval.

Order: disk step, D, A, B, C, E, I (anywhere once confirmed), G, F, H, then tour, CHANGELOG, GRC controls, licence check, live upgrade, all images published and listed. One item at a time, commit and push each. Slips from 8.12 allowed: Core Intel graph leftovers, node studio, flaky tests, SBOM debt, connection-pool setting.

### Basalt
Read as jesdga95/basalt (verified by GitHub API): MIT, C++/CUDA, local LLM engine, OpenAI- and Anthropic-style API, created 2026-10-06, v0.11.0 on 2026-12-23, a release every few days: pin a version. Other "Basalt" projects (goodmai Swift/MLX Apple only, BlueBrain LGPL graph lib unmaintained, getbasalt.ai SaaS) do not fit. Not in the repo today.
Limits: Blackwell only (CC 12.x), driver R580+, CUDA 13, glibc 2.38, own `.basalt` model format. This host (RTX 3090, CC 8.6) and a Hopper H200 host cannot run it. Ship as experimental like DeepInfer: capabilities Managed true, TensorParallel false, Sleep false, SpillToRam true, Replicas false, backend cuda gated on CC 12.x, new format `basalt`. Touch points copy the DeepInfer commits: `EngineKinds.cs`, backend class and advisor, `deploy/services/basalt/serve.py` + Dockerfile, shared `supervisor.sh` and Helm copy, features/.env.example/compose/podman/fake-gpu, Helm + `check-chart.py`, arenactl build and bundle lists, web `engine-choice.ts`, `engine-api.ts`, `engine-fields.tsx`, docs, CHANGELOG, THIRD-PARTY-NOTICES, `licence-policy.yaml`, tour.
Proof: fake-engine parity and a capability-gate test that refuses a non-Blackwell GPU. Real run only on Blackwell hardware. Unchecked: licences of `.basalt` packs and base models, `/metrics`, embeddings, tool calls, prompt-cache reporting.

### Not taken (licence)
Sourcegraph code search, FalkorDB (SSPL/AGPL), Onyx `ee/` directories (MIT core is reference only). Decide on purpose before taking: Docmost, Elasticsearch, MinIO (AGPL). Typesense, Outline, Neo4j Community: licences from memory, read them first.

### Needs a yes
- Basalt release or image and any `.basalt` pack (size not measured).
- Reranker weights (not chosen).
- Slack/Teams/Drive/ticket connectors and live ACL checks need credentials from the user.
- Disk deletions (below).

### Disk (235 GB free, 87% used; the 8.13 bundle needs about 120 GB)
Nothing deleted. Candidates, sizes from the audit, not all re-measured:
- `~/code-arena/.claude/worktrees/v15-chat/target` 60 GB (worktree was active an hour before the audit: only when idle).
- Docker cache volumes `mer-target` 59 GB and `mer-release-target`, `ngpms-dev_target`, `trivy-cache`, `arenactl-nuget`, `mer-musl-target` (about 78 GB together); rebuildable.
- Stale worktree `target` 4.7 GB, podman storage up to 15 GB, caches 2.6 GB.
After the 8.13 live upgrade only: build cache 42 GB, old `arena-rollback` studio images (8.11.0, 8.12.1), old `arena-freetoken` images (8.10.1, 8.11.0).
Never: `docker volume prune`, image prune before a live upgrade, the locked `wf_70b3237d-5ad-1` worktree, volumes `bktime_*`, `llmservice_argus-data`, `wf-strata-data`, `*postgres-data`, `test-gitlab_*`.

## Next

1. **Core Intel's code graphs.** Who calls a method, what implements an interface,
   what a merge request breaks across every repository a person can read, with
   the lines, tests and owners. A Code map page, call and type hierarchy in
   Code Arena, an Impact card on reviews; `symbol_graph`, `mr_impact` and
   `service_contracts` for agents. Design: [core-intel-graph.md](design/core-intel-graph.md),
   31 commits; the headline is reachable at commit 27. Done: 1 (access kept as
   GitLab project ids, repository row ids never reused), 2 (the allowlist in
   the SQL of the graph tools, impact_of and semantic search), 3 (a name several
   repositories provide settled only by the user's own manifests; candidates
   shared among the readable), 4 (secrets taken out of configuration files
   before they are stored, and out of those stored before), and the symbol graph inside
   each repository with `symbol_graph` (callers, callees, references, implementations,
   bases; Code Arena's scanners linked). Still to do: stable symbol keys, cross-repository
   symbol edges, tests and owners, `mr_impact`, contracts, the Code map page, and the
   measured gates.
2. **The app's own gateway**, commits 10 to 21 of
   [own-gateway.md](design/own-gateway.md). Measured on the offline host
   (2026-11-11, [gateway.md](measurements/gateway.md)): every gate passes,
   6 ms overhead at p95 against LiteLLM's 17 ms; two app replicas, a pool of two
   copies, a copy killed, speech and transcription all pass. LiteLLM is gone
   (commits 19 to 21: the code, the deployment, the docs), with its keys and
   log imported once on an upgrade and its database dropped after the backup.
   Still to do: the day's soak (`gateway-soak.py`, started 2026-11-11) before
   it is merged into v8.0; clients-check.py on the H200 host; the importer goes
   in the release after 8.0.
3. **Evals.** Test sets for assistants, prompts and models, run on every
   change, scored by rules or a judge model, what got worse shown first.
4. **Code Arena's extensions.** An extension host for VS Code extensions that
   need their own code (ESLint, GitLens, Pylance).
5. **Flaky tests to fix at their cause:** `ConcurrencyTests.A_model_asked_for_at_the_engines_limit_unloads_an_idle_one_not_kept_never_the_big_one`,
   `StdioChildTests.A_child_that_listens_is_reached_on_its_port_and_one_that_ends_first_says_why`,
   `DebugSessionTests.Each_response_goes_to_the_page_that_asked_with_its_own_number_and_events_go_to_every_page`
   (the stop took 8.7 s on CI, past the 5 s its waits add up to: something else waits)
   (each failed once under a full suite's load, and passes alone).

## Groundwork, in between

1. vLLM and SGLang measured on the H200 host: a smoke test per model, numbers,
   and the people load tests; DCGM's image.
2. `core-intel graph-eval` with the owners' links of the company's repositories,
   and the priors calibrated from it.
3. Reviews: plain git repositories, two refs compared on Gitea, and GitHub's
   and Gitea's webhooks for automatic reviews.
4. The chat's default model with more answers at once, or a second copy, where
   people wait for it.
5. Kubernetes: CloudNativePG in the chart, and backups to object storage.
6. Measurements: Fix it on CVEfixes (needs a yes), qiskit-ibm-runtime for the
   quantum set's 51 device problems (needs a yes), chemistry's and physics'
   lab sets.
7. The science lab: a team of models on one problem, plots in cells, and
   telling a person when the model's context is too small for its tools.
8. Tool modes: the graph questions (need a measured person with GitLab
   rights), and tools on demand a direct-mode model passes over.
9. Carried: Code Arena's sandbox on Windows; Laya's routing quality; deep
   research under six minutes.

## Later, each needing a yes

FedRAMP's baselines; NIST AI 600-1; NIS2 and DORA; ISO/IEC 27701, 27017 and
27018; a FIPS mode built on OpenSSL's validated provider.
