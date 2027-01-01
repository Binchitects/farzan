# Progress of the 8.13 parallel sessions

Each session writes its own section here: what is pushed, the tour text and the
changelog lines the release session takes over (nobody but that session edits
CHANGELOG.md, whats-new.tsx or the version files).

## Hotfix 8.13.2: active sessions (branch v8.13.2)

- **What.** `user_sessions` table (migration `UserSessions`); `UserSessions` service; sid claim in the cookie; the check in
  `OnValidatePrincipal` (answer kept 15 s, activity written once a minute); `GET/DELETE /api/account/sessions`,
  `POST /api/account/sessions/end-others`, `GET /api/admin/sessions`, `DELETE /api/admin/people/{id}/sessions/{sid}`
  (people.passwords; end-all is the existing `/sign-out`). Retention:SessionDays. Web: Account card, Admin → Logged-on users, help.
- **Ends a session:** sign-out, own/admin end, password change/reset, 2FA on/off/reset, disable, delete, role change, safeguards suspend.
- **Not listed:** API keys, OIDC tokens (Code Arena, Core Intel).
- **Also in 8.13.2:** Code Arena signing optional (publish an unsigned version).
- **Not proven:** a real browser through Traefik (the address is read as the throttle reads it); multi-replica 15 s lag;
  the web is checked by vitest only (no Playwright run); the cookie of before the upgrade is refused (one sign-in for everyone).

## Session C, F, H (experts and decisions, incidents, questionnaires)

### C. Decisions: pushed

- **What.** Workspace → Decisions: the decision log on the existing `decision`
  memory kind (no new table). `log_decision` and `find_decisions` in the chat
  (tool "Decisions"). Decisions are drafted from a meeting's minutes (when the
  meeting is ready) and from a room (a member presses **Draft decisions**);
  a draft is a proposed memory that no answer reads until its person confirms.
- **Scope, on purpose.** A decision is its person's own (scope person). Only
  someone with `knowledge.manage` can share one with the company (scope
  company), which puts it in everyone's prompt block and counts toward the
  300-memory company limit. No migration. Test: another person never sees it.
- **Tour text.** "Decisions: what was decided, and why, in one list. Meetings
  and rooms draft them; you confirm. Ask the chat what was decided."
- **Changelog lines.** Added: Decisions page, `log_decision` and
  `find_decisions`, decisions drafted from meetings and rooms.

### C. Expert finder: pushed (second push of C)

- **What.** Wiki → People tab and the `find_expert` function (tool "Experts"): who knows a subject, from the authors and
  assignees a document's source names (GitLab issues today), and, read as the asker through Core Intel, the code owners
  (CODEOWNERS: GitLab/GitHub rules), the assignees and authors of issues about it. Ranked by kind, nearness and recency.
- **Access.** Both halves are read as the person who asks: a document or repository they may not read names no one and leaves no
  trace (test `ExpertTests`). Only people of the app are named (sign-in name, which for code is the GitLab username, email,
  or a display name that names one person), shown by sign-in name, never email. Names that match no one are left out (people
  without an account cannot opt out, so they are not listed).
- **Opt-out and GDPR.** "You in the finder" switch in the People tab: opting out forgets what was kept at once, nothing is kept
  at later syncs, and the person is never named; a person with restricted processing or disabled is never named; they can see
  everything held about them; opt-out/in is audited. New control **DAT-10** with its test. New tables only
  (`expert_opt_outs`, `expert_signals`), so no upgrade test is needed (no new column on an existing table).
  **Decision for the release session / the user:** the finder is on by default with an opt-out (lawful basis: the company's
  legitimate interest in finding who to ask); a stricter "opt in" default is a one-line change if a lawyer wants it. Erasing a
  person (DataRequests) deletes their opt-out row by cascade and forgets the signs that name them (listed on the certificate).
- **Core Intel change.** `issue_list` rows now carry `assignees` (additive).
- **Measured.** `docs/measurements/experts.md`: ranking precision@1 10/10 on 10 hand-labelled subjects I wrote myself after the
  weights (so a sanity check, not an independent evaluation); counting signs gets 9/10. The searches' own recall is not measured.
- **Open.** (1) Confluence authors: done (2026-12-24: the page listing also asks for `history` and the last editor; a page's creator is its author, a different last editor a contributor; test in KnowledgeConnectorTests); GitLab wiki authors: done 2026-12-24 (opt-in per source, `WikiAuthors`; LibGit2Sharp, libgit2 accepted in licence-policy.yaml; a failed clone only adds a note to the source and its pages name no author; HTTPS clone with the bot token not run against a real GitLab). (2) Core Intel evidence is live (4 repos, 20
  issues each per question), not stored.
- **Tour text.** "Wiki → People: ask who knows about a payments ledger or a retry policy and get the code owner, the person
  the issues went to and the author of the notes, each with a link. Don't want to be found? One switch."
- **Changelog lines.** Added: Wiki → People and `find_expert`; the finder's opt-out and what-is-kept view; control DAT-10;
  Core Intel's `issue_list` carries assignees; GitLab issues' authors and assignees kept per document for the finder.

### F. Incident memory: pushed

- **What.** Incidents page and tool "Incidents" (`find_similar_incidents`, `log_incident`, `draft_postmortem`). An incident has title,
  severity, status, services, what was seen, cause, fix, timeline and ticket link. **Similar lookup** from an alert's or a ticket's
  pasted words: by meaning when the embedder answers (vectors kept per incident, same embedder as memories), else by shared words;
  reads only the person's own incidents and the company's. **Postmortem** drafted by a model from the recorded facts only ("Not known"
  where the facts do not say, no one blamed); it is a **draft** (marked so in every lookup) until its person edits it, marks the
  incident resolved and signs it; a signed one is changed only after Reopen. Only someone with `knowledge.manage` can share, and only a
  signed incident can be shared (it leaves the company's list again on Reopen). Signing, reopening and sharing are audited.
- **Naming.** The security-incident register in Admin → Security → GRC (v7.1, `Llm.Core.Compliance.Incident`, table `incidents`) is a
  different thing (the law's clocks), so this one is `OpsIncident` / table `ops_incidents` / namespace `IncidentMemory`, and docs call
  it incident memory. They are not linked yet (see open).
- **Data.** New table only (`ops_incidents`, cascades with the person; listed in DataRequests' export/erase), so no upgrade test.
  New control **DAT-11** with its test. Docs: docs/chat.md "Incident memory".
- **Measured.** `docs/measurements/incidents.md`: words-only lookup 15/16 first, 15/16 in three, on 16 alerts I labelled myself
  (a sanity check). The by-meaning path is not measured (no embedder in the test host).
- **Open.** (1) ~~A ticket is pasted, not fetched~~: done 2026-12-24 — a ticket's link is read from the knowledge documents the person may read (GitLab/GitHub issues, Jira, Confluence pages already synced), never fetched from the address (no SSRF); not held and not readable give the same answer. A ticket no source holds is still pasted. (2) ~~No link to the GRC security-incident register~~: done, a security incident's page links to Incidents with its title, summary and severity in the link's state (not its address). (3) Not drafted from a chat or room automatically: the
  person asks for it. (4) Company incidents are not capped (decisions are), nothing needed so far.
- **Tour text.** "Incidents: paste an alert and see whether it has happened before, with the cause and the fix. After it is resolved,
  one press drafts the postmortem; you read it, edit it and sign it."
- **Changelog lines.** Added: Incidents page; `find_similar_incidents`, `log_incident`, `draft_postmortem`; postmortems drafted
  for sign-off and shared with the company only when signed; control DAT-11.

### H. Questionnaire workbench: pushed

- **What.** Admin → Security → GRC → **Questionnaires** tab and `/api/admin/compliance/questionnaires`. Upload a customer's CAIQ, SIG
  or own sheet (.xlsx/.csv, 10 MB, 2,000 questions); the question column is found by its header (else the longest text); each
  question is looked up among passages (every control of controls.yaml: what it meets, clauses served, the company's part; every
  section of every policy **in force**, never a template or draft) by stems with rarity weights, a title bonus and a few aliases; a
  model words the answer from those passages only (JSON `covered` yes/partial/no); no passage, or `no`, leaves the answer **empty**
  and marked "nothing covers it". Drafting runs in the background as the person who asked (their model and credit; restart leaves the
  rest pending, ask again). A person edits and **approves** (one by one, or the shown ones after a confirmation); the export
  (Excel/CSV, through the marked-export path) holds **only approved answers**, in the sheet's own Answer column when it has one,
  with evidence and "Approved by …" and every other row "Needs a person". Upload, approve, take back, export, delete are audited.
  Read = `compliance.read`, write = `compliance.attest`.
- **openpyxl.** Not needed and not added: the app already reads (`TabularFiles`) and writes (`ReportXlsx`) .xlsx without a library, so
  no download and no new dependency (openpyxl 3.1.5 is MIT and is already in the sandbox image, unused here). Limit: the export is
  the sheet's cells, not its formatting.
- **Data.** New tables only (`questionnaires`, `questionnaire_items`), so no upgrade test. New control **GOV-13** with its test.
  Docs: docs/compliance/README.md "Questionnaires".
- **Measured.** `docs/measurements/questionnaires.md`: on controls only, words only, 18/20 first on questions I tuned on, **8/8 on 8
  questions written afterwards**, 0/4 false finds on questions nothing covers. Small hand-labelled sets I wrote; the wording of the
  model's answer is not measured.
- **Open.** (1) By words only. The embedder could join the lookup, but its similarity threshold must be measured on the real embedder first (the test host has none); do it on a live host with a labelled set before shipping. (2) The export does not keep the customer's formatting or
  merged cells. (3) Policies are read only when the company has approved a version (a fresh install answers from controls only).
  (4) A "Yes/No" style column is not filled apart from the answer column. (5) No retention for questionnaires (kept until deleted).
- **Tour text.** "Questionnaires: upload a customer's security sheet, get every answer drafted from your controls and policies with
  its evidence, approve what is right, and download the file with only what you approved."
- **Changelog lines.** Added: questionnaire workbench (Admin → Security → GRC → Questionnaires); control GOV-13; answers only from
  controls and policies in force, empty where nothing covers, approved by a person before they leave.

## Session G (source permissions)

### G. Source ACL mirroring (GitHub and Gitea, Jira, Notion) and "why can't I see this"

**Audit (checked against the code, 2026-12-23).** Connectors that name only the
admin's chosen groups (`Readers.Chosen`) were: GitHub and Gitea (one kind,
`github`), Jira, Notion, WebDAV, S3, feeds, folder, website, **and file
upload** (missing from the plan's list). GitLab, Confluence and SharePoint
already mirror. Confluence and SharePoint still fall back to the chosen groups
where their source cannot tell, and so do the three new mirrors.

**Done** (tests: `SourceAclTests`, against fakes; no live check yet):
- GitHub/Gitea: public repository = everyone; private = its collaborators, by the
  code host login linked under Account → Code hosts (a proven identity) or by
  email when the host shows it. Internal repositories, a token that cannot list
  collaborators, and a Gitea organisation's repositories (teams are not listed)
  also go to the chosen groups.
- Jira: whoever has Browse projects in the project (`user/permission/search`),
  by email (Cloud) or username (Data Center); unmatched people and unreadable
  permissions add the chosen groups; an issue under a security level goes to the
  chosen groups only.
- Notion: its API tells nothing about page sharing, so this narrows, not mirrors:
  chosen groups AND the workspace's members (by email). Not listed: no narrowing.
- Reader keys carry the source id, so one source's people never read another's
  documents; rows refresh at every sync and a stale row reads nobody; a failed
  sync changes nothing.
- `explain_knowledge_access` (part of the Company knowledge tool, personal, behind
  the Knowledge permission, with the untrusted-content marker): by link or key, the
  same rule a search uses, no other person named, title only if readable.
- No migration. IAM-05 gained the sentence and the four tests.

**Behaviour change to say in the CHANGELOG.** An existing GitHub/Gitea, Jira or
Notion source keeps its audience as the fallback, but its documents are now read
by the mirrored people (and the fallback only where the source cannot tell). A
person who is a collaborator but has linked no login and shows no email does not
find a private repository's documents until they link it. Weakened controls: none.

**Tour line.** "Company knowledge now follows GitHub, Gitea, Jira and Notion
permissions, and you can ask why a document does not show up."

**Needs the user.** Live checks against real GitHub/Gitea/Jira/Notion need a read
token each, entered in Admin → Knowledge (never in chat). Unverified live: Jira's
`user/permission/search` parameters on Cloud, Notion's `/users` email capability.

## Session I (Basalt engine)

### I. Basalt engine (experimental): pushed

Tour line: **Basalt, an engine for NVIDIA Blackwell GPUs (experimental).** Admin → Models can run a model on Basalt
(github.com/jesdga95/basalt, MIT): its own `.basalt` packs on one RTX 50, RTX PRO 6000 Blackwell or DGX Spark GPU, the experts that
do not fit in RAM. The form refuses every other GPU and says which one it found. Never run by Arena's makers: their hosts have no
Blackwell GPU.

CHANGELOG, Added:
- Basalt (`basalt` feature, `engineKind: basalt`), experimental: one `basalt serve` a model, run by the shared supervisor through
  Arena's launcher (`services/basalt/serve.py`), in `arena-basalt` (built only by name from Basalt's pinned release 0.11.0,
  archive checked against its SHA-256: `./arenactl build --with basalt --services basalt`; left out of builds and bundles
  otherwise). Capabilities: managed, no tensor parallelism, no sleep, no copies, experts spill to RAM, cuda backend gated on compute
  capability 12.x, format `basalt` (the library lists `.basalt` packs, a pack in parts by its first). Docker, Podman and Helm
  (`basalt.enabled`, `basalt.fake`); the fake engine answers on any GPU for the parity tests.
- The model API: `GET /api/admin/models/library/packs`.
- The advice and the save refuse a GPU that is not an NVIDIA GPU of compute capability 12.x (Hopper, Ada, Ampere and the data
  centre Blackwell 10.x included), a model on more than one GPU, a file that is not a pack of the library, and more than 64 answers
  at once. No memory estimate for a pack: Basalt's header is not read here.
- `arenactl`: the experimental engines' images are one list (`BY_NAME`: DeepInfer, Basalt).

Weakened controls: none. The engine key reaches Basalt as a file of mode 0600 (`--api-key-file`; Basalt takes its key on its
command line only), in a folder of mode 0700 removed with the server.

### What is proven, and what is not

Proven here (a host with an RTX 3090, compute capability 8.6, which Basalt cannot run on):
- xUnit `BasaltTests`: the kind and its capabilities, its arguments, the packs of the library, the gate (RTX 3090, Ada, Hopper,
  B200 and an unknown GPU are refused; RTX 5090, RTX PRO 6000 Blackwell and GB10 pass; a machine with no Blackwell names every GPU it
  has), one GPU, 1 to 64 answers, and the metrics' names.
- `tests/deploy/test_basalt_launcher.py`: the launcher's arguments, and the real launcher in front of a fake `basalt serve`
  (`tools/fake-vllm/basalt`): the key's file (mode 0600, gone with the server), /health without the key, /v1/* with it, the
  `basalt_*` metrics, no key on any command line. The image's pins. `check-chart.py` and the supervisor, arenactl and runtime
  parity tests.
- Vitest `engine-api.test.ts`: the kind in the form.

Not run: Basalt itself, its image build (nothing was downloaded: the release archive is 111,094,181 bytes for linux-x64, and
needs a yes), a `.basalt` pack (sizes are on each model's page at Basalt, not measured), the model dialog against a live
library (the other web tests could not run here: this checkout's node_modules is out of step with package.json).

Read in Basalt's README, docs (api, metrics, running, configuration, model-file) and release.json at v0.11.0, not run:
- `/health` answers 200 (with `"loaded": false` while loading) or, with `--health-loading 503`, 503; the launcher sets 503.
- `/metrics?format=prometheus` (or `Accept: text/plain`) gives `basalt_requests_running`, `basalt_requests_waiting`,
  `basalt_request_slots`, `basalt_kv_cache_used_tokens` and, for models with an elastic KV, `basalt_kv_cache_capacity_tokens`. The
  docs say `--api-key` guards `/v1/*`; whether `/metrics` asks for the key is not said: the app sends it.
- Tool calls: yes (grammar-held, OpenAI and Anthropic styles, `--no-grammar` to turn it off).
- Embeddings: **no `/v1/embeddings` in its route list**; not needed (Arena's own embedder serves them).
- Prompt cache reporting: **not verified**. The docs describe a conversation cache and checkpoints, and its totals count
  cache hits for pricing, but no `cached_tokens` in usage and no prefix-cache hit figure in `/metrics` were found; the app shows
  none for Basalt (`PrefixCache: false`).
- `.basalt` pack licences: **not verified**. Basalt's code is MIT (with Strata MIT, ggml MIT, Infernix and NInfer Apache-2.0 inside
  it: its `THIRD_PARTY_LICENSES`); each pack is a conversion of a model that has its own licence on its card (Qwen, DeepSeek,
  Tencent, Google, Mistral, Meta and others), and `.basalt` packs of other makers (community STQ packs) have none stated that
  was read. Read the card before each download. The Python packages of the image (its `uv.lock`) are not in
  THIRD-PARTY-NOTICES: their licences were not read.
- Unverified build assumptions: uv 0.14.0 on PyPI; `nvcr.io/nvidia/cuda:13.4.3-runtime-ubuntu24.04` (the tag Basalt's own
  Dockerfile uses; its archive is built on CUDA 13.0.2); `uv sync --frozen` in the archive's folder; the archive's top folder
  (`--strip-components=1`); `--gpu` taking nvidia-smi's number; `--alias`, `--totals-file none`, `--api-key-file` and
  `--health-loading` as the configuration page names them.

## Session D, A, B, E (trusted answers)

### D. Retrieval quality: pushed

- **What.** Company knowledge (`search_knowledge`, plugins, flows) is searched by meaning and by words together: BM25 over
  Postgres full-text (generated `Search`/`TitleSearch` columns, migration `KnowledgeFullText`), fused by rank. Optional
  reranker (`Knowledge:RerankUrl`, any /v1/rerank; off by default). Links between a source's documents
  (`knowledge_links`, rebuilt after a sync that changed documents) come back as `related` in the search result, readers-checked.
  Six settings under Knowledge (Hybrid, WordsWeight, Rerank*).
- **Measured.** `docs/measurements/knowledge-retrieval.md`: section recall@6 0.893 (vector) to 0.965 (hybrid) to 0.983 (+ reranker),
  with the caveat that the questions quote the docs.
- **Upgrade.** The migration adds stored generated columns to `knowledge_documents` and `knowledge_chunks`: Postgres rewrites those
  tables on upgrade (time grows with the number of passages). Test: `KnowledgeHybridTests` (old rows found after upgrade).
- **Reranker weights.** No download: `bge-reranker-v2-m3-Q8_0.gguf` (636 MB) is already in `~/llm-models/rerank`. Serving it as a
  module (compose service) is not done; it needs a yes.
- **Pre-existing failure.** `SettingsCoverageTests.Every_option_the_app_binds...`: `Engine:AskMilliseconds` has no setting (from the base commit).
- **Tour text.** "Search finds names and codes, not only meaning: company knowledge is searched by meaning and by words, and
  answers come with the documents linked to them."
- **Changelog lines.** Added: hybrid (BM25 + vector) company knowledge search, optional reranker, links between company documents,
  `related` in `search_knowledge`, Knowledge settings, retrieval eval (`evals/run_knowledge_retrieval.sh`).

### A. Trust layer: pushed

- **What.** `knowledge_trust` (owner, verified at/by, review by; own table so a re-sync never loses it) and `knowledge_reports`
  (one nightly report a day). `PUT /api/admin/knowledge/documents/{id}/trust` (knowledge.edit, audited), `GET /api/admin/knowledge/report[?day=]`,
  documents list carries owner/verified/review. `search_knowledge` results carry `status` (verified / stale / review overdue /
  unverified), `owner`, `last_verified`, `age_days`, `review_by`; the tool text tells the model to name age when not verified.
  Settings: `Knowledge:TrustedOnly` (default off), `Knowledge:VerifiedWithinDays` (365).
- **Control.** GOV-14 with test `KnowledgeTrustTests` (release session: renumber if another session also took GOV-14).
- **Open.** No admin UI yet for setting owner/review (API only; the Admin → Knowledge document list in `src/web` does not show the
  new fields). Duplicates are identical text only. Only new tables, so no upgrade test needed.
- **Tour text.** "Every answer from company documents says who owns the source and when it was last checked; set 'verified only'
  and it answers from nothing else."
- **Changelog lines.** Added: document owner, last-verified and review-by; status and age in answers; "answer only from verified
  documents" setting; nightly stale/duplicate report; control GOV-14.

### B. Grounded answers: pushed (without the measurement and the panel)

- **What.** `AnswerSources`/`ClaimCheck` (`src/Llm.Api/Knowledge/ClaimCheck.cs`): `GET /api/chat/conversations/{id}/messages/{message}/sources`
  (sources of an answer with document id, version, read-on day, status, owner) and `POST .../check` (the answer's own model lists claims
  and quotes the supporting line; the app accepts a claim only when the quote is found word for word in that source). Search results
  now carry `document_id`, `version`, `synced_at`. `Knowledge:RequireSource` ("no source, no answer"): instruction to the model, a
  stronger "no source" note when nothing is found. This is an instruction plus an after-the-fact check, not a block: a model may still
  answer from memory.
- **The "v7.4 grounded review" is code-specific**, not reusable as is; what is reused is its idea (a finding counts only on a quote
  that is verifiably in the file).
- **Not done.** (1) The unsupported-claim rate before/after is **not measured**: it needs a chat model answering the question set
  with and without the mode (a throwaway person with credit, as `run_tool_modes.py` does); the check is ready to count it. (2) No sources
  panel in the web UI yet (API only). (3) The check is not run automatically on each answer.
- **Tour text.** "Ask 'which sources?': every answer from company documents lists them with the version of each, and a check
  shows which claims the sources really say."
- **Changelog lines.** Added: answer sources with document version, claim-to-passage check, "No source, no answer" setting.

### E. Knowledge-gap report: pushed

- **What.** `knowledge_questions` (question, passages holding its words; no person), `knowledge_hits` (a document's finds per day),
  `knowledge_asks`. `GET /api/admin/knowledge/gaps` (unanswered questions, answers rated down by source and reason, documents never found,
  asks), `POST /api/knowledge/ask-owner`, `POST /api/admin/knowledge/gaps/asks/{id}/answered`, `POST /api/admin/knowledge/gaps/triage`
  (Laya workflow `knowledge-gaps`, four choices). Setting `Knowledge:QuestionDays` (90). Control **GOV-15** with test `KnowledgeGapTests`
  (renumber if another session also took GOV-15). New tables only: no upgrade test.
- **Not done / not verified.** No admin page in `src/web` (API only). The owner is not notified by mail or in the app: the ask is recorded
  and audited and shows in the report. The Laya triage call is written to the module's documented API but not run against a real laya
  module here. "Rated down by source" reads each rated chat's messages (up to 300 ratings in the period).
- **Tour text.** "What your documents do not know: the questions nobody could answer, the documents nobody finds, and a button to ask the owner."
- **Changelog lines.** Added: knowledge-gap report, ask the owner, Laya triage of unanswered questions, `Knowledge:QuestionDays`, control GOV-15.

### Flaky test: admin/knowledge.test.tsx

Cause found by reproducing under CPU load (2x cores of busy loops): the form tests typed hundreds of characters key by key into a
heavy dialog, so "adds SharePoint" and "adds an S3 bucket" passed in 2 s idle and ran past the 15 s timeout when the machine was busy.
Fix: long fields are pasted at once (`fill` helper); no retries, no longer timeout. 10 consecutive clean runs under the same load; no
other test types a string of 70+ characters.

### Follow-up (2026-12-24, after the user's yes)

- **Reranker as a stack module.** `rerank` service in `deploy/docker-compose.yml` under the `knowledge` feature (`deploy/features` line
  lists `embed rerank`): llama.cpp `--reranking` on bge-reranker-v2-m3 Q8_0, waits for `MODELS_DIR/rerank/bge-reranker-v2-m3-Q8_0.gguf`.
  **Off by default in the app**: set `Knowledge:RerankUrl` to `http://rerank:8080`. The app does **not** fetch the weights (their
  Hugging Face repo was not verified here); put the file there by hand. Not done: Helm chart, the installer's file fetch, the offline bundle.
  The container needs a GPU like `embed` does (`-ngl 99`); change to `-ngl 0` for CPU.
- **Unsupported-claim measurement** (`docs/measurements/knowledge-grounding.md`, `evals/run_knowledge_grounding.py`): Qwen3-4B, 60+20 questions:
  unsupported claims 32.8% off, 23.8% with `Knowledge:RequireSource`; it does not stop invention on unanswerable questions (2 vs 5 of 20
  answers with an unsupported claim). The mode also adds a sentence to the tool's instructions (`KnowledgeTool.RequireSourceText`), and the
  claim check now compares words only (punctuation and markup ignored).
- **Changelog line.** Added: reranker module for company knowledge (off until `Knowledge:RerankUrl` is set).

### Flaky chat tests (denied, panel)

Cause: the first test of a file that renders the chat paid for compiling the chat page (markdown, highlighting, maths) inside its own
15 s timeout (2.7 s against 0.6 s for the next test, idle), so on a busy machine it ran out. Fix: `warmChat` (test/utils) is called in
a `beforeAll` with its own 60 s limit in the 33 files that render `/chat`. Proof: 3 full web runs (195 files, 1,478 tests) clean at a
load average over 100; the chat directory clean 3 times. Not proof: with 48 busy loops added on 24 cores (load over 100 from my loops
alone) the chat tests still time out, because the page is heavy to render; that load is harsher than any real run.


### Web pages for owner, sources and gaps (2026-12-24)

- `admin/knowledge.tsx` (owner/verified/review-by per document, link to the gaps page), `admin/knowledge-gaps.tsx` (new, route `/admin/knowledge/gaps`),
  `chat/answer-sources.tsx` (sources panel, claim check, ask the owner; button in `turns.tsx` for answers that called `search_knowledge`). Tests: vitest
  for each; `tsc` clean. **Not checked in a running browser** (no stack with the new API here). The old Code Arena client has no sources panel.
- **Tour text.** "Under each answer from your documents, open its sources: their versions, how fresh each is, and a check of what the answer claims."

- **Helm entry for the reranker (2026-12-24).** `rerank` Deployment and Service in `deploy/helm/arena/templates/engines.yaml`, values `rerank:` (on with `embed`;
  CPU, `-ngl 0`; waits for `rerank/bge-reranker-v2-m3-Q8_0.gguf` in the library claim, put there by hand), `rerank: { enabled: false }` in `kind-values.yaml`.
  Render test in `tests/deploy/test_chart_render.py`. Not run on a cluster. The app still needs `Knowledge:RerankUrl` = `http://rerank:8080`.
- **Installer's file fetch for the reranker (2026-12-24).** `MediaModels.Servers` has `rerank`: `gpustack/bge-reranker-v2-m3-GGUF`, `bge-reranker-v2-m3-Q8_0.gguf` into `rerank/` (636 MB; its sha256 equals Hugging Face's `x-linked-etag`, checked with a HEAD request, nothing downloaded). The app fetches it with the other default models
  when the `rerank` service exists (compose with the knowledge feature, the chart's `rerank`): `DEFAULT_MODELS=download` at first start, or Admin → Models → Default models. **A fresh install with `download` now fetches 636 MB more.** The chart needed no other entry (it has `defaultModels` and the same models claim). Also: disk and storage labels, the picture-model list leaves the folder out. Test `RerankModelTests`.
  The offline bundle (airgapped) does not carry the file yet.

### Questionnaire embedder: measurement script ready (2026-12-24)

`tools/questionnaire-embedder.py` + `docs/measurements/questionnaire-questions.json`: run on the host with the embed module, pick the cut-off, then wire the embedder into `PassageIndex` (not done). Dry-run with `--fake` only; no real numbers yet.

Changelog line (wiki authors): GitLab sources can name who wrote each wiki page, from the wiki's git history, for the expert finder (off by default; adds LibGit2Sharp, libgit2 under its linking exception).

### Questionnaire embedder: measured, not wired (2026-12-24)

Ran the script against the stack's `embed` container (nomic-embed-text, read-only calls with the repo's own control text and questions). Words 26/28 first; embedder 23/28 at the lowest false-find-free cut-off (0.65, margin 0.004). Not wired in; see docs/measurements/questionnaires.md.

- **Reranker in the offline bundle (2026-12-24).** `airgap.sh` lists `reranker rerank/bge-reranker-v2-m3-Q8_0.gguf` (packed with `--models` and `--no-chat-models` when MODELS_DIR has it); `make-installer.sh` carries it
  like the embedding model but optional (MANIFEST `reranker: packed | not on this host | left out`). Tests: `test_airgap.py`, `EmbedModelTests` in `test_installer.py`. The installer does not warn when a host lacks it (the service just waits). The bundle gets 636 MB larger when it is there. The full `test_installer.py` run on a loaded host (load ~22) failed 6 interrupted-upgrade tests
  by timing; each passes alone (pre-existing sensitivity, not fixed here).

## 8.13.1 item 3: the benchmark catalog and the README model list (2026-12-25)

- **What.** `benchmarks/<pack>/<benchmark>.yaml`: 104 manifests in 13 packs, each with the status `runs`, `convertible`,
  `needs-harness` or `external-score-only` and facts read on 2026-12-25 (licence and size from Hugging Face's and GitHub's APIs,
  the Artificial Analysis Intelligence Index v5.1.1 from its methodology page). Not a bundle format: nothing in the C# app reads them.
  `tools/benchmark-catalog.py` (check, `--write` the page `docs/benchmark-catalog.md`, `build --out` one zip a pack),
  test `tests/deploy/test_benchmark_catalog.py`. Manual page added in `manual.ts`.
- **Runners.** `tools/public-benchmarks.py` gained mmlu-pro, mmlu-redux, gpqa-diamond, aime, math, arc-challenge, truthfulqa,
  mgsm, global-mmlu-lite, simpleqa, omni-math. Proof: stand-in rows in the datasets' shapes (`tests/fixtures/public-benchmarks`),
  committed bundles and reference answers, `tests/deploy/test_public_benchmarks.py` and `PublicBenchmarkTests` (C#, Arena's real
  scorers: the right answer passes, "No idea." fails; ran 34 tests green with `./tools/dn test`).
- **Models.** README "Models" table between `<!-- models:start/end -->`, from `tools/model-catalog.json`; `tools/model-catalog.py`
  fails when the code (MediaModels.cs, Models3d.cs, MODEL in .env.example and the Helm values), the catalog and the README differ;
  `--refresh` re-reads licences and sizes from Hugging Face. Test `tests/deploy/test_model_catalog.py`. No scores: none measured.
- **Changelog lines.** In `## v8.13.1` of CHANGELOG.md (three bullets, written by this session as asked).
- **Not done, on purpose.** No dataset was downloaded (metadata and one methodology page only). Nothing stores an external score
  in Admin → Benchmarks: the catalog says to type it as a scorecard KPI. The C# app does not read the catalog.

## Hotfix 8.13.1, item 1 (thinking per model)

- **What.** `LocalModel` and `RemoteModel` have `ThinkingDefault` (what the model's record says) and `ThinkingLevel` (set by an
  admin); migration `ThinkingPerModel` (two nullable columns, no default needed; upgrade test in `ThinkingPerModelTests`).
  `ThinkingPresets.Of/For` is the one resolver: set, else record, else `Chat:DefaultThinking`, none for a model that does not
  think. Used by the chat answer and its agents (`ChatService`), the API and Code Arena key path (`AnswerCache`, only when the
  caller names no thinking; a non-thinking model has the fields stripped), and benchmarks (`BenchmarkRunner`, unless the
  bundle says `off`). `/api/chat/config` has `thinkingDefault` per model (the top-level `defaultThinking` is gone);
  `PUT /api/admin/models/{name}/thinking` writes it; Models → Details → Thinking.
- **"Manifest".** There is no model manifest file in this repository, so the model's own record (its row) plays that part.
  `ThinkingFamilies` (Models/) fills `ThinkingDefault` from a small family table (gpt-oss, Qwen3+, DeepSeek R1/V3.x, GLM 4.5+,
  Kimi K2, MiniMax M2, Nemotron, ...) else from the GGUF template (`ModelProfile.ThinkingStyle`: reasoning_effort or
  enable_thinking → medium), none for a model that does not think. It runs when a model is added or changed (only if empty),
  for remote models when their server is saved, and at every start for rows still empty (`StartupDatabase`). The table gives a
  default only, not a list of supported levels: the picker offers every chat level.
- **Left alone on purpose.** `ModelBench` (always off for its short tests), `SmallModel.NoThinking`, Hurry, Between-tools
  levels, an assistant's or flow step's own level. The 8.13 tour is not touched (a hotfix does not reopen it).


## Hotfix 8.13.3 (thinking levels are a list per model; vLLM v0.36.0)

- **Why.** 8.13.1's "per model" was one default level while the picker still offered the company's list. Now: `LocalModel` and
  `RemoteModel` have `ThinkingLevels` ("level:Label,..." text; null: none known, follow the company's) and `ThinkingLevelsSet` (an
  admin wrote it); `ThinkingLevel` is the admin's default and `ThinkingDefault` the record's. Migration `ThinkingLevelsPerModel`.
- **Code.** `ThinkingFamilies.Known` has the list and default per family (reasoning_effort families: gpt-oss; toggle families:
  off/on; always-thinking: on); `Infer` gives them (family, else template style); `Check` validates what an admin writes; `Edit`
  applies a form save (levels, default, reset, or follow the family again while not written); `FillAsync` fills rows with no list
  at every start (keeps a recorded default the list has; never touches a written list). The one resolver is `ThinkingPresets`:
  `Levels`, `Of`, `For`, `Clamp` (nearest level; used by the chat answer and, for what a caller asked, by `Apply` in the API
  path), `Describe` (the shape the Models and servers lists give). `TemplateKwargs("on")` is `enable_thinking: true`.
- **API.** `/api/chat/config` models have `thinkingLevels` and `thinkingDefault`; `/v1/models`, `/v1/models/{id}` and `/v1/model/info`
  (`OwnApi`) have `reasoning_levels`, `supported_reasoning_efforts`, `default_reasoning`. The form fields are `thinkingLevels`,
  `thinkingDefault`, `resetThinking` on `PATCH /api/admin/models/{name}`, `POST /api/admin/models` and each model of
  `PATCH /api/admin/servers/{id}`. `PUT .../thinking` is gone.
- **Web.** `thinking-levels.tsx` (editor, chips); the chat picker, "With thinking" and Code Arena read `thinkingLevels`.
- **Not proven.** The family table's levels are from what each family documents, not tried on each model; Seed-OSS's real knob is
  a thinking budget (here: off/on only); no request was sent to a real engine with a clamped level.
- **vLLM pin.** `vllm/vllm-openai:v0.36.0` in the Dockerfile, compose, settings, tests and docs (the release exists on GitHub and
  PyPI; the Docker Hub tag was not pulled here). The PyPI/ROCm build stays on 0.34.0.

## Hotfix 8.13.1, item 2 (load test, quick test)

- **What.** The Test button of the Models page is gone; **Admin → Benchmarks** has three tabs: task benchmarks, **Load test**, **Quick test**.
  Quick test is the old Test (capability and capacity, media models too) moved to `/api/admin/benchmarks/quick/…`; its requests are tagged
  `benchmark` (they were `model-bench`, which the scorecard did not leave out).
- **Load test.** New table `load_runs` (migration `LoadTests`; parameters, preflight and steps as JSON, one row a run). Code in `src/Llm.Api/Load/`:
  `LoadGenerator` (async, a task for each user, the clock's time for steps, think time, limits and latencies), `LoadTargets` (gateway: `GatewayChat`;
  engine: `HttpLoadTarget`, its own HTTP/1.1 pool with a connection for each user), `FileLimits` (reads `/proc/self/limits`), `LoadEstimate`
  (size, files, confirm), `LoadRunner` (one at a time, beat, never restarts, stop at once), `LoadEndpoints`. Same permission as benchmarks
  (`models.manage`). Web: `load-test.tsx`, `load-chart.tsx`, `load-math.ts` (the knee, also in C# as `Knee.Of`), `quick-test.tsx`.
- **Feeds.** `ModelCapacity` (dashboards' capacity) reads the latest of a quick test's capacity and a load test's best step; the scorecard has a new
  Platform KPI `load_users` (Users a model carries, company only).
- **Tests.** `LoadGeneratorTests` (a Kestrel server on a real socket, a clock the test moves: the ramp holds each step's users at once, latencies
  from the clock, early stop, timeouts, stop, non-streamed, **1024 users over real connections**), `LoadArithmeticTests`, `LoadEndpointTests`
  (estimate, confirm, a run through the gateway, stop, capacity), scorecard test, web `load-test.test.tsx` and `load-math.test.ts`.
- **Limits on purpose.** Through the gateway at most 128 users (each answer is a ledger line written to the app's database, whose pool is 100
  connections by default and shared with everyone); more users ask an engine copy straight (`target: engine`, own HTTP/1.1 pool, company CAs
  trusted, copy NAME@i chosen in the page). The ramp always ends at the most users. One load test at a time, never beside a benchmark run.
  Scorecard and dashboards' capacity count tests through the gateway only (a copy is not the model). The full-suite run showed one failure that
  is not this item's: `SettingsCoverageTests` (docs name `Database:MigrationTimeoutMinutes` and `Database:StartWaitMinutes` with no place in
  Settings: the upgrade-timeouts item).
- **Not done / unproven.** No run on a real model or engine, and no real 1024-user run against one. Whether the app container's open-files limit
  holds 1024 users in the live stack is unchecked (the preflight reads it and refuses; `deploy/` sets no `nofile` for the API: the container
  engine's default applies, and nothing was changed there). DCGM/queue readings were not seen on a real GPU host. Power needs
  `nvidia_smi_power_draw_watts` or `DCGM_FI_DEV_POWER_USAGE` in Prometheus.

## 8.13.1, item 4: upgrades of a big database

Pushed. A report: `arenactl upgrade` timed out on a big database and the rollback failed too.

### Causes found (in the code; the user's own logs were not seen)

1. **Npgsql's 30 s command timeout** on the migration. 8.13.0's `KnowledgeFullText` adds stored generated columns, so
   Postgres writes both knowledge tables again; measured on a scratch Postgres: 90 s for a 1.8 GB table by hand, and 145 s for
   the real migration on 4M rows (3.5 GB) through the new `migrate` command. The migration
   was cancelled (and rolled back) and began again for ever; `catch (NpgsqlException) when attempt < 30` also retried
   real errors such as a full disk. No installer timeout could fix that.
2. **`compose down` gave Postgres 10 s**: SIGKILL in the middle of the rewrite, then a crash recovery on the next start.
3. **Postgres health check** `pg_isready` with no start period and 3 retries: during that recovery it turned unhealthy
   and `compose up` (the app depends on it being healthy) failed, in the upgrade and in the rollback.
4. **The rollback's backup of the data as it is** ran with the stack down: an archive of the whole data folder (with the
   half-written rewrite in it, the largest copy there could be) instead of a dump; a full disk made it fail and the
   rollback stopped with nothing restored (exit 5).
5. **backup.sh restore** waited 120 s for `pg_isready` on the socket (the temporary server of a first start answers
   there, then goes), ignored a psql that lost its connection ("psql reported errors", then done), and stopped
   Postgres with the 10 s grace after a bulk load.
6. The rollback's wait for the stack was the same `--timeout` that ended the upgrade.

### What changed

`StartupDatabase` / `DatabaseBootstrap` (no command timeout, transient errors only, a `migrate` command);
`installer.sh` (`pg_preflight`, `migrate_database`, `watch_db`, `pg_ready_wait`, `pg_abort_backends`, `rollback_wait`,
`--stall`, `ARENA_UPGRADE_TIMEOUT/STALL/MIGRATION_MBPS/ROLLBACK_FLOOR`, stop grace, rollback skips the restore when no
migration committed and the new app never served); `backup.sh` restore; `docker-compose.yml` Postgres health check;
`deploy/migration-weight`. `KnowledgeFullText` is left as released (the stack is down while it runs, so
`CREATE INDEX CONCURRENTLY` buys nothing and would leave the transaction the rollback relies on); no migration changed,
so no upgrade-with-data test was needed.

### Tests

`tests/deploy/test_installer.py` (fake Postgres: `FAKE_DB` in `fake_engine.py`): a migration longer than `--timeout`
succeeds; the timeout scales with the database; too little disk refuses before any stop; a stalled migration is ended
and nothing is restored; a failed one is not retried; a committed one with a release that does not come up restores;
a restore that loses its connection gives exit 5 and `upgrade` again finishes it; recovery waited for by its log, and
given up on when the log stands still. `tests/Llm.Tests/StartupDatabaseTests.cs`: which errors are retried.

### The timeout map (before, then now)

| Where | Before | Now |
| --- | --- | --- |
| Npgsql command timeout of a migration | 30 s (the default) | none; `Database:MigrationTimeoutMinutes` |
| App start waiting for Postgres | 30 tries of 2 s, any `NpgsqlException` (a full disk too) | connection errors only, 30 min (`Database:StartWaitMinutes`) |
| App image `HEALTHCHECK` | 30 s start period, 10 s, 5 retries | same; the migration no longer runs inside it |
| Postgres compose health | `pg_isready` on the socket, 10 s, 3 retries, no start period | TCP, start period 30 s, 360 retries |
| `compose stop`/`down` grace | the engine's 10 s | Postgres 300 s+ (scaled by size), the rest 30 s |
| `installer.sh --timeout` (wait for the stack) | 15 min | 15 min or twice the estimate unless given; `ARENA_UPGRADE_TIMEOUT` |
| The migration itself | inside that wait | its own step: no limit while it shows work, `--stall` 30 min without (`ARENA_UPGRADE_STALL`) |
| `answer_until` (version check) | 90 s | same |
| `drop-litellm-database --wait` | 600 s | same |
| backup.sh `pg_dumpall`, restore's `psql` | none | none (the dump is checked afterwards) |
| backup.sh restore waiting for Postgres | 60 x 2 s on the socket | TCP, while its log moves, `ARENA_PG_STALL` 30 min |
| Rollback's wait for the stack | the upgrade's `--timeout` | at least twice it, and 15 min (`ARENA_ROLLBACK_FLOOR`) + the database / 50 MB/s |
| arenactl `output()` | 120 s | same (status probes, not the upgrade) |

### Also checked

- `migrate` run with `tools/dn run` on an empty scratch Postgres (213 migrations, 12 s); then 4M rows in
  `knowledge_chunks`, `KnowledgeFullText` removed again and migrated: 145 s, exit 0, the progress signal (WAL position,
  one busy statement) matched EF's `ALTER TABLE ... ADD "Search" ... GENERATED` all along. An index build was ended with
  `pg_terminate_backend`: nothing left behind. The scratch container and volume are removed.
- `Dockerfile` ENTRYPOINT is `dotnet Llm.Api.dll`: the installer replaces it (`--entrypoint dotnet`), or `migrate`
  would have been an argument of the app.
- The rollback skips the restore only when this installer's record says, in so many words, that the migration committed
  nothing, the new app never served, no volumes were moved and no `--from-backup` restore ran.
- The deploy suite (625 tests): the only errors are `test_traefik_routes` (`docker network create` fails on this host) and
  tests that need the whole checkout, which pass in it (`test_release_scan`, `test_licence_check`, `test_images_for`).

### Unproven

- No real engine ran the installer path (the fake engine and fake Postgres did); the offline scenarios (tools/offline-e2e)
  were not run though the installer and compose changed.
- A real run on a database of hundreds of GB. Measured: the ALTER and the progress signal on a 1.8 GB scratch table
  (container and volume removed afterwards), the abort of an index build by `pg_terminate_backend`.
- The cause of the user's own rollback failure is inferred from the code (items 2 to 5); their logs would say which.
- `docker compose run --name` and `down --timeout` under Podman compose; the Helm chart's probes (Kubernetes) probably
  loop the same way on a long migration and were not changed.

### 8.13.1 item 3, review fixes (2026-12-25)

- Converters read Hugging Face's real layouts (a folder for each language or subject, only the test files, Arrow and Parquet next to JSONL and CSV); the fixtures follow those layouts. The Parquet and Arrow readers were not run (no pyarrow here).
- Every converted set now runs through the runner and the gateway on a stand-in model that knows the answers and one that does not (`PublicBenchmarkRunTests`): 100 and 0, judged sets graded by a stand-in judge.
- Artificial Analysis entries corrected from its full methodology page (version history, weights, datasets, licences, sizes); VIALS added; the standalone Core Intel sample models are in the model catalog and its check.
- Found, not fixed (not mine): `qwen3.8-flash-next.rtx5090.env` lists three of the four UD-IQ4_XS files and says 94.1 GB.

### Benchmark data bundles (2026-12-26)

- 21 real bundles (MMLU, MMLU-Pro/Redux, GSM8K, MATH-500, AIME 24/25, Omni-MATH, SimpleQA, ARC-C, TruthfulQA, HumanEval/+, MBPP/+, MGSM, Global-MMLU/Lite, MMMLU, WMDP, BBQ) made from the sources' own files (no proxy), attached to the v8.13.2 release as `benchmark-data-*.zip` with README (sources, revisions, licences) and SHA256SUMS. Not shipped: gated sets, HMMT (NC), HellaSwag (no licence), ARC-AGI-1/2, XSTest, LongBench v2, RULER (no converter).
- Converter: six new readers; skips damaged source rows with a message (U+FFFD, control characters, empty answers, MBPP+ 737/787/794/596, HumanEval+ 32, known wrong Tajik/zh/ko Global-MMLU keys); CSV is no longer split at U+2028/form feed inside a quoted field (MMMLU rows were split in three languages).
- Checked: all 22 bundles load in `BenchmarkBundle.Read`; right answers pass and wrong ones fail; canonical solutions pass their hidden tests in the sandbox image; five independent reviewers compared every task with its source.
- Open: MATH-500 and the letter scorer match literally (`\$18.90`, `90^\circ`, lowercase letters fail); ARC-AGI-2 tasks are on GitHub (120 files, 1.4 MB), the catalog URL was a model-outputs repo and is fixed, no converter yet.

### 8.13.4 (branch v8.13.4 from v8.13.3, started 2026-12-27)

Five requests: scopes UI, pack upload, storage areas and clean-up, full `/v1/models`, MCP of the internal tools for Code Arena.

- **Item 1, scopes UI (done).** Table of scopes (counts for admins only, derived scopes under their parent), a page for each (`/admin/scopes/:id`, `/scopes/:id`), Add a source in steps (type, search, ONE branch, look). Decision: the data model is unchanged (an item keeps `refs[]`); the UI shows one line per branch and saves them together, so there is no migration and no upgrade test is owed. Not delivered: GitHub and Gitea repositories as scope sources: `SourceRegistry` registers only the repositories Core Intel indexes, all "gitlab:"; the wizard lists hosts from the source key, so they appear when the registry emits them.
- **Item 2, pack upload (done).** Core Intel stages uploads in `<packs>/.uploads/<id>` (`PackUploads`), reads packs with `Registry.Inspect`, compares with installed, installs through `Registry.Install`; the app streams the file through (`core-intel-upload` client, 2 h timeout) and audits upload and apply. Unproven: a multi-GB upload through Traefik and a browser (no timeout or size limit is set in `deploy/config/traefik`, the entrypoint's own are not checked).
- **Item 3, storage (done, tests pass; unproven on a GPU host).** `areas` in the storage report (`StorageAreas`), `kv-cache` clean-up (dry run in the app; the run writes `<ConfigDir>/kvpurge`, and the engines' `router.sh` removes the files because the app mounts `/kvcache/*` read only and is not their owner), Python/3D/Lean job leftovers, settings `Storage:UnusedFileDays` and `Storage:KvCacheCleanDays`. A test keeps compose volumes and the list in step. Compose changed (two read-only mounts), so the offline scenarios are owed. vLLM's KV tier: host command only. Helm: the app mount is not added, areas say not mounted.
- **Item 4, full model pages (done, tests pass).** `Deployment.Facts` (kept out of `Info`, so fingerprints are unchanged), built from the model's record and its file's header; `OwnApi.Decorated` adds family, parameters, quantisation, default sampling, engine, server, status, limits, structured output and cost to `/v1/models`, `/v1/models/{id}` and `model_info`. Only known facts are written; a server's key and address are never read from `Params` (tested). Not delivered: licence and languages (not stored anywhere; omitted, not guessed), embedding size (embeddings models are not listed to keys), vLLM/remote parameter counts (their files are folders or another server's).
- **Item 5, MCP of the internal tools (done, tests pass).** Arena MCP already served every chat tool as the person, with audit, credit and the per-minute limit (`ArenaMcp`); what was missing is added: the `studio` tool (`studio_start`, `studio_job`, `studio_gallery`: paint-over, enlarge, cutout, music, trace, animate, 3D and more, through the studio's own `MediaEndpoints.BeginAsync`), the read-only `benchmarks` tool (Manage models), `studio` counted in the rate limit, and `mcp` (url, tools served) in `/api/code-arena/config`; table of tool names in `docs/mcp.md`. Not delivered: a VM tool (it lives in Code Arena, not in Arena), the functions' schemas inside the config (they are `tools/list`'s: listing them would start every tool).

### Benchmark catalog 228 + weekly renewal (2026-12-26)

- 123 new manifests (DeepSWE, NL2Repo, Work360, Chartography, VideoIndex, SWE-Sweep, THU-ResearchMath and about 115 more), found and cross-checked by two research passes (a verifier per batch, then corrections applied). 85 are `convertible` (a converter is the only thing missing), 94 `needs-harness`, 22 external. Facts are from the pages named in each manifest; nothing was downloaded.
- `tools/benchmarks-weekly.py` + `arena-benchmarks-weekly.timer` (Saturdays 03:00, installed for this account): reads each bundle source's revision, rebuilds what changed, checks it, publishes `benchmarks-DATE`; `--drift` writes `benchmarks-data/drift.md` (dead, gated or relicensed addresses). `--adopt` recorded the 26 shipped bundles; a forced rebuild of gsm8k, xstest, arc-agi-2 matched them exactly.
- Converters: 46 more sets downloaded (644 MB, direct, revisions in /var/tmp/bench-data/*/REVISION) and made `runs` (44 published by the weekly tool, JMMLU and KMMLU never: no-derivatives). Written by builder agents, each re-checked by an independent verifier against the source rows; fixtures are 4-6 real rows; recipes in `tools/benchmarks-weekly.d/sets-2026-12-26.json`. ZebraLogic could not be built: its public rows hold no solutions (needs-harness now).
- Not done: none of the 44 is attached to a release yet (the first Saturday run does it, or run `tools/benchmarks-weekly.py --publish`); the full .NET suite was not rerun (tooling and docs only); the new bundles were not loaded in a live Arena.

## 8.14 (started 2026-12-31, branch v8.14)

- Designs: docs/design/code-review-tasks.md (items 1-4, agentic mode agreed with Code Arena), docs/design/model-use-history.md (item 10).
- Item 8 media modal: merged (aa1c68df). One `media-modal.tsx` provider; old ImageViewer/MediaPlayer/new-tab openers deleted. PDFs open as server-drawn pages (needs the sandbox), not an embed (CSP). Unproven: e2e not run, Firefox/Safari/touch, no tests for story/graph/deck/vector openers.
- Contracts with Code Arena (2026-12-31): source headers X-Arena-Source/Session/Agent/Job/Memory; compact API `/api/code-arena/{memories|skills}/compact/{preview|apply|undo}`; company memory API; 503 `model_out_of_hours`; names `/api/code-arena/security` and MCP tools unchanged.
- Code review reworked 2027-01-01 by the user's second list: tasks by hand (no schedule), the connected GitLab only, skills chosen by the model, a tag or commit for each repository of a change report, a task in three pages, old security reviews as results of no task, a scope's source from one dialog. Migrations `ReviewTasksByHand`, `ReviewSkills`, `EarlierSecurityReviews`. GitHub and Gitea stay in scopes, code hosts, MR reviews and automations. Unproven: the model's choice of skills with a real model; the pages against a real server (seen in Chrome with made-up answers); the agentic engine's skills folder with the real binary.
- Access rules now reach Core Intel's listed projects outside the index (`ArenaRules`): before, a deny rule closed indexed ones only.
- Code review suggestions (2027-01-02): core-intel `repo_search` and `repo_refs`, `/api/code/code-review/repo-search` and `/repo-refs`, one `suggest-input.tsx` for the repositories, branches, tags and commits of a task. Unproven: against a real GitLab (branches sorted by update, commit search, descriptions in the listing).
- Note: local `main` in ~/llm-service was 15 commits behind origin/main; v8.14 was cut from origin/main.

### Packs renewal 2027.01.01 (2027-01-01)

- The Friday timer released `packs-2027.01.01` with 11 packs; grc, law, commoncriteria, sqlite, web and cpp failed there (fetch timeouts; cpp-docs is gone). Retried by hand from a clean worktree, and the same release was completed at the user's request: commoncriteria (23,387 pages, was 23,385) and sqlite 3.55.0 (848 pages, was 847) built and added; golang, grc, iso, qt and cppreference (unchanged upstream) hosted on it too, so it holds 18 packs; `index.json` and `SHA256SUMS` regenerated and the assets' digests checked against the library's files.
- Left out: **law** (UK legislation.gov.uk 503, Canada laws-lois.justice.gc.ca 403, Switzerland fedlex connection reset, on every try), **web** (a source's git fetch failed on every try), **cpp** (upstream gone). Their index entries still point at the earlier releases. commoncriteria: five protection-profile PDFs answer 404 now and are skipped.
- Fixed: web's `graphql` source (its docs moved to `src/content/learn` and `src/content/faq`; the old paths stopped the whole web build). Not built after the fix: the fetch failed first, so the new path is untested on a real build.
- Lessons: five parallel `gh release upload` runs on a 260 KB/s line end in HTTP 408, so upload big packs one or two at a time with packs-weekly's `upload()`; the GPU showed an NVML driver/library mismatch on 2027-01-02 (embedder needs `--cpu`).
- Not done: loading into the live stack (needs the user's yes); the smoke test was full-text only (FTS5, two or three queries per pack), not `docs_search` with embeddings.
