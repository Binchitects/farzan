# History of model use for everything (8.14, item 10)

Asked 2026-12-31: the request log must show who or what used a model, for agents, automations and every other
feature, not only chat and API keys. Status: design, before code.

## Today (measured by reading the code)

- The ledger `gateway.requests` (`GatewayRequest`) already gets a row for nearly every model call through
  `ModelGateway`: Surface (chat/app/api/studio/media), Tag (free text: "studio", "workflow", "panel", "security"...),
  ConversationId, UserId, tokens, cost, status. Kept `Retention:GatewayLogDays` (400).
- The request log (`RequestLogEntry`, 90 days, prompt and answer bodies) is written only for API-key and media lines.
- No stored source kind; Tag is free text and for key calls client-supplied. Code Arena has no marker.
- Calls with no ledger row: embeddings (`Knowledge/Embedder.cs`, `CoreIntel/Indexing/Embed.cs`), rerank (`Reranker.cs`),
  `HttpLoadTarget`, `count_tokens`. Calls with no tag: `Compaction`, `ProjectJudge`, voice (`GatewayChat` transcribe/speech),
  plain chat turns (tag is `chat:ID`).

## Shape

Three new columns on `gateway.requests`, all NOT NULL with `defaultValueSql` (existing rows: kind `unknown`, others empty),
plus an upgrade test:
- `SourceKind` (closed list, a C# enum stored as text): chat, agent, sub-agent, automation, workflow, panel, review,
  change-report, benchmark, load-test, data-question, app, deck, meeting, call, media, embedding-build, rerank, judge,
  memory, compaction, code-arena, tool, api-key, other, unknown.
- `SourceRef` (id of the run/job/chat/agent run; text), `SourceName` (agent or automation name; text, max 200).
Index on (SourceKind, CreatedAt) and (SourceName, CreatedAt).

`GatewayCaller` gets a REQUIRED `Source` (kind, ref, name): no default, so a new call path fails to compile. The existing
Tag strings stay as they are (dashboards use them); Source is the structured one. Calls that bypass `ModelGateway`
(embeddings, rerank, load-test direct) write a ledger line through one new helper. `count_tokens` is excluded, stated in
the test.

Key-path calls: clients may send `X-Arena-Source`, `X-Arena-Session`, `X-Arena-Agent`, `X-Arena-Job` (headers only, length
capped, stripped of control characters). Kind for a key call is `api-key` unless the header says `code-arena` (or another
value from an allow list). Missing header on a key = `api-key` with empty ref (shown as "source not sent").

Test that fails when a new feature calls a model without a source: (1) compile-time (required parameter); (2) a
repository test that scans `src/` for `HttpClient` use against the engines' `/v1/` paths and for `GatewayCaller`
constructions with `SourceKind.Unknown`/`Other` outside an allow list file; a new entry in the allow list needs a reason.

## Show

- Requests page: a "Model use" tab on `/admin/requests` (same permission, `requests.review`, audited searches as today)
  reading the ledger, filters: source kind, agent/automation name, person, model, status, time; columns: who/what, kind,
  model, tokens in/out, cost or credit, latency, status, link to the source (agent run, automation run, review run,
  benchmark run, conversation). No prompt bodies in this tab; bodies stay where the existing request-log setting keeps them.
- Per-agent and per-automation history pages (a "History" tab on each): the same rows filtered, with totals.
- Person view: a person sees their own rows under Account > Usage (existing page), never others'.
- Retention: the ledger's setting. Secrets: no prompt text, headers values capped and control characters removed.

## Unproven at design time

Whether every path inside third-party MCP/engine-direct calls is reachable; Code Arena's headers (proposed to that session).
