# Progress of the 8.13 parallel sessions

Each session writes its own section here: what is pushed, the tour text and the
changelog lines the release session takes over (nobody but that session edits
CHANGELOG.md, whats-new.tsx or the version files).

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
