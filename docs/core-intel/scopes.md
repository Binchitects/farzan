# Scopes

A scope is a named set of Core Intel's sources: product 3.3 is these repositories at these branches or tags, these
document spaces, these data connections and these packs. People and groups are given each scope on its own, and a
chat, a project, a Code Arena session or an MCP session locked to a scope answers only from it.

## Scopes

Admin → Core Intel → Scopes is a **table** of the scopes you may use: name and key, what it derives from (a derived scope
sits right under its parent, indented), how many repositories (and branches), document sources, data connections, packs
and people it holds, your role on it, and when it changed. Search, sort, and click a row to open the scope's own page
(`/admin/scopes/<id>`; the same page is at `/scopes/<id>` for a scope's own admins). The counts are shown to a scope's
admins only: how much a scope keeps from a reader is not theirs to learn.

On its page, **Add a source** is one dialog with everything in it. Search all of Core Intel's sources by name, or paste a
repository's path or its address in the browser (a branch's or a tag's page chooses that ref too); narrow them by kind
(GitHub, Gitea, GitLab, documents, data, packs: what there is). Under the one chosen are, for a repository, **one branch** (one
of those it is indexed at, the first of them already chosen; another branch, tag or commit, or a pattern, that you type; or
every indexed branch), and for documents and data their paths. The line above the buttons says what will be added. **Add, then
another** keeps the dialog open for the next. A repository is in
a scope at one branch per line; to hold several branches of it, add it again, or use **Another branch** on its line.
They are saved together as the one item the server keeps (`refs` is still a list in the API, and what was saved before
shows as one line per ref). Nothing is changed until **Save sources**.

Who has **core-intel.scopes**
(part of the Core Intel admin role) makes and deletes scopes and changes every one; a scope's own admins change it and
choose its people.

### Sources

Core Intel keeps one list of its sources, of four kinds, in step with where they live (every five minutes, or
**Refresh sources**):

| Kind | What it is | Narrowed by |
|---|---|---|
| Repository | a repository Core Intel indexes, by its path in the code host | its refs: branches and tags, one a line, globs such as `release/3.*` (none: every ref it is indexed at) |
| Documents | a knowledge source (a GitLab wiki, Confluence, SharePoint, a folder, a website, uploads) | paths: the start of a document's key, such as a Confluence space or a folder |
| Data | a connection of Ask your data | paths: its tables (`schema.name`) |
| Pack | an installed knowledge pack | — |

A source that is no longer there stays in the scopes that name it, marked as gone, until someone takes it out.

### Derived scopes

A scope may derive from another: product 3.5 from product 3.3. It has its parent's sources, its own added; its own item
for a source the parent names replaces the parent's (other refs, other paths), and an item marked **taken out** removes
the parent's. Who may use a derived scope is its own, never its parent's. A scope cannot derive from itself or from one
that derives from it.

### People

Each scope has its readers (**read**: they may use it) and admins (**admin**: they may also change it and choose its
people): people, and groups: the app's own, directory (LDAP) groups, SCIM's, and the company sign-in's (OIDC) groups as
they are linked to the app's. Whoever makes a scope is its admin.

**A scope only narrows.** A reader sees a scope's sources only where each source already lets them read: GitLab's rights
on a repository and the app's rules on code, a document's readers, the data permission and the connection's groups. A
scope never opens anything to anyone.

## Locking a chat or session to a scope

- **A chat**: the scope menu at the top of the chat, or `/scope product-v3.5` (and `/scope none`) in the message box.
  Only the person does it: a model never changes the chat's scope, and a tool that asks for another is refused.
- **A project**: its owners choose its scope (the project's Settings tab). A chat put in the project, and a Code Arena
  session started in it, is locked to it; a chat moved to another project takes that project's scope, unless its person
  locked it to one of their own.
- **An agent** (Agent Studio): its owner chooses its scope in its settings; its runs' chats and tool steps answer only
  from it.
- **Code Arena** (0.8.1 on): the scope its session's chat in Arena is locked to (its project's, or one chosen in the chat's
  scope menu or with `/scope`), else its `coreIntel.scope` setting (or `ARENA_CORE_INTEL_SCOPE`), the scope's key. Code
  Arena names it to Arena and Core Intel on every call (`Core-Intel-Scope`), and reads a lock changed on the web as soon as
  Arena tells it the chat changed (at its next turn while it is answering).
- **An MCP client**: the `Core-Intel-Scope` header in the client's configuration (the scope's key), or the `scope_use`
  tool, which the client calls only when the person asks for another scope; `scope_list` and `scope_current` say which
  there are and which is in force.

A scope's page names to its readers only the sources they may read themselves (the others are counted, never named), and
`scope_current` only the repositories they may read. A scope's admin who does not manage every scope chooses among the
sources they may read. Reviews asked for in a locked chat, the review's room, a fork of a locked chat, and deep research
from a locked MCP session all keep the scope.

In a locked chat or session, the code tools answer only from the scope's repositories at its refs (a branch or tag
outside it is refused; a commit id is taken as the repository's), company knowledge from its document sources, Ask your
data from its connections and tables, and the documentation tools from its packs when it names any. Citations come from
the same sources. The chat's header shows the scope, and the model is told to keep to it and to say when a question
falls outside it.

**A scope never leaks.** A scope you may not use answers exactly as one that does not exist, everywhere (the scope
pages, the chat, Core Intel, MCP); lists show only the scopes you may use; a repository outside the scope is answered as
one Core Intel does not know, with no maintainers named. A chat locked to a scope its person may no longer use answers
from nothing until they choose another.

## Audit

Every change is in the audit log: `core-intel.scope.created`, `.changed`, `.deleted`, `.access` (who was added and
removed), `.chat`, `.project` and `.agent` (a chat's, project's or agent's scope set or taken off), and `core-intel.scope.denied` for each
use of a scope by someone who may not use it. Core Intel's own log has each `scope_use` and, on every tool call, the
scope it answered inside.
