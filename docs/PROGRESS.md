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
