# Plugins and APIs

A plugin is a folder (or a signed `.fap` package) with a `plugin.yaml` and the
files it names. It may bring tools for the chat (an API by its OpenAPI
document, an MCP server, or functions in its own code), skills, assistants,
safeguard rules and toolsets, and, since 8.3, **code and pages of its own**:
server code with routes, hooks, events and scheduled jobs, and pages, panels,
menu items, a settings screen and chat actions, with access to Arena's chats,
projects, models, knowledge, files, people and settings through a versioned
host API ([below](#plugins-with-code-and-pages)). **No plugin code runs in the
app**: a plugin's code runs in the plugin runtime, each plugin apart, and its
pages in sandboxed frames.

Plugins are made with the plugin framework,
[Binchitects/farzan-arena-plugin-framework](https://github.com/Binchitects/farzan-arena-plugin-framework):
its SDKs, its CLI (`arena-plugin`), its docs and examples. Arena is held to its
conformance suite (`tests/fixtures/plugins`, from the commit
`plugins/framework.lock` names; `tools/plugin-framework-sync.sh` takes a newer
one).

Installed, a plugin is a tool like any other in **Admin → Tools**: on or off,
for everyone or some groups, on in new chats, asking before each call. Its
own writes always ask first.

## Installing

**Admin → Plugins** lists:

- the plugins that come with the app (the repository's `plugins/` folder, in
  the image at `/plugins`);
- a catalog's, when **Settings → Plugins → Plugin catalog** names one (below).

**Install** first says what the plugin does (its operations or its MCP
server, how people sign in, what asks first, the skills it adds) and what
installing **grants** it: the hosts its calls go to, people's own accounts,
the calls that change things, and the skills, assistants, safeguard rules
and toolsets it adds. A plugin that asks for more than adding tools installs
only with the admin's yes (**Install and grant**); the grant is kept and
audited. Then it asks for its settings. A
secret setting is stored encrypted (under `APP_KEY`) and never shown again.
**Upload a zip** and **From an address** (with its SHA-256, so only that exact
file installs) take a plugin from outside the catalog.

**Its certificate (https)**, in **Install** and in **Settings**: the same choice
as for any server in **Admin → Tools**. **Check the certificate** (the
default), **Trust this CA** (a company CA's certificate in PEM, pasted or from
a file; the name must still match), or **Do not check** (warned of on its card,
audited as `tool.server_tls`). It applies to the plugin's MCP server or API,
and to its OAuth token address when that is on the same server (same host and
port), never to a host either redirects to (not followed); an update keeps it.

**Update to …** appears when a catalog has a newer version (compared part by
part, 1.10.0 after 1.9.2); the settings stay, and its skills, assistants,
rules and toolsets become the new version's. A version that asks for more
than was granted waits for the admin's yes. **Pin this version** keeps it
where it is: no update is offered until it is unpinned. Every version
installed is kept, its files with it: **Back to …** puts the one before back
(its settings kept, nothing new granted). **Health** shows its calls, failures
and time over the last week, the last error and failures in a row; **Check
now** reaches its server as you. A plugin's tool that fails 25 calls in a row
is turned off, and the admins hear of it (Settings → Chat → **Turn off a
failing tool**; 0: never). **Remove** takes its tool out of every chat, its
skills out of the library, its assistants, rules and toolsets away, and
forgets everyone's connected accounts for it.

Every install, update, settings change, connection and call is in the audit
log (`plugin.*`).

### Settings for a group

**For groups** on a plugin's card gives a group its own values for the
plugin's settings: another key for one department's account, another address
for a team's own server. The group's people use them; everyone else uses the
plugin's. A setting the group leaves empty is the plugin's, and emptying all
of them (or the bin) gives the group the plugin's own again. A group's
secrets are kept encrypted and never shown, as the plugin's are. Someone in
several groups gets each setting from the first of them by name that sets
it. The plugin's address and its one key are made from those values for
each call; a key each person connects themselves (Your account →
Connections) is still theirs.

## Each person's own account

A plugin that signs in **per person** (`per_person: oauth2` or `api_key`)
calls its service as the person asking, with their rights there, never with a
shared key. Until they connect, the chat says so and where: **Your account →
Connections**.

- **OAuth** (`oauth2`): **Connect** sends them to sign in at the service,
  which sends them back with a code; the app trades it for tokens, keeps them
  encrypted, and refreshes them at the plugin's token address when they
  expire. When the service no longer takes the refresh token (revoked, or
  expired itself), the chat says the sign-in has expired and to connect again
  in **Your account → Connections**. The admin registers the app
  at the service once (for GitLab: Admin → Applications, redirect URI
  `https://DOMAIN/api/account/connections/callback`) and puts its ID and
  secret in the plugin's settings.
- **API key** (`api_key`): the person pastes their own key.

## The manifest

```yaml
name: gitlab-issues            # lowercase, digits, dashes
version: 1.1.0
title: GitLab issues
description: Finds projects, reads issues, creates them and comments on them in GitLab.
tools:
  openapi: openapi.yaml        # a file in the plugin; or  mcp: https://tools.example.com/mcp
  url: "{gitlab_url}/api/v4"   # where the API is; {setting} is filled in
auth:
  per_person: oauth2           # none (one key for everyone), api_key or oauth2
  header: Authorization
  value: "Bearer {token}"      # {token}: the person's token or key (or the "token" setting)
  oauth2:
    authorize: "{gitlab_url}/oauth/authorize"
    token: "{gitlab_url}/oauth/token"
    scopes: [api]
  help: Sign in to GitLab and allow the chat to work with issues as you.
writes: [create_issue, add_note]   # functions (their own names) that ask first
skills: [skills/triage]            # folders, each a SKILL.md: a slash command and a Code Arena skill
settings:
  - { key: gitlab_url, title: GitLab address, type: url, required: true }
  - { key: client_id, title: Application ID, type: text, required: true }
  - { key: client_secret, title: Application secret, type: secret, required: true }
```

With `per_person: none`, a `token` setting (a secret) is the one key for
everyone, sent as `header: value`.

What else a plugin may bring, each a file in the plugin:

```yaml
author: Your team                      # shown before installing
homepage: https://example.com/weather-desk
assistants: [assistants/forecaster.yaml]
safeguards: [safeguards/rules.yaml]
benchmarks: [benchmarks/forecaster.yaml]
toolsets:
  - name: Weather
    description: The weather desk and the web.
    tools: [self, web]                 # self: the plugin's own tool; others by their ids
tasks:
  - name: Morning forecast
    description: Today's weather for the office, before people arrive.
    prompt: What is the weather today at the office, and should we expect delays?
    cron: "0 7 * * 1-5"
    tools: [self]                      # none: the plugin's own
```

- **An assistant** (`assistants/*.yaml`): `name`, `description`,
  `instructions`, `starters`, `tools` (`self` and others; none: the plugin's
  own), `model`, `icon`, `color`. It is for everyone; nobody changes it, and
  it goes with the plugin.
- **Safeguard rules** (`safeguards/*.yaml`): one rule, or `rules:` with
  several, each as Admin → Safeguards takes it (`name`, `detector`, `stages`,
  `action`, and the detector's fields: `patterns`, `kinds`, `topics`,
  `domains`...). They come **in monitor mode**: an admin makes them bite.
- **A benchmark** (`benchmarks/*.yaml`): one YAML bundle each, as **Admin →
  Benchmarks** takes it ([benchmarks](benchmarks.md)). It is listed there as
  the plugin's, follows its versions and goes with it; its past runs stay.
- **A toolset**: a named set of tools people switch a chat to.
- **A scheduled task**: offered as a template in **Automations** (marked
  **From** the plugin) to the people who may use the plugin's tool: a
  workflow on its schedule that asks its question with the plugin's tool and
  tells the answer under the bell. Once started from, it is theirs (runs as
  them, changed or removed as any of theirs) and stays if the plugin goes.
## Making a plugin

**Admin → Plugins → Make a plugin** downloads a starter plugin with every
part (an API document, settings, a skill, an assistant, a rule, a benchmark, a toolset).
Change it, zip the folder, and **Check a plugin** reads the zip as installing
would, without installing it: what would stop it (a file it names that is
missing, an API document with no operations, a `{placeholder}` that is not a
setting) and what looks wrong (a version not like 1.2.3, plain http, `writes`
naming no operation), and what it would ask for.

## A server of its own, in the sandbox

A plugin can bring its own MCP server, written in Python, instead of an
address: `tools: { sandbox: mcp }` names a folder in the plugin with its
`server.py` and the files beside it (side by side, up to 100 files and
1 MB). It runs in the Python sandbox: no network, a read-only root, its own
user, killed at its time limit (the sandbox's, or the server's own call
limit). Each list of its tools and each call is one short run: the app gives
it its files and its settings (`settings.json`), writes `initialize` and the
one request on its input, and reads the answers until it ends. Its list is
kept for the version installed. It needs the sandbox running (the `sandbox`
profile); otherwise the tool says so.

```yaml
name: units
version: 1.0.0
title: Units
tools: { sandbox: mcp }
settings:
  - { key: precision, title: Digits, type: text }
```

`mcp/server.py`, with the helper the sandbox has:

```python
from sandbox_tools.mcp_server import Server

server = Server("units", instructions="Lengths between metres and feet.")

@server.tool("Converts a length.", {"value": {"type": "number"}, "unit": {"type": "string", "enum": ["m", "ft"]}})
def convert(value, unit):
    digits = int(server.settings.get("precision", "2"))
    return f"{value * 3.28084:.{digits}f} ft" if unit == "m" else f"{value / 3.28084:.{digits}f} m"

server.run()
```

What a function returns is the call's text (anything else is sent as JSON);
an exception is the call's error, which the model reads. It can use what the
sandbox has (pandas, numpy, the document and picture tools...) and nothing
from the network. Its writes ask first, and who may use it is set as for any
tool.

## Skills

`skills:` lists folders in the plugin, each a `SKILL.md` (front matter, then
its instructions) and the files beside it, up to 100 files and 1 MB. A skill
is two things at once:

- **A slash command in the chat** (**Workspace → Skills**, and `/` in the
  composer), like Claude Code's: its `name` is the command, its `description`
  says when it is for (the model uses it on its own when the question fits),
  its `parameters` are the fields the composer asks for, and its instructions
  take them as `{{name}}`; `$ARGUMENTS` is what the person typed after the
  fields. A `{{variable}}` not declared is a required parameter.
- **A Code Arena skill**: Code Arena keeps the skills of the plugins its
  person may use under its config folder's `plugin-skills/`, written anew at
  each start when Arena answers (kept as they were when it does not); the
  project's and the person's own skills of the same name win.

```markdown
---
name: triage
title: Triage a GitLab issue
description: Sort a GitLab issue — what it asks, bug or feature, how urgent, which labels — without changing it.
parameters:
  - { name: issue, description: "The issue's number, like 42" }
  - { name: project, description: "The project's path, like team/app" }
---
Triage issue #{{issue}} in the GitLab project {{project}}. Read it and its comments, then say …
```

A parameter may say `required: false` and a `default`. A plugin's skills are
for whoever may use its tool (Admin → Tools), and nobody changes them: they
come with an install or an update, and go with the plugin. `gitlab-issues`
brings `/triage`.

## An API by its OpenAPI document

Without a plugin, **Admin → Tools → Add a server or API → API (OpenAPI)**
takes a document (pasted, or fetched from its address), the API's address (or
the document's first server) and an optional key header. **Read it** lists
the operations before you add it. On a server with a company CA or a
self-signed certificate, choose **Trust this CA** or **Do not check** under
**Its certificate**: the document is fetched, and the calls made, with it.
**Read it** says why a certificate was refused, at the document's address or
at the API's own (checked even when the document is pasted).

Each operation becomes a function named `{api}__{operationId}` (snake case):
its path, query and header parameters and its JSON body are the arguments,
references (`$ref`) resolved. A call returns the status and the body (cut at
100,000 characters). Anything but GET, HEAD and OPTIONS asks the person first,
whatever the tool's own setting. OpenAPI 3 only; convert Swagger 2 first.

## A catalog

**Settings → Plugins → Plugin catalog** is the address of an `index.json`:

```json
{ "plugins": [
  { "name": "jira", "version": "1.2.0", "title": "Jira", "description": "…",
    "url": "jira-1.2.0.zip", "sha256": "…", "per_person": "oauth2" } ] }
```

A zip's address may be relative to the index. Each zip is checked against its
SHA-256. With **Catalog's public key** (PEM, ECDSA P-256) set, the index must
also come with `index.json.sig`, its signature in base64 (DER), or nothing is
installed from it:

```bash
openssl dgst -sha256 -sign catalog-key.pem index.json | base64 -w0 > index.json.sig
```

## Plugins with code and pages

`apiVersion: arena.plugins/v3`, a superset of the manifest above: every field
keeps its meaning, and a plugin installed before 8.3 is made v3 by the upgrade
(its manifest and every version kept, with `apiVersion` first and a version like
1.2.3). The framework's docs say every field; in short:

```yaml
apiVersion: arena.plugins/v3
name: ticket-desk
version: 1.0.0
arena: ">=8.3.0 <9.0.0"            # refused outside these versions
permissions: [chats.read, storage, notify, { network: [tickets.example.com] }]
server: { entry: server/index.js, memoryMb: 128, timeoutMs: 15000 }
tools: { functions: [{ name: create_ticket, description: Opens a ticket., writes: true }] }
routes: [{ method: GET, path: /tickets, access: person }]
hooks: [{ on: chat.message.before_model, mode: observe }]
events: [chat.message.created]
jobs: [{ name: digest, cron: "0 7 * * 1-5" }]
ui:
  pages: [{ id: board, title: Ticket board, path: board, entry: ui/board.html }]
  menu: [{ page: board, section: build }]
  panels: [{ id: related, title: Tickets of this chat, slot: chat.sidebar, entry: ui/panel.html }]
  settings: { entry: ui/settings.html }
```

### Media, streaming and files (Arena 8.7, framework 0.4.0)

- **`media.start` / `media.get`** (scope `media.make`): a picture, speech, music, video (from a picture of the
  person's) or 3D model, as the person: their access rules, credit, safeguards, the request log, and at most three
  jobs going at once with their own. Its files are theirs, in the media studio. **`media.finished`** is sent to the
  plugin that started the job, and no other.
- **`models.chat` with `onText`** gives the answer in pieces. Where an answer rule watches the person or model,
  the answer comes whole, after the rule has read it.
  A plugin's media is booked to the person, tagged `plugin:<name>`; it starts at most 20 a minute.
- **Files** are read whole up to 2.5 MB, or in parts of 1.5 MB (`files.read`). A message to or from a worker over
  4 MB fails that call alone; before 8.7 it ended the worker.

### Installing one

A plugin with code or pages installs only from a `.fap` **signed by a trusted
publisher**: Admin → Plugins → **Trusted publishers** takes a publisher's public
key (`arena-plugin keygen` writes it; a private key is refused). Settings →
Plugins → **Allow unsigned plugins with code** lets unsigned ones in, for a test
Arena. Installing shows what it asks for in words (its code, its pages, each
host API scope, each internet host) and needs the admin's yes; Arena checks
every file against the package's signed list first.

On its card: **On / Off**, and why it is off (an admin, or its breaker: below);
who signed it; **What it may reach**: each scope and host it asks for, ticked
when granted (an admin with Grant plugins may grant less, or take a grant back:
refused from the plugin's next call on); **Worker and logs**: its process in the
runtime, its memory and restarts, the last lines it wrote, timed and searchable
(the newest 5,000 are kept, for 30 days); **Its own settings**,
the plugin's screen, for its managers. Who may use it is set in Admin → Tools
as for any tool (everyone, admins, or some groups): its tools, pages, panels,
events and hooks are only for them.

Permissions: **plugins.grant** (what plugins may reach, the trusted keys),
**plugins.enable** (on and off), beside plugins.read, install, configure and
remove; a plugin's **managers** (people or groups) may configure that plugin
only. **feature.plugins.develop** pushes dev installs (below).

### How it runs

- **Its code** runs in the `plugins` service (deploy/services/plugins, the
  `plugins` feature): one worker a plugin, its own user, its code where it can
  read and not change it, no network at all, rlimits (processes, open files,
  file size, CPU), a heap cap and a watch on its memory and CPU, a deadline on
  every call. A crash fails only its own call; the worker starts again on the
  next (waiting longer each time it crashes again with no call answered).
- **Its pages** are frames with an opaque origin (`sandbox allow-scripts`, and
  the same as the files' own policy): no cookies, storage or Arena of their own,
  no network. They reach Arena only through the page around them, which answers
  only its own frame, 50 calls a second, and shows a frame that does not start
  within 8 seconds, or floods it, as not working, while the page goes on.
- **Every host API call** is checked: the plugin on, the scope granted, the
  call's person allowed the plugin and holding the feature, then only their own
  things. `http.fetch` is made by the app, to the granted hosts only, https,
  public addresses only. Denials and every write or outward call are audited
  (`plugin.denied`, `plugin.call`).
- **The breaker**: five of its own failures in a row, or ten of its last twenty
  within ten minutes, turn the plugin off by itself: its worker stopped, its
  admins told on the bell, audited `plugin.auto_disabled`. An admin turns it on.
- **Hooks** (a message before the model reads it, an answer once it is
  finished, a tool call before it runs, a file a person uploads before it is
  kept) run within their deadlines; a failing one is skipped unless it fails
  closed with hooks.block granted. A changed answer replaces the words on the
  person's page; a refused upload is not kept. **Events** (chats, messages,
  projects, tasks, uploads, people made, group members, plugins installed or
  set) are delivered at least once in the background; **jobs** run on their
  cron, once across replicas.
- **IDE panels** show in Code Studio: the Code page's Plugins tab, and beside
  each review, which the panel is told (`context.review`).

### Publishing and dev installs

`POST /api/plugins/packages` takes a `.fap` with a person's API key
(`arena-plugin publish`): one who may install plugins installs a new one with
only what needs nobody's yes granted (off until an admin grants the rest), or
updates one that asks for nothing more. With `?dev=true` (`arena-plugin dev`),
and Settings → Plugins → **Developers' own installs** on, a person with
feature.plugins.develop pushes a dev install of their own: its own name, a
version of its own each push, seen and used by them only.

`tools/plugin-dev-stack.sh up` starts a throwaway Arena from this checkout for
making plugins (Postgres and the runtime from local images, the app by
`tools/dn run`, the web by vite, on http://localhost:5173); its browser tests
are `src/web/e2e/plugins.spec.ts`.

### How it is tested

`tests/deploy/test_plugin_runtime.py` runs the runtime's container with
compose's limits and breaks the framework's chaos plugin every way (isolation,
timeouts, memory, processes, files, crashes, the protocol);
`PluginRuntimeTests` drives the app with the real runtime (signatures, tools,
routes, grants, the frames' files, the breaker, hooks, events, dev installs);
`PluginConformanceTests` holds Arena to the framework's manifests and packages;
`PluginsV3MigrationTests` upgrades v2 installs; `plugin-bridge.test.ts` and
`e2e/plugins.spec.ts` the frames in a browser.
