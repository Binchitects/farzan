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

## Leaderboard metrics (item 4)

Per-person programming skill, knowledge and specialty (languages, areas) derived from the change reports and
review evidence and Code Arena usage, each number with its evidence, a time window, an opt-out per person, and the
report's privacy rules. Stored as rows of `(person, metric, window, value, basis jsonb)`; shown on the existing
leaderboard and scorecard.

## Unproven at design time

Code Arena's marker for its commits; the time estimate's accuracy; the quality rubric's agreement with humans.
