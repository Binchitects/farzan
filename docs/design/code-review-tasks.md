# Code review: tasks, repositories, change report (8.14)

Asked 2026-12-31 (items 1 to 4 of the 8.14 list). Status: design, before code.

## Rename

- The page "Security review" becomes "Code review": nav title, `/code-review`, help, docs, tour. `/security`,
  `/security/scans/:id`, `/security/batches/:id`, `/code/security/:id` redirect (movedPages). No other old-name code.
- API `/api/code/security/*` becomes `/api/code/code-review/*` (scans, batches, sbom, sarif, findings as today).
- Audit events `security.review.*` become `code-review.*` (old stored rows are not rewritten; the audit filters and the
  compliance checks that name them are updated, guarded by compliance-docs.py).
- Permissions stay: `review.run` starts, `reviews.admin` sees all. `security.read` is Admin > Security, a different thing.
- `SecurityScan`, `SecurityFinding`, `SecurityBatch` keep their names and tables: they are the security job's results.
- NOT renamed until the Code Arena session agrees: `/api/code-arena/security` and MCP tool names.

## Task and run

`CodeReviewTask` (table `code_review_tasks`): Id, OwnerId, Name, Preset (`security` | `change-report` | `custom`),
Prompt (extra instructions), SkillIds (uuid[]), PackIds (text[]), ScopeId?, Model?, Repos (jsonb: list of
{host, project, refKind `branch|commit|tag`, ref}), DefaultRef, Mode (`together` | `separate`), Schedule (cron, null =
manual), Enabled, Shared (owner only, or everyone with review.run), CreatedAt, UpdatedAt. New NOT NULL array columns
have `defaultValueSql` and an upgrade test.

`CodeReviewRun` (table `code_review_runs`): Id, TaskId? (null: a one-off started from the page, same shape), UserId,
Preset, Status, Step, Model, Mode, Repos snapshot (jsonb, the refs resolved to commits once known), BatchId?
(security together/separate: the existing `SecurityBatch`, its scans are the per-repo children), ReportId? (change report),
Summary (Markdown, the combined report), tokens, Error, times, Trigger (`manual` | `schedule` | `api`).
A run is the unit in history; the table of tasks shows the last run and its open findings.

Modes: `together`: one cross-repo run (today's batch with `Cross`). `separate`: one scan per repository, each on its own,
then one combined report (no cross-repo paths section). A single repository is both.

Endpoints (`/api/code/code-review`): `tasks` GET/POST, `tasks/{id}` GET/PUT/DELETE, `tasks/{id}/run` POST,
`runs` GET, `runs/{id}` GET/DELETE, `runs/{id}/export` GET (md, csv, json). A schedule is run by the one worker that
already runs scheduled automations' cron helper (`Schedules/Cron.cs`), leader gated.

## Repositories and refs

- Picker source: the person's code host links (`/api/account/code-hosts`: gitlab, github, gitea) through the existing
  `/api/code/projects` and the branches relay; same guided steps as the 8.13.4 scopes page (source, search, repository,
  one branch or commit). Manual URL: https only, no credentials in the URL, no `file`, `ssh`, `ext` transports, no
  loopback, link-local or private addresses (resolved, and checked again after redirects).
- GitLab stays read-only: reads go through core-intel as the person, as today.
- Per repository ref (branch or commit), with a run default. Resolved to a commit when the run starts and shown.
- Reading: core-intel owns git. It reads at the resolved commit from its mirror (no working tree on the app host). A manual
  URL not yet indexed is mirrored by core-intel into a temporary area, shallow at the ref where the host allows, removed
  after the run; tokens are passed through an askpass helper, never in a URL, the log or the audit.

## Change report (preset)

For a date or ref range over the repositories: authors, commits, files, churn (git log, numstat); Code Arena
involvement (trailer or note written by Code Arena: to be agreed with that session; until then only what the git
history shows: no guess); time taken (estimated from commit gaps and Code Arena session durations, labelled
"estimate" with the rule used); code quality (the model reads the diffs against a written rubric; tests touched,
risk); each person's skills and knowledge shown by the work, each claim carrying its evidence (commit ids).
No score is shown without its basis. Admin-only by default (`reviews.admin`), audited, a setting decides who may
run or read reports about other people. Output per person and per repository, export as Markdown, CSV and JSON.

As built: `change_reports` (one a run) and `change_report_people` (one row a person, or a person and repository when
separate), so that one person's part can be exported, erased and left out alone. The period (`days`, `from`/`to` or
`sinceRef`) is on the task and copied to the run. Core Intel answers `commit_log` and `commit_diff` from its mirror, or from
a temporary copy made with its history. The git facts, the time estimate and the Code Arena detection are plain code
(`ChangeHistory`, `WorkTime`, `ChangeFacts`); the model is asked once a repository for what changed and once a person for
the rubric. The setting `Reviews:ChangeReports` (`off`, `admins`, `reviewers`) is asked at each run and each reading.

## Leaderboard metrics (item 4)

Per-person programming skill, knowledge and specialty (languages, areas) derived from the change reports and
review evidence and Code Arena usage, each number with its evidence, a time window, an opt-out per person, and the
report's privacy rules. Stored as rows of `(person, metric, window, value, basis jsonb)`; shown on the existing
leaderboard and scorecard.

As built: `person_metrics` (UserId, Metric, Window in days, Value, Basis jsonb, At), worked out by plain code (`MetricRules`)
after each report that counts, when such a run is deleted, and daily. `MetricValue.Of` is the only way to make one, and
makes none without a basis. Others' metrics are for reviews admins even where reports are opened to reviewers, because they
name parts of repositories. The opt-out is `AspNetUsers.CodeMetricsOffAt`: it also hides the judgements in old reports.
Nobody is ranked: people are listed by name.

## Unproven at design time

Code Arena's marker for its commits; the time estimate's accuracy; the quality rubric's agreement with humans.

Still so as built. Code Arena marks (`Co-Authored-By: Code Arena` with `Code-Arena-Session`) only the commits it makes
itself: a trailer may be forged, or lost in a squash, and its work committed by a person cannot be told. The estimate has
been checked against its rule, not against hours anybody noted. Nobody has compared the rubric's scores with reviewers'.
A diff can hold words meant for the model; judgements must cite commits it was shown, which limits a lie, not a flattery.

## Agentic mode (added 2026-12-31, agreed with the Code Arena session)

A task has `Engine`: `quick` (single-shot, as above) or `agentic`.
- Farzan creates the sandbox and the workspace (repos read through core-intel at their resolved commits, written read-only
  into the workspace), no network by default (optional allow-list for dependency fetch), no secrets in it, CPU/memory/disk
  and wall-clock limits, a token and cost budget.
- Farzan runs Code Arena's static binary in it: `code-arena -p PROMPT -C WORKSPACE -m MODEL --only-tools ... --max-turns N
  --max-seconds S --max-cost N --max-tokens N --skills LIST --job-file SPEC.json --result-file PATH --output json --benchmark`
  (the last flags are Code Arena's to add: `--max-tokens`, `--skills`, `--job-file`, `--result-file`).
- Config by env (Code Arena's own names): `ARENA_URL` (gateway), `ARENA_API_KEY` (a per-run key limited to the run's budget and
  model, revoked at the end), `CODE_ARENA_HOME` (a clean writable directory per run), `CODE_ARENA_BENCHMARK=1` (no web, memory
  or Arena chat sync).
- Result file: `{findings:[{path,line,cwe,severity,title,evidence,fix}], checklist:[{id,text,status}], transcript, usage,
  exit_reason}`; exit codes 0 ok, 3 needs a decision, 4 limit (max_turns|max_seconds|max_cost), 5 blocked, 6 unsaved. Findings
  go through the same checks as quick mode (line cited, CWE known, refutation pass) before they are kept.
- Every model call of the run carries `X-Arena-Source: code-arena`, `X-Arena-Session: <run id>`, `X-Arena-Job`, and is a
  ledger row tagged with the run (item 10). Transcript and result are attached to the run.
- Unproven until Code Arena ships those flags: the whole path; the allow-list fetch; how well agentic findings compare with
  quick (to be measured on the security benchmark before it is advertised).

Names kept as they are until Code Arena ships a version that knows new ones: `/api/code-arena/security` and the MCP tool names.

### Code Arena headless contract as built (its docs/headless.md, unreleased 2026-12-31)

`code-arena -p "" --job-file job.json --result-file out/result.json --output json -C WORKSPACE --benchmark`. Job keys (all optional,
an unknown key exits 2): prompt, skills[], maxTokens, maxSeconds, maxTurns, maxCost, onlyTools[], model, mode. Exit 0 completed,
3 needs_decision, 4 limit (max_turns|max_seconds|max_cost|max_tokens), 5 unfinished/blocked, 1 error. Result: findings[{path, line,
cwe?, severity info|low|medium|high|critical, title, evidence, fix?}], checklist[{id,text,status todo|doing|blocked|done}],
transcript[], tokens_used; written atomically, also on a time limit or signal (then checklist and transcript are empty).
Farzan maps `info` to its lowest level and a missing CWE is a finding without one (the quick mode's "CWE known" check does not apply:
an agentic finding without a CWE is kept but marked unclassified). Exit 6 (the result could not be saved) is an early stop too. Besides
`ARENA_URL` it needs `ARENA_GATEWAY_URL`. It now sends the X-Arena-* source headers; a run's calls are tagged by its own key all the
same (the key's run id), whatever the headers say: what runs in the sandbox does not choose what it is booked as.

### Agentic mode as built (8.14)

- **Sandbox**: a kind of its own on the sandboxes' folder protocol (`services/sandbox/runner.py`, `SANDBOX_RUN=code-arena`), not the
  chat's Python sandbox: that one runs Python only, cannot start another program, and ends after 300 seconds. No network: the
  runner's relay on 127.0.0.1 takes the run's key alone and leaves each request in the `calls` folder; the app answers it, from an exact
  list (the chat, completion, message and response calls of `/v1`, and `GET /v1/models`) through its own gateway. Nothing else of the
  app is reachable. An answer goes back whole, not token by token.
- **Limits**: turns, seconds, cost and tokens are Code Arena's to keep, and the run key's budget holds them at the gateway too (the
  requests in flight may pass it). Processors by affinity, memory per process (RLIMIT_DATA) with the container's as the lid, the disk by
  a watcher and a file's size limit, the wall clock by the runner: SIGTERM, 15 seconds to write the result, SIGKILL.
- **Workspace**: the files at the commit, read through core-intel as the person, as a tar; 64 MB in all and 1 MB a file, code first;
  what is left out is counted in the report. Together: one sandbox, a folder for each repository. Separate: one each, one after the
  other, with one budget for the run.
- **Key**: kind `run`, for the run's model alone, with its token and cost budget and an end; works only from the app's own machine, signs
  nobody in, takes no Arena MCP; revoked as the run ends, and what an app that went away left is revoked as the next starts.
- **Checks**: a finding's line is found again within three lines of where it says, and its evidence must quote it, or it is dropped; its CWE is
  looked up, and one that is unknown or missing is kept as unclassified; the second pass tries to refute it, on the run's budget.
- **States**: exit 0 is done; 3, 4, 5 and 6 are `stopped`, with why, and keep what was found; anything else, no program in the sandbox, or
  no readable result is failed. A stopped scan does not count in the security overview.
- **Settings**: `CodeReviewAgent:OnlyTools`, `CodeReviewAgent:FetchHosts` (empty: off; the sites are read by the app, GET only).
  At install: `CodeReviewAgent:Dir` (`/agent-sandbox`), `CodeReviewAgent:AppUrl`.

**Not wired by the installer yet.** Until it is, an agentic run fails and the task's page says that there is no sandbox:

- an image with Code Arena's static binary at `/opt/code-arena/code-arena` (or `SANDBOX_CODE_ARENA`) on the sandbox image, and its
  place among the release's images;
- the service, its profile and its volume, mounted at `/agent-sandbox` in the app, and the volume's owner (`VOLUME_OWNERS`):

```yaml
  code-review-agent:
    <<: *service
    image: arena-code-review-agent
    profiles: [code-review-agent]
    init: true
    network_mode: none
    read_only: true
    cap_drop: [ALL]
    cap_add: [SETUID, SETGID, CHOWN, DAC_OVERRIDE, FOWNER, KILL]
    security_opt: [no-new-privileges:true]
    environment: { SANDBOX_RUN: code-arena, SANDBOX_SLOTS: "1", SANDBOX_MAX_TIMEOUT: "14400" }
    pids_limit: 512
    mem_limit: 9g
    cpus: 4
    tmpfs: ["/work:size=4g,mode=0711", "/tmp:size=64m,mode=0700"]
    volumes: [code-review-agent:/jobs]
```

- the same in the Helm chart, and its restart beside the other sandboxes in Admin (`Runtimes`).

Not proven: the real binary in the real container; the allow-list fetch from inside it; agentic against quick on the security benchmark.
