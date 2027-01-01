# Compacting memories and skills, and the company's memory (8.14, items 5 and 6)

Asked 2027-01-01. The API below is agreed with Code Arena, whose client is written against it. Status: built.

## Rules both parts keep

- A person's own memories are seen by nobody else, admins included. No admin page, audit entry, log, export or notice
  shows one, and nothing here changes that.
- Code Arena reads 404, 405 and 501 on these routes as "this Arena does not have it". A preview, a backup or a cursor that
  is not there answers 410, 409 or 400. Only `DELETE …/company-memory/{id}` answers 404, with Arena's problem body.
- Its client takes no `null` for a text or a list: an empty one is `""` or `[]`.

## 5. Compact, merge, shrink

`POST /api/code-arena/{memories|skills}/compact/{preview|apply|undo}` with the person's key, and the same under
`/api/account/{memories|skills}/compact/` for the web, with `GET …/compact` for what was done.

| | Body | Answer |
|---|---|---|
| preview | `{scope, mode, maxItems?}`; scope is `"all"`, `"tag:X"`, `"project:KEY"` or `{"ids":[…]}`; mode is `merge`, `shrink` or `both` | `{previewId, expiresAt, changes:[{kind, ids, into, reason, saves:{tokens}}], totals:{before, after}, more}` |
| apply | `{previewId, only?:[index]}` | `{applied, backupId, skipped:[index]}` |
| undo | `{backupId}` | `{restored}` |

- **What is looked at.** The person's own, only: `UserId` is theirs and the scope is not the company's. Never a pinned one, a
  proposal, or a skill that is built in, a plugin's, shared, held by the scanner, learned and not kept yet, or used by a project.
  Two people's are never in one change. The garden (Tidy now) keeps its own rules.
- **Changes.** `merge`: those that say the same, of one scope and project, into the one read most (the same words need no
  model). `drop`: one a newer one replaced, one not read for months. `summarise`: a long one in fewer words. No item is in two
  changes, so any of them can be applied alone.
- **The model.** The model for small steps, as the person, through `OneQuestion` with `SourceKind.Memory`. At most 12
  questions a preview (`more: true` says there is more to do). What it writes is checked as an edit is; a skill's must keep
  every `{{parameter}}`, `$ARGUMENTS` and file name of the original. What fails the check, or saves nothing, is left out.
- **Tags.** A memory has none: `tag:X` is its kind (`tag:decision`). Skills take `all` and `ids`.
- **Table `compactions`.** A preview and, once applied, its backup: whole rows as they were, so the source ids stay known.
  Previews live 30 minutes, backups 90 days. Both hold the person's words, so they go with "Forget all", with an erasure
  and with the person.
- **Apply** takes the preview once (a second apply answers 409) and checks each item against its print in the preview: what
  was edited, pinned or deleted since is skipped, and named in `skipped`.
- **Undo** has one owner, the backup. An item edited since keeps its edit; the ones merged into it or dropped come back.
  If the person deleted the merged one since, that change is not brought back: they forgot it.
- **Audit**: `memories.compact`, `memories.compact.undo`, `skills.…`: counts, never words.
- **Admins** compact what is the company's (its memories with `knowledge.manage`, its skills with `sharing.skills`), one
  writer's memories at a time. For people's they see totals only.

## 6. The company's memory

### Not the same as today's company memories

A memory of scope `company` is a note an admin writes, read by every answer. Those stay as they are. What people and agents
share is a table of its own, `company_memories`, so no query over people's memories can reach it, nor the reverse.

### States

`proposed` → `approved` or `rejected`, by someone who holds `company-memory.review`. `private` is one its author took back:
only they see it. An edit of an approved one is a proposal again and is not served until approved. An approval names the
version that was read, so words changed meanwhile are not approved unseen.

**Nothing is served without an admin's approval, in either mode.** `approval` takes every scope and tag; `limited` takes, and
serves, only the scopes, teams, projects and tags the policy lists. `off` (the default) stops reads and writes at once.

### Who reads an item

Worked out by the server for each request, never taken from what the caller says:

| Scope | Read by |
|---|---|
| `person` (Code Arena's word: about no project) | everyone who may read the company's memory |
| `team` | the group's members |
| `project`, an Arena project (its id) | its owner, people and groups; everyone when it is global |
| `project`, a repository (`host/group/name`) | whoever Core Intel says may read it on the code host |

Being in an Arena project that lists a repository does **not** count as reading the repository: any contributor can add any
path to a project. Without Core Intel nobody can be shown to read a repository, so sharing for one is refused (422, `policy`).
A folder that is no clone (`local/…`) cannot be shared for.

### Switches

- The company: mode, and the limits of `limited`; the longest item; how long approved and undecided ones are kept; agents
  that may neither share nor read (by name; an API caller says its own name, so for those it is a setting, not a wall).
- Each person (Memory page): read it (on), share (off), let my agents share (off). Processing restricted: no sharing.
- Permissions: `company-memory.manage` (policy, deletion) holds `company-memory.review` (the queue). Not `.read`, which the
  Auditor role would get by itself: proposals are people's words. Features `feature.company_memory` (read) and
  `feature.company_memory.share`, which rules take from a person, group or role.

### Secrets

Every text of a proposal is scanned with `Safeguards.Secrets` before anything is stored, on a share, an edit and an approval.
A hit is `422 {blocked:"secret", why}` naming the kind, never the secret; nothing of it is stored or logged.

### API for Code Arena

- `GET /api/code-arena/company-memory/policy` → `{mode, scopes, tags, you:{share, agentShare}, maxChars}`. `scopes` are words
  Code Arena compares with a memory's own (`person`, `project`), so teams and projects allowed are not in it.
- `POST /api/code-arena/company-memory` `{text, tags, scope, project, sourceId, agent?}` → `201 {id, state}`, or `422 {blocked,
  why}`. The same `sourceId` of the same person is the same item.
- `GET …?project=&since=&cursor=` → `{items:[{id, text, tags, scope, author, approvedBy, approvedAt, sourceId, sources}], next}`.
  `sourceId` is empty but for the author: it is an id of their private memory. `sources` says by what it came.
- `GET …?mine=1` → own items with `state` and `reason`. `DELETE …/{id}`: own only.

### Shown when used

Ids are short (12 characters), so that nine fit in Code Arena's `X-Arena-Memory` header of 128. The ledger keeps them in
`gateway.requests.source_memories` (`text[]`, not null, default `{}`), from the header and from the chat's own answers:
only ids of approved items. Model use shows ids, never words. In the chat, the tool `company-memory` (off in rooms) searches
approved items the asker may read, and the answer lists those it was given. It can propose one where the person lets agents.

### Kept and erased

Approved ones go after `KeepDays` (0: never), undecided and rejected ones after `UndecidedDays` (90); not for a person on
legal hold. A person's export has theirs; an admin's export leaves out the private ones, and what
memory said in the person's chats. So do a shared chat, its fork and the request log's detail. Programs (`run_code`) cannot call
the tool: what an answer was given is always listed. When a person is deleted or erased,
what is not approved goes; what is approved stays without their name, and the certificate says so.
